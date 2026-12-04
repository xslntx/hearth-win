using System;
using System.Collections.Generic;

namespace Hearth.Crypto
{
    public enum TlsHandshakeType
    {
        ClientHello = 1,
        ServerHello = 2,
        Certificate = 11,
        ServerKeyExchange = 12,
        ServerHelloDone = 14,
        ClientKeyExchange = 16,
        Finished = 20,
    }

    /// <summary>One handshake message: a type, a 24-bit length, and a body.</summary>
    public sealed class TlsHandshake
    {
        public readonly TlsHandshakeType Type;
        public readonly byte[] Body;

        public TlsHandshake(TlsHandshakeType type, byte[] body)
        {
            Type = type;
            Body = body;
        }

        public byte[] Encode()
        {
            return new TlsWriter()
                .UInt8((int)Type)
                .UInt24(Body.Length)
                .Raw(Body)
                .ToArray();
        }

        /// <summary>
        /// Split one message out of a buffer. `consumed` reports how many bytes it
        /// used, so a caller can walk the records of a flight.
        /// </summary>
        public static TlsHandshake Decode(byte[] data, int offset, out int consumed)
        {
            TlsReader reader = new TlsReader(Slice(data, offset));
            TlsHandshakeType type = (TlsHandshakeType)reader.UInt8();
            int length = reader.UInt24();
            byte[] body = reader.Bytes(length);
            consumed = 4 + length;
            return new TlsHandshake(type, body);
        }

        private static byte[] Slice(byte[] data, int offset)
        {
            byte[] result = new byte[data.Length - offset];
            Array.Copy(data, offset, result, 0, result.Length);
            return result;
        }
    }

    /// <summary>The ClientHello we send: TLS 1.2, one AEAD suite, one curve.</summary>
    public static class ClientHello
    {
        /// <summary>TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256 (RFC 5289).</summary>
        public const int SuiteEcdheRsaAes128GcmSha256 = 0xc02f;

        /// <summary>TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256 — the same record layer, ECDSA certificate.</summary>
        public const int SuiteEcdheEcdsaAes128GcmSha256 = 0xc02b;

        /// <summary>Named curve secp256r1 (RFC 4492).</summary>
        public const int CurveSecp256r1 = 23;

