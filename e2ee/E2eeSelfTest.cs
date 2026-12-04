using System;
using System.Diagnostics;
using System.Text;

namespace Hearth.E2ee
{
    /// <summary>Tiny check counter shared by the self-tests.</summary>
    public sealed class Checks
    {
        public int Passed;
        public int Failed;

        public void Ok(string name, bool condition)
        {
            if (condition)
            {
                Passed++;
                if (Verbose) Console.WriteLine("  ok    " + name);
            }
            else
            {
                Failed++;
                Console.WriteLine("  FAIL  " + name);
            }
        }

        /// <summary>HEARTH_TEST_VERBOSE=1 also prints every passing check.</summary>
        public static readonly bool Verbose = Environment.GetEnvironmentVariable("HEARTH_TEST_VERBOSE") == "1";

        public void Eq(string name, string actual, string expected)
        {
            if (actual == expected)
            {
                Passed++;
            }
            else
            {
                Failed++;
                Console.WriteLine("  FAIL  " + name);
                Console.WriteLine("        expected " + expected);
                Console.WriteLine("        actual   " + actual);
            }
        }

        public void Section(string title)
        {
            Console.WriteLine(title);
        }
    }

    /// <summary>
    /// Offline checks of the E2EE primitives: RFC vectors where they exist, and
    /// vectors produced by the web client's own libraries (@noble) for the parts
    /// that are Hearth-specific, so a pass means byte-for-byte interoperability.
    /// </summary>
    public static class E2eeSelfTest
    {
        private static byte[] Hex(string h)
        {
            byte[] b = new byte[h.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(h.Substring(i * 2, 2), 16);
            return b;
        }

        private static byte[] Seq(int n, int start)
        {
            byte[] b = new byte[n];
            for (int i = 0; i < n; i++) b[i] = (byte)(start + i);
            return b;
        }

        private static byte[] FromHex(string hex)
        {
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        private static string H(byte[] b)
        {
            return E2eeCodec.Hex(b);
        }

        public static int Run(bool includeSlow)
        {
            Checks c = new Checks();
            Run(c, includeSlow);
            Console.WriteLine("e2ee primitives: " + c.Passed + " passed, " + c.Failed + " failed");
            return c.Failed == 0 ? 0 : 1;
        }

        public static void Run(Checks c, bool includeSlow)
        {
            c.Section("Ed25519 signature verification (RFC 8032, for update signatures)");
            string[][] ev = new string[][] {
                new string[] { "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a", "", "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b" },
                new string[] { "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c", "72", "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00" } };
            for (int ei = 0; ei < ev.Length; ei++)
            {
                byte[] epk = Hex(ev[ei][0]), emsg = Hex(ev[ei][1]), esig = Hex(ev[ei][2]);
                c.Ok("RFC 8032 test " + (ei + 1) + ": the signature verifies", Ed25519.Verify(epk, emsg, esig));
                byte[] bad = (byte[])esig.Clone(); bad[10] ^= 1;
                c.Ok("RFC 8032 test " + (ei + 1) + ": a changed signature is refused", !Ed25519.Verify(epk, emsg, bad));
                byte[] msg2 = new byte[emsg.Length + 1]; Array.Copy(emsg, msg2, emsg.Length); msg2[emsg.Length] = 1;
                c.Ok("RFC 8032 test " + (ei + 1) + ": a changed message is refused", !Ed25519.Verify(epk, msg2, esig));
            }
            c.Ok("a wrong key is refused", !Ed25519.Verify(Hex(ev[1][0]), Hex(ev[0][1]), Hex(ev[0][2])));

            c.Section("E2EE primitives");

            // RFC 7748 section 5.2, first vector, and section 6.1 (Diffie-Hellman).
            c.Eq("x25519 rfc7748 5.2",
                H(X25519.ScalarMult(FromHex("a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4"),
                    FromHex("e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c"))),
                "c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552");
            byte[] alice = FromHex("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
            byte[] bob = FromHex("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
            c.Eq("x25519 alice public", H(X25519.PublicKey(alice)), "8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a");
            c.Eq("x25519 bob public", H(X25519.PublicKey(bob)), "de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f");
            c.Eq("x25519 shared",
                H(X25519.SharedSecret(alice, X25519.PublicKey(bob))),
                "4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742");
            // Vectors from @noble/curves, the library the web client uses.
            byte[] sk1 = Seq(32, 1), sk2 = Seq(32, 100);
            c.Eq("x25519 noble pk1", H(X25519.PublicKey(sk1)), "07a37cbc142093c8b755dc1b10e86cb426374ad16aa853ed0bdfc0b2b86d1c7c");
            c.Eq("x25519 noble shared", H(X25519.SharedSecret(sk1, X25519.PublicKey(sk2))),
                "148ec3d260615114e3d25c79551b7809f4716199beb8b04dd775cf146ca7ef3e");

            // RFC 8439 2.5.2 Poly1305 and 2.8.2 ChaCha20-Poly1305.
            c.Eq("poly1305 rfc8439",
                H(XChaCha.Poly1305(FromHex("85d6be7857556d337f4452fe42d506a80103808afb0db2fd4abff6af4149f51b"),
                    Encoding.ASCII.GetBytes("Cryptographic Forum Research Group"))),
                "a8061dc1305136c6c22b8baf0c0127a9");
            byte[] aeadKey = Seq(32, 0x80);
            byte[] aeadNonce = FromHex("070000004041424344454647");
            byte[] aad = FromHex("50515253c0c1c2c3c4c5c6c7");
            byte[] pt = Encoding.ASCII.GetBytes("Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it.");
            byte[] sealedData = XChaCha.AeadSeal(aeadKey, aeadNonce, aad, pt);
            string sealedHex = H(sealedData);
            c.Ok("chacha20-poly1305 rfc8439 ciphertext", sealedHex.StartsWith("d31a8d34648e60db7b86afbc53ef7ec2"));
            c.Ok("chacha20-poly1305 rfc8439 tag", sealedHex.EndsWith("1ae10b594f09e26a7e902ecbd0600691"));
            byte[] opened = XChaCha.AeadOpen(aeadKey, aeadNonce, aad, sealedData);
            c.Ok("chacha20-poly1305 opens", opened != null && Encoding.ASCII.GetString(opened) == Encoding.ASCII.GetString(pt));
            sealedData[5] ^= 1;
            c.Ok("chacha20-poly1305 rejects tampering", XChaCha.AeadOpen(aeadKey, aeadNonce, aad, sealedData) == null);

            // XChaCha20-Poly1305 and HKDF against @noble.
            byte[] key = Seq(32, 9);
            byte[] nonce = Seq(24, 50);
            string msg = "hello hearth, this is a longer message to cross a block boundary 0123456789 0123456789 0123456789";
            c.Eq("xchacha20-poly1305 noble", H(XChaCha.Seal(key, nonce, Encoding.UTF8.GetBytes(msg))),
                "ea965d74f4d5fd5b63b7db656cb806c12dc479b86d61bc7039f0f03a3c9abb0cf1da797b57dfe2a94e2974b7e0ce90943f0fc5f032891594ad62b25d7170da68b5b26a29041493cc88406cb21f7f163bbedc67161fbc4f327e43de5da7afd141fde4aeecbe64ecb2bbd728ef1b56763cba");
            c.Eq("xchacha20-poly1305 empty", H(XChaCha.Seal(key, nonce, new byte[0])), "6e14ae18e541c6860164b179dfbc151a");
            c.Eq("hkdf-sha256 noble", H(E2eeCodec.Hkdf32(Seq(32, 7), E2eeCodec.AppSalt, Encoding.UTF8.GetBytes("hearth:chat:room1"))),
                "aae15ad47fb48689ceda91c77681338fcb73ed8f5063d1d0d668121a4f897124");
            // RFC 5869 test case 1 (HKDF-SHA256, first 32 of the 42 bytes).
            c.Eq("hkdf rfc5869 case 1",
                H(E2eeCodec.Hkdf32(FromHex("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b"), FromHex("000102030405060708090a0b0c"),
                    FromHex("f0f1f2f3f4f5f6f7f8f9"))),
                "3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf");

            // Wrap and unwrap round trip, wrong key, message round trip, tamper.
            byte[] theta = E2eeCodec.RandomBytes(32);
            string eph, n, ct;
            E2eeCodec.WrapGroupKey(X25519.PublicKey(sk1), theta, out eph, out n, out ct);
            byte[] back = E2eeCodec.UnwrapGroupKey(sk1, eph, n, ct);
            c.Ok("wrap/unwrap round trip", back != null && H(back) == H(theta));
            c.Ok("unwrap with the wrong key fails", E2eeCodec.UnwrapGroupKey(sk2, eph, n, ct) == null);
            byte[] rk = E2eeCodec.RoomKey(theta, "room-x", "chat");
            string kid = E2eeCodec.GroupKeyId(theta);
            string enc = E2eeCodec.EncryptV2(rk, kid, "grüße ☺");
            c.Ok("enc:v2 format", enc.StartsWith("enc:v2:" + kid + ":") && enc.Split(':').Length == 5);
            c.Eq("enc:v2 round trip", E2eeCodec.DecryptWithKey(rk, enc), "grüße ☺");
            c.Ok("enc:v2 other room fails", E2eeCodec.DecryptWithKey(E2eeCodec.RoomKey(theta, "room-y", "chat"), enc) == null);

            string env;
            byte[] fileCt = E2eeCodec.SealFile(E2eeCodec.RoomKey(theta, "room-x", "file"), kid, Seq(1000, 3), "image/png", 2, out env);
            E2eeCodec.Envelope parsed = E2eeCodec.DecodeEnvelope(env);
            c.Ok("file envelope round trip", parsed != null && parsed.V == 2 && parsed.Kid == kid && parsed.Mime == "image/png");
            byte[] fileBack = XChaCha.Open(E2eeCodec.RoomKey(theta, "room-x", "file"), parsed.Nonce, fileCt);
            c.Ok("file bytes round trip", fileBack != null && H(fileBack) == H(Seq(1000, 3)));

            // Argon2id (RFC 9106 construction) against @noble/hashes.
            Stopwatch sw = Stopwatch.StartNew();
            c.Eq("argon2id t=2 m=64", H(Argon2.Argon2id(Encoding.UTF8.GetBytes("password"), E2eeCodec.AppSalt, 2, 64, 1, 32)),
                "f9efdc1a013acdaad0a54aad20f39c6cf1eddcafa9d24cb086b75c30f0e2aa97");
            c.Eq("argon2id t=3 m=1024", H(Argon2.Argon2id(Encoding.UTF8.GetBytes("correct horse"), E2eeCodec.AppSalt, 3, 1024, 1, 32)),
                "11059dec1ce89f78f93a9c459892f54c0d22527225ebd3a7d2538f716caf8e53");
            if (includeSlow)
            {
                sw = Stopwatch.StartNew();
                string real = H(Argon2.Argon2id(Encoding.UTF8.GetBytes("hunter2 passphrase"), E2eeCodec.AppSalt, 3, 65536, 1, 32));
                c.Eq("argon2id t=3 m=64MiB (the real v1 cost, " + sw.ElapsedMilliseconds + " ms)", real,
                    "d2b80bbb64ad30441f3e9136aafc0c5979ee0de08fdea68323f3040e95fcfe56");
            }
        }
    }
}
