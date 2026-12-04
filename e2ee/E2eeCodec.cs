using System;
using System.Security.Cryptography;
using System.Text;

namespace Hearth.E2ee
{
    /// <summary>
    /// Hearth's end-to-end encryption formats, byte for byte what
    /// web/src/lib/crypto.ts produces and accepts:
    ///
    ///   v2:  random group key (theta) wrapped to X25519 device keys
    ///        room key = HKDF-SHA256(theta, salt, "hearth:{purpose}:{roomId}")
    ///        text   = enc:v2:{kid}:{b64 nonce24}:{b64 XChaCha20-Poly1305}
    ///   v1:  passphrase -> Argon2id -> master -> HKDF(k_chat/k_file) -> HKDF(room)
    ///        text   = enc:v1:{kid}:{b64 nonce24}:{b64 XChaCha20-Poly1305}
    /// </summary>
    public static class E2eeCodec
    {
        public static readonly byte[] AppSalt = Encoding.UTF8.GetBytes("hearth-e2ee-v1");

        public static byte[] RandomBytes(int n)
        {
            byte[] b = new byte[n];
            RandomNumberGenerator.Create().GetBytes(b);
            return b;
        }

        public static string B64(byte[] b)
        {
            return Convert.ToBase64String(b);
        }

        public static byte[] UnB64(string s)
        {
            return Convert.FromBase64String(s);
        }

        public static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder();
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        public static byte[] HmacSha256(byte[] key, byte[] data)
        {
            HMACSHA256 h = new HMACSHA256(key);
            return h.ComputeHash(data);
        }

        public static byte[] Sha256(byte[] data)
        {
            return SHA256.Create().ComputeHash(data);
        }

        /// <summary>HKDF-SHA256 (RFC 5869), 32 bytes out.</summary>
        public static byte[] Hkdf32(byte[] ikm, byte[] salt, byte[] info)
        {
            byte[] prk = HmacSha256(salt.Length == 0 ? new byte[32] : salt, ikm);
            byte[] data = new byte[info.Length + 1];
            Array.Copy(info, data, info.Length);
            data[info.Length] = 1;
            return HmacSha256(prk, data);
        }

