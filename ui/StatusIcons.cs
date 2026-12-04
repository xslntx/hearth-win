using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// The web client's status icons (web/public/assets/status-*.svg through StatusIcon.tsx), redrawn as GDI+ vector shapes so they are
    /// crisp at any size: an 8 x 8 viewBox with three rounded rectangles, each a vertical gradient: the edge (0.5,0.5 7x7 r1.6),
    /// the face (1,1 6x6 r0.9) and the lower band (1.4,4 5.2x2 r0.3). Invisible shares the offline art. Labels and the menu order
    /// are the web's (STATUS_LABEL, STATUS_ORDER online, away, busy, invisible).
    /// </summary>
    public static class StatusIcons
    {
        private static readonly string[][] Art = new string[][]
        {
            new string[] { "online", "0:4a9a3d 0.45:438d37 1:2f6427", "0:99ff00 0.3:6aff00 1:69ff00", "0:3ebb00 1:43cb00" },
            new string[] { "away", "0:c9660f 0.45:cc680f 1:8a4609", "0:ffede0 0.35:ffd2b2 1:ffe698", "0:ee8102 1:f8a700" },
            new string[] { "busy", "0:b34040 0.45:b23b3b 1:7a2828", "0:ffd0ca 0.35:ffa195 1:f7ae9d", "0:fc4b46 1:f4563f" },
            new string[] { "offline", "0:6e8698 0.45:758ea4 1:4f6172", "0:eef1f4 0.25:ffffff 0.85:ffffff 1:eef1f4", "0:b3d6f4 1:cee6fa" },
        };

        private static void Fill(Graphics g, GraphicsPath path, RectangleF box, string stops)
        {
            string[] parts = stops.Split(' ');
            ColorBlend cb = new ColorBlend(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                int c = parts[i].IndexOf(':');
                cb.Positions[i] = float.Parse(parts[i].Substring(0, c), System.Globalization.CultureInfo.InvariantCulture);
                int rgb = Convert.ToInt32(parts[i].Substring(c + 1), 16);
                cb.Colors[i] = Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
            }
            using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(box.X, box.Y - 0.01f, box.Width, box.Height + 0.02f), Color.Black, Color.White, 90f))
            {
                b.InterpolationColors = cb;
                g.FillPath(b, path);
            }
        }

        private static GraphicsPath Rounded(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Draws the icon for the status (online, away, busy, offline, invisible) size x size pixels at (x, y).</summary>
        public static void Draw(Graphics g, int x, int y, int size, string status, bool shadow)
        {
            string[] art = Art[3];
            foreach (string[] a in Art) if (a[0] == status) art = a;
            SmoothingMode oldSm = g.SmoothingMode;
            PixelOffsetMode oldPo = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float k = size / 8f;
            if (shadow)
            {
                // the web's drop-shadow on the avatar badge: a faint copy one pixel lower
                using (GraphicsPath sp = Rounded(new RectangleF(x + 0.5f * k, y + 0.5f * k + 1f, 7f * k, 7f * k), 1.6f * k))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(46, 0, 0, 0)))
                    g.FillPath(sb, sp);
            }
            RectangleF edge = new RectangleF(x + 0.5f * k, y + 0.5f * k, 7f * k, 7f * k);
            RectangleF face = new RectangleF(x + 1f * k, y + 1f * k, 6f * k, 6f * k);
            RectangleF band = new RectangleF(x + 1.4f * k, y + 4f * k, 5.2f * k, 2f * k);
            using (GraphicsPath p = Rounded(edge, 1.6f * k)) Fill(g, p, edge, art[1]);
            using (GraphicsPath p = Rounded(face, 0.9f * k)) Fill(g, p, face, art[2]);
            using (GraphicsPath p = Rounded(band, Math.Max(0.5f, 0.3f * k))) Fill(g, p, band, art[3]);
            g.SmoothingMode = oldSm;
            g.PixelOffsetMode = oldPo;
        }

        /// <summary>A bitmap of the icon (for list views and image lists).</summary>
        public static Bitmap Make(string status, int size)
        {
            Bitmap b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b)) Draw(g, 0, 0, size, status, false);
            return b;
        }

        /// <summary>An owner-drawn status menu item: the web icon and label, a check mark on the current one.</summary>
        public static MenuItem MenuItem(string status, EventHandler click)
        {
            MenuItem mi = new MenuItem(Luna.StatusLabel(status), click);
            mi.OwnerDraw = true;
            string st = status;
            mi.MeasureItem += new MeasureItemEventHandler(delegate(object s, MeasureItemEventArgs e)
            {
                Size ts = TextRenderer.MeasureText(Luna.StatusLabel(st), Luna.Ui);
                e.ItemWidth = Dpi.S(14) + Dpi.S(36) + ts.Width;
                e.ItemHeight = Math.Max(Dpi.S(22), ts.Height + Dpi.S(8));
            });
            mi.DrawItem += new DrawItemEventHandler(delegate(object s, DrawItemEventArgs e)
            {
                MenuItem it = (MenuItem)s;
                bool sel = (e.State & DrawItemState.Selected) != 0;
                Color bg = sel ? SystemColors.Highlight : SystemColors.Menu;
                Color fg = sel ? SystemColors.HighlightText : SystemColors.MenuText;
                using (SolidBrush b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
                int sz = Dpi.S(14);
                Draw(e.Graphics, e.Bounds.X + Dpi.S(8), e.Bounds.Y + (e.Bounds.Height - sz) / 2, sz, st, false);
                TextRenderer.DrawText(e.Graphics, Luna.StatusLabel(st), Luna.Ui, new Rectangle(e.Bounds.X + Dpi.S(8) + sz + Dpi.S(8), e.Bounds.Y, e.Bounds.Width, e.Bounds.Height), fg, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                if (it.Checked) TextRenderer.DrawText(e.Graphics, "✓", Luna.UiBold, new Rectangle(e.Bounds.Right - Dpi.S(20), e.Bounds.Y, Dpi.S(16), e.Bounds.Height), fg, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            });
            return mi;
        }
    }
}
