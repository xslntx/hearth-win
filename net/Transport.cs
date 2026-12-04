using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Hearth.Crypto;

namespace Hearth.Net
{
    /// <summary>
    /// Opens a byte stream to a server: plain TCP for http, TLS for https.
    ///
    /// For TLS the operating system comes first (SslStream over SChannel, with
    /// TLS 1.2 requested explicitly because the .NET 2.0 enum predates it), and the
    /// hand-written TLS stack in crypto/ is the fallback for machines whose
    /// SChannel cannot speak TLS 1.2, such as Windows XP. A certificate that the
    /// OS rejects is an error, never a reason to fall back: the fallback is for
    /// missing protocol support, not for getting around a failed check.
    /// </summary>
    /// <summary>The server's certificate was not accepted. Fingerprint lets the user pin it knowingly.</summary>
    public sealed class UntrustedCertificateException : IOException
    {
        public readonly string Host;
        public readonly string Fingerprint;

        public UntrustedCertificateException(string host, string fingerprint, string detail)
            : base("The certificate of " + host + " could not be verified: " + detail)
        {
            Host = host;
            Fingerprint = fingerprint;
        }
    }

    public static class Transport
    {
        /// <summary>Tests: skip the OS and use our own stack.</summary>
        public static bool ForceOwnTls;

        /// <summary>host (lower case) to the SHA-256 fingerprint of a leaf certificate the user chose to trust.</summary>
        public static System.Collections.Generic.Dictionary<string, string> Pins
        {
            get { return TlsClient.Pins; }
            set { TlsClient.Pins = value; }
        }

        /// <summary>What the last secure connection used, for diagnostics.</summary>
        public static string LastTlsKind = "";

        private const int Tls12 = 3072;
        private const int Tls11 = 768;
        private const int Tls10 = 192;

        public static Stream Open(string host, int port, bool tls, int connectTimeoutMs)
        {
            if (!tls)
            {
                return new NetworkStream(Connect(host, port, connectTimeoutMs), true);
            }
            if (!ForceOwnTls)
            {
                TlsOutcome outcome = null;
                Stream os = TryOsTls(host, port, connectTimeoutMs, out outcome);
                if (os != null)
                {
                    LastTlsKind = "OS (SChannel), " + outcome.Protocol;
                    return os;
                }
                if (outcome.CertificateRejected)
                {
                    throw new UntrustedCertificateException(host, outcome.Fingerprint, outcome.Detail);
                }
                // fall through: the OS could not negotiate; use our own TLS 1.2.
            }
            TlsClient own = new TlsClient(host, port);
            try
            {
                own.Connect();
            }
            catch (TlsException ex)
            {
                if (ex.Fingerprint.Length > 0)
                {
                    throw new UntrustedCertificateException(host, ex.Fingerprint, ex.Message);
                }
                throw;
            }
            LastTlsKind = "own TLS 1.2 stack (" + own.NegotiatedSuite + ", chain " +
                (own.ChainTrusted ? "trusted" : own.PinMatched ? "pinned by the user" : "not checked") + ")";
            return new OwnTlsStream(own);
        }

        private sealed class TlsOutcome
        {
            public bool CertificateRejected;
            public string Detail = "";
            public string Fingerprint = "";
            public string Protocol = "";
        }

        private static Stream TryOsTls(string host, int port, int timeoutMs, out TlsOutcome outcome)
        {
            outcome = new TlsOutcome();
            TlsOutcome local = outcome;
            Socket socket = null;
            try
            {
                socket = Connect(host, port, timeoutMs);
                NetworkStream ns = new NetworkStream(socket, true);
                SslStream ssl = new SslStream(ns, false,
                    delegate(object s, X509Certificate cert, X509Chain chain, SslPolicyErrors errors)
                    {
                        if (errors != SslPolicyErrors.None)
                        {
                            string fp = "";
                            try
                            {
                                if (cert != null)
                                {
                                    fp = E2ee.E2eeCodec.Hex(System.Security.Cryptography.SHA256.Create().ComputeHash(cert.GetRawCertData()));
                                }
                            }
                            catch (Exception) { }
                            string pin;
                            if (Pins != null && fp.Length > 0 && Pins.TryGetValue(host.ToLowerInvariant(), out pin) && pin == fp)
                            {
                                return true;
                            }
                            local.CertificateRejected = true;
                            local.Fingerprint = fp;
                            local.Detail = errors.ToString();
                            return false;
                        }
                        return true;
                    });
                // 3072 is Tls12. The .NET 2.0 SslProtocols enum has no name for it,
                // but the value is passed straight to SChannel.
                SslProtocols wanted = (SslProtocols)(Tls12 | Tls11 | Tls10);
                ssl.AuthenticateAsClient(host, null, wanted, false);
                local.Protocol = ssl.SslProtocol.ToString();
                return ssl;
            }
            catch (Exception ex)
            {
                if (socket != null)
                {
                    try { socket.Close(); } catch (Exception) { }
                }
                if (!local.CertificateRejected)
                {
                    local.Detail = ex.Message;
                }
                return null;
            }
        }

        public static Socket Connect(string host, int port, int timeoutMs)
        {
            IPAddress[] addresses = Dns.GetHostAddresses(host);
            Exception last = null;
            foreach (IPAddress address in addresses)
            {
                Socket s = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    IAsyncResult ar = s.BeginConnect(new IPEndPoint(address, port), null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false))
                    {
                        s.Close();
                        last = new IOException("Connecting to " + host + " timed out.");
                        continue;
                    }
                    s.EndConnect(ar);
                    s.NoDelay = true;
                    return s;
                }
                catch (Exception ex)
                {
                    last = ex;
                    s.Close();
                }
            }
            throw new IOException("Could not connect to " + host + ":" + port +
                (last != null ? " (" + last.Message + ")" : ""));
        }
    }

    /// <summary>Presents the record-oriented TlsClient as an ordinary Stream.</summary>
    public sealed class OwnTlsStream : Stream
    {
        private readonly TlsClient client;
        private byte[] pending = new byte[0];
        private int pendingOffset;

        public OwnTlsStream(TlsClient client)
        {
            this.client = client;
        }

        public void SetReadTimeout(int ms)
        {
            client.SetReadTimeout(ms);
        }

        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return true; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            while (pendingOffset >= pending.Length)
            {
                byte[] next = client.Read();
                if (next == null)
                {
                    return 0;
                }
                pending = next;
                pendingOffset = 0;
            }
            int n = Math.Min(count, pending.Length - pendingOffset);
            Array.Copy(pending, pendingOffset, buffer, offset, n);
            pendingOffset += n;
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            // TLS records carry at most 16 KB of plaintext.
            while (count > 0)
            {
                int n = Math.Min(count, 16000);
                byte[] chunk = new byte[n];
                Array.Copy(buffer, offset, chunk, 0, n);
                client.Write(chunk);
                offset += n;
                count -= n;
            }
        }

        public override void Close()
        {
            client.Close();
            base.Close();
        }
    }
}
