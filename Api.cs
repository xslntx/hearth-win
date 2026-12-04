using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Hearth.Model;
using Hearth.Net;

namespace Hearth
{
    public sealed class CallToken
    {
        public string Url = "", Token = "", Room = "";
    }

    public sealed class ApiException : Exception
    {
        public readonly int Status;
        /// <summary>Set when the server's certificate was not trusted: the SHA-256 fingerprint of its leaf.</summary>
        public string Fingerprint = "";
        public string CertHost = "";

        public ApiException(int status, string message) : base(message)
        {
            Status = status;
        }
    }

    public sealed class WrapInfo
    {
        public string SenderDevice = "";
        public string KeyId = "";
        public string Eph = "";
        public string N = "";
        public string Ct = "";
    }

    public sealed class DeviceInfo
    {
        public string Id = "";
        public string UserId = "";
        public string PublicKey = "";
        public List<string> KeyIds = new List<string>();
    }

    /// <summary>
    /// The REST side of the Hearth server, one method per endpoint the web client
    /// uses (web/src/lib/api.ts). The session cookie is kept by HttpConnection.
    /// </summary>
    public sealed class Api
    {
        public readonly HttpConnection Http;
        public string DeviceId = "";

        public Api(string baseUrl)
        {
            Http = new HttpConnection(baseUrl);
        }

        public string BaseUrl
        {
            get { return Http.BaseUrl; }
        }

        // ------------------------------------------------------------ core

        private string Call(string method, string path, string jsonBody)
        {
            HttpResult r = Raw(method, path, jsonBody == null ? null : "application/json", jsonBody == null ? null : Encoding.UTF8.GetBytes(jsonBody), null, true);
            return r.Text;
        }

        /// <summary>Like Call, but never sent twice by the connection layer (see HttpConnection.Request with replay false).</summary>
        private string CallOnce(string method, string path, string jsonBody)
        {
            HttpResult r = Raw(method, path, "application/json", Encoding.UTF8.GetBytes(jsonBody), null, false);
            return r.Text;
        }

        private HttpResult Raw(string method, string path, string contentType, byte[] body, Stream sink)
        {
            return Raw(method, path, contentType, body, sink, true);
        }

        private HttpResult Raw(string method, string path, string contentType, byte[] body, Stream sink, bool replay)
        {
            HttpResult r;
            try
            {
                r = Http.Request(method, path, contentType, body, sink, replay);
            }
            catch (UntrustedCertificateException ex)
            {
                ApiException ae = new ApiException(0, ex.Message);
                ae.Fingerprint = ex.Fingerprint;
                ae.CertHost = ex.Host;
                throw ae;
            }
            catch (IOException ex)
            {
                throw new ApiException(0, "Could not reach " + Http.BaseUrl + " (" + ex.Message + ")");
            }
            catch (System.Net.Sockets.SocketException ex)
            {
                throw new ApiException(0, "Could not reach " + Http.BaseUrl + " (" + ex.Message + ")");
            }
            if (r.Status < 200 || r.Status >= 300)
            {
                throw new ApiException(r.Status, ErrorMessage(r.Text, r.Status));
            }
            return r;
        }

        private static string ErrorMessage(string text, int status)
        {
            try
            {
                string msg = Json.Str(Json.Obj(Json.Parse(text)), "error");
                if (msg.Length > 0)
                {
                    return msg;
                }
            }
            catch (FormatException)
            {
            }
            return "Server answered " + status + ".";
        }

        private static Dictionary<string, object> Parse(string text)
        {
            return Json.Obj(Json.Parse(text));
        }

        // ------------------------------------------------------------ auth

        public UserInfo Login(string username, string password)
        {
            string body = "{\"username\":" + Json.Quote(username) + ",\"password\":" + Json.Quote(password) + "}";
            return UserInfo.Parse(Json.Get(Parse(Call("POST", "/api/auth/login", body)), "user"));
        }

