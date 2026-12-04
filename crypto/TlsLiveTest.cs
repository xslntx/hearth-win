using System;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace Hearth.Crypto
{
    /// <summary>
    /// A live check of the whole stack: handshake with the real server using our
    /// own TLS, then fetch /api/health over it. Everything below this is unit
    /// tested; this is the proof that the pieces fit together against a real peer.
    /// </summary>
    public static class TlsLiveTest
    {
        public static int Run(string host)
        {
            TlsClient client = new TlsClient(host, 443);
            try
            {
                Console.WriteLine("handshaking with " + host + ":443 …");
                client.Connect();
                Console.WriteLine("  suite           " + client.NegotiatedSuite);
                Console.WriteLine("  peer key        " + client.PeerKeyType);
                Console.WriteLine("  signature       " + (client.PeerSignatureVerified ? "verified" : "NOT VERIFIED"));
                Console.WriteLine("  names           " + client.PeerDnsNames);
                Console.WriteLine("  name matched    " + client.PeerNameMatches);
                Console.WriteLine("  certificate sha " + client.PeerFingerprint);
                Console.WriteLine("  expires         " + UnixToIso(client.PeerNotAfter));

                string request = "GET /api/health HTTP/1.1\r\n" +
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
                string response = Encoding.UTF8.GetString(body.ToArray());
                string firstLine = response.Split('\n')[0].Trim();
                Console.WriteLine("  response        " + firstLine);
                bool ok = firstLine.IndexOf("200") >= 0 && response.IndexOf("\"ok\":true") >= 0;
                Console.WriteLine(ok ? "TLS stack works against production" : "unexpected response");
                return ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("TLS failed: " + ex.GetType().Name + ": " + ex.Message);
                return 2;
            }
            finally
            {
                client.Close();
            }
        }

        private static string UnixToIso(long seconds)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds)
                .ToString("yyyy-MM-dd");
        }
    }
}
