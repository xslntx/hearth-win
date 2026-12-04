using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// A vertical scroll bar drawn with the real Luna bitmaps (arrows with their glyphs, shaft, thumb with grip,
    /// all four states) at the theme's 17 px width. Same members as the parts of VScrollBar the client uses.
    /// In dark mode (no official art) it draws a flat bar in the scheme's colours.
    /// </summary>
    public class LunaScrollBar : Control
    {
        private int min, max = 100, large = 10, small = 1, val;
        private int hotPart = -1, downPart = -1; // 0 up arrow, 1 down arrow, 2 thumb, 3 track above, 4 track below
        private int dragOffset;
        private readonly Timer repeat = new Timer();
        private int lastY;

        public event ScrollEventHandler Scroll;
        public event EventHandler ValueChanged;

        public LunaScrollBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Width = ThemeWidth;
            repeat.Tick += new EventHandler(OnRepeat);
        }

        public static int ThemeWidth { get { return LunaSkin.Available ? 17 * LunaSkin.K : SystemInformation.VerticalScrollBarWidth; } }

        protected override Size DefaultSize { get { return new Size(ThemeWidth, 100); } }

        /// <summary>For the parts sheet (--skin-sheet): fixes the hot and pressed part (0 up, 1 down, 2 thumb, 3 above, 4 below) without a mouse.</summary>
        public void ForceParts(int hotP, int downP) { hotPart = hotP; downPart = downP; Invalidate(); }

        public int Minimum { get { return min; } set { min = value; Clamp(); Invalidate(); } }
        public int Maximum { get { return max; } set { max = value; Clamp(); Invalidate(); } }
        public int LargeChange { get { return Math.Min(large, max - min + 1); } set { large = Math.Max(1, value); Clamp(); Invalidate(); } }
        public int SmallChange { get { return Math.Min(small, LargeChange); } set { small = Math.Max(1, value); Invalidate(); } }

        public int Value
        {
            get { return val; }
            set
            {
                int v = Math.Max(min, Math.Min(MaxValue, value));
                if (v == val) return;
                val = v;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        private int MaxValue { get { return Math.Max(min, max - LargeChange + 1); } }

        private void Clamp()
        {
            if (val > MaxValue) val = MaxValue;
            if (val < min) val = min;
        }

        private bool CanScroll { get { return Enabled && MaxValue > min; } }

        private int Arrow { get { return Math.Min(Width, Math.Max(1, Height / 2)); } }

        private Rectangle UpRect { get { return new Rectangle(0, 0, Width, Arrow); } }
        private Rectangle DownRect { get { return new Rectangle(0, Height - Arrow, Width, Arrow); } }
        private Rectangle Track { get { return new Rectangle(0, Arrow, Width, Math.Max(0, Height - 2 * Arrow)); } }

        private Rectangle Thumb
        {
            get
            {
                Rectangle t = Track;
                if (!CanScroll || t.Height <= 0) return Rectangle.Empty;
                int range = max - min + 1;
                int len = Math.Max(Math.Min(t.Height, 10 * (LunaSkin.Available ? LunaSkin.K : 1) + 4), (int)((long)t.Height * LargeChange / range));
                len = Math.Min(len, t.Height);
                int span = t.Height - len;
                int pos = MaxValue > min ? (int)((long)(val - min) * span / (MaxValue - min)) : 0;
                return new Rectangle(0, t.Y + pos, Width, len);
            }
        }

        private int PartAt(Point p)
        {
            if (UpRect.Contains(p)) return 0;
            if (DownRect.Contains(p)) return 1;
            Rectangle th = Thumb;
            if (!th.IsEmpty && th.Contains(p)) return 2;
            if (Track.Contains(p)) return p.Y < th.Y ? 3 : 4;
            return -1;
        }

        // ------------------------------------------------------------ drawing

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (LunaSkin.Active) PaintSkin(g); else PaintFlat(g);
        }

        private int State(int part)
        {
            if (!CanScroll) return 3;
            if (downPart == part && hotPart == part) return 2;
            if (hotPart == part && downPart < 0) return 1;
            return 0;
        }

        private void PaintSkin(Graphics g)
        {
            int k = LunaSkin.K;
            Rectangle tr = Track;
            // shaft: states normal, hot, pressed, disabled; the whole shaft is pressed while a page click repeats
            int shaft = !CanScroll ? 3 : (downPart == 3 || downPart == 4) ? 2 : 0;
            Bitmap sh = LunaSkin.Get("scrollshaftvertical", shaft);
            if (sh != null && tr.Height > 0) LunaSkin.Draw9(g, sh, tr, new int[] { k, k, 0, 0 }, false);
            Rectangle th = Thumb;
            if (!th.IsEmpty)
            {
                int ts = downPart == 2 ? 2 : hotPart == 2 ? 1 : 0;
                Bitmap tb = LunaSkin.Get("scrollthumbvertical", ts);
                if (tb != null) LunaSkin.Draw9(g, tb, th, new int[] { 5 * k, 5 * k, 5 * k, 5 * k }, false);
                Bitmap gr = LunaSkin.Get("scrollthumbgrippervertical", Math.Min(ts, 2));
                if (gr != null && th.Height >= gr.Height + 10 * k)
                    g.DrawImage(gr, th.X + (th.Width - gr.Width) / 2, th.Y + (th.Height - gr.Height) / 2, gr.Width, gr.Height);
            }
            DrawArrow(g, UpRect, 0, State(0));
            DrawArrow(g, DownRect, 4, State(1));
        }

        private void DrawArrow(Graphics g, Rectangle r, int baseIdx, int state)
        {
            int k = LunaSkin.K;
            Bitmap a = LunaSkin.Get("scrollarrows", baseIdx + state);
            if (a != null) LunaSkin.Draw9(g, a, r, new int[] { 5 * k, 5 * k, 5 * k, 5 * k }, false);
            Bitmap gl = LunaSkin.Get("scrollarrowglyphs", baseIdx + state);
            if (gl != null) g.DrawImage(gl, r.X + (r.Width - gl.Width) / 2, r.Y + (r.Height - gl.Height) / 2, gl.Width, gl.Height);
        }

        private void PaintFlat(Graphics g)
        {
            Color track = Luna.M(238, 243, 250), edge = Luna.Border, thumb = Luna.M(207, 228, 247), glyph = Luna.BlueDeep;
            using (SolidBrush b = new SolidBrush(track)) g.FillRectangle(b, ClientRectangle);
            Rectangle th = Thumb;
            if (!th.IsEmpty)
            {
                th.Inflate(-1, 0);
                using (SolidBrush b = new SolidBrush(downPart == 2 ? Luna.Selected : hotPart == 2 ? Luna.Hover : thumb)) g.FillRectangle(b, th);
                using (Pen p = new Pen(edge)) g.DrawRectangle(p, th.X, th.Y, th.Width - 1, th.Height - 1);
            }
            Rectangle[] arrows = new Rectangle[] { UpRect, DownRect };
            for (int i = 0; i < 2; i++)
            {
                Rectangle r = arrows[i];
                Color c = CanScroll ? glyph : Luna.Meta;
                int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, s = Math.Max(2, r.Width / 5);
                Point[] tri = i == 0 ? new Point[] { new Point(cx - s, cy + s / 2), new Point(cx + s, cy + s / 2), new Point(cx, cy - s / 2 - 1) }
                                     : new Point[] { new Point(cx - s, cy - s / 2), new Point(cx + s, cy - s / 2), new Point(cx, cy + s / 2 + 1) };
                using (SolidBrush b = new SolidBrush(c)) g.FillPolygon(b, tri);
            }
            using (Pen p = new Pen(edge)) g.DrawLine(p, 0, 0, 0, Height);
        }

        // ------------------------------------------------------------ input

        private void Raise(ScrollEventType type, int newValue)
        {
            newValue = Math.Max(min, Math.Min(MaxValue, newValue));
            ScrollEventArgs a = new ScrollEventArgs(type, newValue);
            if (Scroll != null) Scroll(this, a);
            Value = a.NewValue;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            lastY = e.Y;
            if (downPart == 2)
            {
                Rectangle t = Track;
                int len = Thumb.Height, span = Math.Max(1, t.Height - len);
                int pos = Math.Max(0, Math.Min(span, e.Y - dragOffset - t.Y));
                Raise(ScrollEventType.ThumbTrack, min + (int)((long)pos * (MaxValue - min) / span));
                return;
            }
            int h = PartAt(e.Location);
            if (h != hotPart) { hotPart = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (downPart < 0 && hotPart != -1) { hotPart = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !CanScroll) return;
            lastY = e.Y;
            downPart = PartAt(e.Location);
            hotPart = downPart;
            Capture = true;
            if (downPart == 2) dragOffset = e.Y - Thumb.Y;
            else if (downPart >= 0)
            {
                Step();
                repeat.Interval = 400;
                repeat.Start();
            }
            Invalidate();
        }

        private void Step()
        {
            switch (downPart)
            {
                case 0: Raise(ScrollEventType.SmallDecrement, val - SmallChange); break;
                case 1: Raise(ScrollEventType.SmallIncrement, val + SmallChange); break;
                case 3: if (lastY < Thumb.Y) Raise(ScrollEventType.LargeDecrement, val - LargeChange); break;
                case 4: if (lastY >= Thumb.Bottom) Raise(ScrollEventType.LargeIncrement, val + LargeChange); break;
            }
        }

        private void OnRepeat(object sender, EventArgs e)
        {
            repeat.Interval = 50;
            Point p = PointToClient(Cursor.Position);
            lastY = p.Y;
            if (downPart >= 0 && downPart != 2 && PartAt(p) == downPart) Step();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            repeat.Stop();
            if (downPart == 2) Raise(ScrollEventType.EndScroll, val);
            downPart = -1;
            Capture = false;
            hotPart = PartAt(e.Location);
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!CanScroll) return;
            Raise(e.Delta > 0 ? ScrollEventType.SmallDecrement : ScrollEventType.SmallIncrement, val - e.Delta / 120 * SmallChange * 3);
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) repeat.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// A check box or radio button drawn with the real Luna bitmaps (hot, pressed and disabled states, ticked and mixed),
    /// the 13, 16 or 25 px version chosen by display scale. Dark mode draws a plain box in the scheme's colours.
    /// </summary>
    public class LunaCheckBox : Control
    {
        private bool isChecked, hot, down, radio;
        public event EventHandler CheckedChanged;

        public LunaCheckBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            BackColor = Color.Transparent;
            ForeColor = Luna.Ink;
            Font = Luna.Ui;
            Size = new Size(120, 20);
            Cursor = Cursors.Default;
        }

        protected override Size DefaultSize { get { return new Size(120, 20); } }

        /// <summary>For the parts sheet (--skin-sheet): fixes the hot and pressed look without a mouse.</summary>
        public void ForceState(bool isHot, bool isDown) { hot = isHot; down = isDown; Invalidate(); }

        public override Size GetPreferredSize(Size proposed)
        {
            int box = LunaSkin.Available ? (Dpi.Factor >= 1.5 ? 25 : Dpi.Factor >= 1.25 ? 16 : 13) : Math.Max(Dpi.S(13), 13);
            Size t = TextRenderer.MeasureText(Text, Font, new Size(10000, 100), TextFormatFlags.NoPadding);
            return new Size(box + Dpi.S(5) + t.Width + 6, Math.Max(box + 4, t.Height + 4));
        }

        /// <summary>Radio button behaviour: checking one unchecks the others of the same parent.</summary>
        public bool Radio { get { return radio; } set { radio = value; Invalidate(); } }

        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                if (radio && value && Parent != null)
                    foreach (Control c in Parent.Controls)
                    {
                        LunaCheckBox o = c as LunaCheckBox;
                        if (o != null && o != this && o.radio && o.isChecked) o.Checked = false;
                    }
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        private void Toggle()
        {
            if (!Enabled) return;
            if (radio) Checked = true; else Checked = !isChecked;
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Focus(); Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool fire = down && hot && e.Button == MouseButtons.Left;
            down = false;
            Invalidate();
            base.OnMouseUp(e);
            if (fire) Toggle();
        }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Space || base.IsInputKey(keyData); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) { Toggle(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override bool ProcessMnemonic(char charCode)
        {
            if (Enabled && Visible && IsMnemonic(charCode, Text)) { Focus(); Toggle(); return true; }
            return base.ProcessMnemonic(charCode);
        }

        private Bitmap Glyph(out int size)
        {
            string name = radio ? "radiobutton" : "checkbox";
            double f = Dpi.Factor;
            int k = LunaSkin.K, scale = 1;
            if (k >= 3) { size = 13 * k; scale = k; name += "13"; }
            else if (f >= 1.5) { size = 25; name += "25"; }
            else if (f >= 1.25) { size = 16; name += "16"; }
            else { size = 13; name += "13"; }
            int baseIdx = radio ? (isChecked ? 4 : 0) : (isChecked ? 4 : 0);
            int st = !Enabled ? 3 : down && hot ? 2 : hot ? 1 : 0;
            return LunaSkin.Get(name, baseIdx + st, scale);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int size = 13;
            Rectangle box;
            if (LunaSkin.Active)
            {
                Bitmap b = Glyph(out size);
                box = new Rectangle(0, (Height - size) / 2, size, size);
                if (b != null) g.DrawImage(b, box.X, box.Y, b.Width, b.Height);
            }
            else
            {
                size = Math.Max(Dpi.S(13), 13);
                box = new Rectangle(0, (Height - size) / 2, size, size);
                SmoothingMode sm0 = g.SmoothingMode;
                if (radio) g.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush bg = new SolidBrush(Enabled ? Luna.Bg : Luna.Panel)) { if (radio) g.FillEllipse(bg, box.X, box.Y, box.Width - 1, box.Height - 1); else g.FillRectangle(bg, box); }
                using (Pen p = new Pen(hot ? Luna.BlueSoft : (Scheme.Dark ? Luna.Meta : Luna.Silver))) { if (radio) g.DrawEllipse(p, box.X, box.Y, box.Width - 1, box.Height - 1); else g.DrawRectangle(p, box.X, box.Y, box.Width - 1, box.Height - 1); }
                g.SmoothingMode = sm0;
                if (isChecked)
                {
                    SmoothingMode old = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (Pen p = new Pen(Enabled ? (Scheme.Dark ? Color.FromArgb(94, 206, 94) : Luna.Online) : Luna.Meta, Math.Max(2f, size / 6f)))
                    {
                        if (radio) g.FillEllipse(p.Brush, box.X + size / 4, box.Y + size / 4, size / 2, size / 2);
                        else g.DrawLines(p, new Point[] { new Point(box.X + size / 5, box.Y + size / 2), new Point(box.X + size * 2 / 5, box.Y + size * 7 / 10), new Point(box.X + size * 4 / 5, box.Y + size / 4) });
                    }
                    g.SmoothingMode = old;
                }
            }
            Rectangle tr = new Rectangle(box.Right + (LunaSkin.Active ? 4 * LunaSkin.K : Dpi.S(5)), 0, Math.Max(1, Width - box.Right - 6), Height);
            Color c = Enabled ? ForeColor : (LunaSkin.Active ? LunaSkin.PartText("button.pushbutton", true, Color.Gray) : Luna.Meta);
            TextFormatFlags fl = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, Text, Font, tr, c, fl);
            if (Focused && ShowFocusCues)
            {
                Size ts = TextRenderer.MeasureText(Text, Font, new Size(tr.Width, tr.Height), TextFormatFlags.NoPadding);
                Rectangle fr = new Rectangle(tr.X - 2, (Height - ts.Height) / 2 - 1, Math.Min(tr.Width, ts.Width) + 3, ts.Height + 2);
                ControlPaint.DrawFocusRectangle(g, fr);
            }
        }
    }

    /// <summary>
    /// A text box whose 1 px frame is the theme's edit border colour (#7f9db9 Blue, #a4b97f HomeStead, #a5acb2 Metallic; the scheme's
    /// border colour in dark mode) instead of the system frame, so it never shows a white edge on a dark window.
    /// </summary>
    public class LunaTextBox : TextBox
    {
        private const int WM_NCPAINT = 0x85;

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        public LunaTextBox()
        {
            BorderStyle = BorderStyle.FixedSingle;
        }

        public static Color FrameColor { get { return LunaSkin.Active ? LunaSkin.Sys("editborder", Luna.Border) : Luna.Border; } }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_NCPAINT && BorderStyle == BorderStyle.FixedSingle && IsHandleCreated)
            {
                IntPtr dc = GetWindowDC(Handle);
                if (dc != IntPtr.Zero)
                {
                    try
                    {
                        using (Graphics g = Graphics.FromHdc(dc))
                        using (Pen p = new Pen(FrameColor))
                            g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
                    }
                    finally { ReleaseDC(Handle, dc); }
                }
            }
        }
    }

    /// <summary>A progress bar: the real Luna track with its green chunks (dark mode: a flat bar in the scheme's colours).</summary>
    public class LunaProgress : Control
    {
        private int min, max = 100, val;

        public LunaProgress()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Size = new Size(100, 19);
        }

        public int Minimum { get { return min; } set { min = value; Invalidate(); } }
        public int Maximum { get { return max; } set { max = Math.Max(value, min + 1); Invalidate(); } }
        public int Value { get { return val; } set { int v = Math.Max(min, Math.Min(max, value)); if (v != val) { val = v; Invalidate(); } } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (SolidBrush b = new SolidBrush(Parent != null ? Parent.BackColor : Luna.Panel)) g.FillRectangle(b, ClientRectangle);
            double frac = max > min ? (double)(val - min) / (max - min) : 0;
            if (LunaSkin.Active)
            {
                int k = LunaSkin.K;
                Bitmap tr = LunaSkin.Get("progresstrack", 0);
                if (tr != null) LunaSkin.Draw9(g, tr, ClientRectangle, LunaSkin.Sizing("progress.bar"), true);
                Bitmap ch = LunaSkin.Get("progresschunk", 0);
                if (ch != null)
                {
                    Rectangle inner = new Rectangle(4 * k, 3 * k, Width - 8 * k, Height - 6 * k);
                    int fill = (int)(inner.Width * frac);
                    int cw = ch.Width, n = fill / cw;
                    int[] m = new int[] { 0, 0, 6 * k, 5 * k };
                    for (int i = 0; i < n; i++)
                        LunaSkin.Draw9(g, ch, new Rectangle(inner.X + i * cw, inner.Y, cw, inner.Height), m, false);
                }
            }
            else
            {
                Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
                using (SolidBrush b = new SolidBrush(Luna.Bg)) g.FillRectangle(b, r);
                using (SolidBrush b = new SolidBrush(Luna.BlueSoft)) g.FillRectangle(b, 2, 2, (int)((Width - 4) * frac), Height - 4);
                using (Pen p = new Pen(Luna.Border)) g.DrawRectangle(p, r);
            }
        }
    }

    /// <summary>
    /// A panel that paints itself: drawn into an off-screen bitmap first and put on the screen in one go. A plain Panel erases its background
    /// and then paints on top, and a repaint that happens while it is on screen (a clock tick, a picture that arrived) shows the erased state
    /// for a moment: the text and pictures blink. That is most visible on Windows XP and on machines without window composition.
    /// </summary>
    public class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
    }

    /// <summary>A group box: the real Luna group-box frame (tiled 9-slice) with the caption in the theme's group text colour.</summary>
    public class LunaGroupBox : Panel
    {
        public LunaGroupBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Luna.Ui;
            ForeColor = Luna.Ink;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (SolidBrush b = new SolidBrush(BackColor)) g.FillRectangle(b, ClientRectangle);
            Size ts = TextRenderer.MeasureText(Text, Font, new Size(Width, Height), TextFormatFlags.NoPadding);
            int top = ts.Height / 2;
            Rectangle frame = new Rectangle(0, top, Width, Height - top);
            if (LunaSkin.Active)
            {
                Bitmap f = LunaSkin.Get("groupbox", 0);
                if (f != null) LunaSkin.Draw9(g, f, frame, LunaSkin.Sizing("button.groupbox"), true);
            }
            else
            {
                using (Pen p = new Pen(Luna.Border)) g.DrawRectangle(p, frame.X, frame.Y, frame.Width - 1, frame.Height - 1);
            }
            if (Text.Length > 0)
            {
                int pad = 3 * (LunaSkin.Available ? LunaSkin.K : 1);
                Rectangle tr = new Rectangle(8 * (LunaSkin.Available ? LunaSkin.K : 1), 0, ts.Width + 2 * pad, ts.Height);
                using (SolidBrush b = new SolidBrush(BackColor)) g.FillRectangle(b, tr);
                Color c = LunaSkin.Active ? LunaSkin.PartText("button.groupbox", false, Luna.BlueDeep) : Luna.BlueDeep;
                TextRenderer.DrawText(g, Text, Font, new Rectangle(tr.X + pad, tr.Y, ts.Width, ts.Height), c, TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>A panel framed like a tab page body: the real Luna tab pane edge (9-slice) with the page inset inside it.</summary>
    public class LunaTabPane : Panel
    {
        public LunaTabPane()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UpdatePadding();
        }

        public void UpdatePadding()
        {
            int k = LunaSkin.Available ? LunaSkin.K : 1;
            Padding = LunaSkin.Available ? new Padding(2 * k, 2 * k, 4 * k, 4 * k) : new Padding(1);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (SolidBrush b = new SolidBrush(BackColor)) g.FillRectangle(b, ClientRectangle);
            if (LunaSkin.Active)
            {
                Bitmap f = LunaSkin.Get("tabpaneedge", 0);
                if (f != null) LunaSkin.Draw9(g, f, ClientRectangle, LunaSkin.Sizing("tab.pane"), false);
            }
            else
            {
                using (Pen p = new Pen(Luna.Border)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            }
        }
    }
}
