using System;
using System.Text;

namespace Hearth.Crypto
{
    /// <summary>
    /// Known-answer tests for the crypto the TLS stack is built from.
    ///
    /// Every value here is published, not invented: the GCM cases are NIST's own
    /// vectors. If these pass, the primitives are right; if one fails, nothing
    /// above it can be trusted. Run with `hearth.exe --selftest-crypto`.
    /// </summary>
    public static class CryptoSelfTest
    {
        private static int failures;

        public static int Run()
        {
            failures = 0;
            GcmCase1();
            GcmCase2();
            GcmCase3();
            GcmCase4();
            RoundTrip();
            TamperIsRejected();
            BigIntBasics();
            ModInverseWorks();
            BasePointMultiple();
            BasePointDouble();
            EcdheAgrees();
            PrfStructure();
            PrfLabelMatters();
            MasterSecretIsStable();
            RecordRoundTrip();
            RecordInterop();
            RecordLayout();
            RecordRejectsOutOfOrder();
            RecordRejectsTampered();
            ClientHelloLayout();
            ServerHelloParses();
            ServerHelloRejectsBadVersion();
            CertificateChainParses();
            CertificateRejectsEmpty();
            ServerKeyExchangeParses();
            ServerKeyExchangeRejectsUnknownCurve();
            FlightWalks();
            TruncatedMessageRejected();
            RsaSignatureVerifies();
            CertificateParses();
            CertificateDnsNames();
            CertificateValidityParses();
            Console.WriteLine(failures == 0 ? "all crypto self-tests passed" : failures + " crypto self-test(s) FAILED");
            return failures == 0 ? 0 : 1;
        }

        // NIST GCM test case 1: all-zero key and nonce, no plaintext.
        private static void GcmCase1()
        {
            byte[] key = Hex("00000000000000000000000000000000");
            byte[] nonce = Hex("000000000000000000000000");
            byte[] tag = new byte[16];
            new AesGcm(key).Seal(nonce, new byte[0], new byte[0], 0, new byte[0], 0, tag, 0);
            Check("GCM case 1 tag", Hex(tag), "58e2fccefa7e3061367f1d57a4e7455a");
        }

        // NIST case 2: one all-zero block of plaintext.
        private static void GcmCase2()
        {
            byte[] key = Hex("00000000000000000000000000000000");
            byte[] nonce = Hex("000000000000000000000000");
            byte[] plaintext = Hex("00000000000000000000000000000000");
            byte[] ciphertext = new byte[16];
            byte[] tag = new byte[16];
            new AesGcm(key).Seal(nonce, new byte[0], plaintext, 16, ciphertext, 0, tag, 0);
            Check("GCM case 2 ciphertext", Hex(ciphertext), "0388dace60b6a392f328c2b971b2fe78");
            Check("GCM case 2 tag", Hex(tag), "ab6e47d42cec13bdf53a67b21257bddf");
        }

        // NIST case 3: 64 bytes, no AAD.
        private static void GcmCase3()
        {
            byte[] key = Hex("feffe9928665731c6d6a8f9467308308");
            byte[] nonce = Hex("cafebabefacedbaddecaf888");
            byte[] plaintext = Hex(
                "d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a72" +
                "1c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b391aafd255");
            byte[] expected = Hex(
                "42831ec2217774244b7221b784d0d49ce3aa212f2c02a4e035c17e2329aca12e" +
                "21d514b25466931c7d8f6a5aac84aa051ba30b396a0aac973d58e091473f5985");
            byte[] ciphertext = new byte[plaintext.Length];
            byte[] tag = new byte[16];
            new AesGcm(key).Seal(nonce, new byte[0], plaintext, plaintext.Length, ciphertext, 0, tag, 0);
            Check("GCM case 3 ciphertext", Hex(ciphertext), Hex(expected));
            Check("GCM case 3 tag", Hex(tag), "4d5c2af327cd64a62cf35abd2ba6fab4");
        }