        /// <summary>"Remember me on this device": asks the server for a public id and a single-use secret to keep (never the password).</summary>
        public void Remember(string label, out string id, out string token)
        {
            Dictionary<string, object> o = Parse(Call("POST", "/api/auth/remember", "{\"label\":" + Json.Quote(label) + "}"));
            id = Json.Str(o, "id");
            token = Json.Str(o, "token");
        }

        /// <summary>Trades a remembered device's secret for a session; returns the user and the NEXT secret (the one used is spent).</summary>
        public UserInfo RememberLogin(string id, string token, out string nextToken)
        {
            Dictionary<string, object> o = Parse(Call("POST", "/api/auth/remember-login", "{\"id\":" + Json.Quote(id) + ",\"token\":" + Json.Quote(token) + "}"));
            nextToken = Json.Str(o, "token");
            return UserInfo.Parse(Json.Get(o, "user"));
        }

        public void Forget(string id, string token)
        {
            Call("POST", "/api/auth/forget", "{\"id\":" + Json.Quote(id) + ",\"token\":" + Json.Quote(token) + "}");
        }

        /// <summary>A LiveKit room token for this room and this device (the identity is userId:device).</summary>
        public CallToken GetCallToken(string roomId)
        {
            Dictionary<string, object> o = Parse(Call("POST", "/api/rooms/" + roomId + "/call/token", "{\"device\":" + Json.Quote(DeviceId) + "}"));
            CallToken t = new CallToken();
            t.Url = Json.Str(o, "url");
            t.Token = Json.Str(o, "token");
            t.Room = Json.Str(o, "room");
            return t;
        }

        public string CreateInvite()
        {
            return Json.Str(Parse(Call("POST", "/api/invites", null)), "code");
        }

        public UserInfo Register(string invite, string username, string displayName, string password)
        {
            string body = "{\"invite\":" + Json.Quote(invite) + ",\"username\":" + Json.Quote(username) +
                ",\"displayName\":" + Json.Quote(displayName) + ",\"password\":" + Json.Quote(password) + "}";
            return UserInfo.Parse(Json.Get(Parse(Call("POST", "/api/auth/register", body)), "user"));
        }

        public UserInfo Me()
        {
            return UserInfo.Parse(Json.Get(Parse(Call("GET", "/api/auth/me", null)), "user"));
        }

        public void Logout()
        {
            try { Call("POST", "/api/auth/logout", null); } catch (ApiException) { }
        }

        public UserInfo UpdateMe(string displayName, string statusMessage)
        {
            StringBuilder sb = new StringBuilder("{");
            bool first = true;
            if (displayName != null)
            {
                sb.Append("\"displayName\":").Append(Json.Quote(displayName));
                first = false;
            }
            if (statusMessage != null)
            {
                if (!first) sb.Append(',');
                sb.Append("\"statusMessage\":").Append(Json.Quote(statusMessage));
            }
            sb.Append('}');
            return UserInfo.Parse(Json.Get(Parse(Call("PATCH", "/api/auth/me", sb.ToString())), "user"));
        }

        public List<UserInfo> Users()
        {
            List<UserInfo> list = new List<UserInfo>();
            foreach (object o in Json.Arr(Json.Get(Parse(Call("GET", "/api/users", null)), "users")) ?? new List<object>())
            {
                UserInfo u = UserInfo.Parse(o);
                if (u != null) list.Add(u);
            }
            return list;
        }

        /// <summary>Contact state: accepted contact ids, requests waiting for this person, and requests this person sent.</summary>
        public sealed class ContactState
        {
            public List<string> Contacts = new List<string>();
            public List<UserInfo> Incoming = new List<UserInfo>();
            public List<UserInfo> Outgoing = new List<UserInfo>();
        }

