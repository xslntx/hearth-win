using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Hearth.E2ee
{
    /// <summary>
    /// This device's end-to-end encryption state for one account on one server:
    /// the X25519 identity (private key never leaves the machine), the group keys
    /// it has been given, and an optional legacy passphrase. Follows
    /// web/src/lib/group.ts. The private key is stored with DPAPI (per Windows
    /// user) where the system has it, and as a plain file otherwise.
    /// </summary>
    public sealed class E2eeKeys
    {
        public string DeviceId = "";
        private byte[] secret;
        public byte[] Public;
        /// <summary>none = nobody has a group key yet, waiting = others do and we must be added, ready.</summary>
        public string Status = "none";
        public string LatestKid = "";
        private readonly Dictionary<string, byte[]> groups = new Dictionary<string, byte[]>();
        public E2eeCodec.PassphraseKeys Passphrase;

        private readonly object sync = new object();
        private string file;
        public bool UsedDpapi;

        public byte[] SecretKey
        {
            get { return secret; }
        }

        public static E2eeKeys LoadOrCreate(string directory, string server, string userId)
        {
            E2eeKeys k = new E2eeKeys();
            string tag = E2eeCodec.Hex(E2eeCodec.Sha256(Encoding.UTF8.GetBytes(server.ToLowerInvariant() + "|" + userId))).Substring(0, 16);
            Directory.CreateDirectory(directory);
            k.file = Path.Combine(directory, "e2ee-" + tag + ".dat");
            if (File.Exists(k.file))
            {
                try
                {
                    k.Read();
                    return k;
                }
                catch (Exception)
                {
                    // unreadable (another Windows user, corrupted): start over
                }
            }
            k.secret = X25519.GeneratePrivateKey();
            k.Public = X25519.PublicKey(k.secret);
            k.DeviceId = E2eeCodec.Hex(E2eeCodec.RandomBytes(12));
            k.Save();
            return k;
        }

        /// <summary>For tests: a throwaway identity that is never written to disk.</summary>
        public static E2eeKeys InMemory()
        {
            E2eeKeys k = new E2eeKeys();
            k.secret = X25519.GeneratePrivateKey();
            k.Public = X25519.PublicKey(k.secret);
            k.DeviceId = E2eeCodec.Hex(E2eeCodec.RandomBytes(12));
            return k;
        }

        private void Read()
        {
            byte[] raw = File.ReadAllBytes(file);
            string text;
            if (raw.Length > 4 && raw[0] == (byte)'D' && raw[1] == (byte)'P' && raw[2] == (byte)'1' && raw[3] == (byte)':')
            {
                byte[] blob = new byte[raw.Length - 4];
                Array.Copy(raw, 4, blob, 0, blob.Length);
                text = Encoding.UTF8.GetString(Dpapi.Unprotect(blob));
                UsedDpapi = true;
            }
            else
            {
                text = Encoding.UTF8.GetString(raw);
            }
            Dictionary<string, object> o = Json.Obj(Json.Parse(text));
            DeviceId = Json.Str(o, "deviceId");
            secret = E2eeCodec.UnB64(Json.Str(o, "secretKey"));
            Public = X25519.PublicKey(secret);
            string pk = Json.Str(o, "pKid");
            if (pk.Length > 0)
            {
                Passphrase = new E2eeCodec.PassphraseKeys();
                Passphrase.Kid = pk;
                Passphrase.Chat = E2eeCodec.UnB64(Json.Str(o, "pChat"));
                Passphrase.File = E2eeCodec.UnB64(Json.Str(o, "pFile"));
                Passphrase.Media = E2eeCodec.UnB64(Json.Str(o, "pMedia"));
            }
        }

        public void Save()
        {
            if (file == null)
            {
                return;
            }
            StringBuilder sb = new StringBuilder("{");
            sb.Append("\"deviceId\":").Append(Json.Quote(DeviceId));
            sb.Append(",\"secretKey\":").Append(Json.Quote(E2eeCodec.B64(secret)));
            if (Passphrase != null)
            {
                sb.Append(",\"pKid\":").Append(Json.Quote(Passphrase.Kid));
                sb.Append(",\"pChat\":").Append(Json.Quote(E2eeCodec.B64(Passphrase.Chat)));
                sb.Append(",\"pFile\":").Append(Json.Quote(E2eeCodec.B64(Passphrase.File)));
                sb.Append(",\"pMedia\":").Append(Json.Quote(E2eeCodec.B64(Passphrase.Media)));
            }
            sb.Append('}');
            byte[] plain = Encoding.UTF8.GetBytes(sb.ToString());
            byte[] outBytes;
            try
            {
                byte[] blob = Dpapi.Protect(plain);
                outBytes = new byte[blob.Length + 4];
                outBytes[0] = (byte)'D'; outBytes[1] = (byte)'P'; outBytes[2] = (byte)'1'; outBytes[3] = (byte)':';
                Array.Copy(blob, 0, outBytes, 4, blob.Length);
                UsedDpapi = true;
            }
            catch (Exception)
            {
                outBytes = plain;
                UsedDpapi = false;
            }
            File.WriteAllBytes(file, outBytes);
        }

        public void SetPassphrase(string passphrase)
        {
            Passphrase = E2eeCodec.DeriveFromPassphrase(passphrase, 3, 64 * 1024);
            Save();
        }

        // ------------------------------------------------------------ group key flow

        private void AdoptWraps(List<WrapInfo> wraps)
        {
            for (int i = 0; i < wraps.Count; i++)
            {
                WrapInfo w = wraps[i];
                byte[] key = E2eeCodec.UnwrapGroupKey(secret, w.Eph, w.N, w.Ct);
                if (key != null)
                {
                    groups[w.KeyId] = key;
                    LatestKid = w.KeyId;
                }
            }
        }

        /// <summary>Register this device, learn the group keys wrapped to it, and (optionally) found the group.</summary>
        public void Ensure(Api api, bool createIfMissing)
        {
            lock (sync) { EnsureCore(api, createIfMissing); }
        }

        private void EnsureCore(Api api, bool createIfMissing)
        {
            bool hasGroupKey;
            List<WrapInfo> wraps = api.E2eeRegisterDevice(DeviceId, E2eeCodec.B64(Public), out hasGroupKey);
            AdoptWraps(wraps);
            if (groups.Count == 0 && createIfMissing && !hasGroupKey)
            {
                byte[] theta = E2eeCodec.RandomBytes(32);
                string kid = E2eeCodec.GroupKeyId(theta);
                string eph, n, ct;
                E2eeCodec.WrapGroupKey(Public, theta, out eph, out n, out ct);
                api.E2eeWrap(DeviceId, DeviceId, kid, eph, n, ct);
                groups[kid] = theta;
                LatestKid = kid;
            }
            if (groups.Count == 0)
            {
                Status = hasGroupKey ? "waiting" : "none";
                return;
            }
            Status = "ready";
            ApproveOthers(api);
        }

        /// <summary>Wrap the current key to every device that lacks it (best effort).</summary>
        private void ApproveOthers(Api api)
        {
            try
            {
                byte[] theta = groups[LatestKid];
                foreach (DeviceInfo d in api.E2eeDevices())
                {
                    if (d.KeyIds.Contains(LatestKid))
                    {
                        continue;
                    }
                    string eph, n, ct;
                    E2eeCodec.WrapGroupKey(E2eeCodec.UnB64(d.PublicKey), theta, out eph, out n, out ct);
                    api.E2eeWrap(DeviceId, d.Id, LatestKid, eph, n, ct);
                }
            }
            catch (Exception)
            {
                // approving is opportunistic
            }
        }

        public void Rotate(Api api)
        {
            lock (sync) { RotateCore(api); }
        }

        private void RotateCore(Api api)
        {
            byte[] theta = E2eeCodec.RandomBytes(32);
            string kid = E2eeCodec.GroupKeyId(theta);
            Dictionary<string, byte[]> targets = new Dictionary<string, byte[]>();
            targets[DeviceId] = Public;
            foreach (DeviceInfo d in api.E2eeDevices())
            {
                targets[d.Id] = E2eeCodec.UnB64(d.PublicKey);
            }
            foreach (KeyValuePair<string, byte[]> t in targets)
            {
                string eph, n, ct;
                E2eeCodec.WrapGroupKey(t.Value, theta, out eph, out n, out ct);
                api.E2eeWrap(DeviceId, t.Key, kid, eph, n, ct);
            }
            groups[kid] = theta;
            LatestKid = kid;
            Status = "ready";
        }

        public bool Ready
        {
            get { return Status == "ready" && LatestKid.Length > 0; }
        }

        /// <summary>
        /// The key for an end-to-end encrypted call in this room, in the form the web client gives LiveKit's
        /// ExternalE2EEKeyProvider: the base64 text of HKDF(group key, "hearth:media:room") (or of the
        /// passphrase-derived media key). Null when this device has no key. LiveKit stretches the text itself.
        /// </summary>
        public byte[] MediaKeyText(string roomId)
        {
            lock (sync)
            {
                byte[] raw = null;
                if (Ready) raw = E2eeCodec.RoomKey(groups[LatestKid], roomId, "media");
                else if (Passphrase != null && Passphrase.Media != null) raw = Passphrase.Media;
                if (raw == null) return null;
                return System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(raw));
            }
        }

        public bool HasGroupKey(string kid)
        {
            return groups.ContainsKey(kid);
        }

        // ------------------------------------------------------------ messages

        /// <summary>Seal a chat body: v2 when we have a group key, else v1 when a passphrase is set.</summary>
        public string EncryptText(string roomId, string text)
        {
            lock (sync) { return EncryptTextCore(roomId, text); }
        }

        private string EncryptTextCore(string roomId, string text)
        {
            if (Ready)
            {
                return E2eeCodec.EncryptV2(E2eeCodec.RoomKey(groups[LatestKid], roomId, "chat"), LatestKid, text);
            }
            if (Passphrase != null)
            {
                return E2eeCodec.EncryptV1(Passphrase, roomId, text);
            }
            throw new InvalidOperationException("Encryption is not set up yet. Another device has to add this one first.");
        }

        /// <summary>
        /// Decrypt a chat body of either version. locked = no key yet; failed = we
        /// have a key but it did not open.
        /// </summary>
        public string Decrypt(string roomId, string body, out bool locked, out bool failed)
        {
            lock (sync) { return DecryptCore(roomId, body, out locked, out failed); }
        }

        private string DecryptCore(string roomId, string body, out bool locked, out bool failed)
        {
            locked = false;
            failed = false;
            if (body.Length == 0)
            {
                return "";
            }
            if (E2eeCodec.IsV2(body))
            {
                string kid = E2eeCodec.KeyIdOf(body);
                byte[] theta;
                if (!groups.TryGetValue(kid, out theta))
                {
                    if (LatestKid.Length == 0)
                    {
                        locked = true;
                        return "";
                    }
                    theta = groups[LatestKid]; // the web client ignores the id; try the newest
                }
                string text = E2eeCodec.DecryptWithKey(E2eeCodec.RoomKey(theta, roomId, "chat"), body);
                if (text == null)
                {
                    failed = true;
                    return "";
                }
                return text;
            }
            if (E2eeCodec.IsV1(body))
            {
                if (Passphrase == null)
                {
                    locked = true;
                    return "";
                }
                string text = E2eeCodec.DecryptV1(Passphrase, roomId, body);
                if (text == null)
                {
                    failed = true;
                    return "";
                }
                return text;
            }
            return body;
        }

        // ------------------------------------------------------------ files

        public byte[] SealFile(string roomId, byte[] data, string mime, out string envelope)
        {
            lock (sync) { return SealFileCore(roomId, data, mime, out envelope); }
        }

        private byte[] SealFileCore(string roomId, byte[] data, string mime, out string envelope)
        {
            if (!Ready)
            {
                throw new InvalidOperationException("Encryption is not set up yet.");
            }
            return E2eeCodec.SealFile(E2eeCodec.RoomKey(groups[LatestKid], roomId, "file"), LatestKid, data, mime, 2, out envelope);
        }

        public void SealFileStream(string roomId, Stream plain, Stream output, string mime, out string envelope, Hearth.Net.Transfer t)
        {
            byte[] fileKey, nonce;
            string kid;
            lock (sync)
            {
                if (!Ready) throw new InvalidOperationException("Encryption is not set up yet.");
                fileKey = E2eeCodec.RoomKey(groups[LatestKid], roomId, "file");
                kid = LatestKid;
            }
            nonce = E2eeCodec.RandomBytes(24);
            envelope = E2eeCodec.EncodeEnvelope(2, kid, nonce, mime);
            XChaCha.SealStream(fileKey, nonce, plain, output, t);
        }

        /// <summary>Streams a decrypted attachment into output. False when this device cannot open it.</summary>
        public bool OpenFileStream(string roomId, string envelope, Stream sealedData, Stream output, out string mime, Hearth.Net.Transfer t)
        {
            mime = "";
            E2eeCodec.Envelope e = E2eeCodec.DecodeEnvelope(envelope);
            if (e == null) return false;
            mime = e.Mime;
            byte[] key = null;
            lock (sync)
            {
                if (e.V == 2)
                {
                    byte[] theta;
                    if (!groups.TryGetValue(e.Kid, out theta))
                    {
                        if (LatestKid.Length == 0) return false;
                        theta = groups[LatestKid];
                    }
                    key = E2eeCodec.RoomKey(theta, roomId, "file");
                }
                else if (e.V == 1 && Passphrase != null && Passphrase.Kid == e.Kid)
                {
                    key = E2eeCodec.V1FileKey(Passphrase, roomId);
                }
            }
            if (key == null) return false;
            return XChaCha.OpenStream(key, e.Nonce, sealedData, output, t);
        }

        /// <summary>Opens an encrypted attachment. Returns null when it cannot be opened; mime comes from the envelope.</summary>
        public byte[] OpenFile(string roomId, string envelope, byte[] data, out string mime)
        {
            lock (sync) { return OpenFileCore(roomId, envelope, data, out mime); }
        }

        private byte[] OpenFileCore(string roomId, string envelope, byte[] data, out string mime)
        {
            mime = "";
            E2eeCodec.Envelope e = E2eeCodec.DecodeEnvelope(envelope);
            if (e == null)
            {
                return null;
            }
            mime = e.Mime;
            byte[] key = null;
            if (e.V == 2)
            {
                byte[] theta;
                if (!groups.TryGetValue(e.Kid, out theta))
                {
                    if (LatestKid.Length == 0) return null;
                    theta = groups[LatestKid];
                }
                key = E2eeCodec.RoomKey(theta, roomId, "file");
            }
            else if (e.V == 1 && Passphrase != null && Passphrase.Kid == e.Kid)
            {
                key = E2eeCodec.V1FileKey(Passphrase, roomId);
            }
            if (key == null)
            {
                return null;
            }
            return XChaCha.Open(key, e.Nonce, data);
        }
    }

    /// <summary>DPAPI (ProtectedData is in System.Security, .NET 2.0, Windows 2000 and later).</summary>
    internal static class Dpapi
    {
        public static byte[] Protect(byte[] data)
        {
            return System.Security.Cryptography.ProtectedData.Protect(data, null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
        }

        public static byte[] Unprotect(byte[] data)
        {
            return System.Security.Cryptography.ProtectedData.Unprotect(data, null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
        }
    }
}