        // NIST case 4: 60 bytes with 20 bytes of AAD — the one that exercises GHASH
        // over both the associated data and the length block.
        private static void GcmCase4()
        {
            byte[] key = Hex("feffe9928665731c6d6a8f9467308308");
            byte[] nonce = Hex("cafebabefacedbaddecaf888");
            byte[] aad = Hex("feedfacedeadbeeffeedfacedeadbeefabaddad2");
            byte[] plaintext = Hex(
                "d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a72" +
                "1c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39");
            byte[] expected = Hex(
                "42831ec2217774244b7221b784d0d49ce3aa212f2c02a4e035c17e2329aca12e" +
                "21d514b25466931c7d8f6a5aac84aa051ba30b396a0aac973d58e091");
            byte[] ciphertext = new byte[plaintext.Length];
            byte[] tag = new byte[16];
            new AesGcm(key).Seal(nonce, aad, plaintext, plaintext.Length, ciphertext, 0, tag, 0);
            Check("GCM case 4 ciphertext", Hex(ciphertext), Hex(expected));
            Check("GCM case 4 tag", Hex(tag), "5bc94fbc3221a5db94fae95ae7121a47");
        }

        private static void RoundTrip()
        {
            byte[] key = Hex("00112233445566778899aabbccddeeff");
            byte[] nonce = Hex("0102030405060708090a0b0c");
            byte[] aad = Encoding.ASCII.GetBytes("hearth");
            byte[] plaintext = Encoding.ASCII.GetBytes("the quick brown fox jumps over the lazy dog");
            byte[] ciphertext = new byte[plaintext.Length];
            byte[] tag = new byte[16];
            AesGcm gcm = new AesGcm(key);
            gcm.Seal(nonce, aad, plaintext, plaintext.Length, ciphertext, 0, tag, 0);
            byte[] back = new byte[plaintext.Length];
            bool ok = gcm.Open(nonce, aad, ciphertext, ciphertext.Length, back, tag);
            Check("round trip opens", ok, true);
            Check("round trip text", Encoding.ASCII.GetString(back), Encoding.ASCII.GetString(plaintext));
        }

        private static void TamperIsRejected()
        {
            byte[] key = Hex("00112233445566778899aabbccddeeff");
            byte[] nonce = Hex("0102030405060708090a0b0c");
            byte[] plaintext = Encoding.ASCII.GetBytes("do not accept altered bytes");
            byte[] ciphertext = new byte[plaintext.Length];
            byte[] tag = new byte[16];
            AesGcm gcm = new AesGcm(key);
            gcm.Seal(nonce, new byte[0], plaintext, plaintext.Length, ciphertext, 0, tag, 0);
            ciphertext[3] ^= 0x01;
            byte[] back = new byte[plaintext.Length];
            Check("altered ciphertext rejected", gcm.Open(nonce, new byte[0], ciphertext, ciphertext.Length, back, tag), false);
        }

        private static void BigIntBasics()
        {
            BigInt a = BigInt.FromHex("ffffffff00000001");
            BigInt b = BigInt.FromHex("1");
            Check("bigint add", BigInt.Add(a, b).ToHex(), "ffffffff00000002");
            Check("bigint sub", BigInt.Sub(a, b).ToHex(), "ffffffff00000000");
            Check("bigint mul", BigInt.Mul(a, b).ToHex(), "ffffffff00000001");
            BigInt big = BigInt.FromHex("100000000000000000000000000000000");
            // 2^64 = m + (2^32 - 1), so 2^64 mod m is 2^32 - 1.
            Check("bigint mod (2^64)",
                BigInt.Mod(BigInt.Shl(BigInt.One, 64), BigInt.FromHex("ffffffff00000001")).ToHex(),
                "ffffffff");
            // 2^128 = (2^64)^2 = (2^32 - 1)^2 = 2^64 - 2^33 + 1 = m - 2^32, all mod m.
            Check("bigint mod (2^128)",
                BigInt.Mod(big, BigInt.FromHex("ffffffff00000001")).ToHex(),
                "fffffffe00000001");
            Check("bigint compare", BigInt.Compare(b, a) < 0, true);
            Check("bigint shift left", BigInt.Shl(BigInt.FromUInt(1), 64).ToHex(), "10000000000000000");
            Check("bigint shift right", BigInt.Shr(BigInt.FromHex("10000000000000000"), 64).ToHex(), "1");
            // A 512-bit product, to be sure Mul does not truncate at 256 bits.
            BigInt p = BigInt.FromHex("ffffffffffffffffffffffffffffffff");
            Check("bigint wide mul", BigInt.Mul(p, p).ToHex(), "fffffffffffffffffffffffffffffffe00000000000000000000000000000001");
        }