        public ContactState Contacts()
        {
            Dictionary<string, object> root = Parse(Call("GET", "/api/contacts", null));
            ContactState s = new ContactState();
            foreach (object o in Json.Arr(Json.Get(root, "contacts")) ?? new List<object>()) if (o is string) s.Contacts.Add((string)o);
            foreach (object o in Json.Arr(Json.Get(root, "incoming")) ?? new List<object>()) { UserInfo u = UserInfo.Parse(o); if (u != null) s.Incoming.Add(u); }
            foreach (object o in Json.Arr(Json.Get(root, "outgoing")) ?? new List<object>()) { UserInfo u = UserInfo.Parse(o); if (u != null) s.Outgoing.Add(u); }
            return s;
        }

        /// <summary>Ask someone to be a contact. The server answers the same whether or not the name exists.</summary>
        public void AddContact(string username)
        {
            Call("POST", "/api/contacts", "{\"username\":" + Json.Quote(username) + "}");
        }

        public void AcceptContact(string userId)
        {
            Call("POST", "/api/contacts/" + userId + "/accept", null);
        }

        /// <summary>Decline a request, cancel your own, or remove a contact.</summary>
        public void RemoveContact(string userId)
        {
            Call("DELETE", "/api/contacts/" + userId, null);
        }

        public RoomInfo OpenDm(string userId)
        {
            return RoomInfo.Parse(Json.Get(Parse(Call("POST", "/api/users/" + userId + "/dm", null)), "room"));
        }

        // ------------------------------------------------------------ rooms

        public List<RoomInfo> Rooms()
        {
            List<RoomInfo> list = new List<RoomInfo>();
            foreach (object o in Json.Arr(Json.Get(Parse(Call("GET", "/api/rooms", null)), "rooms")) ?? new List<object>())
            {
                RoomInfo r = RoomInfo.Parse(o);
                if (r != null) list.Add(r);
            }
            return list;
        }

