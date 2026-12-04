using System;
using System.Security.Cryptography;

namespace Hearth.Crypto
{
    /// <summary>
    /// AES-GCM, implemented on top of the block cipher .NET 2.0 actually has
    /// (RijndaelManaged). TLS 1.2's AEAD suites are all GCM, and the 2.0 base
    /// library has no GCM of its own, so the two pieces it is built from live
    /// here: counter mode for the ciphertext, and GHASH for the tag.
    ///
    /// This is the part of the TLS stack that must be exactly right — a mistake
    /// here is not a bug, it is a broken cipher — so it is checked against the
    /// published NIST test vectors (see CryptoSelfTest).
    /// </summary>
    public sealed class AesGcm
    {
        private readonly ICryptoTransform block;

        public AesGcm(byte[] key)
        {
            if (key == null || (key.Length != 16 && key.Length != 24 && key.Length != 32))
            {
                throw new ArgumentException("AES key must be 16, 24 or 32 bytes");
            }
            RijndaelManaged aes = new RijndaelManaged();
            aes.KeySize = key.Length * 8;
            aes.BlockSize = 128;
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            block = aes.CreateEncryptor(key, new byte[16]);
        }

        private byte[] EncryptBlock(byte[] input)
        {
            byte[] output = new byte[16];
            block.TransformBlock(input, 0, 16, output, 0);
            return output;
        }

        /// <summary>Encrypt and produce the 16-byte authentication tag.</summary>
        public void Seal(
            byte[] nonce,
            byte[] aad,
            byte[] plaintext,
            int plaintextLength,
            byte[] ciphertext,
            int ciphertextOffset,
            byte[] tag,
            int tagOffset)
        {
            byte[] h = EncryptBlock(new byte[16]);
            byte[] j0 = InitialCounter(nonce);

            // Ciphertext = plaintext XOR the keystream from counter J0+1.
            byte[] counter = (byte[])j0.Clone();
            int offset = 0;
            while (offset < plaintextLength)
            {
                Increment(counter);
                byte[] pad = EncryptBlock(counter);
                int take = Math.Min(16, plaintextLength - offset);
                for (int i = 0; i < take; i++)
                {
                    ciphertext[ciphertextOffset + offset + i] = (byte)(plaintext[offset + i] ^ pad[i]);
                }
                offset += take;
            }

            byte[] s = GHash(h, aad, ciphertext, ciphertextOffset, plaintextLength);
            byte[] mask = EncryptBlock(j0);
            for (int i = 0; i < 16; i++)
            {
                tag[tagOffset + i] = (byte)(s[i] ^ mask[i]);
            }
        }

        /// <summary>Verify the tag, then decrypt. Returns false on a bad tag.</summary>
        public bool Open(
            byte[] nonce,
            byte[] aad,
            byte[] ciphertext,
            int ciphertextLength,
            byte[] plaintext,
            byte[] tag)
        {
            byte[] h = EncryptBlock(new byte[16]);
            byte[] j0 = InitialCounter(nonce);
            byte[] s = GHash(h, aad, ciphertext, 0, ciphertextLength);
            byte[] mask = EncryptBlock(j0);
            byte[] expected = new byte[16];
            for (int i = 0; i < 16; i++)
            {
                expected[i] = (byte)(s[i] ^ mask[i]);
            }
            if (!FixedTimeEquals(expected, tag))
            {
                return false;
            }

            byte[] counter = (byte[])j0.Clone();
            int offset = 0;
            while (offset < ciphertextLength)
            {
                Increment(counter);
                byte[] pad = EncryptBlock(counter);
                int take = Math.Min(16, ciphertextLength - offset);
                for (int i = 0; i < take; i++)
                {
                    plaintext[offset + i] = (byte)(ciphertext[offset + i] ^ pad[i]);
                }
                offset += take;
            }
            return true;
        }

