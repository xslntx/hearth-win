using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Hearth.Crypto
{
    /// <summary>
    /// A TLS 1.2 client for one suite: TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256.
    ///
    /// Written because the 9x tier has no TLS in the OS and no library to link.
    /// The pieces underneath (AES-GCM, P-256, the PRF, the record layer, the
    /// handshake messages) are each verified separately; this is the state machine
    /// that drives them over a socket.
    /// </summary>
    public sealed class TlsClient
    {
        private const byte VersionMajor = 3;
        private const byte VersionMinor = 3;

        private readonly string host;
        private readonly int port;
        private TcpClient socket;
        private NetworkStream stream;

        private TlsRecordLayer writer;
        private TlsRecordLayer reader;
        private readonly MemoryStream transcript = new MemoryStream();
        private readonly List<byte> handshakeBuffer = new List<byte>();

        public TlsClient(string host, int port)
        {
            this.host = host;
            this.port = port;
        }

        public string NegotiatedSuite;
        public string PeerFingerprint;
        public string PeerKeyType;
        public bool PeerSignatureVerified;
        public bool PeerNameMatches;
        public string PeerDnsNames;
        public long PeerNotAfter;

        /// <summary>Run the handshake. Throws TlsException if anything does not check out.</summary>
        public void Connect()
        {
            socket = new TcpClient();
            socket.Connect(host, port);
            socket.NoDelay = true;
            // Never hang forever on a stalled peer.
            socket.ReceiveTimeout = 15000;
            socket.SendTimeout = 15000;
            stream = socket.GetStream();

            byte[] clientRandom = RandomBytes(32);

            // Our ECDHE key pair.
            BigInt privateKey = RandomScalar();
            EcPoint publicPoint = EcP256.Multiply(privateKey, EcP256.BasePoint());
            byte[] publicKey = EncodePoint(publicPoint);

            byte[] clientHello = ClientHello.Build(clientRandom, new byte[0], host);
            Record(TlsContentType.Handshake, clientHello);

            // The server's flight.
            ServerHelloMessage serverHello = null;
            CertificateMessage certificates = null;
            ServerKeyExchangeMessage keyExchange = null;
            bool done = false;
            while (!done)
            {
                TlsContentType type;
                byte[] payload = ReadRecord(out type);
                if (type != TlsContentType.Handshake)
                {
                    throw new TlsException("expected a handshake record, got " + type +
                        " (" + Hex(payload) + ")");
                }
                Append(payload);
                TlsHandshake message;
                while ((message = NextHandshake()) != null)
                {
                    if (message.Type == TlsHandshakeType.ServerHello)
                    {
                        serverHello = ServerHelloMessage.Parse(message.Body);
                    }
                    else if (message.Type == TlsHandshakeType.Certificate)
                    {
                        certificates = CertificateMessage.Parse(message.Body);
                    }
                    else if (message.Type == TlsHandshakeType.ServerKeyExchange)
                    {
                        keyExchange = ServerKeyExchangeMessage.Parse(message.Body);
                    }
                    else if (message.Type == TlsHandshakeType.ServerHelloDone)
                    {
                        done = true;
                    }
                }
            }

            if (serverHello == null || certificates == null || keyExchange == null)
            {
                throw new TlsException("the server's flight was incomplete");
            }
            if (serverHello.CipherSuite != ClientHello.SuiteEcdheRsaAes128GcmSha256 &&
                serverHello.CipherSuite != ClientHello.SuiteEcdheEcdsaAes128GcmSha256)
            {
                throw new TlsException("the server chose an unsupported cipher suite");
            }

            // Check the server really holds the key in the certificate it sent, and
            // that the certificate is for the host we asked for.
            VerifyServer(certificates, keyExchange, serverHello, clientRandom, serverHello.Random);

            // Pre-master secret from ECDHE.
            EcPoint theirPoint = DecodePoint(keyExchange.PublicKey);
            byte[] preMaster = EcP256.SharedSecret(privateKey, theirPoint);
            byte[] master = TlsPrf.MasterSecret(preMaster, clientRandom, serverHello.Random);

            byte[] keyBlock = TlsPrf.KeyBlock(master, serverHello.Random, clientRandom, 40);
            byte[] clientKey = Slice(keyBlock, 0, 16);
            byte[] serverKey = Slice(keyBlock, 16, 16);
            byte[] clientIv = Slice(keyBlock, 32, 4);
            byte[] serverIv = Slice(keyBlock, 36, 4);

            // Our key exchange, then the switch to encrypted records.
            byte[] clientKeyExchange = ClientKeyExchange.Build(publicKey);
            Record(TlsContentType.Handshake, clientKeyExchange);

            writer = new TlsRecordLayer(clientKey, clientIv);
            reader = new TlsRecordLayer(serverKey, serverIv);

            Record(TlsContentType.ChangeCipherSpec, ChangeCipherSpec.Build());

            byte[] clientFinished = Finished.Build(master, true, TranscriptHash());
            RecordEncrypted(TlsContentType.Handshake, clientFinished);

            // The server's ChangeCipherSpec and Finished. A TLS 1.2 server may send
            // other handshake messages first (a NewSessionTicket, for instance), so
            // read past anything that is not the CCS rather than assuming the order.
            TlsContentType ccsType;
            while (true)
            {
                byte[] record = ReadRecord(out ccsType);
                if (ccsType == TlsContentType.ChangeCipherSpec)
                {
                    break;
                }
                if (ccsType == TlsContentType.Alert)
                {
                    throw new TlsException("the server sent an alert (" + Hex(record) + ")");
                }
                // Anything else (NewSessionTicket, a renegotiation hello) is not
                // needed for this handshake.
            }
            TlsContentType finishedType;
            byte[] serverFinishedRecord = ReadRecord(out finishedType);
            if (finishedType != TlsContentType.Handshake)
            {
                throw new TlsException("expected the server's Finished");
            }
            int finishedConsumed;
            TlsHandshake serverFinished = TlsHandshake.Decode(serverFinishedRecord, 0, out finishedConsumed);
            if (serverFinished.Type != TlsHandshakeType.Finished)
            {
                throw new TlsException("the server's Finished was not a Finished");
            }
            byte[] expected = TlsPrf.Finished(master, "server finished", TranscriptHash());
            if (!Same(expected, serverFinished.Body))
            {
                throw new TlsException("the server's Finished did not verify");
            }
            NegotiatedSuite = serverHello.CipherSuite == ClientHello.SuiteEcdheEcdsaAes128GcmSha256
                ? "ECDHE-ECDSA-AES128-GCM-SHA256"
                : "ECDHE-RSA-AES128-GCM-SHA256";
        }

        private void VerifyServer(CertificateMessage certificates, ServerKeyExchangeMessage keyExchange, ServerHelloMessage serverHello, byte[] clientRandom, byte[] serverRandom)
        {
            byte[] leaf = certificates.Chain[0];
            PeerFingerprint = CertificateVerify.Fingerprint(leaf);

            // The signature covers client_random || server_random || the parameters.
            byte[] signed = Concat(Concat(clientRandom, serverRandom), keyExchange.SignedParams);

            bool ecdsa = CertificateVerify.IsEcdsaCertificate(leaf);
            if (ecdsa)
            {
                if (serverHello.CipherSuite != ClientHello.SuiteEcdheEcdsaAes128GcmSha256)
                {
                    throw new TlsException("an ECDSA certificate with an RSA cipher suite");
                }
                if (keyExchange.SignatureAlgorithm != 0x0403)
                {
                    throw new TlsException("the server signed with an algorithm we do not verify (0x" +
                        keyExchange.SignatureAlgorithm.ToString("x4") + ")");
                }
                EcPoint publicPoint = CertificateVerify.EcPublicPoint(leaf);
                PeerKeyType = "ECDSA P-256";
                PeerSignatureVerified = CertificateVerify.VerifyEcdsaSignature(publicPoint, signed, keyExchange.Signature);
            }
            else
            {
                if (serverHello.CipherSuite != ClientHello.SuiteEcdheRsaAes128GcmSha256)
                {
                    throw new TlsException("an RSA certificate with an ECDSA cipher suite");
                }
                if (keyExchange.SignatureAlgorithm != 0x0401)
                {
                    throw new TlsException("the server signed with an algorithm we do not verify (0x" +
                        keyExchange.SignatureAlgorithm.ToString("x4") + ")");
                }
                RsaPublicKey key = CertificateVerify.PublicKey(leaf);
                PeerKeyType = "RSA " + key.Bits + " bit";
                PeerSignatureVerified = CertificateVerify.VerifySignature(key, signed, keyExchange.Signature);
            }
            if (!PeerSignatureVerified)
            {
                throw new TlsException("the server's key exchange signature did not verify");
            }

            List<string> names = CertificateVerify.DnsNames(leaf);
            PeerDnsNames = string.Join(", ", names.ToArray());
            PeerNameMatches = MatchesHost(names, host);
            if (!PeerNameMatches)
            {
                throw new TlsException("the certificate is not valid for " + host);
            }

            long notBefore;
            long notAfter;
            CertificateVerify.Validity(leaf, out notBefore, out notAfter);
            PeerNotAfter = notAfter;
            long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            if (now < notBefore || now > notAfter)
            {
                throw new TlsException("the certificate is not currently valid");
            }

            // The chain must lead to a root the operating system trusts, unless the
            // user has pinned exactly this certificate for this host (the escape hatch for
            // systems whose CryptoAPI cannot verify the chain, such as ECDSA chains on XP).
            if (!SkipChainCheck)
            {
                string problem = ForceChainFailure ? "failure forced by a test" : ChainValidator.Validate(certificates.Chain);
                if (problem == null)
                {
                    ChainTrusted = true;
                }
                else
                {
                    string pin;
                    if (Pins != null && Pins.TryGetValue(host.ToLowerInvariant(), out pin) && pin == PeerFingerprint)
                    {
                        PinMatched = true;
                    }
                    else
                    {
                        TlsException bad = new TlsException("the certificate chain is not trusted: " + problem);
                        bad.Fingerprint = PeerFingerprint;
                        throw bad;
                    }
                }
            }
        }

        /// <summary>host (lower case) to the pinned leaf fingerprint the user accepted.</summary>
        public static System.Collections.Generic.Dictionary<string, string> Pins;
        public static bool ForceChainFailure;
        public bool PinMatched;

        /// <summary>Test hook only: lets the live test run against a private CA.</summary>
        public static bool SkipChainCheck;
        public bool ChainTrusted;

        /// <summary>How long a Read may wait for the peer. 0 = forever.</summary>
        public void SetReadTimeout(int milliseconds)
        {
            if (socket != null)
            {
                socket.ReceiveTimeout = milliseconds;
            }
        }

        private static bool MatchesHost(List<string> names, string host)
        {
            foreach (string name in names)
            {
                if (string.Equals(name, host, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                // A wildcard covers exactly one label: *.example.com matches a.example.com.
                if (name.StartsWith("*.", StringComparison.Ordinal))
                {
                    string suffix = name.Substring(1);
                    if (host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                        host.Length > suffix.Length &&
                        host.Substring(0, host.Length - suffix.Length).IndexOf('.') < 0)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Send an application-data record. The caller writes HTTP bytes.</summary>
        public void Write(byte[] data)
        {
            RecordEncrypted(TlsContentType.ApplicationData, data);
        }

        /// <summary>Read one application-data record, or null when the server closes.</summary>
        public byte[] Read()
        {
            try
            {
                TlsContentType type;
                byte[] payload = ReadRecord(out type);
                if (type == TlsContentType.Alert)
                {
                    return null;
                }
                if (type != TlsContentType.ApplicationData)
                {
                    throw new TlsException("unexpected record type " + type);
                }
                return payload;
            }
            catch (IOException)
            {
                return null;
            }
        }

        public void Close()
        {
            try
            {
                if (stream != null)
                {
                    stream.Close();
                }
                if (socket != null)
                {
                    socket.Close();
                }
            }
            catch (IOException)
            {
                /* going away anyway */
            }
        }

        // --- records ------------------------------------------------------------

        private void Record(TlsContentType type, byte[] payload)
        {
            if (type == TlsContentType.Handshake)
            {
                AppendSent(payload);
            }
            WriteRecord(type, payload);
        }

        private void RecordEncrypted(TlsContentType type, byte[] payload)
        {
            if (type == TlsContentType.Handshake)
            {
                AppendSent(payload);
            }
            byte[] protectedPayload = writer.Protect(type, payload, payload.Length, VersionMajor, VersionMinor);
            WriteRecord(type, protectedPayload);
        }

        private void WriteRecord(TlsContentType type, byte[] payload)
        {
            byte[] header = new byte[5];
            header[0] = (byte)type;
            header[1] = VersionMajor;
            header[2] = VersionMinor;
            header[3] = (byte)(payload.Length >> 8);
            header[4] = (byte)payload.Length;
            stream.Write(header, 0, header.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }

        private byte[] ReadRecord(out TlsContentType type)
        {
            byte[] header = ReadExactly(5);
            type = (TlsContentType)header[0];
            int length = (header[3] << 8) | header[4];
            byte[] payload = ReadExactly(length);
            if (reader != null && (type == TlsContentType.Handshake || type == TlsContentType.ApplicationData))
            {
                return reader.Unprotect(type, payload, payload.Length, VersionMajor, VersionMinor);
            }
            return payload;
        }

        private byte[] ReadExactly(int count)
        {
            byte[] buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int got = stream.Read(buffer, read, count - read);
                if (got <= 0)
                {
                    throw new TlsException("the connection closed mid-record");
                }
                read += got;
            }
            return buffer;
        }

        // --- handshake plumbing -------------------------------------------------

        private void Append(byte[] payload)
        {
            handshakeBuffer.AddRange(payload);
            transcript.Write(payload, 0, payload.Length);
        }

        /// <summary>
        /// A handshake message we sent goes into the transcript but not the parse
        /// buffer. The transcript is both directions — that is what the Finished
        /// hash covers, and leaving our own messages out makes it fail.
        /// </summary>
        private void AppendSent(byte[] payload)
        {
            transcript.Write(payload, 0, payload.Length);
        }

        /// <summary>Pull the next complete handshake message out of the buffer.</summary>
        private TlsHandshake NextHandshake()
        {
            if (handshakeBuffer.Count < 4)
            {
                return null;
            }
            byte[] buffer = handshakeBuffer.ToArray();
            int length = (buffer[1] << 16) | (buffer[2] << 8) | buffer[3];
            if (buffer.Length < 4 + length)
            {
                return null;
            }
            int consumed;
            TlsHandshake message = TlsHandshake.Decode(buffer, 0, out consumed);
            handshakeBuffer.RemoveRange(0, consumed);
            return message;
        }

        private byte[] TranscriptHash()
        {
            return CertificateVerify.Sha256(transcript.ToArray());
        }

        // --- helpers ------------------------------------------------------------

        private static BigInt RandomScalar()
        {
            while (true)
            {
                BigInt candidate = BigInt.Mod(BigInt.FromBytes(RandomBytes(32)), EcP256.N);
                if (!candidate.IsZero)
                {
                    return candidate;
                }
            }
        }

        private static byte[] RandomBytes(int count)
        {
            byte[] bytes = new byte[count];
            // RNGCryptoServiceProvider is not IDisposable in .NET 2.0.
            RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider();
            rng.GetBytes(bytes);
            return bytes;
        }

        private static byte[] EncodePoint(EcPoint point)
        {
            byte[] encoded = new byte[65];
            encoded[0] = 0x04;
            Array.Copy(point.X.ToBytes(32), 0, encoded, 1, 32);
            Array.Copy(point.Y.ToBytes(32), 0, encoded, 33, 32);
            return encoded;
        }

        private static EcPoint DecodePoint(byte[] encoded)
        {
            if (encoded.Length != 65 || encoded[0] != 0x04)
            {
                throw new TlsException("only uncompressed P-256 points are supported");
            }
            return new EcPoint(
                BigInt.FromBytes(Slice(encoded, 1, 32)),
                BigInt.FromBytes(Slice(encoded, 33, 32)));
        }

        private static byte[] Slice(byte[] data, int offset, int length)
        {
            byte[] result = new byte[length];
            Array.Copy(data, offset, result, 0, length);
            return result;
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] result = new byte[a.Length + b.Length];
            Array.Copy(a, 0, result, 0, a.Length);
            Array.Copy(b, 0, result, a.Length, b.Length);
            return result;
        }

        private static string Hex(byte[] bytes)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2"));
            }
            return sb.ToString();
        }

        private static bool Same(byte[] a, byte[] b)        {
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

    /// <summary>HTTP/1.1 over the TLS client — enough for the Hearth API.</summary>
    public static class TlsHttp
    {
        public static string Get(string host, string path)
        {
            TlsClient client = new TlsClient(host, 443);
            try
            {
                client.Connect();
                string request = "GET " + path + " HTTP/1.1\r\n" +
                    "Host: " + host + "\r\n" +
                    "User-Agent: Hearth-Win/0.1\r\n" +
                    "Accept: application/json\r\n" +
                    "Connection: close\r\n\r\n";
                client.Write(Encoding.ASCII.GetBytes(request));
                MemoryStream body = new MemoryStream();
                while (true)
                {
                    byte[] chunk = client.Read();
                    if (chunk == null)
                    {
                        break;
                    }
                    body.Write(chunk, 0, chunk.Length);
                }
                return Encoding.UTF8.GetString(body.ToArray());
            }
            finally
            {
                client.Close();
            }
        }
    }
}
