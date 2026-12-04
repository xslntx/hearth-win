using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using Hearth.E2ee;
using Hearth.Model;
using Hearth.Net;

namespace Hearth.App
{
    public enum SessionEventKind
    {
        Connection,
        Rooms,
        Presence,
        Message,
        MessageUpdated,
        Typing,
        Nudge,
        Read,
        RoomEvent,
        Pins,
        RoomRemoved,
        Me,
        CallActive,
        CallRing,
        CallRingStop,
        CallEnd,
        CallNote,
        Contacts,
    }

    /// <summary>What the server says about a call in a room (call.active frames).</summary>
    public sealed class ActiveCall
    {
        public string RoomId = "";
        public bool Ringing;
        public string StartedBy = "";
        public string StartedByName = "";
        public long StartedAt;
        public List<string> Participants = new List<string>(); // Hearth user ids
        public Dictionary<string, bool> MicOn = new Dictionary<string, bool>(); // identity (userId:device) -> microphone on
        public Dictionary<string, bool> CamOn = new Dictionary<string, bool>();
        public Dictionary<string, bool> ScreenOn = new Dictionary<string, bool>(); // identity -> sharing the screen
    }

    public sealed class SessionEvent
    {
        public SessionEventKind Kind;
        public string RoomId = "";
        public Msg Message;
        public UserInfo User;
        public string Text = "";
        public bool Mine;
        public bool Flag;
    }

    public delegate void SessionHandler(SessionEvent e);

    /// <summary>
    /// Everything the client knows about the signed-in account: contacts, rooms,
    /// messages, encryption keys, and the live connection that keeps them current.
    ///
    /// Thread model: every public method is safe to call from any thread (state is
    /// guarded by one lock); blocking calls are meant to be run off the UI thread.
    /// Events are delivered on the UI thread when Sync is set (a Form), inline
    /// otherwise (tests).
    /// </summary>
    public sealed class Session
    {
        public readonly Api Api;
        public E2eeKeys Keys;
        public ISynchronizeInvoke Sync;
        public event SessionHandler Changed;

        private readonly object gate = new object();
        private UserInfo me;
        private readonly Dictionary<string, UserInfo> users = new Dictionary<string, UserInfo>();
        private readonly List<RoomInfo> rooms = new List<RoomInfo>();
        private readonly Dictionary<string, List<Msg>> messages = new Dictionary<string, List<Msg>>();
        private readonly Dictionary<string, List<SystemLine>> lines = new Dictionary<string, List<SystemLine>>();
        private readonly Dictionary<string, Dictionary<string, DateTime>> typing = new Dictionary<string, Dictionary<string, DateTime>>();
        private readonly Dictionary<string, int> viewing = new Dictionary<string, int>();
        private string dataDir;

        private Thread realtime;
        private volatile bool stopping;
        private readonly ManualResetEvent stopEvent = new ManualResetEvent(false);
        private readonly ManualResetEvent closedEvent = new ManualResetEvent(false);
        private WebSocketClient ws;
        private bool connected;
        private bool visible = true;
        public string ConnectionText = "Connecting";

        public sealed class SystemLine
        {
            public long At;
            public string Text = "";
        }

        public Session(string serverUrl)
        {
            Api = new Api(serverUrl);
        }

        public string Server
        {
            get { return Api.BaseUrl; }
        }

        // ------------------------------------------------------------ snapshots

        public UserInfo Me
        {
            get { lock (gate) { return me; } }
        }

        public bool Connected
        {
            get { lock (gate) { return connected; } }
        }

        public List<RoomInfo> Rooms()
        {
            lock (gate) { return new List<RoomInfo>(rooms); }
        }

        public RoomInfo Room(string id)
        {
            lock (gate)
            {
                foreach (RoomInfo r in rooms)
                {
                    if (r.Id == id) return r;
                }
                return null;
            }
        }

        private Api.ContactState contactState = new Api.ContactState();

        /// <summary>People who asked to add this account and are waiting for an answer.</summary>
        public List<UserInfo> IncomingRequests()
        {
            lock (gate) { return new List<UserInfo>(contactState.Incoming); }
        }

        public List<UserInfo> OutgoingRequests()
        {
            lock (gate) { return new List<UserInfo>(contactState.Outgoing); }
        }

        /// <summary>Accepted contacts (people in a shared chat are visible too, but are not contacts).</summary>
        public List<UserInfo> ContactPeople()
        {
            lock (gate)
            {
                List<UserInfo> list = new List<UserInfo>();
                foreach (string id in contactState.Contacts)
                {
                    UserInfo u;
                    if (users.TryGetValue(id, out u)) list.Add(u);
                }
                return list;
            }
        }

        /// <summary>
        /// Reload who this account may see (the server shows only contacts and people in a shared chat) and the requests waiting.
        /// Blocking: call it off the UI thread.
        /// </summary>
        public void ReloadContacts()
        {
            Api.ContactState state = Api.Contacts();
            List<UserInfo> all = Api.Users();
            lock (gate)
            {
                contactState = state;
                Dictionary<string, bool> keep = new Dictionary<string, bool>();
                foreach (UserInfo u in all)
                {
                    keep[u.Id] = true;
                    if (me != null && u.Id == me.Id) continue;
                    MergeUser(u, true);
                }
                List<string> gone = new List<string>();
                foreach (string id in users.Keys) if (!keep.ContainsKey(id) && (me == null || id != me.Id)) gone.Add(id);
                foreach (string id in gone) users.Remove(id);
            }
            Raise(SessionEventKind.Presence, "");
            Raise(SessionEventKind.Contacts, "");
        }

        public List<UserInfo> Users()
        {
            lock (gate) { return new List<UserInfo>(users.Values); }
        }

        public UserInfo User(string id)
        {
            lock (gate)
            {
                UserInfo u;
                return users.TryGetValue(id, out u) ? u : null;
            }
        }

        public List<Msg> Messages(string roomId)
        {
            lock (gate)
            {
                List<Msg> l;
                return messages.TryGetValue(roomId, out l) ? new List<Msg>(l) : new List<Msg>();
            }
        }

        public List<SystemLine> Lines(string roomId)
        {
            lock (gate)
            {
                List<SystemLine> l;
                return lines.TryGetValue(roomId, out l) ? new List<SystemLine>(l) : new List<SystemLine>();
            }
        }

