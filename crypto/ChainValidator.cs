using System;
using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Hearth.Crypto
{
    /// <summary>
    /// Checks that the server's certificate chain leads to a root the operating
    /// system trusts. The own TLS stack verifies the key exchange signature, the
    /// host name and the dates itself; this adds the part that needs a root store,
    /// using System.Security.Cryptography.X509Certificates.X509Chain, which exists
    /// in the .NET 2.0 base library and talks to CryptoAPI on every Windows
    /// version (so it also picks up roots the user or an administrator added, and
    /// fetches missing intermediates through the AIA extension).
    /// </summary>
    public static class ChainValidator
    {
        /// <summary>Returns null when the chain is trusted, otherwise a plain reason.</summary>
        public static string Validate(List<byte[]> chainDer)
        {
            try
            {
                X509Certificate2 leaf = new X509Certificate2(chainDer[0]);
                X509Chain chain = new X509Chain();
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
                chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(8);
                for (int i = 1; i < chainDer.Count; i++)
                {
                    chain.ChainPolicy.ExtraStore.Add(new X509Certificate2(chainDer[i]));
                }
                bool ok = chain.Build(leaf);
                if (ok)
                {
                    return null;
                }
                StringBuilder sb = new StringBuilder();
                foreach (X509ChainStatus status in chain.ChainStatus)
                {
                    if (sb.Length > 0)
                    {
                        sb.Append("; ");
                    }
                    sb.Append(status.Status.ToString());
                    if (!string.IsNullOrEmpty(status.StatusInformation))
                    {
                        sb.Append(" (").Append(status.StatusInformation.Trim()).Append(")");
                    }
                }
                return sb.Length == 0 ? "the chain could not be built" : sb.ToString();
            }
            catch (Exception ex)
            {
                return "could not check the chain: " + ex.Message;
            }
        }
    }
}