        public RoomInfo CreateRoom(string name, List<string> memberIds, bool encrypted)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"name\":").Append(Json.Quote(name)).Append(",\"memberIds\":[");
            for (int i = 0; i < memberIds.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Json.Quote(memberIds[i]));
            }
            sb.Append("],\"topic\":\"\",\"encrypted\":").Append(encrypted ? "true" : "false").Append('}');
            return RoomInfo.Parse(Json.Get(Parse(Call("POST", "/api/rooms", sb.ToString())), "room"));
        }

        public RoomInfo SetRoomEncrypted(string roomId, bool encrypted)
        {
            return RoomInfo.Parse(Json.Get(Parse(Call("PATCH", "/api/rooms/" + roomId,
                "{\"encrypted\":" + (encrypted ? "true" : "false") + "}")), "room"));
        }

        public void LeaveRoom(string roomId)
        {
            Call("POST", "/api/rooms/" + roomId + "/leave", null);
        }

        public RoomInfo RemoveMember(string roomId, string userId)
        {
            return RoomInfo.Parse(Json.Get(Parse(Call("DELETE", "/api/rooms/" + roomId + "/members/" + userId, null)), "room"));
        }

        public RoomInfo SetOwner(string roomId, string userId)
        {
            return RoomInfo.Parse(Json.Get(Parse(Call("POST", "/api/rooms/" + roomId + "/owner",
                "{\"userId\":" + Json.Quote(userId) + "}")), "room"));
        }

        public RoomInfo SetMuted(string roomId, long until)
        {
            string body = until == 0 ? "{\"until\":null}" : "{\"until\":" + until + "}";
            return RoomInfo.Parse(Json.Get(Parse(Call("POST", "/api/rooms/" + roomId + "/mute", body)), "room"));
        }

        public RoomInfo SetNotifyLevel(string roomId, string level)
        {
            return RoomInfo.Parse(Json.Get(Parse(Call("POST", "/api/rooms/" + roomId + "/notify",
                "{\"level\":" + Json.Quote(level) + "}")), "room"));
        }

        // ------------------------------------------------------------ messages

        public List<Msg> Messages(string roomId, long before, int limit)
        {
            string path = "/api/rooms/" + roomId + "/messages?limit=" + limit;
            if (before > 0)
            {
                path += "&before=" + before;
            }
            List<Msg> list = new List<Msg>();
            foreach (object o in Json.Arr(Json.Get(Parse(Call("GET", path, null)), "messages")) ?? new List<object>())
            {
                Msg m = Msg.Parse(o);
                if (m != null) list.Add(m);
            }
            return list;
        }

        /// <summary>
        /// clientId: a random id for this one send (NewClientId). The server stores it with the message and
        /// answers a repeat with the message it already has, so sending again after a lost reply never posts twice.
        /// </summary>
        public Msg SendMessage(string roomId, string body, string replyTo, string clientId)
        {
            string json = "{\"body\":" + Json.Quote(body) + ",\"clientId\":" + Json.Quote(clientId) +
                (string.IsNullOrEmpty(replyTo) ? "" : ",\"replyTo\":" + Json.Quote(replyTo)) + "}";
            // Sent once: if the connection breaks, Session.SendWithRetry checks whether it arrived before repeating it.
            return Msg.Parse(Json.Get(Parse(CallOnce("POST", "/api/rooms/" + roomId + "/messages", json)), "message"));
        }

        public static string NewClientId()
        {
            return Guid.NewGuid().ToString("N");
        }

        public Msg EditMessage(string id, string body)
        {
            return Msg.Parse(Json.Get(Parse(Call("PATCH", "/api/messages/" + id, "{\"body\":" + Json.Quote(body) + "}")), "message"));
        }

        public void DeleteMessage(string id)
        {
            Call("DELETE", "/api/messages/" + id, null);
        }

        public Msg React(string id, string emoji)
        {
            return Msg.Parse(Json.Get(Parse(Call("POST", "/api/messages/" + id + "/reactions", "{\"emoji\":" + Json.Quote(emoji) + "}")), "message"));
        }

        public void MarkRead(string roomId)
        {
            Call("POST", "/api/rooms/" + roomId + "/read", null);
        }

        public void Nudge(string roomId)
        {
            Call("POST", "/api/rooms/" + roomId + "/nudge", null);
        }

        public sealed class SearchHit
        {
            public Msg Message;
            public string RoomId = "";
            public string RoomName = "";
            public string RoomKind = "";
        }

        public List<Msg> Search(string q)
        {
            List<Msg> list = new List<Msg>();
            foreach (SearchHit h in SearchHits(q)) list.Add(h.Message);
            return list;
        }

        /// <summary>The same search the web client uses (GET /api/search): unencrypted messages across your rooms.</summary>
        public List<SearchHit> SearchHits(string q)
        {
            List<SearchHit> list = new List<SearchHit>();
            string text = Call("GET", "/api/search?q=" + Uri.EscapeDataString(q), null);
            foreach (object o in Json.Arr(Json.Get(Parse(text), "results")) ?? new List<object>())
            {
                Dictionary<string, object> d = Json.Obj(o);
                SearchHit h = new SearchHit();
                h.Message = Msg.Parse(Json.Get(d, "message"));
                Dictionary<string, object> room = Json.Obj(Json.Get(d, "room"));
                if (room != null)
                {
                    h.RoomId = Json.Str(room, "id");
                    h.RoomName = Json.Str(room, "name");
                    h.RoomKind = Json.Str(room, "kind");
                }
                if (h.Message != null) list.Add(h);
            }
            return list;
        }

        // ------------------------------------------------------------ profile picture and invitations

        public UserInfo UploadAvatar(string path)
        {
            string name = System.IO.Path.GetFileName(path);
            string boundary = "----HearthWin" + Guid.NewGuid().ToString("N");
            byte[] data = File.ReadAllBytes(path);
            MemoryStream ms = new MemoryStream(data.Length + 400);
            WriteAscii(ms, "--" + boundary + "\r\n");
            byte[] nb = Encoding.UTF8.GetBytes("Content-Disposition: form-data; name=\"file\"; filename=\"" + name.Replace("\"", "_") + "\"\r\n");
            ms.Write(nb, 0, nb.Length);
            WriteAscii(ms, "Content-Type: " + Hearth.App.Mime.ForFile(name) + "\r\n\r\n");
            ms.Write(data, 0, data.Length);
            WriteAscii(ms, "\r\n--" + boundary + "--\r\n");
            HttpResult r = Raw("POST", "/api/auth/avatar", "multipart/form-data; boundary=" + boundary, ms.ToArray(), null);
            return UserInfo.Parse(Json.Get(Parse(r.Text), "user"));
        }

        public UserInfo RemoveAvatar()
        {
            return UserInfo.Parse(Json.Get(Parse(Call("DELETE", "/api/auth/avatar", null)), "user"));
        }

        public sealed class InviteInfo
        {
            public string Code = "";
            public long CreatedAt;
            public long UsedAt;
            public string UsedBy = "";
        }

        public List<InviteInfo> Invites()
        {
            List<InviteInfo> list = new List<InviteInfo>();
            foreach (object o in Json.Arr(Json.Get(Parse(Call("GET", "/api/invites", null)), "invites")) ?? new List<object>())
            {
                Dictionary<string, object> d = Json.Obj(o);
                InviteInfo i = new InviteInfo();
                i.Code = Json.Str(d, "code");
                i.CreatedAt = Json.Long(d, "created_at");
                i.UsedAt = Json.Long(d, "used_at");
                i.UsedBy = Json.Str(d, "used_by_name");
                list.Add(i);
            }
            return list;
        }

        public void DeleteInvite(string code)
        {
            Call("DELETE", "/api/invites/" + Uri.EscapeDataString(code), null);
        }

        /// <summary>The link people open to register: the server address with ?invite=code, as the web client builds it.</summary>
        public string InviteLink(string code)
        {
            return BaseUrl + "/?invite=" + code;
        }

        public RoomInfo UpdateRoom(string roomId, string name, string topic)
        {
            StringBuilder sb = new StringBuilder("{");
            bool first = true;
            if (name != null) { sb.Append("\"name\":").Append(Json.Quote(name)); first = false; }
            if (topic != null) { if (!first) sb.Append(','); sb.Append("\"topic\":").Append(Json.Quote(topic)); }
            sb.Append('}');
            return RoomInfo.Parse(Json.Get(Parse(Call("PATCH", "/api/rooms/" + roomId, sb.ToString())), "room"));
        }

        // ------------------------------------------------------------ files

        /// <summary>Multipart upload (POST /api/rooms/:id/attachments).</summary>
        public Msg Upload(string roomId, string filename, string mime, byte[] data, string body, bool encrypted, string envelope)
        {
            string boundary = "----HearthWin" + Guid.NewGuid().ToString("N");
            MemoryStream ms = new MemoryStream(data.Length + 1024);
            AddField(ms, boundary, "clientId", NewClientId());
            // Fields first: the server reads them from the part list before the file.
            if (!string.IsNullOrEmpty(body))
            {
                AddField(ms, boundary, "body", body);
            }
            if (encrypted)
            {
                AddField(ms, boundary, "encrypted", "1");
                AddField(ms, boundary, "envelope", envelope ?? "");
            }
            string safe = filename.Replace("\"", "_").Replace("\r", "_").Replace("\n", "_");
            WriteAscii(ms, "--" + boundary + "\r\n");
            byte[] nameBytes = Encoding.UTF8.GetBytes("Content-Disposition: form-data; name=\"file\"; filename=\"" + safe + "\"\r\n");
            ms.Write(nameBytes, 0, nameBytes.Length);
            WriteAscii(ms, "Content-Type: " + mime + "\r\n\r\n");
            ms.Write(data, 0, data.Length);
            WriteAscii(ms, "\r\n--" + boundary + "--\r\n");
            HttpResult r = Raw("POST", "/api/rooms/" + roomId + "/attachments", "multipart/form-data; boundary=" + boundary, ms.ToArray(), null);
            return Msg.Parse(Json.Get(Parse(r.Text), "message"));
        }

        /// <summary>
        /// Streaming multipart upload: the file is read from data as it is sent, never buffered.
        /// Fields go first, because the server reads them from the parts that precede the file.
        /// </summary>
        public Msg UploadStream(string roomId, string filename, string mime, Stream data, long length, string body, bool encrypted, string envelope, Transfer transfer)
        {
            return UploadStream(roomId, filename, mime, data, length, body, encrypted, envelope, transfer, null);
        }

        /// <summary>
        /// Same upload, with the idempotency id chosen by the caller so a retry repeats it.
        /// A null or empty id gets a fresh one, which is what every non-retry call wants.
        /// </summary>
        public Msg UploadStream(string roomId, string filename, string mime, Stream data, long length, string body, bool encrypted, string envelope, Transfer transfer, string clientId)
        {
            string boundary = "----HearthWin" + Guid.NewGuid().ToString("N");
            MemoryStream head = new MemoryStream();
            AddField(head, boundary, "clientId", string.IsNullOrEmpty(clientId) ? NewClientId() : clientId);
            if (!string.IsNullOrEmpty(body)) AddField(head, boundary, "body", body);
            if (encrypted)
            {
                AddField(head, boundary, "encrypted", "1");
                AddField(head, boundary, "envelope", envelope ?? "");
            }
            string safe = filename.Replace("\"", "_").Replace("\r", "_").Replace("\n", "_");
            WriteAscii(head, "--" + boundary + "\r\n");
            byte[] nameBytes = Encoding.UTF8.GetBytes("Content-Disposition: form-data; name=\"file\"; filename=\"" + safe + "\"\r\n");
            head.Write(nameBytes, 0, nameBytes.Length);
            WriteAscii(head, "Content-Type: " + mime + "\r\n\r\n");
            ChainStream chain = new ChainStream();
            chain.Add(head.ToArray());
            chain.Add(data, length);
            chain.Add(Encoding.ASCII.GetBytes("\r\n--" + boundary + "--\r\n"));
            MemoryStream response = new MemoryStream();
            HttpResult r;
            try
            {
                r = Http.Request("POST", "/api/rooms/" + roomId + "/attachments", "multipart/form-data; boundary=" + boundary, chain, chain.Length, response, transfer);
            }
            catch (UntrustedCertificateException ex)
            {
                ApiException ae = new ApiException(0, ex.Message);
                ae.Fingerprint = ex.Fingerprint;
                ae.CertHost = ex.Host;
                throw ae;
            }
            catch (IOException ex)
            {
                if (transfer != null && transfer.Cancelled) throw new ApiException(0, "Cancelled.");
                throw new ApiException(0, "Upload failed (" + ex.Message + ")");
            }
            string text = response.Length > 0 ? Encoding.UTF8.GetString(response.ToArray()) : r.Text;
            if (r.Status < 200 || r.Status >= 300) throw new ApiException(r.Status, ErrorMessage(text, r.Status));
            return Msg.Parse(Json.Get(Parse(text), "message"));
        }

        /// <summary>Streams an attachment to a stream (a file) with progress.</summary>
        public void DownloadAttachmentTo(string id, Stream sink, Transfer transfer)
        {
            HttpResult r;
            try
            {
                r = Http.Request("GET", "/api/attachments/" + id, null, null, 0, sink, transfer);
            }
            catch (IOException ex)
            {
                if (transfer != null && transfer.Cancelled) throw new ApiException(0, "Cancelled.");
                throw new ApiException(0, "Download failed (" + ex.Message + ")");
            }
            if (r.Status < 200 || r.Status >= 300) throw new ApiException(r.Status, ErrorMessage(r.Text, r.Status));
        }

        private static void AddField(Stream s, string boundary, string name, string value)
        {
            WriteAscii(s, "--" + boundary + "\r\n");
            WriteAscii(s, "Content-Disposition: form-data; name=\"" + name + "\"\r\n\r\n");
            byte[] v = Encoding.UTF8.GetBytes(value);
            s.Write(v, 0, v.Length);
            WriteAscii(s, "\r\n");
        }

        private static void WriteAscii(Stream s, string text)
        {
            byte[] b = Encoding.ASCII.GetBytes(text);
            s.Write(b, 0, b.Length);
        }

        public byte[] Download(string path)
        {
            return Raw("GET", path, null, null, null).Body;
        }

        public void DownloadTo(string path, Stream sink)
        {
            Raw("GET", path, null, null, sink);
        }

        public byte[] DownloadAttachment(string id)
        {
            return Download("/api/attachments/" + id);
        }

        // ------------------------------------------------------------ e2ee

        public List<WrapInfo> E2eeRegisterDevice(string deviceId, string publicKey, out bool hasGroupKey)
        {
            string body = "{\"deviceId\":" + Json.Quote(deviceId) + ",\"publicKey\":" + Json.Quote(publicKey) + "}";
            Dictionary<string, object> o = Parse(Call("POST", "/api/e2ee/device", body));
            hasGroupKey = Json.Bool(o, "hasGroupKey");
            return ParseWraps(Json.Get(o, "wraps"));
        }

        public List<WrapInfo> E2eeWraps(string deviceId)
        {
            return ParseWraps(Json.Get(Parse(Call("GET", "/api/e2ee/wraps?deviceId=" + Uri.EscapeDataString(deviceId), null)), "wraps"));
        }

        private static List<WrapInfo> ParseWraps(object node)
        {
            List<WrapInfo> list = new List<WrapInfo>();
            foreach (object o in Json.Arr(node) ?? new List<object>())
            {
                Dictionary<string, object> d = Json.Obj(o);
                WrapInfo w = new WrapInfo();
                w.SenderDevice = Json.Str(d, "senderDevice");
                w.KeyId = Json.Str(d, "keyId");
                w.Eph = Json.Str(d, "eph");
                w.N = Json.Str(d, "n");
                w.Ct = Json.Str(d, "ct");
                list.Add(w);
            }
            return list;
        }

        public List<DeviceInfo> E2eeDevices()
        {
            List<DeviceInfo> list = new List<DeviceInfo>();
            foreach (object o in Json.Arr(Json.Get(Parse(Call("GET", "/api/e2ee/devices", null)), "devices")) ?? new List<object>())
            {
                Dictionary<string, object> d = Json.Obj(o);
                DeviceInfo di = new DeviceInfo();
                di.Id = Json.Str(d, "id");
                di.UserId = Json.Str(d, "userId");
                di.PublicKey = Json.Str(d, "publicKey");
                foreach (object k in Json.Arr(Json.Get(d, "keyIds")) ?? new List<object>())
                {
                    di.KeyIds.Add(Json.Str(k));
                }
                list.Add(di);
            }
            return list;
        }

        public void E2eeWrap(string senderDevice, string recipientDevice, string keyId, string eph, string n, string ct)
        {
            string body = "{\"senderDevice\":" + Json.Quote(senderDevice) +
                ",\"recipientDevice\":" + Json.Quote(recipientDevice) +
                ",\"keyId\":" + Json.Quote(keyId) +
                ",\"wrapped\":{\"eph\":" + Json.Quote(eph) + ",\"n\":" + Json.Quote(n) + ",\"ct\":" + Json.Quote(ct) + "}}";
            Call("POST", "/api/e2ee/wrap", body);
        }

        public string ForwardRaw(string messageId, string roomId)
        {
            return Call("POST", "/api/messages/" + messageId + "/forward", "{\"roomId\":" + Json.Quote(roomId) + "}");
        }

        public LinkPreview Preview(string url)
        {
            string text = Call("POST", "/api/preview", "{\"url\":" + Json.Quote(url) + "}");
            return LinkPreview.Parse(Json.Get(Parse(text), "preview"));
        }

        public string Health()
        {
            return Call("GET", "/api/health", null);
        }
    }
}