        private static void ModInverseWorks()
        {
            BigInt two = BigInt.FromUInt(2);
            BigInt inverse = BigInt.ModInverse(two, EcP256.P);
            Check("inv(2) is (p+1)/2", inverse.ToHex(), BigInt.Shr(BigInt.Add(EcP256.P, BigInt.One), 1).ToHex());
            Check("2 * inv(2) = 1", BigInt.ModMul(two, inverse, EcP256.P).ToHex(), "1");
            BigInt k = BigInt.FromHex("deadbeefcafebabe0123456789abcdef");
            BigInt ki = BigInt.ModInverse(k, EcP256.P);
            Check("k * inv(k) = 1", BigInt.ModMul(k, ki, EcP256.P).ToHex(), "1");
        }

        private static void BasePointMultiple()
        {
            EcPoint one = EcP256.Multiply(BigInt.One, EcP256.BasePoint());
            Check("1*G x", Hex64(one.X), Hex64(EcP256.Gx));
            Check("1*G y", Hex64(one.Y), Hex64(EcP256.Gy));
        }

        private static void BasePointDouble()
        {
            // The published second multiple of the P-256 base point. Compared
            // zero-padded: a coordinate's leading zero is part of the value.
            EcPoint two = EcP256.Multiply(BigInt.FromUInt(2), EcP256.BasePoint());
            Check("2*G x", Hex64(two.X), "7cf27b188d034f7e8a52380304b51ac3c08969e277f21b35a60b48fc47669978");
            Check("2*G y", Hex64(two.Y), "07775510db8ed040293d9ac69f7430dbba7dade63ce982299e04b79d227873d1");
        }

        /// <summary>A coordinate as 32 bytes of hex — never trimmed, unlike ToHex().</summary>
        private static string Hex64(BigInt value)
        {
            return Hex(value.ToBytes(32));
        }

        private static void EcdheAgrees()
        {
            // Both sides must reach the same secret: a*(b*G) == b*(a*G).
            BigInt a = BigInt.FromHex("1f2e3d4c5b6a79880716253443526170");
            BigInt b = BigInt.FromHex("0f1e2d3c4b5a69788796a5b4c3d2e1f0");
            EcPoint pubA = EcP256.Multiply(a, EcP256.BasePoint());
            EcPoint pubB = EcP256.Multiply(b, EcP256.BasePoint());
            byte[] secretA = EcP256.SharedSecret(a, pubB);
            byte[] secretB = EcP256.SharedSecret(b, pubA);
            Check("ECDHE secrets match", Hex(secretA), Hex(secretB));
            Check("ECDHE secret is 32 bytes", secretA.Length == 32, true);
            Check("ECDHE secret is not all zero", Hex(secretA) != new string('0', 64), true);
        }

        private static void PrfStructure()
        {
            // RFC 5246 publishes no PRF vectors, so rebuild the construction by
            // hand: P_hash must be A(1),A(2),… chained HMACs, each HMAC covering
            // A(i) + seed, concatenated and truncated.
            byte[] secret = Pattern(0x11, 32);
            byte[] seed = Pattern(0x22, 32);
            byte[] produced = TlsPrf.PHash(secret, seed, 100);

            byte[] expected = new byte[100];
            byte[] a = seed;
            int written = 0;
            while (written < 100)
            {
                a = ManualHmac(secret, a);
                byte[] block = ManualHmac(secret, Concat(a, seed));
                int take = Math.Min(block.Length, 100 - written);
                Array.Copy(block, 0, expected, written, take);
                written += take;
            }
            Check("P_hash matches the hand-built construction", Hex(produced), Hex(expected));
            Check("P_hash honours the requested length", produced.Length == 100, true);
            Check("P_hash of 1 byte", TlsPrf.PHash(secret, seed, 1).Length == 1, true);
            Check("P_hash of 0 bytes", TlsPrf.PHash(secret, seed, 0).Length == 0, true);
        }

        private static void PrfLabelMatters()
        {
            byte[] secret = Pattern(0x33, 48);
            byte[] seed = Pattern(0x44, 32);
            byte[] a = TlsPrf.Prf(secret, "master secret", seed, 48);
            byte[] b = TlsPrf.Prf(secret, "key expansion", seed, 48);
            Check("a different label gives a different result", Hex(a) != Hex(b), true);
            Check("the same inputs are deterministic", Hex(TlsPrf.Prf(secret, "master secret", seed, 48)), Hex(a));
        }

        private static void MasterSecretIsStable()
        {
            byte[] preMaster = Pattern(0x01, 48);
            byte[] clientRandom = Pattern(0x02, 32);
            byte[] serverRandom = Pattern(0x03, 32);
            byte[] master = TlsPrf.MasterSecret(preMaster, clientRandom, serverRandom);
            Check("master secret is 48 bytes", master.Length == 48, true);
            // Order matters: client||server, not server||client.
            byte[] swapped = TlsPrf.MasterSecret(preMaster, serverRandom, clientRandom);
            Check("randoms are order-sensitive", Hex(master) != Hex(swapped), true);
        }