        /// <summary>
        /// A TLS 1.2 ClientHello. Deliberately no `key_share` extension: that is
        /// TLS 1.3, and a 1.2 server answers a hello carrying it with an alert.
        /// `signature_algorithms` is not optional in practice — without it a 1.2
        /// server assumes SHA-1, which modern servers refuse. `server_name` is
        /// what lets a host serving many sites choose a certificate at all; without
        /// it the handshake fails outright.
        /// </summary>
        public static byte[] Build(byte[] random, byte[] sessionId, string hostName)
        {
            // Both AEAD suites share the same record layer (AES-128-GCM, SHA-256
            // PRF); they differ only in the certificate type. The real server has
            // an ECDSA certificate, so c02b is the one that actually gets chosen.
            byte[] suites = new byte[] { 0xc0, 0x2b, 0xc0, 0x2f };
            byte[] compression = new byte[] { 0 };

            byte[] hostBytes = Ascii(hostName);
            byte[] serverName = new TlsWriter()
                .UInt8(0)                        // name_type: host_name
                .Vector16(hostBytes)
                .ToArray();
            byte[] extServerName = new TlsWriter().UInt16(0).Vector16(
                new TlsWriter().Vector16(serverName).ToArray()).ToArray();

            byte[] groups = new TlsWriter().UInt16(2).UInt16(CurveSecp256r1).ToArray();
            byte[] extGroups = new TlsWriter().UInt16(10).Vector16(groups).ToArray();

            byte[] formats = new TlsWriter().UInt8(1).UInt8(0).ToArray(); // uncompressed
            byte[] extFormats = new TlsWriter().UInt16(11).Vector16(formats).ToArray();

            byte[] algorithms = new TlsWriter()
                .UInt16(4)
                .UInt16(0x0403)   // ecdsa_secp256r1_sha256
                .UInt16(0x0401)   // rsa_pkcs1_sha256
                .ToArray();
            byte[] extAlgorithms = new TlsWriter().UInt16(13).Vector16(algorithms).ToArray();

            // Empty renegotiation_info, which servers expect to see.
            byte[] extRenegotiation = new TlsWriter().UInt16(0xff01).Vector16(new byte[] { 0 }).ToArray();

            byte[] extensions = Concat(
                Concat(extServerName, extGroups),
                Concat(extFormats, Concat(extAlgorithms, extRenegotiation)));

            byte[] body = new TlsWriter()
                .UInt8(3).UInt8(3)          // version: TLS 1.2
                .Raw(random)                 // 32 bytes
                .Vector8(sessionId)
                .Vector16(suites)
                .Vector8(compression)
                .Vector16(extensions)
                .ToArray();

            return new TlsHandshake(TlsHandshakeType.ClientHello, body).Encode();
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

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] result = new byte[a.Length + b.Length];
            Array.Copy(a, 0, result, 0, a.Length);
            Array.Copy(b, 0, result, a.Length, b.Length);
            return result;
        }
    }

    /// <summary>What the server chose, read back off the wire.</summary>
    public sealed class ServerHelloMessage
    {
        public byte VersionMajor;
        public byte VersionMinor;
        public byte[] Random;
        public byte[] SessionId;
        public int CipherSuite;
        public byte Compression;

        public static ServerHelloMessage Parse(byte[] body)
        {
            TlsReader reader = new TlsReader(body);
            ServerHelloMessage hello = new ServerHelloMessage();
            hello.VersionMajor = reader.UInt8();
            hello.VersionMinor = reader.UInt8();
            hello.Random = reader.Bytes(32);
            hello.SessionId = reader.Vector8();
            hello.CipherSuite = reader.UInt16();
            hello.Compression = reader.UInt8();
            if (hello.VersionMajor != 3)
            {
                throw new TlsException("server did not answer with TLS 3.x");
            }
            return hello;
        }
    }

    /// <summary>The server's certificate chain, in DER, leaf first.</summary>
    public sealed class CertificateMessage
    {
        public readonly List<byte[]> Chain = new List<byte[]>();

        public static CertificateMessage Parse(byte[] body)
        {
            TlsReader reader = new TlsReader(body);
            byte[] list = reader.Vector24();
            TlsReader entries = new TlsReader(list);
            CertificateMessage message = new CertificateMessage();
            while (entries.Remaining > 0)
            {
                message.Chain.Add(entries.Vector24());
            }
            if (message.Chain.Count == 0)
            {
                throw new TlsException("the server sent an empty certificate chain");
            }
            return message;
        }
    }

    /// <summary>The ECDHE public key and the signature that binds it to the certificate.</summary>
    public sealed class ServerKeyExchangeMessage
    {
        public int CurveType;
        public int NamedCurve;
        public byte[] PublicKey;
        public int SignatureAlgorithm;
        public byte[] Signature;
        /// <summary>The exact bytes that were signed.</summary>
        public byte[] SignedParams;

        public static ServerKeyExchangeMessage Parse(byte[] body)
        {
            TlsReader reader = new TlsReader(body);
            ServerKeyExchangeMessage message = new ServerKeyExchangeMessage();
            message.CurveType = reader.UInt8();
            if (message.CurveType != 3)
            {
                throw new TlsException("only named curves are supported");
            }
            message.NamedCurve = reader.UInt16();
            message.PublicKey = reader.Vector8();
            message.SignatureAlgorithm = reader.UInt16();
            message.Signature = reader.Vector16();
            // What was signed is everything before the signature fields:
            // curve_type(1) + named_curve(2) + point(1 length + N bytes).
            int signedLength = message.PublicKey.Length + 4;
            message.SignedParams = new byte[signedLength];
            Array.Copy(body, 0, message.SignedParams, 0, signedLength);
            if (message.NamedCurve != ClientHello.CurveSecp256r1)
            {
                throw new TlsException("the server chose a curve we did not offer");
            }
            return message;
        }
    }

    /// <summary>Our half of the key exchange: the ECDHE public key.</summary>
    public static class ClientKeyExchange
    {
        public static byte[] Build(byte[] publicKey)
        {
            byte[] body = new TlsWriter().Vector8(publicKey).ToArray();
            return new TlsHandshake(TlsHandshakeType.ClientKeyExchange, body).Encode();
        }
    }

    /// <summary>ChangeCipherSpec: a single 0x01 byte, sent in the clear.</summary>
    public static class ChangeCipherSpec
    {
        public static byte[] Build()
        {
            return new byte[] { 0x01 };
        }
    }

    /// <summary>Finished: 12 bytes of verify_data over the handshake transcript.</summary>
    public static class Finished
    {
        public static byte[] Build(byte[] masterSecret, bool fromClient, byte[] transcriptHash)
        {
            byte[] verify = TlsPrf.Finished(
                masterSecret,
                fromClient ? "client finished" : "server finished",
                transcriptHash);
            return new TlsHandshake(TlsHandshakeType.Finished, verify).Encode();
        }
    }
}
