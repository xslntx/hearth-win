using System;
using System.Security.Cryptography;

namespace Hearth.E2ee
{
    /// <summary>
    /// Ed25519 signature verification (RFC 8032), over GF(2^255-19) in 16 limbs of 16 bits (the TweetNaCl representation, which needs only
    /// 64-bit integers, so it runs on .NET 2.0 and Windows XP). Only verification: updates are signed on the publisher's machine.
    /// Checked against the RFC 8032 test vectors and signatures made by node's crypto in the self-test.
    /// </summary>
    public static class Ed25519
    {
        private static readonly long[] Gf0 = new long[16];
        private static readonly long[] Gf1 = new long[] { 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        private static readonly long[] D = new long[] { 0x78a3, 0x1359, 0x4dca, 0x75eb, 0xd8ab, 0x4141, 0x0a4d, 0x0070, 0xe898, 0x7779, 0x4079, 0x8cc7, 0xfe73, 0x2b6f, 0x6cee, 0x5203 };
        private static readonly long[] D2 = new long[] { 0xf159, 0x26b2, 0x9b94, 0xebd6, 0xb156, 0x8283, 0x149a, 0x00e0, 0xd130, 0xeef3, 0x80f2, 0x198e, 0xfce7, 0x56df, 0xd9dc, 0x2406 };
        private static readonly long[] X = new long[] { 0xd51a, 0x8f25, 0x2d60, 0xc956, 0xa7b2, 0x9525, 0xc760, 0x692c, 0xdc5c, 0xfdd6, 0xe231, 0xc0a4, 0x53fe, 0xcd6e, 0x36d3, 0x2169 };
        private static readonly long[] Y = new long[] { 0x6658, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666 };
        private static readonly long[] I = new long[] { 0xa0b0, 0x4a0e, 0x1b27, 0xc4ee, 0xe478, 0xad2f, 0x1806, 0x2f43, 0xd7a7, 0x3dfb, 0x0099, 0x2b4d, 0xdf0b, 0x4fc1, 0x2480, 0x2b83 };
        private static readonly long[] L = new long[] { 0xed, 0xd3, 0xf5, 0x5c, 0x1a, 0x63, 0x12, 0x58, 0xd6, 0x9c, 0xf7, 0xa2, 0xde, 0xf9, 0xde, 0x14, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x10 };

        private static void Set25519(long[] r, long[] a) { for (int i = 0; i < 16; i++) r[i] = a[i]; }

        private static void Car25519(long[] o)
        {
            for (int i = 0; i < 16; i++)
            {
                o[i] += (1L << 16);
                long c = o[i] >> 16;
                o[(i + 1) * (i < 15 ? 1 : 0)] += c - 1 + 37 * (c - 1) * (i == 15 ? 1 : 0);
                o[i] -= c << 16;
            }
        }

        private static void Sel25519(long[] p, long[] q, long b)
        {
            long c = ~(b - 1);
            for (int i = 0; i < 16; i++) { long t = c & (p[i] ^ q[i]); p[i] ^= t; q[i] ^= t; }
        }

        private static void Pack25519(byte[] o, long[] n)
        {
            long[] m = new long[16], t = new long[16];
            Set25519(t, n);
            Car25519(t); Car25519(t); Car25519(t);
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
                Sel25519(t, m, 1 - b);
            }
            for (int i = 0; i < 16; i++) { o[2 * i] = (byte)(t[i] & 0xff); o[2 * i + 1] = (byte)(t[i] >> 8); }
        }

        private static bool Neq25519(long[] a, long[] b)
        {
            byte[] c = new byte[32], d = new byte[32];
            Pack25519(c, a); Pack25519(d, b);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= c[i] ^ d[i];
            return diff != 0;
        }

        private static int Par25519(long[] a)
        {
            byte[] d = new byte[32];
            Pack25519(d, a);
            return d[0] & 1;
        }

        private static void Unpack25519(long[] o, byte[] n, int off)
        {
            for (int i = 0; i < 16; i++) o[i] = n[off + 2 * i] + ((long)n[off + 2 * i + 1] << 8);
            o[15] &= 0x7fff;
        }

        private static void A(long[] o, long[] a, long[] b) { for (int i = 0; i < 16; i++) o[i] = a[i] + b[i]; }
        private static void Z(long[] o, long[] a, long[] b) { for (int i = 0; i < 16; i++) o[i] = a[i] - b[i]; }

        private static void M(long[] o, long[] a, long[] b)
        {
            long[] t = new long[31];
            for (int i = 0; i < 16; i++) for (int j = 0; j < 16; j++) t[i + j] += a[i] * b[j];
            for (int i = 0; i < 15; i++) t[i] += 38 * t[i + 16];
            for (int i = 0; i < 16; i++) o[i] = t[i];
            Car25519(o); Car25519(o);
        }

        private static void S(long[] o, long[] a) { M(o, a, a); }

        private static void Inv25519(long[] o, long[] i)
        {
            long[] c = new long[16];
            Set25519(c, i);
            for (int a = 253; a >= 0; a--) { S(c, c); if (a != 2 && a != 4) M(c, c, i); }
            Set25519(o, c);
        }

        private static void Pow2523(long[] o, long[] i)
        {
            long[] c = new long[16];
            Set25519(c, i);
            for (int a = 250; a >= 0; a--) { S(c, c); if (a != 1) M(c, c, i); }
            Set25519(o, c);
        }

