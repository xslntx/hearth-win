using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// The real Windows XP Luna bitmaps (extracted from luna.msstyles by tools/luna, packed into assets\luna.pak,
    /// embedded in the exe as the resource Hearth.luna.pak). Draws them the way the theme engine does: each part
    /// is a sliced strip of states, scaled by a whole number (nearest neighbour, whole pixels) and drawn as a 9-slice
    /// with the INI's SizingMargins. These are Microsoft assets for private use: the pak is not published.
    /// Dark mode has no official art, so the skin is off there (Active is false) and the hand-drawn look stays.
    /// If the resource is missing the client falls back to that hand-drawn look entirely.
    /// </summary>
    public static class LunaSkin
    {
        private static bool loaded;
        private static byte[] pak;
        private static readonly Dictionary<string, int[]> index = new Dictionary<string, int[]>(); // name -> offset, length
        private static readonly Dictionary<string, string[]> parts = new Dictionary<string, string[]>();
        private static readonly Dictionary<string, string> sys = new Dictionary<string, string>();
        private static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>();
        private static int cacheVersion = -1;
        private static int cacheK = -1;

        private static void Load()
        {
            if (loaded) return;
            loaded = true;
            if (Environment.GetEnvironmentVariable("HEARTH_SKIN") == "off") return;
            try
            {
                using (Stream st = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Hearth.luna.pak"))
                {
                    if (st == null) return;
                    MemoryStream ms = new MemoryStream();
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = st.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                    pak = ms.ToArray();
                }
                if (pak.Length < 8 || pak[0] != 'L' || pak[1] != 'P' || pak[2] != 'A' || pak[3] != 'K') { pak = null; return; }
                int count = BitConverter.ToInt32(pak, 4), p = 8;
                for (int i = 0; i < count; i++)
                {
                    int nl = pak[p++];
                    string name = System.Text.Encoding.ASCII.GetString(pak, p, nl);
                    p += nl;
                    int len = BitConverter.ToInt32(pak, p);
                    p += 4;
                    index[name] = new int[] { p, len };
                    p += len;
                }
                int[] mi;
                if (index.TryGetValue("meta", out mi))
                {
                    string text = System.Text.Encoding.UTF8.GetString(pak, mi[0], mi[1]);
                    foreach (string line in text.Split('\n'))
                    {
                        string[] f = line.TrimEnd('\r').Split('\t');
                        if (f.Length >= 4 && f[0] == "sys") sys[f[1] + "|" + f[2]] = f[3];
                        else if (f.Length >= 10 && f[0] == "part") parts[f[1] + "|" + f[2]] = f;
                    }
                }
            }
            catch (Exception)
            {
                pak = null;
            }
        }

        public static bool Available { get { Load(); return pak != null; } }

        /// <summary>True when the real bitmaps are used: they exist and the scheme is a light one.</summary>
        public static bool Active { get { return Available && !Scheme.Dark; } }

        /// <summary>The whole-number scale for the bitmaps at the current display scale (1 at 100 and 125 percent, 2 at 150 to 249).</summary>
        public static int K { get { return Math.Max(1, (int)Math.Floor(Dpi.Factor + 0.5)); } }

        private static void Sync()
        {
            if (cacheVersion != Scheme.Version || cacheK != K)
            {
                foreach (Bitmap b in cache.Values) b.Dispose();
                cache.Clear();
                cacheVersion = Scheme.Version;
                cacheK = K;
            }
        }

        public static string SchemeName { get { return Scheme.Name; } }

        /// <summary>The theme's system colour (captiontext, inactivecaptiontext, graytext, ...) or the fallback.</summary>
        public static Color Sys(string key, Color fallback)
        {
            string v;
            if (sys.TryGetValue(Scheme.Name + "|" + key, out v)) return Hex(v, fallback);
            return fallback;
        }

        public static string SysText(string key)
        {
            string v;
            return sys.TryGetValue(Scheme.Name + "|" + key, out v) ? v : "";
        }

        public static Color Hex(string v, Color fallback)
        {
            if (v != null && v.Length == 7 && v[0] == '#')
            {
                try { return Color.FromArgb(Convert.ToInt32(v.Substring(1, 2), 16), Convert.ToInt32(v.Substring(3, 2), 16), Convert.ToInt32(v.Substring(5, 2), 16)); }
                catch (FormatException) { }
            }
            return fallback;
        }

        private static string[] Part(string key)
        {
            string[] f;
            return parts.TryGetValue(Scheme.Name + "|" + key, out f) ? f : null;
        }

        /// <summary>Part text colour (field 8) or the disabled text colour (field 9), from the INI.</summary>
        public static Color PartText(string key, bool disabled, Color fallback)
        {
            string[] f = Part(key);
            if (f == null) return fallback;
            return Hex(disabled ? f[9] : f[8], fallback);
        }

        private static int[] Ints(string s, int scale)
        {
            int[] r = new int[4];
            if (s == null || s.Length == 0) return r;
            string[] p = s.Split(',');
            for (int i = 0; i < 4 && i < p.Length; i++) r[i] = int.Parse(p[i]) * scale;
            return r;
        }

        /// <summary>The part's SizingMargins (left, right, top, bottom), scaled.</summary>
        public static int[] Sizing(string key)
        {
            string[] f = Part(key);
            return Ints(f == null ? "" : f[5], K);
        }

        public static int[] Content(string key)
        {
            string[] f = Part(key);
            return Ints(f == null ? "" : f[6], K);
        }

        private static byte[] Entry(string name)
        {
            int[] e;
            if (!index.TryGetValue(name, out e)) return null;
            byte[] b = new byte[e[1]];
            Buffer.BlockCopy(pak, e[0], b, 0, e[1]);
            return b;
        }

        public static bool Has(string bmp, int idx)
        {
            Load();
            return index.ContainsKey(Scheme.Name + "/" + bmp + "/" + idx.ToString("00"));
        }

        /// <summary>Frame idx of a bitmap strip, colour key removed, at the native size.</summary>
        public static Bitmap Native(string bmp, int idx) { return Get(bmp, idx, 1); }

        /// <summary>Frame idx of a bitmap strip scaled by K (nearest neighbour).</summary>
        public static Bitmap Get(string bmp, int idx) { return Get(bmp, idx, K); }

        public static Bitmap Get(string bmp, int idx, int scale)
        {
            Load();
            Sync();
            string key = Scheme.Name + "/" + bmp + "/" + idx.ToString("00");
            string ck = key + "@" + scale;
            Bitmap r;
            if (cache.TryGetValue(ck, out r)) return r;
            byte[] data = Entry(key);
            if (data == null) return null;
            using (MemoryStream ms = new MemoryStream(data))
            using (Image im = Image.FromStream(ms))
            {
                r = Scaled((Bitmap)im, scale);
            }
            cache[ck] = r;
            return r;
        }

        /// <summary>Whole-number nearest-neighbour scale into 32-bit ARGB, with the magenta colour key made transparent.</summary>
        private static Bitmap Scaled(Bitmap src, int k)
        {
            int w = src.Width, h = src.Height;
            Bitmap dst = new Bitmap(w * k, h * k, PixelFormat.Format32bppArgb);
            BitmapData sd = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData dd = dst.LockBits(new Rectangle(0, 0, w * k, h * k), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int[] srow = new int[w];
                int[] drow = new int[w * k];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy((IntPtr)((long)sd.Scan0 + (long)y * sd.Stride), srow, 0, w);
                    for (int x = 0; x < w; x++)
                    {
                        int px = srow[x];
                        if (px == unchecked((int)0xFFFF00FF)) px = 0;
                        for (int i = 0; i < k; i++) drow[x * k + i] = px;
                    }
                    for (int j = 0; j < k; j++) Marshal.Copy(drow, 0, (IntPtr)((long)dd.Scan0 + (long)(y * k + j) * dd.Stride), w * k);
                }
            }
            finally
            {
                src.UnlockBits(sd);
                dst.UnlockBits(dd);
            }
            return dst;
        }

        // ------------------------------------------------------------ drawing

        private static void Piece(Graphics g, Bitmap f, Rectangle src, Rectangle dst, ImageAttributes ia, bool tile)
        {
            if (src.Width <= 0 || src.Height <= 0 || dst.Width <= 0 || dst.Height <= 0) return;
            if (!tile || (dst.Width == src.Width && dst.Height == src.Height))
            {
                g.DrawImage(f, dst, src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, ia);
                return;
            }
            Region old = g.Clip;
            g.SetClip(dst, CombineMode.Intersect);
            for (int y = dst.Y; y < dst.Bottom; y += src.Height)
                for (int x = dst.X; x < dst.Right; x += src.Width)
                    g.DrawImage(f, new Rectangle(x, y, src.Width, src.Height), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            g.Clip = old;
        }

        /// <summary>
        /// Draws the part as a 9-slice: corners at their size, edges and middle stretched (or tiled) between them.
        /// Margins (left, right, top, bottom) are in the scaled bitmap's pixels. Zero margins draw a plain stretch.
        /// </summary>
        public static void Draw9(Graphics g, Bitmap f, Rectangle d, int[] m, bool tile)
        {
            Draw9(g, f, new Rectangle(0, 0, f.Width, f.Height), d, m, tile);
        }

        public static void Draw9(Graphics g, Bitmap f, Rectangle s, Rectangle d, int[] m, bool tile)
        {
            if (f == null || d.Width <= 0 || d.Height <= 0) return;
            int l = m[0], r = m[1], t = m[2], b = m[3];
            // a destination smaller than the margins shrinks them together
            if (l + r > d.Width) { int tot = Math.Max(1, l + r); l = d.Width * l / tot; r = d.Width - l; }
            if (t + b > d.Height) { int tot = Math.Max(1, t + b); t = d.Height * t / tot; b = d.Height - t; }
            int sl = m[0], sr = m[1], st = m[2], sb = m[3];
            int cw = s.Width - sl - sr, ch = s.Height - st - sb;
            InterpolationMode oi = g.InterpolationMode;
            PixelOffsetMode op = g.PixelOffsetMode;
            SmoothingMode os = g.SmoothingMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.SmoothingMode = SmoothingMode.None;
            using (ImageAttributes ia = new ImageAttributes())
            {
                ia.SetWrapMode(WrapMode.TileFlipXY);
                int[] sx = new int[] { s.X, s.X + sl, s.X + s.Width - sr };
                int[] sw = new int[] { sl, cw, sr };
                int[] dx = new int[] { d.X, d.X + l, d.Right - r };
                int[] dw = new int[] { l, d.Width - l - r, r };
                int[] sy = new int[] { s.Y, s.Y + st, s.Y + s.Height - sb };
                int[] sh = new int[] { st, ch, sb };
                int[] dy = new int[] { d.Y, d.Y + t, d.Bottom - b };
                int[] dh = new int[] { t, d.Height - t - b, b };
                for (int j = 0; j < 3; j++)
                    for (int i = 0; i < 3; i++)
                    {
                        // the stretched middle of an edge may be tiled; corners never are
                        bool mid = i == 1 || j == 1;
                        Piece(g, f, new Rectangle(sx[i], sy[j], sw[i], sh[j]), new Rectangle(dx[i], dy[j], dw[i], dh[j]), ia, tile && mid);
                    }
            }
            g.InterpolationMode = oi;
            g.PixelOffsetMode = op;
            g.SmoothingMode = os;
        }

        /// <summary>A frame of a state strip drawn as a 9-slice with the named part's margins (tiled when the INI says tile).</summary>
        public static void DrawPart(Graphics g, string partKey, string bmp, int idx, Rectangle d)
        {
            Bitmap f = Get(bmp, idx);
            if (f == null) return;
            Draw9(g, f, d, Sizing(partKey), IsTile(partKey));
        }

        public static bool IsTile(string key)
        {
            string[] f = Part(key);
            return f != null && f.Length > 7 && f[7] == "tile";
        }

        // ------------------------------------------------------------ caption buttons

        /// <summary>
        /// A caption button: kind 0 minimise, 1 maximise, 2 close, 3 restore; state 0 normal, 1 hot, 2 pressed, 3 disabled;
        /// inactive window adds 4 to the frame. The glyph (white) is composited in the centre as the theme does; its size
        /// follows the button size (13 px at 21 px, 23 px at 42 px, scaled beyond).
        /// </summary>
        public static Bitmap CaptionButton(int kind, int state, bool active)
        {
            Load();
            Sync();
            int k = K;
            string ck = Scheme.Name + "/cb/" + kind + "/" + state + "/" + (active ? 1 : 0) + "@" + k;
            Bitmap r;
            if (cache.TryGetValue(ck, out r)) return r;
            int idx = state + (active ? 0 : 4);
            Bitmap bs = Get(kind == 2 ? "closebutton" : "captionbutton", idx);
            if (bs == null) return null;
            string gn = kind == 0 ? "minimizeglyph" : kind == 1 ? "maximizeglyph" : kind == 2 ? "closeglyph" : "restoreglyph";
            string suffix;
            int gscale = 1;
            if (k == 1) suffix = "";
            else if (k == 2) suffix = "23";
            else { suffix = ""; gscale = k; }
            Bitmap gl = Get(gn + suffix, idx, gscale);
            r = new Bitmap(bs.Width, bs.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(r))
            {
                g.CompositingMode = CompositingMode.SourceOver;
                g.DrawImage(bs, 0, 0, bs.Width, bs.Height);
                if (gl != null) g.DrawImage(gl, (bs.Width - gl.Width) / 2, (bs.Height - gl.Height) / 2, gl.Width, gl.Height);
            }
            cache[ck] = r;
            return r;
        }

        /// <summary>The Region of the window (rounded transparent top corners) taken from the caption bitmap's own alpha, so nothing is drawn outside the curve.</summary>
        public static Region WindowRegion(int width, int height)
        {
            Bitmap cap = Get("framecaption", 0);
            if (cap == null) return null;
            int rows = 0;
            int[] left = new int[cap.Height], right = new int[cap.Height];
            for (int y = 0; y < cap.Height; y++)
            {
                int lx = 0, rx = 0;
                while (lx < cap.Width / 2 && cap.GetPixel(lx, y).A == 0) lx++;
                while (rx < cap.Width / 2 && cap.GetPixel(cap.Width - 1 - rx, y).A == 0) rx++;
                left[y] = lx;
                right[y] = rx;
                if (lx > 0 || rx > 0) rows = y + 1;
            }
            Region reg = new Region(new Rectangle(0, rows, width, Math.Max(0, height - rows)));
            for (int y = 0; y < rows; y++)
                reg.Union(new Rectangle(left[y], y, Math.Max(1, width - left[y] - right[y]), 1));
            return reg;
        }
    }
}
