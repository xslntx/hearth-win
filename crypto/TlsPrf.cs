using System;
using System.Security.Cryptography;

namespace Hearth.Crypto
{
    /// <summary>
    /// The TLS 1.2 key schedule: PRF(secret, label, seed) = P_SHA256(secret, label + seed),
    /// with P_hash built from HMAC-SHA256 (RFC 5246 §5).
    ///
    /// Every key in a TLS session comes out of this — the master secret, the key
    /// block, the Finished verify_data — so it is checked before anything is built
    /// on it. RFC 5246 publishes no vectors, so the checks here rebuild the
    /// construction by hand with HMAC-SHA256 and compare (see CryptoSelfTest).
    /// </summary>
    public static class TlsPrf
    {
        /// <summary>P_hash: A(1)…A(n) chained HMACs, concatenated until `length` bytes.</summary>
        public static byte[] PHash(byte[] secret, byte[] seed, int length)
        {
            byte[] output = new byte[length];
            int written = 0;
            byte[] a = seed;
            while (written < length)
            {
                a = Hmac(secret, a);                       // A(i) = HMAC(secret, A(i-1))
                byte[] block = Hmac(secret, Concat(a, seed)); // HMAC(secret, A(i) + seed)
                int take = Math.Min(block.Length, length - written);
                Array.Copy(block, 0, output, written, take);
                written += take;
            }
            return output;
        }

        public static byte[] Prf(byte[] secret, string label, byte[] seed, int length)
        {
            byte[] labelBytes = new byte[label.Length];
            for (int i = 0; i < label.Length; i++)
            {
                labelBytes[i] = (byte)label[i];
            }
            return PHash(secret, Concat(labelBytes, seed), length);
        }

        /// <summary>The 48-byte master secret from the pre-master secret.</summary>
        public static byte[] MasterSecret(byte[] preMaster, byte[] clientRandom, byte[] serverRandom)
        {
            return Prf(preMaster, "master secret", Concat(clientRandom, serverRandom), 48);
        }

        /// <summary>
        /// The key block for the negotiated suite: client and server write keys,
        /// then their fixed IVs (the GCM salt is 4 bytes here).
        /// </summary>
        public static byte[] KeyBlock(byte[] master, byte[] serverRandom, byte[] clientRandom, int length)
        {
            return Prf(master, "key expansion", Concat(serverRandom, clientRandom), length);
        }

        public static byte[] Finished(byte[] master, string which, byte[] transcriptHash)
        {
            return Prf(master, which, transcriptHash, 12);
        }

        private static byte[] Hmac(byte[] key, byte[] data)
        {
            using (HMACSHA256 hmac = new HMACSHA256(key))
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
    }
}
