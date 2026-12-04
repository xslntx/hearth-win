using System;

namespace Hearth.E2ee
{
    /// <summary>
    /// ChaCha20 (RFC 8439), HChaCha20, Poly1305 and the XChaCha20-Poly1305 AEAD
    /// that Hearth's web client gets from @noble/ciphers. The .NET 2.0 base library
    /// has none of these.
    /// </summary>
    public static class XChaCha
    {
        private static uint Rotl(uint v, int n)
        {
            return (v << n) | (v >> (32 - n));
        }

        private static uint Le32(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        private static void PutLe32(byte[] b, int o, uint v)
        {
            b[o] = (byte)v;
            b[o + 1] = (byte)(v >> 8);
            b[o + 2] = (byte)(v >> 16);
            b[o + 3] = (byte)(v >> 24);
        }

        private static void QuarterRound(uint[] x, int a, int b, int c, int d)
        {
            x[a] += x[b]; x[d] = Rotl(x[d] ^ x[a], 16);
            x[c] += x[d]; x[b] = Rotl(x[b] ^ x[c], 12);
            x[a] += x[b]; x[d] = Rotl(x[d] ^ x[a], 8);
            x[c] += x[d]; x[b] = Rotl(x[b] ^ x[c], 7);
        }

        private static void Rounds(uint[] x)
        {
            for (int i = 0; i < 10; i++)
            {
                QuarterRound(x, 0, 4, 8, 12);
                QuarterRound(x, 1, 5, 9, 13);
                QuarterRound(x, 2, 6, 10, 14);
                QuarterRound(x, 3, 7, 11, 15);
                QuarterRound(x, 0, 5, 10, 15);
                QuarterRound(x, 1, 6, 11, 12);
                QuarterRound(x, 2, 7, 8, 13);
                QuarterRound(x, 3, 4, 9, 14);
            }
        }

        private static readonly uint[] Sigma = new uint[] { 0x61707865, 0x3320646e, 0x79622d32, 0x6b206574 };

        /// <summary>One 64-byte ChaCha20 block (96-bit nonce, 32-bit counter).</summary>
        public static void Block(byte[] key, uint counter, byte[] nonce12, byte[] output, int outOffset)
        {
            uint[] s = new uint[16];
            for (int i = 0; i < 4; i++) s[i] = Sigma[i];
            for (int i = 0; i < 8; i++) s[4 + i] = Le32(key, i * 4);
            s[12] = counter;
            for (int i = 0; i < 3; i++) s[13 + i] = Le32(nonce12, i * 4);
            uint[] x = (uint[])s.Clone();
            Rounds(x);
            for (int i = 0; i < 16; i++) PutLe32(output, outOffset + i * 4, x[i] + s[i]);
        }

        public static byte[] HChaCha20(byte[] key, byte[] nonce16)
        {
            uint[] x = new uint[16];
            for (int i = 0; i < 4; i++) x[i] = Sigma[i];
            for (int i = 0; i < 8; i++) x[4 + i] = Le32(key, i * 4);
            for (int i = 0; i < 4; i++) x[12 + i] = Le32(nonce16, i * 4);
            Rounds(x);
            byte[] o = new byte[32];
            for (int i = 0; i < 4; i++) PutLe32(o, i * 4, x[i]);
            for (int i = 0; i < 4; i++) PutLe32(o, 16 + i * 4, x[12 + i]);
            return o;
        }

        private static void Crypt(byte[] key, uint counter, byte[] nonce12, byte[] input, byte[] output)
        {
            byte[] block = new byte[64];
            for (int off = 0; off < input.Length; off += 64)
            {
                Block(key, counter++, nonce12, block, 0);
                int n = Math.Min(64, input.Length - off);
                for (int i = 0; i < n; i++) output[off + i] = (byte)(input[off + i] ^ block[i]);
            }
        }

        // ------------------------------------------------------------ Poly1305

        /// <summary>Poly1305 as an incremental MAC (so big files can be sealed and opened as a stream).</summary>
        public sealed class Mac
        {
            private readonly uint r0, r1, r2, r3, r4, s1, s2, s3, s4;
            private uint h0, h1, h2, h3, h4;
            private readonly byte[] pad;
            private readonly byte[] buf = new byte[16];
            private int bufLen;

            public Mac(byte[] key)
            {
                uint t0 = Le32(key, 0), t1 = Le32(key, 4), t2 = Le32(key, 8), t3 = Le32(key, 12);
                r0 = t0 & 0x3ffffff;
                r1 = ((t0 >> 26) | (t1 << 6)) & 0x3ffff03;
                r2 = ((t1 >> 20) | (t2 << 12)) & 0x3ffc0ff;
                r3 = ((t2 >> 14) | (t3 << 18)) & 0x3f03fff;
                r4 = (t3 >> 8) & 0x00fffff;
                s1 = r1 * 5; s2 = r2 * 5; s3 = r3 * 5; s4 = r4 * 5;
                pad = new byte[16];
                Array.Copy(key, 16, pad, 0, 16);
            }

            private void Block(byte[] blk, int off, uint hibit)
            {
                uint b0 = Le32(blk, off), b1 = Le32(blk, off + 4), b2 = Le32(blk, off + 8), b3 = Le32(blk, off + 12);
                h0 += b0 & 0x3ffffff;
                h1 += ((b0 >> 26) | (b1 << 6)) & 0x3ffffff;
                h2 += ((b1 >> 20) | (b2 << 12)) & 0x3ffffff;
                h3 += ((b2 >> 14) | (b3 << 18)) & 0x3ffffff;
                h4 += (b3 >> 8) | hibit;

                ulong d0 = (ulong)h0 * r0 + (ulong)h1 * s4 + (ulong)h2 * s3 + (ulong)h3 * s2 + (ulong)h4 * s1;
                ulong d1 = (ulong)h0 * r1 + (ulong)h1 * r0 + (ulong)h2 * s4 + (ulong)h3 * s3 + (ulong)h4 * s2;
                ulong d2 = (ulong)h0 * r2 + (ulong)h1 * r1 + (ulong)h2 * r0 + (ulong)h3 * s4 + (ulong)h4 * s3;
                ulong d3 = (ulong)h0 * r3 + (ulong)h1 * r2 + (ulong)h2 * r1 + (ulong)h3 * r0 + (ulong)h4 * s4;
                ulong d4 = (ulong)h0 * r4 + (ulong)h1 * r3 + (ulong)h2 * r2 + (ulong)h3 * r1 + (ulong)h4 * r0;

                uint c = (uint)(d0 >> 26); h0 = (uint)d0 & 0x3ffffff;
                d1 += c; c = (uint)(d1 >> 26); h1 = (uint)d1 & 0x3ffffff;
                d2 += c; c = (uint)(d2 >> 26); h2 = (uint)d2 & 0x3ffffff;
                d3 += c; c = (uint)(d3 >> 26); h3 = (uint)d3 & 0x3ffffff;
                d4 += c; c = (uint)(d4 >> 26); h4 = (uint)d4 & 0x3ffffff;
                h0 += c * 5; c = h0 >> 26; h0 &= 0x3ffffff;
                h1 += c;
            }

            public void Update(byte[] data, int off, int len)
            {
                if (bufLen > 0)
                {
                    int take = Math.Min(16 - bufLen, len);
                    Array.Copy(data, off, buf, bufLen, take);
                    bufLen += take; off += take; len -= take;
                    if (bufLen < 16) return;
                    Block(buf, 0, 1u << 24);
                    bufLen = 0;
                }
                while (len >= 16)
                {
                    Block(data, off, 1u << 24);
                    off += 16; len -= 16;
                }
                if (len > 0)
                {
                    Array.Copy(data, off, buf, 0, len);
                    bufLen = len;
                }
            }

            public byte[] Finish()
            {
                if (bufLen > 0)
                {
                    byte[] last = new byte[16];
                    Array.Copy(buf, last, bufLen);
                    last[bufLen] = 1;
                    Block(last, 0, 0);
                    bufLen = 0;
                }
                uint cc = h1 >> 26; h1 &= 0x3ffffff;
                h2 += cc; cc = h2 >> 26; h2 &= 0x3ffffff;
                h3 += cc; cc = h3 >> 26; h3 &= 0x3ffffff;
                h4 += cc; cc = h4 >> 26; h4 &= 0x3ffffff;
                h0 += cc * 5; cc = h0 >> 26; h0 &= 0x3ffffff;
                h1 += cc;

                uint g0 = h0 + 5; cc = g0 >> 26; g0 &= 0x3ffffff;
                uint g1 = h1 + cc; cc = g1 >> 26; g1 &= 0x3ffffff;
                uint g2 = h2 + cc; cc = g2 >> 26; g2 &= 0x3ffffff;
                uint g3 = h3 + cc; cc = g3 >> 26; g3 &= 0x3ffffff;
                uint g4 = h4 + cc - (1u << 26);

                uint mask = (g4 >> 31) - 1;
                g0 &= mask; g1 &= mask; g2 &= mask; g3 &= mask; g4 &= mask;
                mask = ~mask;
                h0 = (h0 & mask) | g0;
                h1 = (h1 & mask) | g1;
                h2 = (h2 & mask) | g2;
                h3 = (h3 & mask) | g3;
                h4 = (h4 & mask) | g4;

                uint w0 = h0 | (h1 << 26);
                uint w1 = (h1 >> 6) | (h2 << 20);
                uint w2 = (h2 >> 12) | (h3 << 14);
                uint w3 = (h3 >> 18) | (h4 << 8);

                ulong f = (ulong)w0 + Le32(pad, 0);
                w0 = (uint)f;
                f = (ulong)w1 + Le32(pad, 4) + (f >> 32);
                w1 = (uint)f;
                f = (ulong)w2 + Le32(pad, 8) + (f >> 32);
                w2 = (uint)f;
                f = (ulong)w3 + Le32(pad, 12) + (f >> 32);
                w3 = (uint)f;

                byte[] tag = new byte[16];
                PutLe32(tag, 0, w0);
                PutLe32(tag, 4, w1);
                PutLe32(tag, 8, w2);
                PutLe32(tag, 12, w3);
                return tag;
            }
        }

        public static byte[] Poly1305(byte[] key, byte[] msg)
        {
            Mac m = new Mac(key);
            m.Update(msg, 0, msg.Length);
            return m.Finish();
        }

        // ------------------------------------------------------------ streaming files

        private const int Chunk = 64 * 1024; // a multiple of the 64-byte ChaCha block

        private static void KeyStream(byte[] key, uint counter, byte[] nonce12, byte[] buf, int n)
        {
            byte[] block = new byte[64];
            for (int off = 0; off < n; off += 64)
            {
                Block(key, counter++, nonce12, block, 0);
                int m = Math.Min(64, n - off);
                for (int i = 0; i < m; i++) buf[off + i] ^= block[i];
            }
        }

        private static void FinishMac(Mac mac, long ctLen)
        {
            int padLen = (int)((16 - ctLen % 16) % 16);
            if (padLen > 0) mac.Update(new byte[padLen], 0, padLen);
            byte[] lens = new byte[16];
            PutLe32(lens, 0, 0);
            PutLe32(lens, 8, (uint)ctLen);
            PutLe32(lens, 12, (uint)(ctLen >> 32));
            mac.Update(lens, 0, 16);
        }

        /// <summary>
        /// XChaCha20-Poly1305 over a stream: writes ciphertext then the 16-byte tag, in 64 KiB
        /// pieces, so a large file never has to sit in memory. Byte-for-byte the same output
        /// as Seal() on the whole data.
        /// </summary>
        public static void SealStream(byte[] key, byte[] nonce24, System.IO.Stream plain, System.IO.Stream output, Hearth.Net.Transfer t)
        {
            byte[] sub, n12;
            XNonce(key, nonce24, out sub, out n12);
            byte[] polyKey = new byte[64];
            Block(sub, 0, n12, polyKey, 0);
            byte[] pk = new byte[32];
            Array.Copy(polyKey, pk, 32);
            Mac mac = new Mac(pk);
            uint counter = 1;
            long total = 0;
            byte[] buf = new byte[Chunk];
            int n;
            while ((n = ReadFull(plain, buf)) > 0)
            {
                if (t != null && t.Cancelled) throw new System.IO.IOException("cancelled");
                KeyStream(sub, counter, n12, buf, n);
                counter += (uint)((n + 63) / 64);
                mac.Update(buf, 0, n);
                output.Write(buf, 0, n);
                total += n;
                if (t != null) t.Report(total, -1);
            }
            FinishMac(mac, total);
            byte[] tag = mac.Finish();
            output.Write(tag, 0, 16);
        }

        private static int ReadFull(System.IO.Stream s, byte[] buf)
        {
            int got = 0;
            while (got < buf.Length)
            {
                int n = s.Read(buf, got, buf.Length - got);
                if (n <= 0) break;
                got += n;
            }
            return got;
        }

        /// <summary>
        /// Opens a sealed stream (ciphertext then tag) into output. The tag is verified over the
        /// whole input first (a second pass over a seekable stream), so nothing is written when
        /// it does not verify. Returns false for a wrong key or tampering.
        /// </summary>
        public static bool OpenStream(byte[] key, byte[] nonce24, System.IO.Stream sealedData, System.IO.Stream output, Hearth.Net.Transfer t)
        {
            long len = sealedData.Length;
            if (len < 16) return false;
            long ctLen = len - 16;
            byte[] sub, n12;
            XNonce(key, nonce24, out sub, out n12);
            byte[] polyKey = new byte[64];
            Block(sub, 0, n12, polyKey, 0);
            byte[] pk = new byte[32];
            Array.Copy(polyKey, pk, 32);

            Mac mac = new Mac(pk);
            sealedData.Position = 0;
            byte[] buf = new byte[Chunk];
            long left = ctLen;
            while (left > 0)
            {
                int want = (int)Math.Min(buf.Length, left);
                int got = 0;
                while (got < want)
                {
                    int r = sealedData.Read(buf, got, want - got);
                    if (r <= 0) return false;
                    got += r;
                }
                mac.Update(buf, 0, want);
                left -= want;
            }
            FinishMac(mac, ctLen);
            byte[] expect = mac.Finish();
            byte[] tag = new byte[16];
            int tg = 0;
            while (tg < 16) { int r = sealedData.Read(tag, tg, 16 - tg); if (r <= 0) return false; tg += r; }
            int diff = 0;
            for (int i = 0; i < 16; i++) diff |= expect[i] ^ tag[i];
            if (diff != 0) return false;

            sealedData.Position = 0;
            uint counter = 1;
            left = ctLen;
            long done = 0;
            while (left > 0)
            {
                if (t != null && t.Cancelled) throw new System.IO.IOException("cancelled");
                int want = (int)Math.Min(buf.Length, left);
                int got = 0;
                while (got < want)
                {
                    int r = sealedData.Read(buf, got, want - got);
                    if (r <= 0) return false;
                    got += r;
                }
                KeyStream(sub, counter, n12, buf, want);
                counter += (uint)((want + 63) / 64);
                output.Write(buf, 0, want);
                left -= want;
                done += want;
                if (t != null) t.Report(done, ctLen);
            }
            return true;
        }

        // ------------------------------------------------------------ AEAD

        private static byte[] MacData(byte[] aad, byte[] ct)
        {
            int padA = (16 - aad.Length % 16) % 16;
            int padC = (16 - ct.Length % 16) % 16;
            byte[] d = new byte[aad.Length + padA + ct.Length + padC + 16];
            Array.Copy(aad, 0, d, 0, aad.Length);
            Array.Copy(ct, 0, d, aad.Length + padA, ct.Length);
            int o = aad.Length + padA + ct.Length + padC;
            PutLe32(d, o, (uint)aad.Length);
            PutLe32(d, o + 8, (uint)ct.Length);
            return d;
        }

        /// <summary>ChaCha20-Poly1305 (RFC 8439). Returns ciphertext || tag.</summary>
        public static byte[] AeadSeal(byte[] key, byte[] nonce12, byte[] aad, byte[] plain)
        {
            byte[] polyKey = new byte[64];
            Block(key, 0, nonce12, polyKey, 0);
            byte[] pk = new byte[32];
            Array.Copy(polyKey, pk, 32);
            byte[] ct = new byte[plain.Length];
            Crypt(key, 1, nonce12, plain, ct);
            byte[] tag = Poly1305(pk, MacData(aad, ct));
            byte[] outp = new byte[ct.Length + 16];
            Array.Copy(ct, outp, ct.Length);
            Array.Copy(tag, 0, outp, ct.Length, 16);
            return outp;
        }

        /// <summary>Returns the plaintext, or null if the tag does not verify.</summary>
        public static byte[] AeadOpen(byte[] key, byte[] nonce12, byte[] aad, byte[] sealedData)
        {
            if (sealedData.Length < 16)
            {
                return null;
            }
            byte[] polyKey = new byte[64];
            Block(key, 0, nonce12, polyKey, 0);
            byte[] pk = new byte[32];
            Array.Copy(polyKey, pk, 32);
            byte[] ct = new byte[sealedData.Length - 16];
            Array.Copy(sealedData, ct, ct.Length);
            byte[] tag = Poly1305(pk, MacData(aad, ct));
            int diff = 0;
            for (int i = 0; i < 16; i++) diff |= tag[i] ^ sealedData[ct.Length + i];
            if (diff != 0)
            {
                return null;
            }
            byte[] plain = new byte[ct.Length];
            Crypt(key, 1, nonce12, ct, plain);
            return plain;
        }

        private static void XNonce(byte[] key, byte[] nonce24, out byte[] subKey, out byte[] nonce12)
        {
            byte[] n16 = new byte[16];
            Array.Copy(nonce24, n16, 16);
            subKey = HChaCha20(key, n16);
            nonce12 = new byte[12];
            Array.Copy(nonce24, 16, nonce12, 4, 8);
        }

        /// <summary>XChaCha20-Poly1305 with a 24-byte nonce and no associated data.</summary>
        public static byte[] Seal(byte[] key, byte[] nonce24, byte[] plain)
        {
            byte[] sub, n12;
            XNonce(key, nonce24, out sub, out n12);
            return AeadSeal(sub, n12, new byte[0], plain);
        }

        public static byte[] Open(byte[] key, byte[] nonce24, byte[] sealedData)
        {
            byte[] sub, n12;
            XNonce(key, nonce24, out sub, out n12);
            return AeadOpen(sub, n12, new byte[0], sealedData);
        }

        public static byte[] SealWithAad(byte[] key, byte[] nonce24, byte[] aad, byte[] plain)
        {
            byte[] sub, n12;
            XNonce(key, nonce24, out sub, out n12);
            return AeadSeal(sub, n12, aad, plain);
        }
    }
}
