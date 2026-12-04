using System;
using System.Security.Cryptography;

namespace Hearth.E2ee
{
    /// <summary>
    /// X25519 (RFC 7748) over the field GF(2^255-19), in 16 limbs of 16 bits —
    /// the representation TweetNaCl uses, which needs nothing but 64-bit integers.
    /// Hearth's v2 end-to-end encryption wraps its group key with X25519.
    /// </summary>
    public static class X25519
    {
        private static readonly long[] C121665 = new long[] { 0xDB41, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

        public static byte[] GeneratePrivateKey()
        {
            byte[] k = new byte[32];
            RandomNumberGenerator.Create().GetBytes(k);
            return k;
        }

        public static byte[] PublicKey(byte[] privateKey)
        {
            byte[] nine = new byte[32];
            nine[0] = 9;
            return ScalarMult(privateKey, nine);
        }

        public static byte[] SharedSecret(byte[] privateKey, byte[] theirPublic)
        {
            return ScalarMult(privateKey, theirPublic);
        }

        private static void Car(long[] o)
        {
            for (int i = 0; i < 16; i++)
            {
                o[i] += (1L << 16);
                long c = o[i] >> 16;
                if (i < 15)
                {
                    o[i + 1] += c - 1;
                }
                else
                {
                    o[0] += 38 * (c - 1);
                }
                o[i] -= c << 16;
            }
        }

        private static void Sel(long[] p, long[] q, long b)
        {
            long c = ~(b - 1);
            for (int i = 0; i < 16; i++)
            {
                long t = c & (p[i] ^ q[i]);
                p[i] ^= t;
                q[i] ^= t;
            }
        }

        private static void Pack(byte[] o, long[] n)
        {
            long[] t = (long[])n.Clone();
            long[] m = new long[16];
            Car(t);
            Car(t);
            Car(t);
            for (int j = 0; j < 2; j++)
            {
                m[0] = t[0] - 0xffed;
                for (int i = 1; i < 15; i++)
                {
                    m[i] = t[i] - 0xffff - ((m[i - 1] >> 16) & 1);
                    m[i - 1] &= 0xffff;
                }
                m[15] = t[15] - 0x7fff - ((m[14] >> 16) & 1);
                long b = (m[15] >> 16) & 1;
                m[14] &= 0xffff;
                Sel(t, m, 1 - b);
            }
            for (int i = 0; i < 16; i++)
            {
                o[2 * i] = (byte)(t[i] & 0xff);
                o[2 * i + 1] = (byte)(t[i] >> 8);
            }
        }

        private static void Unpack(long[] o, byte[] n)
        {
            for (int i = 0; i < 16; i++)
            {
                o[i] = n[2 * i] + ((long)n[2 * i + 1] << 8);
            }
            o[15] &= 0x7fff;
        }

        private static void Add(long[] o, long[] a, long[] b)
        {
            for (int i = 0; i < 16; i++) o[i] = a[i] + b[i];
        }

        private static void Sub(long[] o, long[] a, long[] b)
        {
            for (int i = 0; i < 16; i++) o[i] = a[i] - b[i];
        }

        private static void Mul(long[] o, long[] a, long[] b)
        {
            long[] t = new long[31];
            for (int i = 0; i < 16; i++)
            {
                for (int j = 0; j < 16; j++)
                {
                    t[i + j] += a[i] * b[j];
                }
            }
            for (int i = 0; i < 15; i++)
            {
                t[i] += 38 * t[i + 16];
            }
            for (int i = 0; i < 16; i++) o[i] = t[i];
            Car(o);
            Car(o);
        }

        private static void Sqr(long[] o, long[] a)
        {
            Mul(o, a, a);
        }

        private static void Inv(long[] o, long[] i)
        {
            long[] c = (long[])i.Clone();
            for (int a = 253; a >= 0; a--)
            {
                Sqr(c, c);
                if (a != 2 && a != 4)
                {
                    Mul(c, c, i);
                }
            }
            Array.Copy(c, o, 16);
        }

        public static byte[] ScalarMult(byte[] n, byte[] p)
        {
            if (n.Length != 32 || p.Length != 32)
            {
                throw new ArgumentException("X25519 keys are 32 bytes");
            }
            byte[] z = (byte[])n.Clone();
            z[31] = (byte)((n[31] & 127) | 64);
            z[0] &= 248;
            long[] x = new long[16];
            Unpack(x, p);
            long[] a = new long[16], b = new long[16], c = new long[16], d = new long[16];
            long[] e = new long[16], f = new long[16];
            Array.Copy(x, b, 16);
            a[0] = 1;
            d[0] = 1;
            for (int i = 254; i >= 0; i--)
            {
                long r = (z[i >> 3] >> (i & 7)) & 1;
                Sel(a, b, r);
                Sel(c, d, r);
                Add(e, a, c);
                Sub(a, a, c);
                Add(c, b, d);
                Sub(b, b, d);
                Sqr(d, e);
                Sqr(f, a);
                Mul(a, c, a);
                Mul(c, b, e);
                Add(e, a, c);
                Sub(a, a, c);
                Sqr(b, a);
                Sub(c, d, f);
                Mul(a, c, C121665);
                Add(a, a, d);
                Mul(c, c, a);
                Mul(a, d, f);
                Mul(d, b, x);
                Sqr(b, e);
                Sel(a, b, r);
                Sel(c, d, r);
            }
            long[] cinv = new long[16];
            Inv(cinv, c);
            Mul(a, a, cinv);
            byte[] q = new byte[32];
            Pack(q, a);
            return q;
        }
    }
}