        /// <summary>People currently typing in a room, other than me.</summary>
        public List<UserInfo> Typers(string roomId)
        {
            lock (gate)
            {
                List<UserInfo> result = new List<UserInfo>();
                Dictionary<string, DateTime> d;
                if (typing.TryGetValue(roomId, out d))
                {
                    DateTime now = DateTime.UtcNow;
                    foreach (KeyValuePair<string, DateTime> kv in d)
                    {
                        UserInfo u;
                        if (kv.Value > now && users.TryGetValue(kv.Key, out u))
                        {
                            result.Add(u);
                        }
                    }
                }
                return result;
            }
        }

        public int TotalUnread()
        {
            lock (gate)
            {
                int n = 0;
                foreach (RoomInfo r in rooms) n += r.Unread;
                return n;
            }
        }

        // ------------------------------------------------------------ events

        private void Raise(SessionEvent e)
        {
            SessionHandler h = Changed;
            if (h == null)
            {
                return;
            }
            ISynchronizeInvoke s = Sync;
            if (s != null && s.InvokeRequired)
            {
                try
                {
                    s.BeginInvoke(h, new object[] { e });
                }
                catch (InvalidOperationException)
                {
                    // the window is gone
                }
            }
            else
            {
                h(e);
            }
        }

        private void Raise(SessionEventKind kind, string roomId)
        {
            SessionEvent e = new SessionEvent();
            e.Kind = kind;
            e.RoomId = roomId;
            Raise(e);
        }

        // ------------------------------------------------------------ sign in

        public UserInfo SignIn(string username, string password)
        {
            UserInfo u = Api.Login(username, password);
            Attach(u);
            return u;
        }

        /// <summary>Signs in with a remembered device (the secret is spent; nextToken is the one to keep).</summary>
        public UserInfo SignInRemembered(string id, string token, out string nextToken)
        {
            UserInfo u = Api.RememberLogin(id, token, out nextToken);
            Attach(u);
            return u;
        }

        public UserInfo Resume(string cookie)
        {
            Api.Http.Cookie = cookie;
            UserInfo u = Api.Me();
            Attach(u);
            return u;
        }

        public string Cookie
        {
            get { return Api.Http.Cookie; }
        }

        private void Attach(UserInfo u)
        {
            lock (gate)
            {
                me = u;
                users[u.Id] = u;
            }
            dataDir = Paths.Dir;
            Keys = E2eeKeys.LoadOrCreate(dataDir, Api.BaseUrl, u.Id);
            Api.DeviceId = Keys.DeviceId;
        }

        /// <summary>Load contacts and rooms, register this device for encryption, decrypt previews.</summary>
        public void Load()
        {
            List<UserInfo> all = Api.Users();
            Api.ContactState cstate = null;
            try { cstate = Api.Contacts(); } catch (Exception) { /* an older server has no contacts: everyone is visible */ }
            try
            {
                Keys.Ensure(Api, false);
            }
            catch (Exception)
            {
                // encryption stays locked; plain rooms still work
            }
            List<RoomInfo> list = Api.Rooms();
            lock (gate)
            {
                if (cstate != null) contactState = cstate;
                foreach (UserInfo u in all)
                {
                    if (me != null && u.Id == me.Id)
                    {
                        me.Status = u.Status;
                        me.StatusMessage = u.StatusMessage;
                        me.DisplayName = u.DisplayName;
                        users[u.Id] = me;
                    }
                    else
                    {
                        users[u.Id] = u;
                    }
                }
                rooms.Clear();
                foreach (RoomInfo r in list)
                {
                    foreach (UserInfo m in r.Members)
                    {
                        MergeUser(m, false);
                    }
                    DecryptInto(r.LastMessage, r);
                    rooms.Add(r);
                }
                SortRooms();
            }
            Raise(SessionEventKind.Rooms, "");
        }

        private void SortRooms()
        {
            rooms.Sort(delegate(RoomInfo a, RoomInfo b)
            {
                long at = a.LastMessage != null ? a.LastMessage.CreatedAt : a.CreatedAt;
                long bt = b.LastMessage != null ? b.LastMessage.CreatedAt : b.CreatedAt;
                return bt.CompareTo(at);
            });
        }

        private void MergeUser(UserInfo u, bool presence)
        {
            UserInfo existing;
            if (users.TryGetValue(u.Id, out existing))
            {
                existing.Username = u.Username;
                existing.DisplayName = u.DisplayName;
                existing.AvatarColor = u.AvatarColor;
                existing.Avatar = u.Avatar;
                if (presence || existing.Id != (me != null ? me.Id : ""))
                {
                    if (presence)
                    {
                        existing.Status = u.Status;
                        existing.StatusMessage = u.StatusMessage;
                    }
                }
            }
            else
            {
                users[u.Id] = u;
            }
        }

        // ------------------------------------------------------------ decryption

        private void DecryptInto(Msg m, RoomInfo room)
        {
            if (m == null)
            {
                return;
            }
            if (m.Deleted)
            {
                m.Text = "";
                return;
            }
            bool locked, failed;
            m.Text = Keys.Decrypt(m.RoomId.Length > 0 ? m.RoomId : (room != null ? room.Id : ""), m.Body, out locked, out failed);
            m.Locked = locked;
            m.Failed = failed;
            if (m.ReplyTo != null)
            {
                bool l2, f2;
                string qt = Keys.Decrypt(m.RoomId, m.ReplyTo.Body, out l2, out f2);
                m.ReplyTo.Text = l2 || f2 ? "" : qt;
            }
        }

        /// <summary>The text to show for a message, with a placeholder when it cannot be read.</summary>
        public static string Display(Msg m)
        {
            if (m.Deleted) return "This message was deleted.";
            if (m.Locked) return "Encrypted message. Another device has to add this one before it can be read.";
            if (m.Failed) return "Encrypted message that could not be opened with the key this device has.";
            return m.Text;
        }

        // ------------------------------------------------------------ messages

        public void OpenRoom(string roomId, int limit)
        {
            List<Msg> list = Api.Messages(roomId, 0, limit);
            RoomInfo room = Room(roomId);
            lock (gate)
            {
                foreach (Msg m in list) DecryptInto(m, room);
                messages[roomId] = list;
            }
            Raise(SessionEventKind.Message, roomId);
        }

        /// <summary>Older history. Returns how many messages were added.</summary>
        public int LoadOlder(string roomId, int limit)
        {
            List<Msg> cur = Messages(roomId);
            if (cur.Count == 0)
            {
                return 0;
            }
            List<Msg> older = Api.Messages(roomId, cur[0].CreatedAt, limit);
            RoomInfo room = Room(roomId);
            lock (gate)
            {
                List<Msg> have = messages[roomId];
                int added = 0;
                for (int i = older.Count - 1; i >= 0; i--)
                {
                    if (IndexOf(have, older[i].Id) < 0)
                    {
                        DecryptInto(older[i], room);
                        have.Insert(0, older[i]);
                        added++;
                    }
                }
                return added;
            }
        }