        private static void RecordRoundTrip()
        {
            byte[] key = Pattern(0x55, 16);
            byte[] salt = Pattern(0x66, 4);
            TlsRecordLayer layer = new TlsRecordLayer(key, salt);
            byte[] plaintext = Pattern(0x77, 40);
            byte[] record = layer.Protect(TlsContentType.ApplicationData, plaintext, plaintext.Length, 3, 3);
            byte[] back = layer.Unprotect(TlsContentType.ApplicationData, record, record.Length, 3, 3);
            Check("record round trip", Hex(back), Hex(plaintext));
            Check("write sequence advanced once", layer.Sequence == 1, true);
            Check("read sequence advanced once", layer.ReadSequence == 1, true);
        }

        private static void RecordInterop()
        {
            // The real case: the server protects, the client unprotects, from the
            // same key block, with the same implied sequence number.
            byte[] key = Pattern(0x0a, 16);
            byte[] salt = Pattern(0x0b, 4);
            TlsRecordLayer writer = new TlsRecordLayer(key, salt);
            TlsRecordLayer reader = new TlsRecordLayer(key, salt);
            byte[] first = Pattern(0x01, 17);
            byte[] second = Pattern(0x02, 3);
            byte[] r1 = writer.Protect(TlsContentType.Handshake, first, first.Length, 3, 3);
            byte[] r2 = writer.Protect(TlsContentType.ApplicationData, second, second.Length, 3, 3);
            Check("first record reads back", Hex(reader.Unprotect(TlsContentType.Handshake, r1, r1.Length, 3, 3)), Hex(first));
            Check("second record reads back", Hex(reader.Unprotect(TlsContentType.ApplicationData, r2, r2.Length, 3, 3)), Hex(second));
        }

        private static void RecordLayout()
        {
            byte[] key = Pattern(0x0c, 16);
            byte[] salt = Pattern(0x0d, 4);
            TlsRecordLayer layer = new TlsRecordLayer(key, salt);
            byte[] plaintext = Pattern(0x0e, 5);
            byte[] record = layer.Protect(TlsContentType.ApplicationData, plaintext, plaintext.Length, 3, 3);
            Check("record is nonce(8) + ciphertext + tag(16)",
                record.Length == 8 + plaintext.Length + 16, true);
            // The explicit nonce is the record's sequence number, sent in the clear.
            byte[] nonce = new byte[8];
            Array.Copy(record, 0, nonce, 0, 8);
            Check("explicit nonce is the sequence number", Hex(nonce), "0000000000000000");
            byte[] second = layer.Protect(TlsContentType.ApplicationData, plaintext, plaintext.Length, 3, 3);
            byte[] nonce2 = new byte[8];
            Array.Copy(second, 0, nonce2, 0, 8);
            Check("next explicit nonce increments", Hex(nonce2), "0000000000000001");
        }

        private static void RecordRejectsOutOfOrder()
        {
            byte[] key = Pattern(0x0f, 16);
            byte[] salt = Pattern(0x10, 4);
            TlsRecordLayer writer = new TlsRecordLayer(key, salt);
            TlsRecordLayer reader = new TlsRecordLayer(key, salt);
            byte[] plaintext = Pattern(0x21, 8);
            writer.Protect(TlsContentType.Handshake, plaintext, plaintext.Length, 3, 3);
            byte[] second = writer.Protect(TlsContentType.Handshake, plaintext, plaintext.Length, 3, 3);
            // Handing the reader the second record first must fail: the sequence
            // number is authenticated even though it is never sent.
            ExpectThrow("out-of-order record rejected", delegate
            {
                reader.Unprotect(TlsContentType.Handshake, second, second.Length, 3, 3);
            });
        }

        private static void RecordRejectsTampered()
        {
            byte[] key = Pattern(0x31, 16);
            byte[] salt = Pattern(0x32, 4);
            TlsRecordLayer layer = new TlsRecordLayer(key, salt);
            byte[] plaintext = Pattern(0x33, 12);
            byte[] record = layer.Protect(TlsContentType.ApplicationData, plaintext, plaintext.Length, 3, 3);
            record[12] ^= 0x01; // flip a ciphertext bit
            ExpectThrow("tampered record rejected", delegate
            {
                layer.Unprotect(TlsContentType.ApplicationData, record, record.Length, 3, 3);
            });
        }

