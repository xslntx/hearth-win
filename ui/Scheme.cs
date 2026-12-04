using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// The web client's colour schemes (msn, olive, silver) in light and dark, natively. All drawing code is
    /// written in the msn/light colours; every colour goes through Luna.M / Luna.T which remap it with the
    /// token tables generated from web/src/lunaSchemes.css (see tools/gen-schemes.mjs). A colour the web
    /// stylesheets do not name is remapped by its lightness and hue instead, so nothing is left behind.
    /// </summary>
    public static class Scheme
    {
        public static readonly string[] Names = new string[] { "msn", "olive", "silver" };
        public static readonly string[] Labels = new string[] { "MSN Blue", "Olive Green", "Silver" };

        public static string Name = "msn";
        public static bool Dark;

        private static Dictionary<int, int> bg = new Dictionary<int, int>();
        private static Dictionary<int, int> fg = new Dictionary<int, int>();
        private static Dictionary<string, int> vars = new Dictionary<string, int>();
        private static float hueShift;
        private static readonly Dictionary<int, int> usedBack = new Dictionary<int, int>(); // result -> source (this scheme)

        public static int Version;

        public static bool IsScheme(string s) { return Array.IndexOf(Names, s) >= 0; }

        private static Dictionary<int, int> Parse(string s)
        {
            Dictionary<int, int> d = new Dictionary<int, int>();
            if (s.Length == 0) return d;
            foreach (string pair in s.Split(','))
            {
                int c = pair.IndexOf(':');
                if (c != 6 || pair.Length != 13) continue;
                d[Convert.ToInt32(pair.Substring(0, 6), 16)] = Convert.ToInt32(pair.Substring(7, 6), 16);
            }
            return d;
        }

        public static void Apply(string name, bool dark)
        {
            if (!IsScheme(name)) name = "msn";
            Name = name;
            Dark = dark;
            string[] data = SchemeData.Get(name + "-" + (dark ? "dark" : "light"));
            bg = Parse(data[0]);
            fg = Parse(data[1]);
            vars.Clear();
            if (data[2].Length > 0)
                foreach (string pair in data[2].Split(','))
                {
                    int c = pair.LastIndexOf(':');
                    vars[pair.Substring(0, c)] = Convert.ToInt32(pair.Substring(c + 1), 16);
                }
            // hue of the scheme's accent, for colours the tables do not name
            hueShift = 0;
            if (name == "olive") hueShift = 72f - 210f;
            else if (name == "silver") hueShift = 235f - 210f;
            usedBack.Clear();
            Version++;
        }

        public static Color Var(string key, Color fallback)
        {
            int v;
            return vars.TryGetValue(key, out v) ? Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255) : fallback;
        }

        private static int Key(Color c) { return (c.R << 16) | (c.G << 8) | c.B; }

        private static Color FromKey(int k, int alpha) { return Color.FromArgb(alpha, (k >> 16) & 255, (k >> 8) & 255, k & 255); }

        /// <summary>A background, border or fill colour (written in msn/light) in the current scheme.</summary>
        public static Color Map(Color c, bool text)
        {
            if (Name == "msn" && !Dark) return c;
            int k = Key(c), r;
            Dictionary<int, int> first = text ? fg : bg, second = text ? bg : fg;
            Color result;
            if (first.TryGetValue(k, out r) || second.TryGetValue(k, out r)) result = FromKey(r, c.A);
            else result = Generic(c, text);
            lock (usedBack) { usedBack[Key(result)] = k; }
            return result;
        }

        /// <summary>The original (msn/light) colour behind a colour this scheme produced, or the colour itself.</summary>
        public static Color Source(Color c)
        {
            int s;
            lock (usedBack) { if (usedBack.TryGetValue(Key(c), out s)) return FromKey(s, c.A); }
            return c;
        }

        private static Color Generic(Color c, bool text)
        {
            float h, s, l;
            ToHsl(c, out h, out s, out l);
            if (s > 0.08f) h = (h + hueShift + 360f) % 360f;
            if (Name == "olive" && !Dark) s *= 0.7f;
            if (Name == "silver") s *= 0.35f;
            if (Dark)
            {
                // invert lightness into the dark surface range, keep text legible
                l = text ? 0.55f + 0.4f * (1f - l) : 0.08f + 0.22f * (1f - l) * (1f - l) + (l > 0.97f ? 0 : 0);
                s *= 0.6f;
            }
            return FromHsl(h, s, l, c.A);
        }

        private static void ToHsl(Color c, out float h, out float s, out float l)
        {
            float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
            float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            l = (max + min) / 2f;
            float d = max - min;
            if (d < 1e-5f) { h = 0; s = 0; return; }
            s = l > 0.5f ? d / (2f - max - min) : d / (max + min);
            if (max == r) h = ((g - b) / d + (g < b ? 6f : 0f)) * 60f;
            else if (max == g) h = ((b - r) / d + 2f) * 60f;
            else h = ((r - g) / d + 4f) * 60f;
        }

        private static Color FromHsl(float h, float s, float l, int alpha)
        {
            float q = l < 0.5f ? l * (1f + s) : l + s - l * s, p = 2f * l - q;
            float hk = h / 360f;
            return Color.FromArgb(alpha, (int)Math.Round(Hue(p, q, hk + 1f / 3f) * 255f), (int)Math.Round(Hue(p, q, hk) * 255f), (int)Math.Round(Hue(p, q, hk - 1f / 3f) * 255f));
        }

        private static float Hue(float p, float q, float t)
        {
            if (t < 0) t += 1f;
            if (t > 1) t -= 1f;
            if (t < 1f / 6f) return p + (q - p) * 6f * t;
            if (t < 0.5f) return q;
            if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
            return p;
        }

        // ------------------------------------------------------------ changing the scheme while windows are open

        /// <summary>
        /// Re-colours every open window: a control colour that this scheme produced from a source colour is
        /// produced again from that source in the new scheme (the table of produced colours is kept per scheme).
        /// </summary>
        public static void Retheme(string name, bool dark)
        {
            Dictionary<int, int> before = new Dictionary<int, int>();
            lock (usedBack) { foreach (KeyValuePair<int, int> kv in usedBack) before[kv.Key] = kv.Value; }
            Apply(name, dark);
            Luna.Recolor();
            foreach (Form f in Application.OpenForms) { Walk(f, before); Luna.StyleInputs(f); }
        }

        private static Color Re(Color c, Dictionary<int, int> before)
        {
            int s;
            if (c.IsEmpty || c.A == 0) return c;
            if (!before.TryGetValue(Key(c), out s))
            {
                // a colour written as a plain white or the msn default that was never mapped (msn/light)
                s = Key(c);
            }
            return Map(FromKey(s, c.A), false);
        }

        private static void Walk(Control c, Dictionary<int, int> before)
        {
            if (c.BackColor != SystemColors.Control && c.BackColor != Color.Transparent) c.BackColor = Re(c.BackColor, before);
            if (c.ForeColor != SystemColors.ControlText && c.ForeColor != SystemColors.WindowText) c.ForeColor = Map(Source(c.ForeColor), true);
            c.Invalidate();
            foreach (Control k in c.Controls) Walk(k, before);
        }
    }
}