        /// <summary>J0: for a 96-bit nonce that is the nonce followed by 0^31 || 1.</summary>
        private static byte[] InitialCounter(byte[] nonce)
        {
            if (nonce.Length == 12)
            {
                byte[] j0 = new byte[16];
                Array.Copy(nonce, j0, 12);
                j0[15] = 1;
                return j0;
            }
            // Longer or shorter nonces are GHASHed, per the spec.
            byte[] h = new byte[16];
            byte[] padded = Pad16(nonce);
            byte[] result = new byte[16];
            GHashInto(result, h, padded);
            byte[] lengths = new byte[16];
            WriteBitLength(lengths, 0, (long)nonce.Length * 8);
            byte[] final = new byte[16];
            for (int i = 0; i < 16; i++)
            {
                final[i] = (byte)(result[i] ^ lengths[i]);
            }
            return final;
        }

        private static void Increment(byte[] counter)
        {
            // Only the low 32 bits are incremented, which is what GCM specifies.
            for (int i = 15; i >= 12; i--)
            {
                counter[i]++;
                if (counter[i] != 0)
                {
                    return;
                }
            }
        }

        private static byte[] GHash(byte[] h, byte[] aad, byte[] ciphertext, int ciphertextOffset, int ciphertextLength)
        {
            byte[] y = new byte[16];
            // AAD, zero-padded to a block boundary.
            byte[] aadPadded = Pad16(aad ?? new byte[0]);
            for (int i = 0; i < aadPadded.Length; i += 16)
            {
                XorBlock(y, aadPadded, i);
                Multiply(y, h);
            }
            // Ciphertext, zero-padded.
            byte[] c = new byte[ciphertextLength];
            Array.Copy(ciphertext, ciphertextOffset, c, 0, ciphertextLength);
            byte[] cPadded = Pad16(c);
            for (int i = 0; i < cPadded.Length; i += 16)
            {
                XorBlock(y, cPadded, i);
                Multiply(y, h);
            }
            // Lengths in bits.
            byte[] lengths = new byte[16];
            WriteBitLength(lengths, 0, (long)(aad == null ? 0 : aad.Length) * 8);
            WriteBitLength(lengths, 8, (long)ciphertextLength * 8);
            XorBlock(y, lengths, 0);
            Multiply(y, h);
            return y;
        }

        private static void GHashInto(byte[] into, byte[] h, byte[] data)
        {
            for (int i = 0; i < data.Length; i += 16)
            {
                XorBlock(into, data, i);
                Multiply(into, h);
            }
        }

        private static byte[] Pad16(byte[] data)
        {
            if (data.Length == 0)
            {
                return new byte[0];
            }
            int blocks = (data.Length + 15) / 16;
            byte[] padded = new byte[blocks * 16];
            Array.Copy(data, padded, data.Length);
            return padded;
        }

        private static void XorBlock(byte[] into, byte[] other, int offset)
        {
            for (int i = 0; i < 16; i++)
            {
                into[i] ^= other[offset + i];
            }
        }

        private static void WriteBitLength(byte[] into, int offset, long bits)
        {
            for (int i = 0; i < 8; i++)
            {
                into[offset + 7 - i] = (byte)(bits >> (8 * i));
            }
        }

        /// <summary>Y = Y · H in GF(2^128), with the GCM bit ordering.</summary>
        private static void Multiply(byte[] y, byte[] h)
        {
            byte[] z = new byte[16];
            byte[] v = (byte[])h.Clone();
            for (int i = 0; i < 128; i++)
            {
                if ((y[i >> 3] & (1 << (7 - (i & 7)))) != 0)
                {
                    for (int j = 0; j < 16; j++)
                    {
                        z[j] ^= v[j];
                    }
                }
                bool lsb = (v[15] & 1) != 0;
                ShiftRight(v);
                if (lsb)
                {
                    v[0] ^= 0xe1;
                }
            }
            Array.Copy(z, y, 16);
        }

        private static void ShiftRight(byte[] v)
        {
            int carry = 0;
            for (int i = 0; i < 16; i++)
            {
                int next = v[i] & 1;
                v[i] = (byte)((v[i] >> 1) | (carry << 7));
                carry = next;
            }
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
