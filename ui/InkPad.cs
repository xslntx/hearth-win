using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// A small pad for drawing a line with the mouse or a pen and sending it as a picture. It is the chat's
    /// doodle mode: press the pencil, draw, press Send. Strokes are kept as points so they can be replayed into
    /// a bitmap at any size, which is what gets saved as a PNG attachment.
    /// </summary>
    public sealed class InkPad : Control
    {
        private readonly List<List<Point>> strokes = new List<List<Point>>();
        private List<Point> current;

        public InkPad()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
            Cursor = Cursors.Cross;
            Font = Luna.Ui;
        }

        public bool Empty { get { return strokes.Count == 0; } }

        public void Clear()
        {
            strokes.Clear();
            current = null;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            current = new List<Point>();
            current.Add(e.Location);
            strokes.Add(current);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (current == null) return;
            current.Add(e.Location);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (current != null) { current.Add(e.Location); current = null; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            using (Pen p = new Pen(Color.FromArgb(20, 40, 70), 2f))
            {
                p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                p.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                foreach (List<Point> stroke in strokes)
                {
                    if (stroke.Count == 1) g.DrawLine(p, stroke[0], new Point(stroke[0].X + 1, stroke[0].Y));
                    else if (stroke.Count > 1) g.DrawLines(p, stroke.ToArray());
                }
            }
            if (strokes.Count == 0)
            {
                TextRenderer.DrawText(g, "Draw here", Font, ClientRectangle, Color.FromArgb(150, 160, 175),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        /// <summary>Renders the strokes into a PNG file and returns its path.</summary>
        public string SavePng()
        {
            int w = Math.Max(64, Width), h = Math.Max(48, Height);
            using (Bitmap b = new Bitmap(w, h))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Color.White);
                    using (Pen p = new Pen(Color.FromArgb(20, 40, 70), 2f))
                    {
                        p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                        p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                        p.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                        foreach (List<Point> stroke in strokes)
                        {
                            if (stroke.Count == 1) g.DrawLine(p, stroke[0], new Point(stroke[0].X + 1, stroke[0].Y));
                            else if (stroke.Count > 1) g.DrawLines(p, stroke.ToArray());
                        }
                    }
                }
                string path = Path.Combine(Path.GetTempPath(), "hearth-doodle-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                b.Save(path, ImageFormat.Png);
                return path;
            }
        }
    }
}
