using System;

namespace Hearth.Crypto
{
    public enum TlsContentType
    {
        ChangeCipherSpec = 20,
        Alert = 21,
        Handshake = 22,
        ApplicationData = 23,
    }

    /// <summary>
    /// The TLS 1.2 record layer for an AEAD suite (AES-128-GCM), which is what
    /// TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256 uses (RFC 5288).
    ///
    /// On the wire an encrypted record's payload is:
    ///     nonce_explicit(8) || ciphertext || tag(16)
    /// with
    ///     nonce = salt(4, from the key block) || nonce_explicit(8)
    ///     aad   = seq_num(8) || type(1) || version(2) || plaintext_length(2)
    ///
    /// The sequence number is not transmitted: it is implied by how many records
    /// have been sent, so both ends have to count identically or the tag fails.
    /// That is deliberate — it stops records being reordered or dropped — and it
    /// is why the counter is part of this class rather than the caller's business.
    /// </summary>
    public sealed class TlsRecordLayer
    {
        public const int TagLength = 16;
        public const int ExplicitNonceLength = 8;

        private readonly AesGcm cipher;
        private readonly byte[] salt;
        private ulong writeSequence;
        private ulong readSequence;

        public TlsRecordLayer(byte[] writeKey, byte[] fixedIv)
        {
            if (fixedIv.Length != 4)
            {
                throw new ArgumentException("the GCM salt is 4 bytes");
            }
            cipher = new AesGcm(writeKey);
            salt = (byte[])fixedIv.Clone();
        }

        /// <summary>Records sent so far — the write half of the sequence number.</summary>
        public ulong Sequence
        {
            get { return writeSequence; }
        }

        public ulong ReadSequence
        {
            get { return readSequence; }
        }

        /// <summary>Protect one record, advancing the write sequence.</summary>
        public byte[] Protect(TlsContentType type, byte[] plaintext, int plaintextLength, byte versionMajor, byte versionMinor)
        {
            byte[] nonce = new byte[12];
            Array.Copy(salt, nonce, 4);
            WriteUInt64(nonce, 4, writeSequence);

            byte[] aad = Aad(writeSequence, type, plaintextLength, versionMajor, versionMinor);

            byte[] output = new byte[ExplicitNonceLength + plaintextLength + TagLength];
            Array.Copy(nonce, 4, output, 0, ExplicitNonceLength); // nonce_explicit
            byte[] tag = new byte[TagLength];
            cipher.Seal(nonce, aad, plaintext, plaintextLength, output, ExplicitNonceLength, tag, 0);
            Array.Copy(tag, 0, output, ExplicitNonceLength + plaintextLength, TagLength);

            writeSequence++;
            return output;
        }

        /// <summary>Unprotect one record, advancing the read sequence. Throws if the tag does not verify.</summary>
        public byte[] Unprotect(TlsContentType type, byte[] record, int recordLength, byte versionMajor, byte versionMinor)
        {
            if (recordLength < ExplicitNonceLength + TagLength)
            {
                throw new TlsException("record too short to be an AEAD record");
            }
            int ciphertextLength = recordLength - ExplicitNonceLength - TagLength;

            byte[] nonce = new byte[12];
            Array.Copy(salt, nonce, 4);
            Array.Copy(record, 0, nonce, 4, ExplicitNonceLength);

            byte[] aad = Aad(readSequence, type, ciphertextLength, versionMajor, versionMinor);

            byte[] ciphertext = new byte[ciphertextLength];
            Array.Copy(record, ExplicitNonceLength, ciphertext, 0, ciphertextLength);
            byte[] tag = new byte[TagLength];
            Array.Copy(record, ExplicitNonceLength + ciphertextLength, tag, 0, TagLength);

            byte[] plaintext = new byte[ciphertextLength];
            if (!cipher.Open(nonce, aad, ciphertext, ciphertextLength, plaintext, tag))
            {
                throw new TlsException("record authentication failed");
            }
            readSequence++;
            return plaintext;
        }

        private static byte[] Aad(ulong seq, TlsContentType type, int plaintextLength, byte versionMajor, byte versionMinor)
        {
            byte[] aad = new byte[13];
            WriteUInt64(aad, 0, seq);
            aad[8] = (byte)type;
            aad[9] = versionMajor;
            aad[10] = versionMinor;
            aad[11] = (byte)(plaintextLength >> 8);
            aad[12] = (byte)plaintextLength;
            return aad;
        }

        private static void WriteUInt64(byte[] into, int offset, ulong value)
        {
            for (int i = 0; i < 8; i++)
            {
                into[offset + 7 - i] = (byte)(value >> (8 * i));
            }
        }
    }

    /// <summary>Anything the TLS layer refuses to accept.</summary>
    public sealed class TlsException : Exception
    {
        /// <summary>Set when the certificate chain was not trusted: SHA-256 of the leaf, lower-case hex.</summary>
        public string Fingerprint = "";

        public TlsException(string message) : base(message)
        {
        }
    }
}