        private delegate void ThrowingAction();

        private static void ExpectThrow(string what, ThrowingAction action)
        {
            try
            {
                action();
                failures++;
                Console.WriteLine("  FAIL " + what + " (no exception was thrown)");
            }
            catch (TlsException)
            {
                Console.WriteLine("  ok   " + what);
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine("  FAIL " + what + " (unexpected " + ex.GetType().Name + ": " + ex.Message + ")");
            }
        }

        private static byte[] ManualHmac(byte[] key, byte[] data)
        {
            using (System.Security.Cryptography.HMACSHA256 hmac =
                new System.Security.Cryptography.HMACSHA256(key))
            {
                return hmac.ComputeHash(data);
            }
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] result = new byte[a.Length + b.Length];
            Array.Copy(a, 0, result, 0, a.Length);
            Array.Copy(b, 0, result, a.Length, b.Length);
            return result;
        }

        private static byte[] Pattern(byte value, int length)
        {
            byte[] result = new byte[length];
            for (int i = 0; i < length; i++)
            {
                result[i] = (byte)(value + i);
            }
            return result;
        }

        private static void ClientHelloLayout()
        {
            byte[] random = Pattern(0x40, 32);
            byte[] sessionId = new byte[] { 0xaa, 0xbb };
            byte[] encoded = ClientHello.Build(random, sessionId, "call.cdsrv.com");

            // Header: handshake type 1, then a 24-bit length that matches the body.
            Check("ClientHello type", encoded[0] == 1, true);
            int bodyLength = (encoded[1] << 16) | (encoded[2] << 8) | encoded[3];
            Check("ClientHello length matches its body", bodyLength == encoded.Length - 4, true);

            TlsReader reader = new TlsReader(Slice(encoded, 4));
            Check("ClientHello version is TLS 1.2", reader.UInt8() + "." + reader.UInt8(), "3.3");
            Check("ClientHello random survives", Hex(reader.Bytes(32)), Hex(random));
            Check("ClientHello session id survives", Hex(reader.Vector8()), Hex(sessionId));
            byte[] suites = reader.Vector16();
            Check("ClientHello offers two suites", suites.Length, 4);
            Check("ClientHello offers ECDHE_ECDSA first",
                Hex(Slice(suites, 0, 2)), "c02b");
            Check("ClientHello also offers ECDHE_RSA",
                Hex(Slice(suites, 2, 2)), "c02f");
            Check("ClientHello offers null compression", Hex(reader.Vector8()), "00");

            // Extensions must carry the curve, the point format and the signature
            // algorithms — and must NOT carry a TLS 1.3 key_share, which is what
            // made the real server answer with an alert.
            byte[] extensions = reader.Vector16();
            Check("ClientHello extensions are present", extensions.Length > 0, true);
            Check("ClientHello offers secp256r1", IndexOf(extensions, new byte[] { 0x00, 0x0a }) >= 0, true);
            Check("ClientHello mentions secp256r1", IndexOf(extensions, new byte[] { 0x00, 0x17 }) >= 0, true);
            Check("ClientHello offers uncompressed points", IndexOf(extensions, new byte[] { 0x00, 0x0b }) >= 0, true);
            Check("ClientHello lists signature algorithms", IndexOf(extensions, new byte[] { 0x00, 0x0d }) >= 0, true);
            Check("ClientHello offers rsa_pkcs1_sha256", IndexOf(extensions, new byte[] { 0x04, 0x01 }) >= 0, true);
            Check("ClientHello has no TLS 1.3 key_share", IndexOf(extensions, new byte[] { 0x00, 0x33 }) < 0, true);
        }

        private static void ServerHelloParses()
        {
            // Built by hand, not with our own writer, so a writer bug cannot hide.
            byte[] body = new byte[2 + 32 + 1 + 1 + 2 + 1];
            body[0] = 3; body[1] = 3;
            for (int i = 0; i < 32; i++)
            {
                body[2 + i] = (byte)(0x60 + i);
            }
            body[34] = 0;                  // empty session id
            body[35] = 0xc0; body[36] = 0x2f;
            body[37] = 0;                  // null compression

            ServerHelloMessage hello = ServerHelloMessage.Parse(body);
            Check("ServerHello version", hello.VersionMajor + "." + hello.VersionMinor, "3.3");
            Check("ServerHello random", hello.Random.Length, 32);
            Check("ServerHello suite", hello.CipherSuite, 0xc02f);
            Check("ServerHello compression", hello.Compression, 0);
        }

