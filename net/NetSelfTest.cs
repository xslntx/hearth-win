using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Hearth.Crypto;
using Hearth.E2ee;

namespace Hearth.Net
{
    /// <summary>Transport, TLS and certificate-chain checks.</summary>
    public static class NetSelfTest
    {
        // A throwaway self-signed certificate for "selftest.invalid" (no CA vouches for it).
        private const string SelfSigned =
            "MIIDLTCCAhWgAwIBAgIQerN4tmOdUYBHb8w/CgyGZjANBgkqhkiG9w0BAQsFADAbMRkwFwYDVQQDDBBzZWxmdGVzdC5pbnZhbGlkMB4XDTI2MTAxNTIwMTU0MFoXDTQ2MTAxNTIwMjUzOVowGzEZMBcGA1UEAwwQc2VsZnRlc3QuaW52YWxpZDCCASIwDQYJKoZIhvcNAQEBBQADggEPADCCAQoCggEBAM4XF3n/1A/Fto4uczldNOPlI2Mc0X8kXYUfhyNHCDt8jCkWKBJgduirSQAEDXUrfsZpHJTlTeslSax1Dnc+cH+78hNXYdVSOIu8AReiMAGer4VMnSbBGQn+6Tampzw3sRobLwFb1X2m/Wxhf/2dSqcKoFaVz5Sjc7XhA7HZNEY8jTGQAnrSt3lQ9ub4nTYfT+fl9W0Wgdwy5ewlM/rwnNw2IuqNNXKhF+cwsuSP8BG1If7782wRv1cUZJxVn7oEOtPhmsRel/uqseEQJTfznXgww4+yCJui1MpB+JUa50FAePWois7rYUu5kq39pKQMPQc2CMMl8qI01GcKXTwEPs0CAwEAAaNtMGswDgYDVR0PAQH/BAQDAgWgMB0GA1UdJQQWMBQGCCsGAQUFBwMCBggrBgEFBQcDATAbBgNVHREEFDASghBzZWxmdGVzdC5pbnZhbGlkMB0GA1UdDgQWBBTjYVlgmrzXQdi8qZgBQ+wNRgcATjANBgkqhkiG9w0BAQsFAAOCAQEAzbWnQQGyAghSgckVOcZQUMiFzMz5f7YbLWsY8TZWFDnfjKDImJD2R5zS9ulWnBotKeBC7+MdMPyushe2uQDy9BuoNTiQA0XJXngDA5tmZkyFlfhKj6Ez3EhacydTTwPvxPCitDp+NZAJAjYMd2xpUz8MhzYXpThnXVAC01iRD3TB2EvKuGRweEzOUSytJNSbRrfyFJ/XRe0GYRBAkJKDLf/N8pQswi+w0NtOAtyGdngzXAu/xqs1ClgMVnH9uFGjMxpdCgIq9o18QgpP5zK3zuM+FMvgH4nbaMb2WnKL5NWS5XoP7M7tRTezNCppcaziUpox7J8ddiUIvlRTmN0xUA==";

        public static void Run(Checks c, string liveHost)
        {
            c.Section("Certificate chain validation");
            List<byte[]> bad = new List<byte[]>();
            bad.Add(Convert.FromBase64String(SelfSigned));
            string problem = ChainValidator.Validate(bad);
            c.Ok("a self-signed certificate is rejected (" + problem + ")", problem != null);
            c.Ok("garbage is rejected", ChainValidator.Validate(new List<byte[]>(new byte[][] { new byte[] { 1, 2, 3 } })) != null);

            if (liveHost == null)
            {
                return;
            }
            c.Section("TLS to " + liveHost + " (production, /api/health only)");
            string want = "\"ok\":true";
            try
            {
                Transport.ForceOwnTls = true;
                HttpConnection own = new HttpConnection("https://" + liveHost);
                HttpResult r = own.Request("GET", "/api/health", null, null);
                c.Ok("own TLS stack: HTTP 200 and health body (" + Transport.LastTlsKind + ")", r.Status == 200 && r.Text.IndexOf(want) >= 0);
                c.Ok("own TLS stack verified the chain to a trusted root", Transport.LastTlsKind.IndexOf("chain trusted") >= 0);
                // a second request reuses the connection
                HttpResult r2 = own.Request("GET", "/api/health", null, null);
                c.Ok("own TLS stack: keep-alive reuse", r2.Status == 200);
                own.CloseAll();
            }
            catch (Exception ex)
            {
                c.Ok("own TLS stack works: " + ex.Message, false);
            }
            finally
            {
                Transport.ForceOwnTls = false;
            }
            // The pin escape hatch: a forced chain failure is refused with the fingerprint, and accepted once pinned.
            try
            {
                Transport.ForceOwnTls = true;
                TlsClient.ForceChainFailure = true;
                string fp = "";
                bool refused = false;
                try
                {
                    new HttpConnection("https://" + liveHost).Request("GET", "/api/health", null, null);
                }
                catch (UntrustedCertificateException ex)
                {
                    refused = true;
                    fp = ex.Fingerprint;
                }
                c.Ok("an untrusted chain is refused and reports the certificate fingerprint", refused && fp.Length == 64);
                System.Collections.Generic.Dictionary<string, string> pins = new System.Collections.Generic.Dictionary<string, string>();
                pins[liveHost.ToLowerInvariant()] = "00" + fp.Substring(2);
                TlsClient.Pins = pins;
                bool wrongPinRefused = false;
                try { new HttpConnection("https://" + liveHost).Request("GET", "/api/health", null, null); }
                catch (UntrustedCertificateException) { wrongPinRefused = true; }
                c.Ok("a pin for a different certificate does not help", wrongPinRefused);
                pins[liveHost.ToLowerInvariant()] = fp;
                HttpResult pr = new HttpConnection("https://" + liveHost).Request("GET", "/api/health", null, null);
                c.Ok("the exact pinned certificate is accepted (" + Transport.LastTlsKind + ")", pr.Status == 200 && Transport.LastTlsKind.IndexOf("pinned") >= 0);
            }
            catch (Exception ex)
            {
                c.Ok("pin test: " + ex.Message, false);
            }
            finally
            {
                TlsClient.ForceChainFailure = false;
                TlsClient.Pins = null;
                Transport.ForceOwnTls = false;
            }
            try
            {
                HttpConnection os = new HttpConnection("https://" + liveHost);
                HttpResult r = os.Request("GET", "/api/health", null, null);
                c.Ok("auto TLS (OS first): HTTP 200 (" + Transport.LastTlsKind + ")", r.Status == 200 && r.Text.IndexOf(want) >= 0);
                Console.WriteLine("  auto TLS used: " + Transport.LastTlsKind + " on CLR " + Environment.Version);
                os.CloseAll();
            }
            catch (Exception ex)
            {
                c.Ok("auto TLS works: " + ex.Message, false);
            }
        }

        public static int RunAlone(string liveHost)
        {
            Checks c = new Checks();
            Run(c, liveHost);
            Console.WriteLine("net: " + c.Passed + " passed, " + c.Failed + " failed");
            return c.Failed == 0 ? 0 : 1;
        }
    }
}
