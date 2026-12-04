using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Hearth.E2ee;
using Hearth.Model;
using Hearth.Net;

namespace Hearth.App
{
    public delegate bool Condition();

    /// <summary>
    /// End-to-end checks of the protocol layer against a running Hearth server:
    /// sign-in, REST, the WebSocket, uploads, and encrypted rooms between two
    /// native sessions. Requires a server you may write to (never production).
    /// </summary>
    public static class ProtocolSelfTest
    {
        public static bool WaitFor(Condition cond, int ms)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end)
            {
                if (cond())
                {
                    return true;
                }
                Thread.Sleep(25);
            }
            return cond();
        }

        private sealed class Recorder
        {
            public readonly List<SessionEvent> Events = new List<SessionEvent>();

            public void On(SessionEvent e)
            {
                lock (Events) { Events.Add(e); }
            }

            public bool Has(SessionEventKind kind, string text)
            {
                lock (Events)
                {
                    foreach (SessionEvent e in Events)
                    {
                        if (e.Kind == kind && (text == null || e.Text == text || (e.Message != null && e.Message.Text == text)))
                        {
                            return true;
                        }
                    }
                }
                return false;
            }

            public int Count(SessionEventKind kind)
            {
                int n = 0;
                lock (Events) { foreach (SessionEvent e in Events) if (e.Kind == kind) n++; }
                return n;
            }

            public SessionEvent Find(SessionEventKind kind, string messageText)
            {
                lock (Events)
                {
                    foreach (SessionEvent e in Events)
                    {
                        if (e.Kind == kind && e.Message != null && e.Message.Text == messageText) return e;
                    }
                }
                return null;
            }
        }

        public const string PeerUser = "nativetest";
        public const string PeerPass = "native-test-pass-1";

        /// <summary>A second account on the local server, created on first use through an invite.</summary>
        public static Session SecondSession(string server, string inviterUser, string inviterPass)
        {
            Session probe = new Session(server);
            try
            {
                probe.SignIn(PeerUser, PeerPass);
                return probe;
            }
            catch (ApiException)
            {
            }
            Session admin = new Session(server);
            admin.SignIn(inviterUser, inviterPass);
            string code = admin.Api.CreateInvite();
            Session fresh = new Session(server);
            fresh.Api.Register(code, PeerUser, "Native Tester", PeerPass);
            fresh.SignIn(PeerUser, PeerPass);
            return fresh;
        }

        public static int Run(string server, string user, string pass, bool verbose)
        {
            Checks c = new Checks();
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                Execute(c, server, user, pass);
            }
            catch (Exception ex)
            {
                c.Ok("unexpected exception: " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace, false);
            }
            Console.WriteLine("protocol: " + c.Passed + " passed, " + c.Failed + " failed (" + sw.ElapsedMilliseconds + " ms)");
            return c.Failed == 0 ? 0 : 1;
        }

        public static void Execute(Checks c, string server, string user, string pass)
        {
            string stamp = DateTime.Now.ToString("HHmmss");
            c.Section("Sign in and REST (" + server + ")");

            Session a = new Session(server);
            Recorder ra = new Recorder();
            a.Changed += new SessionHandler(ra.On);
            UserInfo me = a.SignIn(user, pass);
            c.Ok("login returns the user", me != null && me.Username == user);
            bool wrongPassword = false;
            try { new Session(server).SignIn(user, "definitely-wrong"); }
            catch (ApiException ex) { wrongPassword = ex.Status == 401; }
            c.Ok("a wrong password is refused with 401", wrongPassword);
            a.Load();
            c.Ok("rooms and contacts load", a.Users().Count >= 1);

            Session b = SecondSession(server, user, pass);
            Recorder rb = new Recorder();
            b.Changed += new SessionHandler(rb.On);
            b.Load();
            c.Ok("a second account exists (" + b.Me.Username + ")", b.Me != null);

            c.Section("Contacts (people see each other only by agreement)");
            a.Api.RemoveContact(b.Me.Id);
            a.ReloadContacts();
            b.ReloadContacts();
            c.Ok("after removal A no longer sees B (they share no chat yet)", a.User(b.Me.Id) == null);
            a.Api.AddContact("no-such-person-" + stamp);
            c.Ok("a request to a name that does not exist looks like any other", a.OutgoingRequests().Count == 0);
            a.Api.AddContact(b.Me.Username);
            a.ReloadContacts();
            b.ReloadContacts();
            bool waiting = false;
            foreach (UserInfo w in b.IncomingRequests()) if (w.Id == a.Me.Id) waiting = true;
            c.Ok("B sees A's request and A still cannot see B", waiting && a.User(b.Me.Id) == null);
            bool selfAccept = false;
            try { a.Api.AcceptContact(b.Me.Id); } catch (ApiException ex) { selfAccept = ex.Status == 404; }
            c.Ok("the asker cannot accept their own request", selfAccept);
            b.Api.AcceptContact(a.Me.Id);
            a.ReloadContacts();
            b.ReloadContacts();
            c.Ok("after B accepts, each sees the other as a contact", a.User(b.Me.Id) != null && b.User(a.Me.Id) != null && a.ContactPeople().Count >= 1);

            c.Section("Remembered devices (click your picture to sign in)");
            string rid, rtok, rnext;
            a.Api.Remember("selftest device", out rid, out rtok);
            c.Ok("the server issues a device id and a secret", rid.Length > 0 && rtok.Length > 20);
            RememberedPerson rp = new RememberedPerson();
            rp.Server = server; rp.Id = rid; rp.Token = rtok; rp.Username = a.Me.Username; rp.DisplayName = a.Me.DisplayName; rp.AvatarColor = a.Me.AvatarColor; rp.LastUsed = Remembered.Now();
            Remembered.Save(rp);
            c.Ok("the stored value is DPAPI text and does not show the secret", Remembered.StoredText().StartsWith("D:") && Remembered.StoredText().IndexOf(rtok, StringComparison.Ordinal) < 0);
            List<RememberedPerson> rl = Remembered.List();
            c.Ok("it reads back the same person and secret" + (rl.Count >= 1 ? "" : " (list empty)") + (rl.Count >= 1 && (rl[0].Token != rtok || rl[0].Id != rid) ? " (first is " + rl[0].Username + " on " + rl[0].Server + ", " + rl.Count + " stored)" : ""), rl.Count >= 1 && rl[0].Token == rtok && rl[0].Id == rid);
            Session rs2 = new Session(server);
            rs2.SignInRemembered(rid, rtok, out rnext);
            c.Ok("the secret signs in without a password and returns a new one", rs2.Me != null && rs2.Me.Username == a.Me.Username && rnext.Length > 20 && rnext != rtok);
            Remembered.Rotate(server, rid, rnext, Remembered.Now());
            bool spent = false;
            try { string dummy; new Session(server).SignInRemembered(rid, rtok, out dummy); }
            catch (ApiException ex) { spent = ex.Status == 401; }
            c.Ok("the spent secret is refused (single use)", spent);
            new Api(server).Forget(rid, rnext);
            Remembered.Remove(server, rid);
            bool gone = false;
            try { string dummy; new Session(server).SignInRemembered(rid, rnext, out dummy); }
            catch (ApiException ex) { gone = ex.Status == 401; }
            c.Ok("after Forget the server refuses the device and the file has no entry", gone && Remembered.List().Count == 0);

            c.Section("Realtime");
            a.StartRealtime();
            b.StartRealtime();
            c.Ok("A connects to the WebSocket", WaitFor(delegate { return a.Connected; }, 5000));
            c.Ok("B connects to the WebSocket", WaitFor(delegate { return b.Connected; }, 5000));
            c.Ok("presence: A sees B online",
                WaitFor(delegate { UserInfo u = a.User(b.Me.Id); return u != null && u.Status != "offline"; }, 5000));

            RoomInfo dm = a.OpenDm(b.Me.Id);
            c.Ok("open a direct message", dm != null && dm.Kind == "dm");
            b.Load();
            a.OpenRoom(dm.Id, 30);
            b.OpenRoom(dm.Id, 30);

            string t1 = "hello from native " + stamp;
            Msg sent = a.SendText(dm.Id, t1, null);
            c.Ok("send text returns the message", sent != null && sent.Text == t1 && sent.UserId == a.Me.Id);
            c.Ok("B receives it live over the WebSocket", WaitFor(delegate { return rb.Find(SessionEventKind.Message, t1) != null; }, 5000));
            c.Ok("B's room list shows an unread", WaitFor(delegate { RoomInfo r = b.Room(dm.Id); return r != null && r.Unread >= 1; }, 3000));

            b.SetViewing(dm.Id, true);
            b.MarkRead(dm.Id);
            c.Ok("read receipt reaches A", WaitFor(delegate
            {
                RoomInfo r = a.Room(dm.Id);
                long at;
                return r != null && r.Reads.TryGetValue(b.Me.Id, out at) && at >= sent.CreatedAt;
            }, 5000));

            // reply
            string t2 = "reply from B " + stamp;
            Msg reply = b.SendText(dm.Id, t2, sent.Id);
            c.Ok("a reply carries its quote", reply != null && reply.ReplyTo != null && reply.ReplyTo.Id == sent.Id);
            c.Ok("A gets the reply with the quoted text decoded",
                WaitFor(delegate { SessionEvent e = ra.Find(SessionEventKind.Message, t2); return e != null && e.Message.ReplyTo != null && e.Message.ReplyTo.Text == t1; }, 5000));

            // typing
            a.Typing(dm.Id, true);
            c.Ok("typing indicator reaches B", WaitFor(delegate { return b.Typers(dm.Id).Count == 1; }, 4000));
            a.Typing(dm.Id, false);
            c.Ok("typing stops", WaitFor(delegate { return b.Typers(dm.Id).Count == 0; }, 4000));

            // reaction
            Msg reacted = b.React(sent, "👍");
            c.Ok("reaction is stored", reacted != null && reacted.Reactions.Count == 1 && reacted.Reactions[0].UserId == b.Me.Id);
            c.Ok("A sees the reaction live", WaitFor(delegate
            {
                foreach (Msg m in a.Messages(dm.Id)) if (m.Id == sent.Id && m.Reactions.Count == 1) return true;
                return false;
            }, 5000));
            Msg unreacted = b.React(sent, "👍");
            c.Ok("reacting again removes it (toggle)", unreacted != null && unreacted.Reactions.Count == 0);

            // edit and delete
            Msg edited = a.Edit(sent, t1 + " (edited)");
            c.Ok("edit sets editedAt", edited != null && edited.EditedAt > 0 && edited.Text == t1 + " (edited)");
            c.Ok("B sees the edit live", WaitFor(delegate
            {
                foreach (Msg m in b.Messages(dm.Id)) if (m.Id == sent.Id && m.Text == t1 + " (edited)") return true;
                return false;
            }, 5000));
            bool otherCannotEdit = false;
            try { b.Api.EditMessage(sent.Id, "hijack"); } catch (ApiException ex) { otherCannotEdit = ex.Status == 403; }
            c.Ok("someone else cannot edit my message (403)", otherCannotEdit);
            a.Delete(sent);
            c.Ok("B sees the delete live", WaitFor(delegate
            {
                foreach (Msg m in b.Messages(dm.Id)) if (m.Id == sent.Id && m.Deleted) return true;
                return false;
            }, 5000));
            List<Msg> fresh = a.Api.Messages(dm.Id, 0, 20);
            bool deletedOnServer = false;
            foreach (Msg m in fresh) if (m.Id == sent.Id && m.Deleted && m.Body.Length == 0) deletedOnServer = true;
            c.Ok("the server blanks a deleted message", deletedOnServer);

            // nudge
            a.Nudge(dm.Id);
            c.Ok("nudge reaches B", WaitFor(delegate { return rb.Count(SessionEventKind.Nudge) >= 1; }, 5000));

            // status
            b.SetPresence("busy", "testing the native client");
            c.Ok("status and personal message reach A", WaitFor(delegate
            {
                UserInfo u = a.User(b.Me.Id);
                return u != null && u.Status == "busy" && u.StatusMessage == "testing the native client";
            }, 5000));
            b.SetPresence("online", "");

            // files
            c.Section("Attachments");
            byte[] blob = new byte[300000];
            new Random(7).NextBytes(blob);
            string tmp = Path.Combine(Path.GetTempPath(), "hearth-native-" + stamp + ".bin");
            File.WriteAllBytes(tmp, blob);
            Msg fm = a.SendFile(dm.Id, tmp, "a binary file " + stamp);
            File.Delete(tmp);
            c.Ok("multipart upload creates a message with one attachment", fm != null && fm.Attachments.Count == 1 && fm.Attachments[0].Size == blob.Length);
            c.Ok("the caption field arrived", fm != null && fm.Text == "a binary file " + stamp);
            string mime;
            byte[] back = b.FetchAttachment(fm, fm.Attachments[0], out mime);
            c.Ok("download returns identical bytes (" + back.Length + ")", back.Length == blob.Length && E2eeCodec.Hex(E2eeCodec.Sha256(back)) == E2eeCodec.Hex(E2eeCodec.Sha256(blob)));

            // streaming: a large file goes disk -> server and server -> disk without being held in memory
            c.Section("Streaming transfers");
            string big = Path.Combine(Path.GetTempPath(), "hearth-big-" + stamp + ".bin");
            string bigBack = Path.Combine(Path.GetTempPath(), "hearth-big-back-" + stamp + ".bin");
            byte[] chunk = new byte[1024 * 1024];
            new Random(11).NextBytes(chunk);
            using (FileStream w = new FileStream(big, FileMode.Create))
                for (int i = 0; i < 40; i++) { chunk[0] = (byte)i; w.Write(chunk, 0, chunk.Length); }
            string bigHash;
            using (FileStream r = File.OpenRead(big)) bigHash = E2eeCodec.Hex(System.Security.Cryptography.SHA256.Create().ComputeHash(r));
            long memBefore = GC.GetTotalMemory(true);
            long peak = 0;
            Hearth.Net.Transfer up = new Hearth.Net.Transfer();
            int upReports = 0;
            up.Progress = delegate(long done, long total) { upReports++; long m = GC.GetTotalMemory(false); if (m > peak) peak = m; };
            Msg bm = a.SendFile(dm.Id, big, "40 MB streamed", up);
            c.Ok("a 40 MB file uploads from disk (" + upReports + " progress reports)", bm != null && bm.Attachments.Count == 1 && bm.Attachments[0].Size == 40L * 1024 * 1024 && upReports >= 2);
            c.Ok("upload progress reached the full size", up.Done == up.Total && up.Total > 40L * 1024 * 1024);
            Hearth.Net.Transfer down = new Hearth.Net.Transfer();
            int downReports = 0;
            down.Progress = delegate(long done, long total) { downReports++; long m = GC.GetTotalMemory(false); if (m > peak) peak = m; };
            b.FetchAttachmentToFile(bm, bm.Attachments[0], bigBack, down);
            string backHash;
            using (FileStream r = File.OpenRead(bigBack)) backHash = E2eeCodec.Hex(System.Security.Cryptography.SHA256.Create().ComputeHash(r));
            c.Ok("the 40 MB download to disk is identical (" + downReports + " progress reports)", backHash == bigHash && downReports >= 2);
            c.Ok("managed memory stayed small while streaming (peak growth " + ((peak - memBefore) / 1024) + " KiB, file 40960 KiB)", peak - memBefore < 12L * 1024 * 1024);
            Hearth.Net.Transfer stop = new Hearth.Net.Transfer();
            stop.Progress = delegate(long done, long total) { if (done > 2 * 1024 * 1024) stop.Cancelled = true; };
            bool cancelled = false;
            try { b.FetchAttachmentToFile(bm, bm.Attachments[0], bigBack + ".part", stop); }
            catch (ApiException) { cancelled = true; }
            c.Ok("a cancelled download stops and removes its partial file", cancelled && !File.Exists(bigBack + ".part"));
            File.Delete(big); File.Delete(bigBack);

            // a real PNG, to prove images come back usable
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
            string pngPath = Path.Combine(Path.GetTempPath(), "dot-" + stamp + ".png");
            File.WriteAllBytes(pngPath, png);
            Msg pm = a.SendFile(dm.Id, pngPath, null);
            File.Delete(pngPath);
            c.Ok("png uploads with image/png", pm != null && pm.Attachments.Count == 1 && pm.Attachments[0].Mime == "image/png");

            Encrypted(c, a, b, ra, rb, png, stamp);

            // reconnect
            c.Section("Reconnect");
            int before = rb.Count(SessionEventKind.Connection);
            // kill B's socket from our side and expect a reconnect
            b.DebugDropSocket();
            c.Ok("B notices the drop", WaitFor(delegate { return !b.Connected; }, 5000));
            c.Ok("B reconnects with backoff", WaitFor(delegate { return b.Connected; }, 15000));
            string t3 = "after reconnect " + stamp;
            a.SendText(dm.Id, t3, null);
            c.Ok("messages flow again after the reconnect", WaitFor(delegate { return rb.Find(SessionEventKind.Message, t3) != null; }, 5000));

            // clean up
            a.Stop();
            b.Stop();
        }

        private static void Encrypted(Checks c, Session a, Session b, Recorder ra, Recorder rb, byte[] png, string stamp)
        {
            c.Section("End-to-end encryption between two native devices");
            a.Keys.Ensure(a.Api, true);
            if (!a.Keys.Ready)
            {
                Console.WriteLine("  SKIPPED  this server already has group keys held by other devices (" + a.Keys.Status +
                    "), so a new device cannot found the group. Run against a fresh server to test encrypted rooms.");
                return;
            }
            c.Ok("A holds a group key (" + a.Keys.Status + ", kid " + a.Keys.LatestKid + ")", a.Keys.Ready);
            b.Keys.Ensure(b.Api, false);
            c.Ok("B is waiting to be added, or already ready (" + b.Keys.Status + ")", b.Keys.Status == "waiting" || b.Keys.Ready);
            a.Keys.Ensure(a.Api, false); // approves B
            b.Keys.Ensure(b.Api, false);
            c.Ok("after A approves, B has the key", b.Keys.Ready && b.Keys.LatestKid == a.Keys.LatestKid);

            List<string> members = new List<string>();
            members.Add(b.Me.Id);
            RoomInfo enc = a.CreateGroup("native e2ee " + stamp, members, true);
            c.Ok("encrypted room is created", enc != null && enc.Encrypted);
            b.Load();
            a.OpenRoom(enc.Id, 30);
            b.OpenRoom(enc.Id, 30);
            string secret = "top secret from native A " + stamp + " ☃ 🔒";
            Msg em = a.SendText(enc.Id, secret, null);
            c.Ok("sender sees its own plaintext", em != null && em.Text == secret);
            List<Msg> raw = a.Api.Messages(enc.Id, 0, 10);
            c.Ok("the server stores only ciphertext (enc:v2:)", raw.Count == 1 && raw[0].Body.StartsWith("enc:v2:") && raw[0].Body.IndexOf("secret") < 0);
            c.Ok("B decrypts it live", WaitFor(delegate { return rb.Find(SessionEventKind.Message, secret) != null; }, 5000));
            string back2 = "answer from native B " + stamp;
            b.SendText(enc.Id, back2, em.Id);
            c.Ok("A decrypts B's reply, quote included", WaitFor(delegate
            {
                SessionEvent e = ra.Find(SessionEventKind.Message, back2);
                return e != null && e.Message.ReplyTo != null && e.Message.ReplyTo.Text == secret;
            }, 5000));

            string encPath = Path.Combine(Path.GetTempPath(), "enc-" + stamp + ".png");
            File.WriteAllBytes(encPath, png);
            Msg ef = a.SendFile(enc.Id, encPath, "encrypted picture");
            File.Delete(encPath);
            c.Ok("encrypted upload is flagged encrypted with an envelope", ef != null && ef.Attachments.Count == 1 && ef.Attachments[0].Encrypted && ef.Attachments[0].Envelope.Length > 0);
            byte[] storedCipher = a.Api.DownloadAttachment(ef.Attachments[0].Id);
            c.Ok("the stored file is ciphertext", storedCipher.Length == png.Length + 16);
            string emime;
            byte[] opened = b.FetchAttachment(ef, ef.Attachments[0], out emime);
            c.Ok("B decrypts the file and learns its type (" + emime + ")", E2eeCodec.Hex(opened) == E2eeCodec.Hex(png) && emime == "image/png");

            Msg editedEnc = a.Edit(em, secret + " (edited)");
            c.Ok("edit in an encrypted room re-encrypts", editedEnc != null && editedEnc.Text == secret + " (edited)" && editedEnc.Body.StartsWith("enc:v2:"));

            // a device that was never added cannot read
            E2eeKeys stranger = E2eeKeys.InMemory();
            bool locked, failed;
            stranger.Decrypt(enc.Id, raw[0].Body, out locked, out failed);
            c.Ok("a device with no wrap sees the message as locked", locked && !failed);
            // rotating the key keeps old history readable through the old key id
            a.Keys.Rotate(a.Api);
            Msg afterRotate = a.SendText(enc.Id, "after rotation " + stamp, null);
            c.Ok("rotation: new messages use the new key id", afterRotate != null && afterRotate.Body.Split(':')[2] == a.Keys.LatestKid);
            b.Keys.Ensure(b.Api, false);
            b.OpenRoom(enc.Id, 30);
            bool oldReadable = false, newReadable = false;
            foreach (Msg m in b.Messages(enc.Id))
            {
                if (m.Text == secret + " (edited)") oldReadable = true;
                if (m.Text == "after rotation " + stamp) newReadable = true;
            }
            c.Ok("B reads messages of both the old and the new key after rotation", oldReadable && newReadable);

            try { a.Api.LeaveRoom(enc.Id); } catch (ApiException) { }
            try { b.Api.LeaveRoom(enc.Id); } catch (ApiException) { }
        }
    }
}