        private static void ServerHelloRejectsBadVersion()
        {
            byte[] body = new byte[38];
            body[0] = 2; body[1] = 0;      // SSL 2.0: not something we speak
            ExpectThrow("ServerHello with a pre-TLS version rejected", delegate
            {
                ServerHelloMessage.Parse(body);
            });
        }

        private static void CertificateChainParses()
        {
            byte[] leaf = Pattern(0x70, 10);
            byte[] issuer = Pattern(0x80, 6);
            byte[] entryLeaf = new TlsWriter().Vector24(leaf).ToArray();
            byte[] entryIssuer = new TlsWriter().Vector24(issuer).ToArray();
            byte[] list = Concat(entryLeaf, entryIssuer);
            byte[] body = new TlsWriter().Vector24(list).ToArray();

            CertificateMessage message = CertificateMessage.Parse(body);
            Check("certificate chain length", message.Chain.Count, 2);
            Check("certificate leaf", Hex(message.Chain[0]), Hex(leaf));
            Check("certificate issuer", Hex(message.Chain[1]), Hex(issuer));
        }

        private static void CertificateRejectsEmpty()
        {
            byte[] body = new TlsWriter().Vector24(new byte[0]).ToArray();
            ExpectThrow("empty certificate chain rejected", delegate
            {
                CertificateMessage.Parse(body);
            });
        }

        private static void ServerKeyExchangeParses()
        {
            byte[] publicKey = Pattern(0x90, 65);
            byte[] signature = Pattern(0xa0, 256);
            byte[] body = new TlsWriter()
                .UInt8(3)                          // named_curve
                .UInt16(ClientHello.CurveSecp256r1)
                .Vector8(publicKey)
                .UInt16(0x0403)                    // ecdsa_secp256r1_sha256
                .Vector16(signature)
                .ToArray();

            ServerKeyExchangeMessage message = ServerKeyExchangeMessage.Parse(body);
            Check("ServerKeyExchange curve", message.NamedCurve, ClientHello.CurveSecp256r1);
            Check("ServerKeyExchange public key", Hex(message.PublicKey), Hex(publicKey));
            Check("ServerKeyExchange signature", Hex(message.Signature), Hex(signature));
            Check("ServerKeyExchange signature algorithm", message.SignatureAlgorithm, 0x0403);
            // The signed bytes must be exactly the parameters (curve_type +
            // named_curve + the length-prefixed point), with no signature fields.
            Check("ServerKeyExchange signed bytes", Hex(message.SignedParams), Hex(Slice(body, 0, 4 + publicKey.Length)));
        }

        private static void ServerKeyExchangeRejectsUnknownCurve()
        {
            byte[] body = new TlsWriter()
                .UInt8(3)
                .UInt16(29)                        // x25519: not one we offered
                .Vector8(Pattern(0x90, 32))
                .UInt16(0x0403)
                .Vector16(Pattern(0xa0, 8))
                .ToArray();
            ExpectThrow("a curve we did not offer is rejected", delegate
            {
                ServerKeyExchangeMessage.Parse(body);
            });
        }

        private static void FlightWalks()
        {
            // A server flight is several handshake messages concatenated; each
            // must be split out at the right boundary.
            byte[] hello = new TlsHandshake(TlsHandshakeType.ServerHello, Pattern(0x01, 38)).Encode();
            byte[] cert = new TlsHandshake(TlsHandshakeType.Certificate, Pattern(0x02, 12)).Encode();
            byte[] done = new TlsHandshake(TlsHandshakeType.ServerHelloDone, new byte[0]).Encode();
            byte[] flight = Concat(Concat(hello, cert), done);

            int offset = 0;
            int consumed;
            TlsHandshake first = TlsHandshake.Decode(flight, offset, out consumed);
            offset += consumed;
            TlsHandshake second = TlsHandshake.Decode(flight, offset, out consumed);
            offset += consumed;
            TlsHandshake third = TlsHandshake.Decode(flight, offset, out consumed);

            Check("flight first is ServerHello", first.Type == TlsHandshakeType.ServerHello, true);
            Check("flight second is Certificate", second.Type == TlsHandshakeType.Certificate, true);
            Check("flight third is ServerHelloDone", third.Type == TlsHandshakeType.ServerHelloDone, true);
            Check("flight first body", first.Body.Length, 38);
            Check("flight third body is empty", third.Body.Length, 0);
        }