        private static byte[] Info(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        // ------------------------------------------------------------ v2

        public static string GroupKeyId(byte[] groupKey)
        {
            return Hex(Sha256(groupKey)).Substring(0, 12);
        }

        public static byte[] RoomKey(byte[] groupKey, string roomId, string purpose)
        {
            return Hkdf32(groupKey, AppSalt, Info("hearth:" + purpose + ":" + roomId));
        }

        public static void WrapGroupKey(byte[] recipientPublic, byte[] groupKey, out string eph, out string nonce, out string ct)
        {
            byte[] esk = X25519.GeneratePrivateKey();
            byte[] epk = X25519.PublicKey(esk);
            byte[] shared = X25519.SharedSecret(esk, recipientPublic);
            byte[] wrapKey = Hkdf32(shared, AppSalt, Info("hearth:wrap"));
            byte[] n = RandomBytes(24);
            eph = B64(epk);
            nonce = B64(n);
            ct = B64(XChaCha.Seal(wrapKey, n, groupKey));
        }

        /// <summary>Returns the group key, or null if this wrap is not for the given key.</summary>
        public static byte[] UnwrapGroupKey(byte[] secretKey, string eph, string nonce, string ct)
        {
            try
            {
                byte[] shared = X25519.SharedSecret(secretKey, UnB64(eph));
                byte[] wrapKey = Hkdf32(shared, AppSalt, Info("hearth:wrap"));
                return XChaCha.Open(wrapKey, UnB64(nonce), UnB64(ct));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        public static bool IsV2(string body)
        {
            return body.StartsWith("enc:v2:", StringComparison.Ordinal);
        }

        public static bool IsV1(string body)
        {
            return body.StartsWith("enc:v1:", StringComparison.Ordinal);
        }

        public static string KeyIdOf(string body)
        {
            string[] p = body.Split(':');
            return p.Length == 5 ? p[2] : "";
        }

        public static string EncryptV2(byte[] roomKey, string kid, string plaintext)
        {
            byte[] n = RandomBytes(24);
            byte[] ct = XChaCha.Seal(roomKey, n, Encoding.UTF8.GetBytes(plaintext));
            return "enc:v2:" + kid + ":" + B64(n) + ":" + B64(ct);
        }

        /// <summary>Plaintext, or null if it does not open.</summary>
        public static string DecryptWithKey(byte[] roomKey, string body)
        {
            string[] p = body.Split(':');
            if (p.Length != 5)
            {
                return null;
            }
            try
            {
                byte[] pt = XChaCha.Open(roomKey, UnB64(p[3]), UnB64(p[4]));
                return pt == null ? null : Encoding.UTF8.GetString(pt);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        // ------------------------------------------------------------ files

        public static string EncodeEnvelope(int version, string kid, byte[] nonce, string mime)
        {
            string json = "{\"v\":" + version + ",\"kid\":" + Json.Quote(kid) + ",\"n\":" + Json.Quote(B64(nonce)) +
                (mime == null ? "" : ",\"mime\":" + Json.Quote(mime)) + "}";
            return B64(Encoding.UTF8.GetBytes(json));
        }

        public sealed class Envelope
        {
            public int V;
            public string Kid = "";
            public byte[] Nonce;
            public string Mime = "";
        }

        public static Envelope DecodeEnvelope(string value)
        {
            try
            {
                System.Collections.Generic.Dictionary<string, object> o =
                    Json.Obj(Json.Parse(Encoding.UTF8.GetString(UnB64(value))));
                Envelope e = new Envelope();
                e.V = (int)Json.Long(o, "v");
                e.Kid = Json.Str(o, "kid");
                e.Nonce = UnB64(Json.Str(o, "n"));
                e.Mime = Json.Str(o, "mime");
                return e;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Seals file bytes with a room key. Returns the envelope and the ciphertext.</summary>
        public static byte[] SealFile(byte[] fileKey, string kid, byte[] data, string mime, int version, out string envelope)
        {
            byte[] n = RandomBytes(24);
            envelope = EncodeEnvelope(version, kid, n, mime);
            return XChaCha.Seal(fileKey, n, data);
        }

        // ------------------------------------------------------------ v1 (passphrase)

        public sealed class PassphraseKeys
        {
            public string Kid = "";
            public byte[] Media;
            public byte[] Chat;
            public byte[] File;
        }

        public static PassphraseKeys DeriveFromPassphrase(string passphrase, int t, int mKiB)
        {
            string normalized = passphrase;
            try
            {
                normalized = passphrase.Normalize(NormalizationForm.FormKC);
            }
            catch (Exception)
            {
                // Normalisation data is missing on some old systems; ASCII is unaffected.
            }
            byte[] master = Argon2.Argon2id(Encoding.UTF8.GetBytes(normalized), AppSalt, t, mKiB, 1, 32);
            PassphraseKeys k = new PassphraseKeys();
            k.Media = Hkdf32(master, AppSalt, Info("hearth:media"));
            k.Chat = Hkdf32(master, AppSalt, Info("hearth:chat"));
            k.File = Hkdf32(master, AppSalt, Info("hearth:file"));
            k.Kid = Hex(Sha256(master)).Substring(0, 12);
            return k;
        }

        public static string DecryptV1(PassphraseKeys keys, string roomId, string body)
        {
            string[] p = body.Split(':');
            if (p.Length != 5 || p[1] != "v1" || p[2] != keys.Kid)
            {
                return null;
            }
            byte[] key = Hkdf32(keys.Chat, AppSalt, Info("hearth:room:" + roomId));
            return DecryptWithKey(key, body);
        }

        public static string EncryptV1(PassphraseKeys keys, string roomId, string plaintext)
        {
            byte[] key = Hkdf32(keys.Chat, AppSalt, Info("hearth:room:" + roomId));
            byte[] n = RandomBytes(24);
            byte[] ct = XChaCha.Seal(key, n, Encoding.UTF8.GetBytes(plaintext));
            return "enc:v1:" + keys.Kid + ":" + B64(n) + ":" + B64(ct);
        }

        public static byte[] V1FileKey(PassphraseKeys keys, string roomId)
        {
            return Hkdf32(keys.File, AppSalt, Info("hearth:room:" + roomId));
        }
    }
}
