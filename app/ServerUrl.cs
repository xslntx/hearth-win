using System;
using System.Net;
using System.Net.Sockets;

namespace Hearth.App
{
    /// <summary>
    /// Turns what a person types into a server URL, and enforces the rule that
    /// anything reachable over the internet must use HTTPS. Plain http is only
    /// accepted for private addresses, where the traffic never leaves the LAN.
    /// </summary>
    public static class ServerUrl
    {
        public static bool IsPrivateHost(string host)
        {
            string h = host.ToLowerInvariant().Trim('[', ']');
            if (h == "localhost" || h.EndsWith(".localhost") || h.EndsWith(".local") || h.EndsWith(".lan") ||
                h.EndsWith(".home") || h.EndsWith(".internal") || h.EndsWith(".test") || h.EndsWith(".home.arpa"))
            {
                return true;
            }
            IPAddress ip;
            if (IPAddress.TryParse(h, out ip))
            {
                if (IPAddress.IsLoopback(ip)) return true;
                if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    byte[] b6 = ip.GetAddressBytes();
                    return (b6[0] & 0xFE) == 0xFC || (b6[0] == 0xFE && (b6[1] & 0xC0) == 0x80); // fc00::/7, fe80::/10
                }
                byte[] b = ip.GetAddressBytes();
                if (b[0] == 10) return true;
                if (b[0] == 192 && b[1] == 168) return true;
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
                if (b[0] == 169 && b[1] == 254) return true;
                return false;
            }
            // a bare single-label name ("nas", "omv") only resolves on a local network
            return h.IndexOf('.') < 0;
        }

        /// <summary>Returns the normalised base URL, or null with a reason in error.</summary>
        public static string Normalize(string input, out string error)
        {
            error = null;
            string s = (input ?? "").Trim();
            if (s.Length == 0)
            {
                error = "Enter the address of your Hearth server.";
                return null;
            }
            if (s.IndexOf("://") < 0)
            {
                // no scheme typed: private hosts default to http, everything else to https
                string hostPart = s;
                int slash = hostPart.IndexOf('/');
                if (slash >= 0) hostPart = hostPart.Substring(0, slash);
                string h = hostPart;
                int colon = h.LastIndexOf(':');
                if (colon > 0 && h.IndexOf(']') < colon) h = h.Substring(0, colon);
                s = (IsPrivateHost(h) ? "http://" : "https://") + s;
            }
            Uri uri;
            if (!Uri.TryCreate(s, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https") || uri.Host.Length == 0)
            {
                error = "That does not look like a server address.";
                return null;
            }
            if (uri.Scheme == "http" && !IsPrivateHost(uri.Host))
            {
                error = "This server is on the internet, so it must use https://. Plain http is only allowed for servers on your own network.";
                return null;
            }
            return uri.Scheme + "://" + uri.Authority;
        }
    }
}