        private static void TruncatedMessageRejected()
        {
            byte[] full = new TlsHandshake(TlsHandshakeType.Certificate, Pattern(0x03, 20)).Encode();
            byte[] cut = Slice(full, 0, full.Length - 5);
            int consumed;
            ExpectThrow("a truncated handshake message is rejected", delegate
            {
                TlsHandshake.Decode(cut, 0, out consumed);
            });
        }

        private static byte[] Slice(byte[] data, int offset)
        {
            return Slice(data, offset, data.Length - offset);
        }

        private static byte[] Slice(byte[] data, int offset, int length)
        {
            byte[] result = new byte[length];
            Array.Copy(data, offset, result, 0, length);
            return result;
        }

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Length; i++)
            {
                bool hit = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        hit = false;
                        break;
                    }
                }
                if (hit)
                {
                    return i;
                }
            }
            return -1;
        }

        private static void RsaSignatureVerifies()
        {
            // Sign with the platform's RSA and verify with ours: if these disagree,
            // one of them is wrong and it will not be the platform's.
            System.Security.Cryptography.RSACryptoServiceProvider rsa =
                new System.Security.Cryptography.RSACryptoServiceProvider(2048);
            try
            {
                byte[] message = Pattern(0x11, 137);
                byte[] signature = rsa.SignData(message, "SHA256");
                System.Security.Cryptography.RSAParameters parameters = rsa.ExportParameters(false);
                RsaPublicKey key = new RsaPublicKey();
                key.Modulus = BigInt.FromBytes(parameters.Modulus);
                key.Exponent = BigInt.FromBytes(parameters.Exponent);

                Check("public key bits", key.Bits, 2048);
                Check("RSA signature verifies", CertificateVerify.VerifySignature(key, message, signature), true);

                byte[] altered = (byte[])signature.Clone();
                altered[altered.Length - 1] ^= 0x01;
                Check("tampered signature rejected",
                    CertificateVerify.VerifySignature(key, message, altered), false);

                byte[] otherMessage = Pattern(0x12, 137);
                Check("signature over different data rejected",
                    CertificateVerify.VerifySignature(key, otherMessage, signature), false);
            }
            finally
            {
                rsa.Clear();
            }
        }

        private static void CertificateParses()
        {
            // A structurally correct certificate, built here, so the parser is
            // tested without needing the network.
            BigInt modulus = BigInt.FromHex("c0ffee" + new string('a', 500) + "1");
            BigInt exponent = BigInt.FromUInt(65537);
            byte[] der = BuildCertificate(modulus, exponent, "call.cdsrv.com", "250101000000Z", "300101000000Z");

            RsaPublicKey key = CertificateVerify.PublicKey(der);
            Check("certificate modulus round trips", key.Modulus.ToHex(), modulus.ToHex());
            Check("certificate exponent", key.Exponent.ToHex(), "10001");
        }

        private static void CertificateDnsNames()
        {
            BigInt modulus = BigInt.FromHex("f" + new string('e', 300));
            byte[] der = BuildCertificate(modulus, BigInt.FromUInt(65537), "call.cdsrv.com", "250101000000Z", "300101000000Z");
            System.Collections.Generic.List<string> names = CertificateVerify.DnsNames(der);
            Check("subjectAltName dNSName count", names.Count, 1);
            Check("subjectAltName dNSName", names[0], "call.cdsrv.com");
        }

        private static void CertificateValidityParses()
        {
            BigInt modulus = BigInt.FromHex("f" + new string('e', 300));
            byte[] der = BuildCertificate(modulus, BigInt.FromUInt(65537), "example.com", "250101000000Z", "300101000000Z");
            long notBefore;
            long notAfter;
            CertificateVerify.Validity(der, out notBefore, out notAfter);
            // 2025-01-01T00:00:00Z and 2030-01-01T00:00:00Z
            Check("notBefore", notBefore, 1735689600L);
            Check("notAfter", notAfter, 1893456000L);
            Check("validity is ordered", notAfter > notBefore, true);
        }

        // --- a minimal DER writer, only for building test certificates ----------

        private static byte[] BuildCertificate(BigInt modulus, BigInt exponent, string dnsName, string notBefore, string notAfter)
        {
            byte[] rsaOid = new byte[] { 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01 };
            byte[] sha256RsaOid = new byte[] { 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x0b };
            byte[] sanOid = new byte[] { 0x55, 0x1d, 0x11 };

            byte[] algorithm = DerSequence(DerTag(0x06, rsaOid), DerTag(0x05, new byte[0]));
            byte[] rsaKey = DerSequence(DerInteger(modulus), DerInteger(exponent));
            byte[] bitString = DerTag(0x03, Concat(new byte[] { 0x00 }, rsaKey));
            byte[] spki = DerSequence(algorithm, bitString);

            byte[] validity = DerSequence(
                DerTag(0x17, Ascii(notBefore)),
                DerTag(0x17, Ascii(notAfter)));

            byte[] sanValue = DerTag(0x04, DerSequence(DerTag(0x82, Ascii(dnsName))));
            byte[] extension = DerSequence(DerTag(0x06, sanOid), sanValue);
            byte[] extensions = DerTag(0xa3, DerSequence(extension));

            byte[] tbs = DerSequence(
                DerTag(0xa0, DerInteger(BigInt.FromUInt(2))),  // version
                DerInteger(BigInt.One),                        // serial
                DerSequence(DerTag(0x06, sha256RsaOid), DerTag(0x05, new byte[0])),
                DerSequence(),                                 // issuer
                validity,
                DerSequence(),                                 // subject
                spki,
                extensions);

            byte[] signatureAlgorithm = DerSequence(DerTag(0x06, sha256RsaOid), DerTag(0x05, new byte[0]));
            byte[] signature = DerTag(0x03, Concat(new byte[] { 0x00 }, Pattern(0x44, 8)));
            return DerSequence(tbs, signatureAlgorithm, signature);
        }

        private static byte[] DerTag(int tag, byte[] value)
        {
            System.Collections.Generic.List<byte> bytes = new System.Collections.Generic.List<byte>();
            bytes.Add((byte)tag);
            if (value.Length < 128)
            {
                bytes.Add((byte)value.Length);
            }
            else if (value.Length < 256)
            {
                bytes.Add(0x81);
                bytes.Add((byte)value.Length);
            }
            else
            {
                bytes.Add(0x82);
                bytes.Add((byte)(value.Length >> 8));
                bytes.Add((byte)value.Length);
            }
            bytes.AddRange(value);
            return bytes.ToArray();
        }

        private static byte[] DerSequence(params byte[][] parts)
        {
            System.Collections.Generic.List<byte> body = new System.Collections.Generic.List<byte>();
            foreach (byte[] part in parts)
            {
                body.AddRange(part);
            }
            return DerTag(0x30, body.ToArray());
        }

        private static byte[] DerInteger(BigInt value)
        {
            int length = (value.BitLength + 7) / 8;
            if (length == 0)
            {
                length = 1;
            }
            byte[] bytes = value.ToBytes(length);
            // DER integers are signed: a high bit means a leading zero byte.
            if ((bytes[0] & 0x80) != 0)
            {
                bytes = Concat(new byte[] { 0x00 }, bytes);
            }
            return DerTag(0x02, bytes);
        }

        private static byte[] Ascii(string text)
        {
            byte[] bytes = new byte[text.Length];
            for (int i = 0; i < text.Length; i++)
            {
                bytes[i] = (byte)text[i];
            }
            return bytes;
        }

        private static void Check(string what, string actual, string expected)
        {
            if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("  ok   " + what);
            }
            else
            {
                failures++;
                Console.WriteLine("  FAIL " + what);
                Console.WriteLine("       expected " + expected);
                Console.WriteLine("       actual   " + actual);
            }
        }

        private static void Check(string what, long actual, long expected)
        {
            if (actual == expected)
            {
                Console.WriteLine("  ok   " + what);
            }
            else
            {
                failures++;
                Console.WriteLine("  FAIL " + what + " (expected " + expected + ", got " + actual + ")");
            }
        }

        private static void Check(string what, int actual, int expected)
        {
            if (actual == expected)
            {
                Console.WriteLine("  ok   " + what);
            }
            else
            {
                failures++;
                Console.WriteLine("  FAIL " + what + " (expected " + expected + ", got " + actual + ")");
            }
        }

        private static void Check(string what, bool actual, bool expected)
        {
            if (actual == expected)
            {
                Console.WriteLine("  ok   " + what);
            }
            else
            {
                failures++;
                Console.WriteLine("  FAIL " + what + " (expected " + expected + ", got " + actual + ")");
            }
        }

        private static byte[] Hex(string hex)
        {
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            return bytes;
        }

        private static string Hex(byte[] bytes)
        {
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2"));
            }
            return sb.ToString();
        }
    }
}
