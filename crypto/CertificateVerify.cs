using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Hearth.Crypto
{
    /// <summary>
    /// A DER reader: the tag/length/value walk that X.509 and RSA keys are made of.
    /// Only the pieces needed to read a certificate are here.
    /// </summary>
    public sealed class DerReader
    {
        private readonly byte[] data;
        private int position;

        public DerReader(byte[] data)
        {
            this.data = data;
        }

        public DerReader(byte[] data, int offset, int length)
        {
            this.data = new byte[length];
            Array.Copy(data, offset, this.data, 0, length);
        }

        public int Remaining
        {
            get { return data.Length - position; }
        }

        public int Tag
        {
            get
            {
                if (position >= data.Length)
                {
                    throw new TlsException("DER ended early");
                }
                return data[position];
            }
        }

        /// <summary>Read one tag and its value, returning the value bytes.</summary>
        public byte[] Next(out int tag)
        {
            if (position >= data.Length)
            {
                throw new TlsException("DER ended early");
            }
            tag = data[position++];
            int length = Length();
            if (position + length > data.Length)
            {
                throw new TlsException("DER length runs past the end");
            }
            byte[] value = new byte[length];
            Array.Copy(data, position, value, 0, length);
            position += length;
            return value;
        }

        /// <summary>Read a value of the expected tag, or throw.</summary>
        public byte[] Expect(int wanted)
        {
            int tag;
            byte[] value = Next(out tag);
            if (tag != wanted)
            {
                throw new TlsException("expected DER tag 0x" + wanted.ToString("x2") + " but found 0x" + tag.ToString("x2"));
            }
            return value;
        }

        public DerReader ExpectSequence()
        {
            return new DerReader(Expect(0x30));
        }

        /// <summary>Step into a constructed value of the given tag.</summary>
        public DerReader Into(int wanted)
        {
            return new DerReader(Expect(wanted));
        }

        private int Length()
        {
            if (position >= data.Length)
            {
                throw new TlsException("DER length missing");
            }
            int first = data[position++];
            if ((first & 0x80) == 0)
            {
                return first;
            }
            int count = first & 0x7f;
            if (count == 0 || count > 4)
            {
                throw new TlsException("unsupported DER length form");
            }
            int length = 0;
            for (int i = 0; i < count; i++)
            {
                if (position >= data.Length)
                {
                    throw new TlsException("DER length truncated");
                }
                length = (length << 8) | data[position++];
            }
            return length;
        }
    }

    /// <summary>An RSA public key, as it appears inside a certificate.</summary>
    public sealed class RsaPublicKey
    {
        public BigInt Modulus;
        public BigInt Exponent;

        public int Bits
        {
            get { return Modulus.BitLength; }
        }
    }

    /// <summary>An EC public key on P-256, as it appears inside a certificate.</summary>
    public sealed class EcPublicKey
    {
        public EcPoint Point;
    }

    /// <summary>
    /// Reading a certificate and checking a signature against it.
    ///
    /// .NET 2.0 can verify RSA, but this does it directly so the same code runs on
    /// the 9x tier where the certificate APIs are thin. The check is the standard
    /// one: verify the ServerKeyExchange signature with the certificate's own
    /// public key, confirm the certificate names the host we asked for, and confirm
    /// it is in date. That proves the server holds the key in the certificate it
    /// presented. Establishing that the certificate itself chains to a trusted root
    /// needs a bundled root store and is the next step.
    /// </summary>
    public static class CertificateVerify
    {
        /// <summary>The DER prefix for a SHA-256 DigestInfo (RFC 3447 §9.2).</summary>
        private static readonly byte[] Sha256DigestInfo = new byte[]
        {
            0x30, 0x31, 0x30, 0x0d, 0x06, 0x09, 0x60, 0x86, 0x48, 0x01,
            0x65, 0x03, 0x04, 0x02, 0x01, 0x05, 0x00, 0x04, 0x20,
        };

        public static byte[] Sha256(byte[] data)
        {
            using (SHA256Managed sha = new SHA256Managed())
            {
                return sha.ComputeHash(data);
            }
        }

        /// <summary>The certificate's own SHA-256 fingerprint, for pinning.</summary>
        public static string Fingerprint(byte[] certificateDer)
        {
            byte[] digest = Sha256(certificateDer);
            StringBuilder sb = new StringBuilder(digest.Length * 2);
            for (int i = 0; i < digest.Length; i++)
            {
                sb.Append(digest[i].ToString("x2"));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Step into the tbsCertificate and consume everything up to (but not
        /// including) validity. The version field is optional in DER, so it is
        /// only consumed when it is actually there.
        /// </summary>
        private static DerReader Tbs(byte[] certificateDer)
        {
            DerReader certificate = new DerReader(certificateDer);
            DerReader body = certificate.ExpectSequence();   // Certificate
            DerReader tbs = body.ExpectSequence();           // tbsCertificate
            if (tbs.Tag == 0xa0)
            {
                tbs.Expect(0xa0);                            // version [0] EXPLICIT, optional
            }
            tbs.Expect(0x02);                                // serialNumber
            tbs.ExpectSequence();                            // signature algorithm
            tbs.ExpectSequence();                            // issuer
            return tbs;
        }

        /// <summary>Pull the RSA public key out of a certificate's SubjectPublicKeyInfo.</summary>
        public static RsaPublicKey PublicKey(byte[] certificateDer)
        {
            DerReader tbs = Tbs(certificateDer);
            tbs.ExpectSequence();                    // validity
            tbs.ExpectSequence();                    // subject
            DerReader spki = tbs.ExpectSequence();   // subjectPublicKeyInfo

            DerReader algorithm = spki.ExpectSequence();
            byte[] oid = algorithm.Expect(0x06);
            if (!IsRsaOid(oid))
            {
                throw new TlsException("the certificate does not use an RSA key");
            }
            byte[] bitString = spki.Expect(0x03);
            if (bitString.Length < 1 || bitString[0] != 0)
            {
                throw new TlsException("unexpected public key bit string");
            }
            DerReader key = new DerReader(bitString, 1, bitString.Length - 1).ExpectSequence();
            RsaPublicKey rsa = new RsaPublicKey();
            rsa.Modulus = BigInt.FromBytes(key.Expect(0x02));
            rsa.Exponent = BigInt.FromBytes(key.Expect(0x02));
            return rsa;
        }

        private static bool IsRsaOid(byte[] oid)
        {
            // 1.2.840.113549.1.1.1 = rsaEncryption
            byte[] expected = new byte[] { 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01 };
            return SameBytes(oid, expected);
        }

        private static bool IsEcOid(byte[] oid)
        {
            // 1.2.840.10045.2.1 = id-ecPublicKey
            byte[] expected = new byte[] { 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x02, 0x01 };
            return SameBytes(oid, expected);
        }

        private static bool IsP256Oid(byte[] oid)
        {
            // 1.2.840.10045.3.1.7 = prime256v1
            byte[] expected = new byte[] { 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x03, 0x01, 0x07 };
            return SameBytes(oid, expected);
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>The SubjectPublicKeyInfo algorithm OID, so the caller knows which key it got.</summary>
        public static byte[] KeyAlgorithm(byte[] certificateDer)
        {
            DerReader tbs = Tbs(certificateDer);
            tbs.ExpectSequence();   // validity
            tbs.ExpectSequence();   // subject
            DerReader spki = tbs.ExpectSequence();
            return spki.ExpectSequence().Expect(0x06);
        }

        public static bool IsEcdsaCertificate(byte[] certificateDer)
        {
            return IsEcOid(KeyAlgorithm(certificateDer));
        }

        /// <summary>Pull the P-256 public point out of an ECDSA certificate.</summary>
        public static EcPoint EcPublicPoint(byte[] certificateDer)
        {
            DerReader tbs = Tbs(certificateDer);
            tbs.ExpectSequence();   // validity
            tbs.ExpectSequence();   // subject
            DerReader spki = tbs.ExpectSequence();

            DerReader algorithm = spki.ExpectSequence();
            byte[] oid = algorithm.Expect(0x06);
            if (!IsEcOid(oid))
            {
                throw new TlsException("the certificate does not use an EC key");
            }
            byte[] curve = algorithm.Expect(0x06);
            if (!IsP256Oid(curve))
            {
                throw new TlsException("the certificate is not on P-256");
            }
            byte[] bitString = spki.Expect(0x03);
            if (bitString.Length < 1 || bitString[0] != 0)
            {
                throw new TlsException("unexpected public key bit string");
            }
            byte[] point = new byte[bitString.Length - 1];
            Array.Copy(bitString, 1, point, 0, point.Length);
            if (point.Length != 65 || point[0] != 0x04)
            {
                throw new TlsException("only uncompressed P-256 points are supported");
            }
            byte[] x = new byte[32];
            byte[] y = new byte[32];
            Array.Copy(point, 1, x, 0, 32);
            Array.Copy(point, 33, y, 0, 32);
            return new EcPoint(BigInt.FromBytes(x), BigInt.FromBytes(y));
        }

        /// <summary>
        /// Verify an ECDSA signature over P-256 with SHA-256 (ECDSA-SHA256 in TLS).
        /// This is the algorithm the ECDSA suites use, and it is what the real
        /// server needs — its certificate is ECDSA, not RSA.
        /// </summary>
        public static bool VerifyEcdsaSignature(EcPoint publicPoint, byte[] message, byte[] derSignature)
        {
            BigInt r;
            BigInt s;
            DerSignatureToRs(derSignature, out r, out s);

            BigInt n = EcP256.N;
            if (r.IsZero || s.IsZero || BigInt.Compare(r, n) >= 0 || BigInt.Compare(s, n) >= 0)
            {
                return false;
            }

            // e is the hash, reduced to the group order.
            BigInt e = BigInt.Mod(BigInt.FromBytes(Sha256(message)), n);

            // u1 = e/s, u2 = r/s, then check (u1*G + u2*Q).x mod n == r.
            BigInt w = BigInt.ModInverse(s, n);
            BigInt u1 = BigInt.ModMul(e, w, n);
            BigInt u2 = BigInt.ModMul(r, w, n);

            EcPoint point = EcP256.Add(
                EcP256.Multiply(u1, EcP256.BasePoint()),
                EcP256.Multiply(u2, publicPoint));
            if (point.Infinity)
            {
                return false;
            }
            BigInt x = BigInt.Mod(point.X, n);
            return BigInt.Compare(x, r) == 0;
        }

        /// <summary>An ECDSA-SHA256 signature is a DER SEQUENCE of two integers.</summary>
        private static void DerSignatureToRs(byte[] derSignature, out BigInt r, out BigInt s)
        {
            DerReader sequence = new DerReader(derSignature).ExpectSequence();
            r = BigInt.FromBytes(sequence.Expect(0x02));
            s = BigInt.FromBytes(sequence.Expect(0x02));
        }

        /// <summary>
        /// Verify an RSASSA-PKCS1-v1_5 signature with SHA-256 (what a TLS 1.2
        /// ServerKeyExchange uses with an RSA certificate).
        /// </summary>
        public static bool VerifySignature(RsaPublicKey key, byte[] message, byte[] signature)
        {
            int modulusBytes = (key.Bits + 7) / 8;
            if (signature.Length != modulusBytes)
            {
                return false;
            }
            // s^e mod n
            BigInt value = BigInt.ModPow(BigInt.FromBytes(signature), key.Exponent, key.Modulus);
            byte[] recovered = value.ToBytes(modulusBytes);

            byte[] expected = EncodePkcs1(key.Bits, Sha256DigestInfo, Sha256(message));
            return FixedTimeEquals(recovered, expected);
        }

        /// <summary>EMSA-PKCS1-v1_5: 0x00 0x01 || 0xFF… || 0x00 || DigestInfo.</summary>
        private static byte[] EncodePkcs1(int bits, byte[] digestInfoPrefix, byte[] digest)
        {
            int length = (bits + 7) / 8;
            byte[] digestInfo = new byte[digestInfoPrefix.Length + digest.Length];
            Array.Copy(digestInfoPrefix, digestInfo, digestInfoPrefix.Length);
            Array.Copy(digest, 0, digestInfo, digestInfoPrefix.Length, digest.Length);

            int paddingLength = length - digestInfo.Length - 3;
            if (paddingLength < 8)
            {
                throw new TlsException("RSA modulus is too small for a SHA-256 signature");
            }
            byte[] encoded = new byte[length];
            encoded[0] = 0x00;
            encoded[1] = 0x01;
            for (int i = 0; i < paddingLength; i++)
            {
                encoded[2 + i] = 0xff;
            }
            encoded[2 + paddingLength] = 0x00;
            Array.Copy(digestInfo, 0, encoded, 3 + paddingLength, digestInfo.Length);
            return encoded;
        }

        /// <summary>The dNSName entries from the subjectAltName extension.</summary>
        public static List<string> DnsNames(byte[] certificateDer)
        {
            List<string> names = new List<string>();
            foreach (byte[] extension in Extensions(certificateDer))
            {
                DerReader ext = new DerReader(extension);
                byte[] oid = ext.Expect(0x06);
                if (!IsSanOid(oid))
                {
                    continue;
                }
                DerReader value = ext.Into(0x04); // OCTET STRING wrapping the extension value
                DerReader list = value.Into(0x30); // GeneralNames
                while (list.Remaining > 0)
                {
                    int tag;
                    byte[] entry = list.Next(out tag);
                    if (tag == 0x82) // [2] dNSName
                    {
                        names.Add(Encoding.ASCII.GetString(entry));
                    }
                }
            }
            return names;
        }

        private static bool IsSanOid(byte[] oid)
        {
            // 2.5.29.17 = subjectAltName
            byte[] expected = new byte[] { 0x55, 0x1d, 0x11 };
            if (oid.Length != expected.Length)
            {
                return false;
            }
            for (int i = 0; i < oid.Length; i++)
            {
                if (oid[i] != expected[i])
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>The notBefore and notAfter times, as seconds since the Unix epoch.</summary>
        public static void Validity(byte[] certificateDer, out long notBefore, out long notAfter)
        {
            DerReader tbs = Tbs(certificateDer);
            DerReader validity = tbs.ExpectSequence();
            notBefore = ParseTime(validity);
            notAfter = ParseTime(validity);
        }

        private static List<byte[]> Extensions(byte[] certificateDer)
        {
            DerReader tbs = Tbs(certificateDer);
            tbs.ExpectSequence();   // validity
            tbs.ExpectSequence();   // subject
            tbs.ExpectSequence();   // subjectPublicKeyInfo
            List<byte[]> extensions = new List<byte[]>();
            while (tbs.Remaining > 0)
            {
                int tag;
                byte[] field = tbs.Next(out tag);
                if (tag != 0xa3)
                {
                    continue; // issuerUniqueID / subjectUniqueID
                }
                DerReader wrapper = new DerReader(field).Into(0x30);
                while (wrapper.Remaining > 0)
                {
                    extensions.Add(wrapper.Next(out tag));
                }
            }
            return extensions;
        }

        private static long ParseTime(DerReader validity)
        {
            int tag;
            byte[] value = validity.Next(out tag);
            string text = Encoding.ASCII.GetString(value);
            int year;
            int month;
            int day;
            int hour;
            int minute;
            int second;
            if (tag == 0x17) // UTCTime: YYMMDDHHMMSSZ
            {
                year = int.Parse(text.Substring(0, 2));
                year += year >= 50 ? 1900 : 2000;
                month = int.Parse(text.Substring(2, 2));
                day = int.Parse(text.Substring(4, 2));
                hour = int.Parse(text.Substring(6, 2));
                minute = int.Parse(text.Substring(8, 2));
                second = int.Parse(text.Substring(10, 2));
            }
            else if (tag == 0x18) // GeneralizedTime: YYYYMMDDHHMMSSZ
            {
                year = int.Parse(text.Substring(0, 4));
                month = int.Parse(text.Substring(4, 2));
                day = int.Parse(text.Substring(6, 2));
                hour = int.Parse(text.Substring(8, 2));
                minute = int.Parse(text.Substring(10, 2));
                second = int.Parse(text.Substring(12, 2));
            }
            else
            {
                throw new TlsException("unrecognised certificate time format");
            }
            DateTime when = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc);
            return (long)(when - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }
    }
}
