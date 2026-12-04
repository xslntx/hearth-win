using System;
using System.IO;

namespace Hearth.App
{
    /// <summary>The version of this build (the embedded assets\version.txt; shown in About and compared with the update feed) and the update signing key.</summary>
    public static class AppVersion
    {
        private static string current;

        public static string Current
        {
            get
            {
                if (current == null)
                {
                    current = "1.0.0";
                    try
                    {
                        using (Stream st = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Hearth.version.txt"))
                        {
                            if (st != null)
                            {
                                string v = new StreamReader(st).ReadToEnd().Trim();
                                if (v.Length > 0) current = v;
                            }
                        }
                    }
                    catch (Exception) { }
                }
                return current;
            }
        }

        /// <summary>Compares x.y.z versions numerically: negative when a is older than b.</summary>
        public static int Compare(string a, string b)
        {
            string[] pa = a.Split('.'), pb = b.Split('.');
            for (int i = 0; i < 3; i++)
            {
                int x = 0, y = 0;
                if (i < pa.Length) int.TryParse(pa[i], out x);
                if (i < pb.Length) int.TryParse(pb[i], out y);
                if (x != y) return x < y ? -1 : 1;
            }
            return 0;
        }

        /// <summary>The Ed25519 public key whose private half signs the updates (tools/publish-update.mjs --genkey made it).</summary>
        public static readonly byte[] UpdatePublicKey = FromHex("177256226512be4a8dcb44953382fe8797cc806e256480e1f14e7732e53446c2");

        public static byte[] FromHex(string h)
        {
            byte[] b = new byte[h.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(h.Substring(i * 2, 2), 16);
            return b;
        }
    }
}
