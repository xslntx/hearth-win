using System;
using System.Security.Cryptography;
using System.Text;

namespace Hearth.E2ee
{
    /// <summary>BLAKE2b (RFC 7693), unkeyed, any digest length up to 64 bytes.</summary>
    public static class Blake2b
    {
        private static readonly ulong[] IV = new ulong[]
        {
            0x6a09e667f3bcc908UL, 0xbb67ae8584caa73bUL, 0x3c6ef372fe94f82bUL, 0xa54ff53a5f1d36f1UL,
            0x510e527fade682d1UL, 0x9b05688c2b3e6c1fUL, 0x1f83d9abfb41bd6bUL, 0x5be0cd19137e2179UL,
        };

        private static readonly byte[][] Sigma = new byte[][]
        {
            new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 },
            new byte[] { 14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3 },
            new byte[] { 11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4 },
            new byte[] { 7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8 },
            new byte[] { 9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13 },
            new byte[] { 2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9 },
            new byte[] { 12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11 },
            new byte[] { 13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10 },
            new byte[] { 6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5 },
            new byte[] { 10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0 },
        };

        private static ulong Rotr(ulong x, int n)
        {
            return (x >> n) | (x << (64 - n));
        }

        public static byte[] Hash(int outLen, byte[] data)
        {
            ulong[] h = (ulong[])IV.Clone();
            h[0] ^= 0x01010000UL ^ (ulong)outLen;
            ulong[] m = new ulong[16];
            ulong[] v = new ulong[16];
            int pos = 0;
            ulong t = 0;
            byte[] block = new byte[128];
            while (true)
            {
                int remaining = data.Length - pos;
                bool last = remaining <= 128;
                int n = last ? remaining : 128;
                Array.Clear(block, 0, 128);
                Array.Copy(data, pos, block, 0, n);
                pos += n;
                t += (ulong)n;
                for (int i = 0; i < 16; i++)
                {
                    ulong w = 0;
                    for (int b = 7; b >= 0; b--) w = (w << 8) | block[i * 8 + b];
                    m[i] = w;
                }
                for (int i = 0; i < 8; i++) { v[i] = h[i]; v[i + 8] = IV[i]; }
                v[12] ^= t;
                if (last) v[14] = ~v[14];
                for (int r = 0; r < 12; r++)
                {
                    byte[] s = Sigma[r % 10];
                    G(v, 0, 4, 8, 12, m[s[0]], m[s[1]]);
                    G(v, 1, 5, 9, 13, m[s[2]], m[s[3]]);
                    G(v, 2, 6, 10, 14, m[s[4]], m[s[5]]);
                    G(v, 3, 7, 11, 15, m[s[6]], m[s[7]]);
                    G(v, 0, 5, 10, 15, m[s[8]], m[s[9]]);
                    G(v, 1, 6, 11, 12, m[s[10]], m[s[11]]);
                    G(v, 2, 7, 8, 13, m[s[12]], m[s[13]]);
                    G(v, 3, 4, 9, 14, m[s[14]], m[s[15]]);
                }
                for (int i = 0; i < 8; i++) h[i] ^= v[i] ^ v[i + 8];
                if (last) break;
            }
            byte[] outp = new byte[outLen];
            for (int i = 0; i < outLen; i++) outp[i] = (byte)(h[i / 8] >> (8 * (i % 8)));
            return outp;
        }

