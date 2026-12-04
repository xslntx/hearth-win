using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Hearth.App;

namespace Hearth.UI
{
    public delegate byte[] EmojiFetcher(string path);

    public sealed class EmojiItem
    {
        public string Category = "";
        public string File = "";
        public string Name = "";
        public string Keywords = "";
        public string Native = "";
        /// <summary>The five skin-tone files (light to dark) when the emoji has them and they are shipped, else null.</summary>
        public string[] Tones;
    }

    /// <summary>
    /// Colour emoji: the Apple images the web client uses, drawn with GDI+. A compact
    /// subset ships in the emoji folder next to the exe (the picker's common emoji plus the
    /// quick reactions); any other emoji that turns up in a message is mapped to its file
    /// name through map.txt and fetched once from the server's /emoji/apple/64/ and cached
    /// under %APPDATA%\Hearth\emoji-cache. If neither is available the character is drawn
    /// with the system font instead.
    /// </summary>
    public static class Emoji
    {
        public static EmojiFetcher Fetcher;

        private static readonly Dictionary<string, string> map = new Dictionary<string, string>();
        private static readonly List<EmojiItem> catalog = new List<EmojiItem>();
        private static readonly Dictionary<string, Image> images = new Dictionary<string, Image>();
        private static readonly Dictionary<string, int> fetching = new Dictionary<string, int>(); // 1 = in flight, 2 = failed
        private static readonly object gate = new object();
        private static bool loaded;
        private static string shipped;

        public static string ShippedDir
        {
            get
            {
                if (shipped == null)
                {
                    string env = Environment.GetEnvironmentVariable("HEARTH_EMOJI");
                    if (!string.IsNullOrEmpty(env)) shipped = env;
                    else shipped = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "emoji");
                }
                return shipped;
            }
            set { shipped = value; }
        }

        private static string CacheDir
        {
            get
            {
                string d = Path.Combine(Paths.Dir, "emoji-cache");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        private static void EnsureLoaded()
        {
            if (loaded) return;
            lock (gate)
            {
                if (loaded) return;
                try
                {
                    string mp = Path.Combine(ShippedDir, "map.txt");
                    if (File.Exists(mp))
                    {
                        foreach (string line in File.ReadAllLines(mp, Encoding.UTF8))
                        {
                            int tab = line.IndexOf('\t');
                            if (tab <= 0) continue;
                            map[line.Substring(tab + 1).Trim()] = line.Substring(0, tab);
                        }
                    }
                    string cp = Path.Combine(ShippedDir, "catalog.txt");
                    if (File.Exists(cp))
                    {
                        foreach (string line in File.ReadAllLines(cp, Encoding.UTF8))
                        {
                            string[] p = line.Split('\t');
                            if (p.Length < 4) continue;
                            EmojiItem it = new EmojiItem();
                            it.Category = p[0]; it.File = p[1]; it.Name = p[2]; it.Keywords = p[3];
                            it.Native = FromFile(p[1]);
                            catalog.Add(it);
                        }
                    }
                    string sp = Path.Combine(ShippedDir, "skin.txt");
                    if (File.Exists(sp))
                    {
                        Dictionary<string, string[]> tones = new Dictionary<string, string[]>();
                        foreach (string line in File.ReadAllLines(sp, Encoding.UTF8))
                        {
                            int tab = line.IndexOf('	');
                            if (tab <= 0) continue;
                            string[] fs = line.Substring(tab + 1).Trim().Split(' ');
                            if (fs.Length == 5) tones[line.Substring(0, tab)] = fs;
                        }
                        foreach (EmojiItem it in catalog) { string[] t; if (tones.TryGetValue(it.File, out t)) it.Tones = t; }
                    }
                }
                catch (Exception ex)
                {
                    Paths.Log("emoji pack could not be read: " + ex.Message);
                }
                loaded = true;
            }
        }

        public static List<EmojiItem> Catalog
        {
            get { EnsureLoaded(); return catalog; }
        }

        public static bool PackAvailable
        {
            get { EnsureLoaded(); return map.Count > 0; }
        }

        /// <summary>"1f468-200d-1f4bb" to the characters it names.</summary>
        public static string FromFile(string file)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string h in file.Split('-'))
            {
                int cp = Convert.ToInt32(h, 16);
                sb.Append(char.ConvertFromUtf32(cp));
            }
            return sb.ToString();
        }

        private static string KeyOf(List<int> cps, bool dropVs)
        {
            StringBuilder sb = new StringBuilder();
            foreach (int cp in cps)
            {
                if (dropVs && cp == 0xFE0F) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(cp.ToString("x"));
            }
            return sb.ToString();
        }

        /// <summary>The image file name for an emoji sequence, or null.</summary>
        public static string FileFor(string seq)
        {
            EnsureLoaded();
            List<int> cps = CodePoints(seq);
            string f;
            if (map.TryGetValue(KeyOf(cps, false), out f)) return f;
            if (map.TryGetValue(KeyOf(cps, true), out f)) return f;
            return null;
        }