        private static void Add(long[][] p, long[][] q)
        {
            long[] a = new long[16], b = new long[16], c = new long[16], d = new long[16], t = new long[16], e = new long[16], f = new long[16], g = new long[16], h = new long[16];
            Z(a, p[1], p[0]); Z(t, q[1], q[0]); M(a, a, t);
            A(b, p[0], p[1]); A(t, q[0], q[1]); M(b, b, t);
            M(c, p[3], q[3]); M(c, c, D2);
            M(d, p[2], q[2]); A(d, d, d);
            Z(e, b, a); Z(f, d, c); A(g, d, c); A(h, b, a);
            M(p[0], e, f); M(p[1], h, g); M(p[2], g, f); M(p[3], e, h);
        }

        private static void Cswap(long[][] p, long[][] q, long b) { for (int i = 0; i < 4; i++) Sel25519(p[i], q[i], b); }

        private static void Pack(byte[] r, long[][] p)
        {
            long[] tx = new long[16], ty = new long[16], zi = new long[16];
            Inv25519(zi, p[2]);
            M(tx, p[0], zi); M(ty, p[1], zi);
            Pack25519(r, ty);
            r[31] ^= (byte)(Par25519(tx) << 7);
        }

        private static long[][] NewPoint() { return new long[][] { new long[16], new long[16], new long[16], new long[16] }; }

        private static void ScalarMult(long[][] p, long[][] q, byte[] s, int soff)
        {
            Set25519(p[0], Gf0); Set25519(p[1], Gf1); Set25519(p[2], Gf1); Set25519(p[3], Gf0);
            for (int i = 255; i >= 0; i--)
            {
                long b = (s[soff + (i / 8)] >> (i & 7)) & 1;
                Cswap(p, q, b);
                Add(q, p);
                Add(p, p);
                Cswap(p, q, b);
            }
        }

        private static void ScalarBase(long[][] p, byte[] s, int soff)
        {
            long[][] q = NewPoint();
            Set25519(q[0], X); Set25519(q[1], Y); Set25519(q[2], Gf1); M(q[3], X, Y);
            ScalarMult(p, q, s, soff);
        }

        private static void ModL(byte[] r, long[] x)
        {
            long carry;
            for (int i = 63; i >= 32; i--)
            {
                carry = 0;
                int j;
                for (j = i - 32; j < i - 12; j++)
                {
                    x[j] += carry - 16 * x[i] * L[j - (i - 32)];
                    carry = (x[j] + 128) >> 8;
                    x[j] -= carry << 8;
                }
                x[j] += carry;
                x[i] = 0;
            }
            carry = 0;
            for (int j = 0; j < 32; j++)
            {
                x[j] += carry - (x[31] >> 4) * L[j];
                carry = x[j] >> 8;
                x[j] &= 255;
            }
            for (int j = 0; j < 32; j++) x[j] -= carry * L[j];
            for (int i = 0; i < 32; i++)
            {
                x[i + 1] += x[i] >> 8;
                r[i] = (byte)(x[i] & 255);
            }
        }

        private static void Reduce(byte[] r)
        {
            long[] x = new long[64];
            for (int i = 0; i < 64; i++) x[i] = r[i];
            for (int i = 0; i < 64; i++) r[i] = 0;
            ModL(r, x);
        }

        private static bool UnpackNeg(long[][] r, byte[] p)
        {
            long[] t = new long[16], chk = new long[16], num = new long[16], den = new long[16], den2 = new long[16], den4 = new long[16], den6 = new long[16];
            Set25519(r[2], Gf1);
            Unpack25519(r[1], p, 0);
            S(num, r[1]);
            M(den, num, D);
            Z(num, num, r[2]);
            A(den, r[2], den);
            S(den2, den); S(den4, den2); M(den6, den4, den2);
            M(t, den6, num); M(t, t, den);
            Pow2523(t, t);
            M(t, t, num); M(t, t, den); M(t, t, den);
            M(r[0], t, den);
            S(chk, r[0]); M(chk, chk, den);
            if (Neq25519(chk, num)) M(r[0], r[0], I);
            S(chk, r[0]); M(chk, chk, den);
            if (Neq25519(chk, num)) return false;
            if (Par25519(r[0]) == (p[31] >> 7)) Z(r[0], Gf0, r[0]);
            M(r[3], r[0], r[1]);
            return true;
        }

        /// <summary>True when signature (64 bytes) is a valid Ed25519 signature of message under publicKey (32 bytes).</summary>
        public static bool Verify(byte[] publicKey, byte[] message, byte[] signature)
        {
            if (publicKey == null || signature == null || publicKey.Length != 32 || signature.Length != 64) return false;
            // the scalar part must be below the group order (no malleable signatures)
            bool lower = false;
            for (int i = 31; i >= 0; i--)
            {
                if (signature[32 + i] < L[i]) { lower = true; break; }
                if (signature[32 + i] > L[i]) break;
            }
            if (!lower) return false;
            long[][] q = NewPoint();
            if (!UnpackNeg(q, publicKey)) return false;
            byte[] buf = new byte[64 + message.Length];
            Buffer.BlockCopy(signature, 0, buf, 0, 32);
            Buffer.BlockCopy(publicKey, 0, buf, 32, 32);
            Buffer.BlockCopy(message, 0, buf, 64, message.Length);
            byte[] h;
            using (SHA512Managed sha = new SHA512Managed()) h = sha.ComputeHash(buf);
            Reduce(h);
            long[][] p = NewPoint();
            ScalarMult(p, q, h, 0);
            long[][] b = NewPoint();
            ScalarBase(b, signature, 32);
            Add(p, b);
            byte[] t = new byte[32];
            Pack(t, p);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= t[i] ^ signature[i];
            return diff == 0;
        }
    }
}