        private static void G(ulong[] v, int a, int b, int c, int d, ulong x, ulong y)
        {
            v[a] = v[a] + v[b] + x; v[d] = Rotr(v[d] ^ v[a], 32);
            v[c] = v[c] + v[d]; v[b] = Rotr(v[b] ^ v[c], 24);
            v[a] = v[a] + v[b] + y; v[d] = Rotr(v[d] ^ v[a], 16);
            v[c] = v[c] + v[d]; v[b] = Rotr(v[b] ^ v[c], 63);
        }
    }

    /// <summary>
    /// Argon2id (RFC 9106, version 0x13) for one lane, which is what Hearth's v1
    /// passphrase scheme uses (t=3, m=64 MiB, p=1, 32-byte output).
    /// </summary>
    public static class Argon2
    {
        private const int BlockWords = 128;

        private static byte[] Le32(uint v)
        {
            return new byte[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24) };
        }

        private static byte[] Cat(params byte[][] parts)
        {
            int n = 0;
            foreach (byte[] p in parts) n += p.Length;
            byte[] r = new byte[n];
            int o = 0;
            foreach (byte[] p in parts)
            {
                Array.Copy(p, 0, r, o, p.Length);
                o += p.Length;
            }
            return r;
        }

        private static byte[] HPrime(int outLen, byte[] input)
        {
            byte[] data = Cat(Le32((uint)outLen), input);
            if (outLen <= 64)
            {
                return Blake2b.Hash(outLen, data);
            }
            int r = (outLen + 31) / 32 - 2;
            byte[] result = new byte[outLen];
            byte[] v = Blake2b.Hash(64, data);
            Array.Copy(v, 0, result, 0, 32);
            int o = 32;
            for (int i = 2; i <= r; i++)
            {
                v = Blake2b.Hash(64, v);
                Array.Copy(v, 0, result, o, 32);
                o += 32;
            }
            v = Blake2b.Hash(outLen - 32 * r, v);
            Array.Copy(v, 0, result, o, v.Length);
            return result;
        }

        private static ulong Rotr(ulong x, int n)
        {
            return (x >> n) | (x << (64 - n));
        }

        private static ulong Mka(ulong a, ulong b)
        {
            return a + b + 2UL * (a & 0xFFFFFFFFUL) * (b & 0xFFFFFFFFUL);
        }

        private static void Gb(ulong[] v, int a, int b, int c, int d)
        {
            v[a] = Mka(v[a], v[b]); v[d] = Rotr(v[d] ^ v[a], 32);
            v[c] = Mka(v[c], v[d]); v[b] = Rotr(v[b] ^ v[c], 24);
            v[a] = Mka(v[a], v[b]); v[d] = Rotr(v[d] ^ v[a], 16);
            v[c] = Mka(v[c], v[d]); v[b] = Rotr(v[b] ^ v[c], 63);
        }

        private static void Perm(ulong[] v, int i0, int i1, int i2, int i3, int i4, int i5, int i6, int i7,
            int i8, int i9, int i10, int i11, int i12, int i13, int i14, int i15)
        {
            // Work on a local 16-word view so rows and columns share one routine.
            ulong[] t = new ulong[16];
            t[0] = v[i0]; t[1] = v[i1]; t[2] = v[i2]; t[3] = v[i3];
            t[4] = v[i4]; t[5] = v[i5]; t[6] = v[i6]; t[7] = v[i7];
            t[8] = v[i8]; t[9] = v[i9]; t[10] = v[i10]; t[11] = v[i11];
            t[12] = v[i12]; t[13] = v[i13]; t[14] = v[i14]; t[15] = v[i15];
            Gb(t, 0, 4, 8, 12); Gb(t, 1, 5, 9, 13); Gb(t, 2, 6, 10, 14); Gb(t, 3, 7, 11, 15);
            Gb(t, 0, 5, 10, 15); Gb(t, 1, 6, 11, 12); Gb(t, 2, 7, 8, 13); Gb(t, 3, 4, 9, 14);
            v[i0] = t[0]; v[i1] = t[1]; v[i2] = t[2]; v[i3] = t[3];
            v[i4] = t[4]; v[i5] = t[5]; v[i6] = t[6]; v[i7] = t[7];
            v[i8] = t[8]; v[i9] = t[9]; v[i10] = t[10]; v[i11] = t[11];
            v[i12] = t[12]; v[i13] = t[13]; v[i14] = t[14]; v[i15] = t[15];
        }

        /// <summary>next = (prev XOR ref) permuted, XOR (prev XOR ref); optionally XORed into next.</summary>
        private static void FillBlock(ulong[] mem, int prev, int refb, int next, bool xor, ulong[] scratchR, ulong[] scratchZ)
        {
            int p = prev * BlockWords, r = refb * BlockWords, n = next * BlockWords;
            for (int i = 0; i < BlockWords; i++)
            {
                scratchR[i] = mem[r + i] ^ mem[p + i];
                scratchZ[i] = scratchR[i];
            }
            for (int i = 0; i < 8; i++)
            {
                int b = 16 * i;
                Perm(scratchZ, b, b + 1, b + 2, b + 3, b + 4, b + 5, b + 6, b + 7, b + 8, b + 9, b + 10, b + 11, b + 12, b + 13, b + 14, b + 15);
            }
            for (int i = 0; i < 8; i++)
            {
                int b = 2 * i;
                Perm(scratchZ, b, b + 1, b + 16, b + 17, b + 32, b + 33, b + 48, b + 49,
                    b + 64, b + 65, b + 80, b + 81, b + 96, b + 97, b + 112, b + 113);
            }
            for (int i = 0; i < BlockWords; i++)
            {
                ulong x = scratchZ[i] ^ scratchR[i];
                mem[n + i] = xor ? mem[n + i] ^ x : x;
            }
        }

        private static void FillStandalone(ulong[] a, ulong[] b, ulong[] result, ulong[] r, ulong[] z)
        {
            // G(a, b) into a scratch memory of three blocks: a, b, out.
            ulong[] m = new ulong[BlockWords * 3];
            Array.Copy(a, 0, m, 0, BlockWords);
            Array.Copy(b, 0, m, BlockWords, BlockWords);
            FillBlock(m, 0, 1, 2, false, r, z);
            Array.Copy(m, BlockWords * 2, result, 0, BlockWords);
        }

        public static byte[] Argon2id(byte[] password, byte[] salt, int t, int mKiB, int p, int outLen)
        {
            if (p != 1)
            {
                throw new NotSupportedException("only one lane is implemented");
            }
            int blocks = mKiB;
            int segLen = blocks / 4;
            int laneLen = blocks;
            byte[] h0 = Blake2b.Hash(64, Cat(
                Le32((uint)p), Le32((uint)outLen), Le32((uint)mKiB), Le32((uint)t), Le32(0x13), Le32(2),
                Le32((uint)password.Length), password, Le32((uint)salt.Length), salt, Le32(0), Le32(0)));

            ulong[] mem = new ulong[(long)blocks * BlockWords];
            for (int i = 0; i < 2; i++)
            {
                byte[] b = HPrime(1024, Cat(h0, Le32((uint)i), Le32(0)));
                for (int w = 0; w < BlockWords; w++)
                {
                    ulong v = 0;
                    for (int k = 7; k >= 0; k--) v = (v << 8) | b[w * 8 + k];
                    mem[i * BlockWords + w] = v;
                }
            }

            ulong[] scratchR = new ulong[BlockWords];
            ulong[] scratchZ = new ulong[BlockWords];
            ulong[] zero = new ulong[BlockWords];
            ulong[] input = new ulong[BlockWords];
            ulong[] address = new ulong[BlockWords];

            for (int pass = 0; pass < t; pass++)
            {
                for (int slice = 0; slice < 4; slice++)
                {
                    bool independent = pass == 0 && slice < 2;
                    int start = (pass == 0 && slice == 0) ? 2 : 0;
                    if (independent)
                    {
                        Array.Clear(input, 0, BlockWords);
                        input[0] = (ulong)pass;
                        input[1] = 0;
                        input[2] = (ulong)slice;
                        input[3] = (ulong)blocks;
                        input[4] = (ulong)t;
                        input[5] = 2;
                        if (pass == 0 && slice == 0)
                        {
                            NextAddresses(input, zero, address, scratchR, scratchZ);
                        }
                    }
                    for (int i = start; i < segLen; i++)
                    {
                        int cur = slice * segLen + i;
                        int prev = (cur == 0) ? laneLen - 1 : cur - 1;
                        ulong rand;
                        if (independent)
                        {
                            if (i % BlockWords == 0)
                            {
                                NextAddresses(input, zero, address, scratchR, scratchZ);
                            }
                            rand = address[i % BlockWords];
                        }
                        else
                        {
                            rand = mem[(long)prev * BlockWords];
                        }
                        ulong j1 = rand & 0xFFFFFFFFUL;
                        long areaSize;
                        if (pass == 0)
                        {
                            areaSize = slice == 0 ? i - 1 : (long)slice * segLen + i - 1;
                        }
                        else
                        {
                            areaSize = laneLen - segLen + i - 1;
                        }
                        ulong rel = (j1 * j1) >> 32;
                        rel = (ulong)areaSize - 1UL - (((ulong)areaSize * rel) >> 32);
                        long startPos = 0;
                        if (pass != 0)
                        {
                            startPos = slice == 3 ? 0 : (long)(slice + 1) * segLen;
                        }
                        int refIndex = (int)((startPos + (long)rel) % laneLen);
                        FillBlock(mem, prev, refIndex, cur, pass != 0, scratchR, scratchZ);
                    }
                }
            }

            byte[] last = new byte[1024];
            int lo = (laneLen - 1) * BlockWords;
            for (int w = 0; w < BlockWords; w++)
            {
                for (int k = 0; k < 8; k++) last[w * 8 + k] = (byte)(mem[lo + w] >> (8 * k));
            }
            return HPrime(outLen, last);
        }

        private static void NextAddresses(ulong[] input, ulong[] zero, ulong[] address, ulong[] r, ulong[] z)
        {
            input[6]++;
            ulong[] tmp = new ulong[BlockWords];
            FillStandalone(zero, input, tmp, r, z);
            FillStandalone(zero, tmp, address, r, z);
        }
    }
}