        public static List<int> CodePoints(string s)
        {
            List<int> r = new List<int>();
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    r.Add(char.ConvertToUtf32(s[i], s[i + 1]));
                    i++;
                }
                else
                {
                    r.Add(s[i]);
                }
            }
            return r;
        }

        // ------------------------------------------------------------ recognising emoji in text

        private static bool IsPictograph(int c)
        {
            return (c >= 0x1F300 && c <= 0x1FAFF) || (c >= 0x2600 && c <= 0x27BF) || (c >= 0x1F000 && c <= 0x1F2FF) ||
                (c >= 0x2190 && c <= 0x21FF) || (c >= 0x2300 && c <= 0x23FF) || (c >= 0x2B00 && c <= 0x2BFF) ||
                c == 0x203C || c == 0x2049 || c == 0x2122 || c == 0x2139 || c == 0x24C2 || c == 0x25AA || c == 0x25AB ||
                c == 0x25B6 || c == 0x25C0 || (c >= 0x25FB && c <= 0x25FE) || c == 0x2934 || c == 0x2935 ||
                c == 0x3030 || c == 0x303D || c == 0x3297 || c == 0x3299 || c == 0xA9 || c == 0xAE;
        }

        private static bool IsRegional(int c)
        {
            return c >= 0x1F1E6 && c <= 0x1F1FF;
        }

        private static bool IsModifier(int c)
        {
            return c >= 0x1F3FB && c <= 0x1F3FF;
        }

        /// <summary>
        /// Length in UTF-16 units of the emoji cluster that starts at i, or 0 when the text
        /// there is not an emoji (digits and symbols only count with their keycap or VS16).
        /// </summary>
        public static int ClusterLength(string s, int i)
        {
            List<int> cps = new List<int>();
            List<int> units = new List<int>();
            int j = i;
            while (j < s.Length && cps.Count < 40)
            {
                int cp, len = 1;
                if (char.IsHighSurrogate(s[j]) && j + 1 < s.Length && char.IsLowSurrogate(s[j + 1]))
                {
                    cp = char.ConvertToUtf32(s[j], s[j + 1]);
                    len = 2;
                }
                else cp = s[j];
                cps.Add(cp);
                units.Add(len);
                j += len;
            }
            if (cps.Count == 0) return 0;
            int n = 0; // code points consumed
            int first = cps[0];
            if (IsRegional(first))
            {
                if (cps.Count > 1 && IsRegional(cps[1])) return units[0] + units[1];
                return 0;
            }
            if ((first >= '0' && first <= '9') || first == '#' || first == '*')
            {
                int k = 1;
                if (k < cps.Count && cps[k] == 0xFE0F) k++;
                if (k < cps.Count && cps[k] == 0x20E3)
                {
                    int total = 0;
                    for (int q = 0; q <= k; q++) total += units[q];
                    return total;
                }
                return 0;
            }
            if (!IsPictograph(first)) return 0;
            if ((first == 0xA9 || first == 0xAE || first == 0x2122 || first == 0x203C || first == 0x2049 || first == 0x2139 || first == 0x24C2) &&
                !(cps.Count > 1 && cps[1] == 0xFE0F))
            {
                return 0; // plain (c), (r), (tm): keep as text unless VS16 asks for the emoji form
            }
            n = 1;
            while (n < cps.Count)
            {
                int c = cps[n];
                if (c == 0xFE0F || IsModifier(c) || c == 0x20E3 || (c >= 0xE0020 && c <= 0xE007F)) { n++; continue; }
                if (c == 0x200D && n + 1 < cps.Count && (IsPictograph(cps[n + 1]) || IsRegional(cps[n + 1]))) { n += 2; continue; }
                break;
            }
            int sum = 0;
            for (int q = 0; q < n; q++) sum += units[q];
            return sum;
        }

        // ------------------------------------------------------------ images

        /// <summary>The 64 px image, or null while it is being fetched or when none exists.</summary>
        public static Image Get(string file)
        {
            lock (gate)
            {
                Image img;
                if (images.TryGetValue(file, out img)) return img;
            }
            string path = Path.Combine(ShippedDir, file + ".png");
            if (!File.Exists(path)) path = Path.Combine(CacheDir, file + ".png");
            if (File.Exists(path))
            {
                try
                {
                    using (Image raw = Image.FromFile(path))
                    {
                        Bitmap copy = new Bitmap(raw);
                        lock (gate) { images[file] = copy; }
                        return copy;
                    }
                }
                catch (Exception)
                {
                }
            }
            FetchLater(file);
            return null;
        }

        /// <summary>True when the emoji can never be drawn as an image (so text rendering should be used).</summary>
        public static bool Unavailable(string file)
        {
            lock (gate)
            {
                int st;
                return fetching.TryGetValue(file, out st) && st == 2;
            }
        }

        private static void FetchLater(string file)
        {
            EmojiFetcher f = Fetcher;
            lock (gate)
            {
                if (f == null || fetching.ContainsKey(file)) return;
                fetching[file] = 1;
            }
            ThreadPool.QueueUserWorkItem(new WaitCallback(delegate(object o)
            {
                bool ok = false;
                try
                {
                    byte[] data = f("/emoji/apple/64/" + file + ".png");
                    if (data != null && data.Length > 100 && data.Length < 200000)
                    {
                        // must really be an image: decode before caching
                        using (MemoryStream ms = new MemoryStream(data))
                        using (Image test = Image.FromStream(ms)) { }
                        File.WriteAllBytes(Path.Combine(CacheDir, file + ".png"), data);
                        ok = true;
                    }
                }
                catch (Exception)
                {
                }
                lock (gate) { fetching[file] = ok ? 0 : 2; if (ok) fetching.Remove(file); }
                if (ok) Pictures.NotifyLoaded();
            }));
        }
    }
}
