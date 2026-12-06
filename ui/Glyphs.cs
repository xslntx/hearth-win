using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Hearth.UI
{
    /// <summary>
    /// 16x16 glyphs drawn in code, so the chat toolbar can show icons instead of words on every Windows
    /// from XP up. Nothing here comes from a theme file: plain GDI+ shapes in the Luna ink colours.
    /// </summary>
    public static class Glyphs
    {
        private static readonly Color Ink = Color.FromArgb(27, 63, 115);

        private static Bitmap New()
        {
            Bitmap b = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
            }
            return b;
        }

        private static void Stroke(Graphics g, Pen p, params Point[] pts)
        {
            if (pts.Length > 1) g.DrawLines(p, pts);
        }

        /// <summary>A smiling face for the emoticon menu.</summary>
        public static Bitmap Smiley()
        {
            Bitmap b = New();
            using (Graphics g = Graphics.FromImage(b))
            using (Pen p = new Pen(Ink, 1.2f))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(255, 214, 72)))
            using (SolidBrush ink = new SolidBrush(Ink))
            {
                g.FillEllipse(fill, 1, 1, 14, 14);
                g.DrawEllipse(p, 1, 1, 14, 14);
                g.FillEllipse(ink, 5, 5, 2, 3);
                g.FillEllipse(ink, 9, 5, 2, 3);
                g.DrawArc(p, 4, 6, 8, 7, 20, 140);
            }
            return b;
        }

        /// <summary>A paperclip for sending a file.</summary>
        public static Bitmap Clip()
        {
            Bitmap b = New();
            using (Graphics g = Graphics.FromImage(b))
            using (Pen p = new Pen(Ink, 1.6f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawArc(p, 4, 2, 8, 5, 200, 320);
                g.DrawLine(p, 5, 5, 5, 11);
                g.DrawArc(p, 5, 8, 6, 5, 180, 180);
                g.DrawLine(p, 11, 4, 11, 9);
            }
            return b;
        }

        /// <summary>A hand for the nudge.</summary>
        public static Bitmap Hand()
        {
            Bitmap b = New();
            using (Graphics g = Graphics.FromImage(b))
            using (Pen p = new Pen(Ink, 1.2f))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(255, 222, 170)))
            {
                g.FillRectangle(fill, 5, 7, 6, 7);
                g.FillRectangle(fill, 4, 4, 2, 6);
                g.FillRectangle(fill, 7, 2, 2, 6);
                g.FillRectangle(fill, 10, 4, 2, 6);
                g.DrawRectangle(p, 5, 7, 6, 7);
                g.DrawLine(p, 4, 10, 11, 10);
            }
            return b;
        }

        /// <summary>A telephone handset for the call button.</summary>
        public static Bitmap Phone()
        {
            Bitmap b = New();
            using (Graphics g = Graphics.FromImage(b))
            using (Pen p = new Pen(Color.FromArgb(0, 120, 40), 1.8f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawArc(p, 2, 2, 12, 12, 200, 140);
                g.DrawLine(p, 3, 10, 6, 13);
            }
            return b;
        }

        /// <summary>A pencil, for the doodle pad.</summary>
        public static Bitmap Pen()
        {
            Bitmap b = New();
            using (Graphics g = Graphics.FromImage(b))
            using (Pen p = new Pen(Ink, 1.2f))
            using (SolidBrush body = new SolidBrush(Color.FromArgb(250, 214, 90)))
            {
                Point[] shaft = new Point[] { new Point(3, 13), new Point(6, 10), new Point(12, 4), new Point(13, 5), new Point(7, 11) };
                g.FillPolygon(body, shaft);
                g.DrawPolygon(p, shaft);
                g.DrawLine(p, 12, 4, 14, 2);
                g.DrawLine(p, 13, 5, 15, 3);
                g.DrawLine(p, 3, 13, 2, 15);
            }
            return b;
        }
    }
}