        private static int IndexOf(List<Msg> list, string id)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Id == id) return i;
            }
            return -1;
        }

        private void Upsert(Msg m, bool raiseNew, bool updated)
        {
            RoomInfo room;
            Msg quotedFix = null;
            lock (gate)
            {
                room = null;
                foreach (RoomInfo r in rooms) if (r.Id == m.RoomId) room = r;
                DecryptInto(m, room);
                List<Msg> list;
                if (messages.TryGetValue(m.RoomId, out list))
                {
                    int i = IndexOf(list, m.Id);
                    if (i >= 0) list[i] = m;
                    else
                    {
                        list.Add(m);
                        list.Sort(delegate(Msg a, Msg b) { return a.CreatedAt.CompareTo(b.CreatedAt); });
                    }
                }
                if (room != null && (room.LastMessage == null || m.CreatedAt >= room.LastMessage.CreatedAt || room.LastMessage.Id == m.Id))
                {
                    room.LastMessage = m;
                    SortRooms();
                }
                quotedFix = m;
            }
            SessionEvent e = new SessionEvent();
            e.Kind = updated ? SessionEventKind.MessageUpdated : SessionEventKind.Message;
            e.RoomId = m.RoomId;
            e.Message = quotedFix;
            e.Mine = me != null && m.UserId == me.Id;
            Raise(e);
        }

        public Msg SendText(string roomId, string text, string replyTo)
        {
            RoomInfo room = Room(roomId);
            string body = text.Trim();
            if (body.Length == 0)
            {
                return null;
            }
            if (room != null && room.Encrypted)
            {
                EnsureEncryptionReady();
                body = Keys.EncryptText(roomId, body);
            }
            bool known;
            long baseline = Baseline(roomId, out known);
            Msg m = SendWithRetry(roomId, body, replyTo, room != null && room.Encrypted, baseline, known);
            if (m != null)
            {
                Upsert(m, true, false);
            }
            Typing(roomId, false);
            return m;
        }

        /// <summary>
        /// Newest server timestamp in this room before sending. From the cache when the room is open;
        /// otherwise one message is asked from the server (0 for an empty room). known is false only when
        /// that request failed, and then a lost reply cannot be told from a lost request.
        /// </summary>
        private long Baseline(string roomId, out bool known)
        {
            long newest = 0;
            List<Msg> cached = Messages(roomId);
            List<Msg> list = cached;
            known = true;
            if (cached.Count == 0)
            {
                try
                {
                    list = Api.Messages(roomId, 0, 1);
                }
                catch (Exception)
                {
                    known = false;
                    return 0;
                }
            }
            foreach (Msg m in list)
            {
                if (m != null && m.CreatedAt > newest)
                {
                    newest = m.CreatedAt;
                }
            }
            return newest;
        }

        /// <summary>
        /// One retry for transport failures. A send can fail after the server stored the
        /// message, when the connection dies on the way back, so look for it before repeating.
        /// Matching is by the server-assigned createdAt against the newest message we held
        /// before sending, never against this PC's clock: a skewed clock would never match and
        /// the retry would duplicate the line anyway.
        /// Encrypted rooms are not retried, because the ciphertext is randomised, so a
        /// duplicate cannot be detected. Certificate failures are not retried either: they are
        /// not transient and the same host will fail the same way.
        /// </summary>
        private Msg SendWithRetry(string roomId, string body, string replyTo, bool encrypted, long baseline, bool known)
        {
            // One id for both attempts: a server that knows clientId returns the first copy instead of storing a second.
            string clientId = Api.NewClientId();
            try
            {
                return Api.SendMessage(roomId, body, replyTo, clientId);
            }
            catch (ApiException ex)
            {
                if (ex.Status != 0 || encrypted || !string.IsNullOrEmpty(ex.Fingerprint))
                {
                    throw;
                }
                Thread.Sleep(700);
                if (known)
                {
                    Msg already = FindJustSent(roomId, body, baseline);
                    if (already != null)
                    {
                        return already;
                    }
                }
                // Not found (or no baseline could be read): send once more. Losing the line is worse for
                // the user than a rare duplicate they can delete.
                return Api.SendMessage(roomId, body, replyTo, clientId);
            }
        }

        /// <summary>The message from this attempt, if the previous send actually landed.</summary>
        private Msg FindJustSent(string roomId, string body, long baseline)
        {
            UserInfo self = Me;
            if (self == null)
            {
                return null;
            }
            try
            {
                foreach (Msg m in Api.Messages(roomId, 0, 5))
                {
                    if (m != null && m.UserId == self.Id && m.Body == body && m.CreatedAt > baseline)
                    {
                        return m;
                    }
                }
            }
            catch (Exception)
            {
                // Best effort only. If this lookup fails we still retry once above; the code
                // says so rather than pretending we always have a guard.
            }
            return null;
        }

        /// <summary>Like the web client's ensureGroupReady: found the group if nobody has, else we must wait to be added.</summary>
        public void EnsureEncryptionReady()
        {
            if (Keys.Ready)
            {
                return;
            }
            Keys.Ensure(Api, true);
            if (!Keys.Ready)
            {
                throw new ApiException(0, "This device has not been added to the encrypted group yet. Open Hearth on a device that has, and it will add this one.");
            }
        }

        public Msg Edit(Msg m, string newText)
        {
            RoomInfo room = Room(m.RoomId);
            string body = newText.Trim();
            if (room != null && room.Encrypted)
            {
                EnsureEncryptionReady();
                body = Keys.EncryptText(m.RoomId, body);
            }
            Msg u = Api.EditMessage(m.Id, body);
            if (u != null) Upsert(u, false, true);
            return u;
        }

        public void Delete(Msg m)
        {
            Api.DeleteMessage(m.Id);
            // the server broadcasts message.deleted; apply locally as well for instant feedback
            RemoveMessage(m.RoomId, m.Id);
        }

        /// <summary>Take a deleted message out of the conversation, the list preview and the pins.</summary>
        private void RemoveMessage(string roomId, string id)
        {
            lock (gate)
            {
                List<Msg> list;
                if (messages.TryGetValue(roomId, out list))
                {
                    int i = IndexOf(list, id);
                    if (i >= 0) list.RemoveAt(i);
                }
                foreach (RoomInfo r in rooms)
                {
                    if (r.Id != roomId) continue;
                    if (r.LastMessage != null && r.LastMessage.Id == id)
                    {
                        r.LastMessage = (messages.TryGetValue(roomId, out list) && list.Count > 0) ? list[list.Count - 1] : null;
                        SortRooms();
                    }
                }
            }
            SessionEvent e = new SessionEvent();
            e.Kind = SessionEventKind.MessageUpdated;
            e.RoomId = roomId;
            Raise(e);
            SessionEvent rooms2 = new SessionEvent();
            rooms2.Kind = SessionEventKind.Rooms;
            rooms2.RoomId = roomId;
            Raise(rooms2);
        }

        public static long NowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        public Msg React(Msg m, string emoji)
        {
            Msg u = Api.React(m.Id, emoji);
            if (u != null) Upsert(u, false, true);
            return u;
        }

        public Msg SendFile(string roomId, string path, string caption)
        {
            return SendFile(roomId, path, caption, null);
        }

        /// <summary>
        /// Uploads a file without holding it in memory: plain rooms stream straight from the disk;
        /// encrypted rooms are sealed to a temporary file in 64 KiB pieces first (the same bytes the
        /// web client produces) and that file is streamed. Progress and cancellation via transfer.
        /// </summary>
        public Msg SendFile(string roomId, string path, string caption, Transfer transfer)
        {
            return SendFile(roomId, path, caption, transfer, null);
        }

        /// <summary>
        /// Same upload, with a caller-chosen idempotency id: a retry after a failure repeats
        /// the id instead of creating a second message.
        /// </summary>
        public Msg SendFile(string roomId, string path, string caption, Transfer transfer, string clientId)
        {
            string name = Path.GetFileName(path);
            string mime = Mime.ForFile(name);
            RoomInfo room = Room(roomId);
            Msg m;
            if (room != null && room.Encrypted)
            {
                EnsureEncryptionReady();
                string tmp = Path.Combine(Path.GetTempPath(), "hearth-seal-" + Guid.NewGuid().ToString("N"));
                try
                {
                    string envelope;
                    using (FileStream plain = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (FileStream outp = new FileStream(tmp, FileMode.Create, FileAccess.ReadWrite))
                    {
                        Keys.SealFileStream(roomId, plain, outp, mime, out envelope, transfer);
                    }
                    string body = caption;
                    if (body != null && body.Length > 0) body = Keys.EncryptText(roomId, body);
                    using (FileStream up = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        m = Api.UploadStream(roomId, name, "application/octet-stream", up, up.Length, body, true, envelope, transfer, clientId);
                    }
                }
                finally
                {
                    try { File.Delete(tmp); } catch (Exception) { }
                }
            }
            else
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    m = Api.UploadStream(roomId, name, mime, fs, fs.Length, caption, false, null, transfer, clientId);
                }
            }
            if (m != null) Upsert(m, true, false);
            return m;
        }

        /// <summary>Downloads an attachment to a file, decrypting when needed, never holding it in memory.</summary>
        public string FetchAttachmentToFile(Msg m, Attachment a, string target, Transfer transfer)
        {
            if (!a.Encrypted)
            {
                using (FileStream fs = new FileStream(target, FileMode.Create, FileAccess.Write))
                {
                    try { Api.DownloadAttachmentTo(a.Id, fs, transfer); }
                    catch (Exception) { fs.Close(); try { File.Delete(target); } catch (Exception) { } throw; }
                }
                return a.Mime;
            }
            string tmp = Path.Combine(Path.GetTempPath(), "hearth-open-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (FileStream enc = new FileStream(tmp, FileMode.Create, FileAccess.ReadWrite))
                {
                    Api.DownloadAttachmentTo(a.Id, enc, transfer);
                    enc.Flush();
                    string mime;
                    using (FileStream outp = new FileStream(target, FileMode.Create, FileAccess.Write))
                    {
                        if (!Keys.OpenFileStream(m.RoomId, a.Envelope, enc, outp, out mime, transfer))
                        {
                            outp.Close();
                            try { File.Delete(target); } catch (Exception) { }
                            throw new ApiException(0, "This attachment is encrypted and this device does not have the key to open it.");
                        }
                        return mime.Length > 0 ? mime : a.Mime;
                    }
                }
            }
            finally
            {
                try { File.Delete(tmp); } catch (Exception) { }
            }
        }

        /// <summary>Small attachments (pictures shown inline, tests) as bytes. Large files use FetchAttachmentToFile.</summary>
        public byte[] FetchAttachment(Msg m, Attachment a, out string mime)
        {
            MemoryStream raw = new MemoryStream();
            Api.DownloadAttachmentTo(a.Id, raw, null);
            if (!a.Encrypted) { mime = a.Mime; return raw.ToArray(); }
            raw.Position = 0;
            MemoryStream outp = new MemoryStream();
            if (!Keys.OpenFileStream(m.RoomId, a.Envelope, raw, outp, out mime, null))
                throw new ApiException(0, "This attachment is encrypted and this device does not have the key to open it.");
            if (mime == null || mime.Length == 0) mime = a.Mime;
            return outp.ToArray();
        }

        public Msg Forward(Msg m, string targetRoomId)
        {
            RoomInfo src = Room(m.RoomId), dst = Room(targetRoomId);
            if (src != null && dst != null && !src.Encrypted && !dst.Encrypted)
            {
                Msg f = Msg.Parse(Json.Get(Json.Obj(Json.Parse(Api.ForwardRaw(m.Id, targetRoomId))), "message"));
                if (f != null) Upsert(f, true, false);
                return f;
            }
            // encrypted rooms: the text is re-sealed for the destination room (keys are per room)
            return SendText(targetRoomId, m.Text, null);
        }

        public void MarkRead(string roomId)
        {
            lock (gate)
            {
                RoomInfo r = null;
                foreach (RoomInfo x in rooms) if (x.Id == roomId) r = x;
                if (r != null) r.Unread = 0;
            }
            Api.MarkRead(roomId);
            Raise(SessionEventKind.Rooms, roomId);
        }

        public void ChangeRoom(string roomId, string name, string topic)
        {
            RoomInfo r = Api.UpdateRoom(roomId, name, topic);
            lock (gate) { UpsertRoom(r); }
            Raise(SessionEventKind.Rooms, roomId);
        }

        public void SetAvatar(string pathOrNull)
        {
            UserInfo u = pathOrNull == null ? Api.RemoveAvatar() : Api.UploadAvatar(pathOrNull);
            lock (gate)
            {
                if (me != null) me.Avatar = u.Avatar;
                avatarBytes.Clear();
            }
            Raise(SessionEventKind.Me, "");
            Raise(SessionEventKind.Presence, "");
        }

        public void Nudge(string roomId)
        {
            Api.Nudge(roomId);
        }

        private readonly Queue<string> nudgeQueue = new Queue<string>();
        private Thread nudgeWorker;
        public long NudgesSent, NudgesFailed;

        /// <summary>
        /// Fire and forget: every call sends one nudge, in order, on a worker thread (never on the caller, never dropped, no cool-down).
        /// A burst of clicks just queues; the worker drains it as fast as the server answers.
        /// </summary>
        public void QueueNudge(string roomId)
        {
            lock (nudgeQueue)
            {
                nudgeQueue.Enqueue(roomId);
                if (nudgeWorker != null) return;
                nudgeWorker = new Thread(new ThreadStart(NudgeLoop));
                nudgeWorker.IsBackground = true;
                nudgeWorker.Start();
            }
        }

        private void NudgeLoop()
        {
            while (true)
            {
                string room;
                lock (nudgeQueue)
                {
                    if (nudgeQueue.Count == 0) { nudgeWorker = null; return; }
                    room = nudgeQueue.Dequeue();
                }
                try { Api.Nudge(room); Interlocked.Increment(ref NudgesSent); }
                catch (Exception ex) { Interlocked.Increment(ref NudgesFailed); Hearth.App.Paths.Log("nudge failed: " + ex.Message); }
            }
        }

        public RoomInfo OpenDm(string userId)
        {
            RoomInfo r = Api.OpenDm(userId);
            lock (gate)
            {
                UpsertRoom(r);
            }
            Raise(SessionEventKind.Rooms, r.Id);
            return r;
        }

        public RoomInfo CreateGroup(string name, List<string> memberIds, bool encrypted)
        {
            if (encrypted) EnsureEncryptionReady();
            RoomInfo r = Api.CreateRoom(name, memberIds, encrypted);
            lock (gate) { UpsertRoom(r); }
            Raise(SessionEventKind.Rooms, r.Id);
            return r;
        }

        public void SetRoomEncrypted(string roomId, bool encrypted)
        {
            if (encrypted) EnsureEncryptionReady();
            RoomInfo r = Api.SetRoomEncrypted(roomId, encrypted);
            lock (gate) { UpsertRoom(r); }
            Raise(SessionEventKind.Rooms, roomId);
        }

        public void RemoveMember(string roomId, string userId)
        {
            RoomInfo r = Api.RemoveMember(roomId, userId);
            lock (gate) { UpsertRoom(r); }
            Raise(SessionEventKind.Rooms, roomId);
        }

        public void SetOwner(string roomId, string userId)
        {
            RoomInfo r = Api.SetOwner(roomId, userId);
            lock (gate) { UpsertRoom(r); }
            Raise(SessionEventKind.Rooms, roomId);
        }

        public void SetMuted(string roomId, long until)
        {
            RoomInfo r = Api.SetMuted(roomId, until);
            lock (gate) { UpsertRoom(r); }
            Raise(SessionEventKind.Rooms, roomId);
        }

        public void SetNotifyLevel(string roomId, string level)
        {
            RoomInfo r = Api.SetNotifyLevel(roomId, level);
            lock (gate) { UpsertRoom(r); }
            Raise(SessionEventKind.Rooms, roomId);
        }

        private void UpsertRoom(RoomInfo r)
        {
            DecryptInto(r.LastMessage, r);
            foreach (UserInfo m in r.Members) MergeUser(m, false);
            for (int i = 0; i < rooms.Count; i++)
            {
                if (rooms[i].Id == r.Id)
                {
                    // keep the live unread count the server just sent, and any reads we learned
                    rooms[i] = r;
                    SortRooms();
                    return;
                }
            }
            rooms.Add(r);
            SortRooms();
        }

        // ------------------------------------------------------------ presence

        public void SetPresence(string status, string statusMessage)
        {
            string msg;
            lock (gate)
            {
                msg = statusMessage != null ? statusMessage : (me != null ? me.StatusMessage : "");
                if (me != null)
                {
                    me.Status = status == "invisible" ? "invisible" : status;
                    me.StatusMessage = msg;
                }
            }
            SendFrame("{\"t\":\"presence.set\",\"status\":" + Json.Quote(status) + ",\"statusMessage\":" + Json.Quote(msg) + "}");
            Raise(SessionEventKind.Me, "");
        }

        public void UpdateProfile(string displayName)
        {
            UserInfo u = Api.UpdateMe(displayName, null);
            lock (gate)
            {
                if (me != null) me.DisplayName = u.DisplayName;
            }
            Raise(SessionEventKind.Me, "");
        }

        public void Typing(string roomId, bool on)
        {
            SendFrame("{\"t\":\"typing\",\"roomId\":" + Json.Quote(roomId) + ",\"typing\":" + (on ? "true" : "false") + "}");
        }

        public void SetVisible(bool v)
        {
            visible = v;
            SendFrame("{\"t\":\"presence.visibility\",\"visible\":" + (v ? "true" : "false") + "}");
        }

        /// <summary>The UI says which conversations are on screen and focused; new messages there are marked read.</summary>
        public void SetViewing(string roomId, bool on)
        {
            lock (gate)
            {
                int n;
                viewing.TryGetValue(roomId, out n);
                n += on ? 1 : -1;
                if (n <= 0) viewing.Remove(roomId); else viewing[roomId] = n;
            }
        }

        private bool IsViewing(string roomId)
        {
            lock (gate) { return viewing.ContainsKey(roomId); }
        }

        private void SendFrame(string json)
        {
            WebSocketClient w = ws;
            if (w != null && w.IsOpen)
            {
                try { w.SendText(json); } catch (Exception) { }
            }
        }

        // ------------------------------------------------------------ realtime

        public void StartRealtime()
        {
            if (realtime != null)
            {
                return;
            }
            stopping = false;
            realtime = new Thread(new ThreadStart(RealtimeLoop));
            realtime.IsBackground = true;
            realtime.Name = "hearth-realtime";
            realtime.Start();
        }

        /// <summary>Tests: drop the socket as a network failure would; the loop must reconnect.</summary>
        public void DebugDropSocket()
        {
            WebSocketClient w = ws;
            if (w != null)
            {
                w.Close();
            }
        }

        public void Stop()
        {
            stopping = true;
            stopEvent.Set();
            WebSocketClient w = ws;
            if (w != null)
            {
                try { w.Close(); } catch (Exception) { }
            }
            closedEvent.Set();
        }

        private void SetConnected(bool on, string text)
        {
            bool changed;
            lock (gate)
            {
                changed = connected != on || ConnectionText != text;
                connected = on;
                ConnectionText = text;
            }
            if (changed)
            {
                SessionEvent e = new SessionEvent();
                e.Kind = SessionEventKind.Connection;
                e.Flag = on;
                e.Text = text;
                Raise(e);
            }
        }

        private void RealtimeLoop()
        {
            int attempt = 0;
            bool first = true;
            Random rng = new Random();
            while (!stopping)
            {
                try
                {
                    SetConnected(false, attempt == 0 ? "Connecting" : "Reconnecting");
                    WebSocketClient w = new WebSocketClient();
                    w.Text += new WsTextHandler(OnText);
                    w.Closed += new WsClosedHandler(delegate(string why) { closedEvent.Set(); });
                    closedEvent.Reset();
                    w.Connect(Api.Http, "/ws?device=" + Uri.EscapeDataString(Api.DeviceId), 80000);
                    ws = w;
                    attempt = 0;
                    SetConnected(true, "Connected");
                    w.SendText("{\"t\":\"presence.visibility\",\"visible\":" + (visible ? "true" : "false") + "}");
                    if (!first)
                    {
                        ThreadPool.QueueUserWorkItem(new WaitCallback(delegate(object o) { Resync(); }));
                    }
                    first = false;
                    closedEvent.WaitOne();
                }
                catch (Exception)
                {
                    // fall through to the backoff
                }
                ws = null;
                if (stopping)
                {
                    break;
                }
                SetConnected(false, "Disconnected, retrying");
                double delay = Math.Min(30000.0, 800.0 * Math.Pow(2, attempt)) * (0.5 + rng.NextDouble() * 0.5);
                attempt++;
                if (stopEvent.WaitOne((int)delay, false))
                {
                    break;
                }
            }
        }

        /// <summary>After a reconnect, catch up on anything missed while offline.</summary>
        private void Resync()
        {
            try
            {
                List<RoomInfo> list = Api.Rooms();
                List<string> loaded = new List<string>();
                lock (gate)
                {
                    foreach (RoomInfo r in list)
                    {
                        UpsertRoom(r);
                    }
                    loaded.AddRange(messages.Keys);
                }
                foreach (string id in loaded)
                {
                    OpenRoom(id, 60);
                }
                Raise(SessionEventKind.Rooms, "");
            }
            catch (Exception)
            {
            }
        }

        private void OnText(string text)
        {
            try
            {
                HandleFrame(text);
            }
            catch (Exception)
            {
                // a bad frame must never kill the reader
            }
        }

        private void HandleFrame(string text)
        {
            Dictionary<string, object> f = Json.Obj(Json.Parse(text));
            if (f == null)
            {
                return;
            }
            string t = Json.Str(f, "t");
            if (t.StartsWith("call.")) Paths.Log("frame " + t + " " + (text.Length > 200 ? text.Substring(0, 200) : text));
            switch (t)
            {
                case "ready":
                    {
                        UserInfo self = UserInfo.Parse(Json.Get(f, "me"));
                        lock (gate)
                        {
                            if (self != null)
                            {
                                if (me != null)
                                {
                                    me.DisplayName = self.DisplayName;
                                    me.Status = self.Status;
                                    me.StatusMessage = self.StatusMessage;
                                    me.Avatar = self.Avatar;
                                }
                            }
                            foreach (object o in Json.Arr(Json.Get(f, "online")) ?? new List<object>())
                            {
                                UserInfo u = UserInfo.Parse(o);
                                if (u != null && (me == null || u.Id != me.Id)) { MergeUser(u, true); }
                            }
                        }
                        lock (gate)
                        {
                            calls.Clear();
                            foreach (object o in Json.Arr(Json.Get(f, "calls")) ?? new List<object>())
                            {
                                Dictionary<string, object> cf = Json.Obj(o);
                                if (cf != null) { ActiveCall c = ParseCall(cf); calls[c.RoomId] = c; }
                            }
                        }
                        Raise(SessionEventKind.Me, "");
                        Raise(SessionEventKind.Presence, "");
                        Raise(SessionEventKind.CallActive, "");
                        break;
                    }
                case "presence":
                    {
                        UserInfo u = UserInfo.Parse(Json.Get(f, "user"));
                        if (u == null) break;
                        SessionEvent e = new SessionEvent();
                        e.Kind = SessionEventKind.Presence;
                        lock (gate)
                        {
                            UserInfo prev;
                            string before = users.TryGetValue(u.Id, out prev) ? prev.Status : "offline";
                            if (me != null && u.Id == me.Id)
                            {
                                me.DisplayName = u.DisplayName;
                                me.Avatar = u.Avatar;
                                if (u.Status != "offline") { me.Status = u.Status; }
                                me.StatusMessage = u.StatusMessage;
                            }
                            else
                            {
                                MergeUser(u, true);
                            }
                            e.User = u;
                            e.Text = before;
                        }
                        Raise(e);
                        break;
                    }
                case "contacts.changed":
                    {
                        ThreadPool.QueueUserWorkItem(new WaitCallback(delegate(object o)
                        {
                            try { ReloadContacts(); }
                            catch (Exception) { /* offline: the next reconnect reloads everything */ }
                        }));
                        break;
                    }
                case "room.updated":
                    {
                        RoomInfo r = RoomInfo.Parse(Json.Get(f, "room"));
                        if (r == null) break;
                        lock (gate)
                        {
                            UpsertRoom(r);
                        }
                        Raise(SessionEventKind.Rooms, r.Id);
                        break;
                    }
                case "room.removed":
                    {
                        string id = Json.Str(f, "roomId");
                        lock (gate)
                        {
                            rooms.RemoveAll(delegate(RoomInfo r) { return r.Id == id; });
                            messages.Remove(id);
                        }
                        Raise(SessionEventKind.RoomRemoved, id);
                        break;
                    }
                case "room.event":
                    AddLine(Json.Str(f, "roomId"), Json.Str(f, "text"));
                    break;
                case "message":
                    {
                        Msg m = Msg.Parse(Json.Get(f, "message"));
                        if (m == null) break;
                        bool mine = me != null && m.UserId == me.Id;
                        bool known;
                        lock (gate)
                        {
                            known = false;
                            foreach (RoomInfo r in rooms) if (r.Id == m.RoomId) known = true;
                        }
                        if (!known)
                        {
                            // a conversation we have never seen: fetch it, then deliver
                            try
                            {
                                List<RoomInfo> list = Api.Rooms();
                                lock (gate) { foreach (RoomInfo r in list) UpsertRoom(r); }
                                Raise(SessionEventKind.Rooms, m.RoomId);
                            }
                            catch (Exception) { }
                        }
                        bool seen = IsViewing(m.RoomId);
                        Upsert(m, true, false);
                        if (!mine)
                        {
                            if (seen)
                            {
                                string rid = m.RoomId;
                                ThreadPool.QueueUserWorkItem(new WaitCallback(delegate(object o)
                                {
                                    try { Api.MarkRead(rid); } catch (Exception) { }
                                }));
                            }
                            else
                            {
                                lock (gate)
                                {
                                    foreach (RoomInfo r in rooms) if (r.Id == m.RoomId) r.Unread++;
                                }
                                Raise(SessionEventKind.Rooms, m.RoomId);
                            }
                        }
                        break;
                    }
                case "message.updated":
                    {
                        Msg m = Msg.Parse(Json.Get(f, "message"));
                        if (m != null) Upsert(m, false, true);
                        break;
                    }
                case "message.deleted":
                    {
                        // Deleted for good: it leaves the conversation without a trace.
                        RemoveMessage(Json.Str(f, "roomId"), Json.Str(f, "id"));
                        break;
                    }
                case "read":
                    {
                        string roomId = Json.Str(f, "roomId");
                        string userId = Json.Str(f, "userId");
                        long at = Json.Long(f, "at");
                        lock (gate)
                        {
                            foreach (RoomInfo r in rooms) if (r.Id == roomId) r.Reads[userId] = at;
                        }
                        SessionEvent e = new SessionEvent();
                        e.Kind = SessionEventKind.Read;
                        e.RoomId = roomId;
                        e.Text = userId;
                        Raise(e);
                        break;
                    }
                case "pins":
                    {
                        string roomId = Json.Str(f, "roomId");
                        List<Msg> pins = new List<Msg>();
                        foreach (object o in Json.Arr(Json.Get(f, "pinned")) ?? new List<object>())
                        {
                            Msg pm = Msg.Parse(o);
                            if (pm != null) { DecryptInto(pm, null); pins.Add(pm); }
                        }
                        lock (gate)
                        {
                            foreach (RoomInfo r in rooms) if (r.Id == roomId) r.Pinned = pins;
                        }
                        Raise(SessionEventKind.Pins, roomId);
                        break;
                    }
                case "typing":
                    {
                        string roomId = Json.Str(f, "roomId");
                        string userId = Json.Str(f, "userId");
                        bool on = Json.Bool(f, "typing");
                        lock (gate)
                        {
                            Dictionary<string, DateTime> d;
                            if (!typing.TryGetValue(roomId, out d))
                            {
                                d = new Dictionary<string, DateTime>();
                                typing[roomId] = d;
                            }
                            if (on) d[userId] = DateTime.UtcNow.AddSeconds(5); else d.Remove(userId);
                        }
                        Raise(SessionEventKind.Typing, roomId);
                        break;
                    }
                case "call.active":
                    {
                        ActiveCall c = ParseCall(f);
                        lock (gate) { calls[c.RoomId] = c; }
                        SessionEvent ce = new SessionEvent();
                        ce.Kind = SessionEventKind.CallActive;
                        ce.RoomId = c.RoomId;
                        Raise(ce);
                        break;
                    }
                case "call.ring":
                    {
                        string roomId = Json.Str(f, "roomId");
                        string from = Json.Str(f, "fromUserId");
                        if (me != null && from == me.Id) break;
                        SessionEvent ce = new SessionEvent();
                        ce.Kind = SessionEventKind.CallRing;
                        ce.RoomId = roomId;
                        ce.User = User(from);
                        ce.Text = Json.Str(f, "fromName");
                        Raise(ce);
                        break;
                    }
                case "call.ring.stop":
                case "call.ring.timeout":
                    Raise(SessionEventKind.CallRingStop, Json.Str(f, "roomId"));
                    break;
                case "call.end":
                    {
                        string roomId = Json.Str(f, "roomId");
                        lock (gate) { calls.Remove(roomId); }
                        Raise(SessionEventKind.CallEnd, roomId);
                        break;
                    }
                case "call.accepted":
                case "call.declined":
                    {
                        SessionEvent ce = new SessionEvent();
                        ce.Kind = SessionEventKind.CallNote;
                        ce.RoomId = Json.Str(f, "roomId");
                        ce.User = User(Json.Str(f, "userId"));
                        ce.Text = t == "call.accepted" ? "joined" : "declined";
                        Raise(ce);
                        break;
                    }
                case "nudge":
                    {
                        string roomId = Json.Str(f, "roomId");
                        string userId = Json.Str(f, "userId");
                        UserInfo u = User(userId);
                        bool mine = me != null && userId == me.Id;
                        AddLine(roomId, mine ? "You sent a nudge" : (u != null ? u.Name : "Someone") + " sent a nudge");
                        SessionEvent e = new SessionEvent();
                        e.Kind = SessionEventKind.Nudge;
                        e.RoomId = roomId;
                        e.User = u;
                        e.Mine = mine;
                        Raise(e);
                        break;
                    }
            }
        }

        private static readonly System.Text.RegularExpressions.Regex NudgeLine = new System.Text.RegularExpressions.Regex("^(.*) sent a nudge(?: \u00d7(\\d+))?$");

        private void AddLine(string roomId, string text)
        {
            lock (gate)
            {
                List<SystemLine> l;
                if (!lines.TryGetValue(roomId, out l))
                {
                    l = new List<SystemLine>();
                    lines[roomId] = l;
                }
                long now = NowMs();
                // web/src/lib/nudgeEvents.ts: a nudge from the same person within a minute updates the last line ("Alex sent a nudge x5")
                System.Text.RegularExpressions.Match mine = NudgeLine.Match(text);
                SystemLine lastLine = l.Count > 0 ? l[l.Count - 1] : null;
                System.Text.RegularExpressions.Match prev = lastLine != null ? NudgeLine.Match(lastLine.Text) : null;
                if (mine.Success && prev != null && prev.Success && prev.Groups[1].Value == mine.Groups[1].Value && now - lastLine.At < 60000)
                {
                    int count = (prev.Groups[2].Success ? int.Parse(prev.Groups[2].Value) : 1) + 1;
                    lastLine.At = now;
                    lastLine.Text = mine.Groups[1].Value + " sent a nudge \u00d7" + count;
                    text = lastLine.Text;
                }
                else
                {
                    SystemLine sl = new SystemLine();
                    sl.At = now;
                    sl.Text = text;
                    l.Add(sl);
                    if (l.Count > 50) l.RemoveAt(0);
                }
            }
            SessionEvent e = new SessionEvent();
            e.Kind = SessionEventKind.RoomEvent;
            e.RoomId = roomId;
            e.Text = text;
            Raise(e);
        }

        // ------------------------------------------------------------ link previews

        private readonly LinkPreviewCache previews = new LinkPreviewCache();

        public LinkPreview PreviewFor(string url)
        {
            LinkPreview cached;
            if (previews.TryGet(url, out cached)) return cached;
            LinkPreview result;
            try { result = Api.Preview(url); }
            catch (ApiException) { result = new LinkPreview(); }
            previews.Set(url, result);
            return result;
        }

        /// <summary>
        /// Fetch a picture from another web site (a link preview image). No session cookie is
        /// sent, only http(s) is allowed, private addresses are refused (the server vets the
        /// address too, but this client must never be steered at its own network), and the
        /// size is capped.
        /// </summary>
        public byte[] FetchExternal(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https"))
                throw new ApiException(0, "not a web address");
            for (int hop = 0; hop < 3; hop++)
            {
                if (ServerUrl.IsPrivateHost(u.Host) && u.Host != new Uri(Api.BaseUrl).Host)
                    throw new ApiException(0, "private address refused");
                HttpConnection c = new HttpConnection(u.Scheme + "://" + u.Authority);
                c.TimeoutMs = 10000;
                HttpResult r = c.Request("GET", u.PathAndQuery, null, null);
                c.CloseAll();
                if (r.Status >= 300 && r.Status < 400 && r.Header("location").Length > 0)
                {
                    Uri next;
                    if (!Uri.TryCreate(u, r.Header("location"), out next)) break;
                    u = next;
                    if (u.Scheme != "http" && u.Scheme != "https") break;
                    continue;
                }
                if (r.Status != 200 || r.Body.Length > 4 * 1024 * 1024) throw new ApiException(r.Status, "picture unavailable");
                return r.Body;
            }
            throw new ApiException(0, "too many redirects");
        }

        // ------------------------------------------------------------ calls (signalling; the media is in Hearth.Calls)

        private readonly Dictionary<string, ActiveCall> calls = new Dictionary<string, ActiveCall>();

        /// <summary>The call going on in a room, or null.</summary>
        public ActiveCall CallIn(string roomId)
        {
            lock (gate)
            {
                ActiveCall c;
                return calls.TryGetValue(roomId, out c) ? c : null;
            }
        }

        public void StartCall(string roomId) { SendFrame("{\"t\":\"call.start\",\"roomId\":" + Json.Quote(roomId) + "}"); }
        public void JoinCall(string roomId) { SendFrame("{\"t\":\"call.join\",\"roomId\":" + Json.Quote(roomId) + "}"); }
        public void LeaveCall(string roomId) { SendFrame("{\"t\":\"call.leave\",\"roomId\":" + Json.Quote(roomId) + "}"); }
        public void AcceptCall(string roomId) { SendFrame("{\"t\":\"call.accept\",\"roomId\":" + Json.Quote(roomId) + "}"); }
        public void DeclineCall(string roomId) { SendFrame("{\"t\":\"call.decline\",\"roomId\":" + Json.Quote(roomId) + "}"); }
        public void EndCall(string roomId) { SendFrame("{\"t\":\"call.end\",\"roomId\":" + Json.Quote(roomId) + "}"); }

        /// <summary>Tells the others whether this device's microphone is on (the web UI shows it).</summary>
        public void SignalCallState(string roomId, bool mic)
        {
            SignalCallState(roomId, mic, false, false);
        }

        /// <summary>The web client reports mic, camera and screen the same way: the chat bar shows who is sharing their screen from it.</summary>
        public void SignalCallState(string roomId, bool mic, bool cam, bool screen)
        {
            SendFrame("{\"t\":\"call.state\",\"roomId\":" + Json.Quote(roomId) + ",\"mic\":" + (mic ? "true" : "false") + ",\"cam\":" + (cam ? "true" : "false") + ",\"screen\":" + (screen ? "true" : "false") + "}");
        }

        private ActiveCall ParseCall(Dictionary<string, object> f)
        {
            ActiveCall c = new ActiveCall();
            c.RoomId = Json.Str(f, "roomId");
            c.Ringing = Json.Bool(f, "ringing");
            c.StartedBy = Json.Str(f, "startedBy");
            c.StartedByName = Json.Str(f, "startedByName");
            c.StartedAt = Json.Long(f, "startedAt");
            List<object> ps = Json.Arr(Json.Get(f, "participants"));
            if (ps != null) foreach (object o in ps) c.Participants.Add(Json.Str(o));
            Dictionary<string, object> st = Json.Obj(Json.Get(f, "states"));
            if (st != null)
            {
                foreach (KeyValuePair<string, object> kv in st)
                {
                    Dictionary<string, object> one = Json.Obj(kv.Value);
                    c.MicOn[kv.Key] = one != null && Json.Bool(one, "mic");
                    c.CamOn[kv.Key] = one != null && Json.Bool(one, "cam");
                    c.ScreenOn[kv.Key] = one != null && Json.Bool(one, "screen");
                }
            }
            return c;
        }

        // ------------------------------------------------------------ avatars

        private readonly Dictionary<string, byte[]> avatarBytes = new Dictionary<string, byte[]>();

        public byte[] AvatarBytes(string path)
        {
            lock (gate)
            {
                byte[] b;
                if (avatarBytes.TryGetValue(path, out b)) return b;
            }
            byte[] data = Api.Download(path);
            lock (gate) { avatarBytes[path] = data; }
            return data;
        }
    }

    public static class Mime
    {
        public static string ForFile(string name)
        {
            string ext = Path.GetExtension(name).ToLowerInvariant();
            switch (ext)
            {
                case ".png": return "image/png";
                case ".jpg": case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".bmp": return "image/bmp";
                case ".webp": return "image/webp";
                case ".txt": return "text/plain";
                case ".pdf": return "application/pdf";
                case ".zip": return "application/zip";
                case ".mp3": return "audio/mpeg";
                case ".wav": return "audio/wav";
                case ".mp4": return "video/mp4";
                case ".json": return "application/json";
                case ".doc": return "application/msword";
                case ".docx": return "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
                default: return "application/octet-stream";
            }
        }
    }
}
