using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// A window with the Luna look all the way to the edge: the title bar gradient, the 21 px caption buttons,
    /// the blue frame with its inner edge lines, rounded top corners, and a drawn menu bar, all from the web
    /// client's stylesheet. It is still an ordinary top-level window with a caption as far as Windows is
    /// concerned (WM_NCHITTEST answers HTCAPTION over the bar), so dragging, double-click maximise, Aero snap,
    /// Alt+Space and the taskbar behave natively on every Windows from XP to 11. HEARTH_FRAME=system turns it off.
    /// </summary>
    public class LunaForm : Form
    {
        public static bool Custom = Environment.GetEnvironmentVariable("HEARTH_FRAME") != "system";

        private const int WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84, WM_NCPAINT = 0x85, WM_NCACTIVATE = 0x86, WM_GETMINMAXINFO = 0x24;
        private const int WM_WINDOWPOSCHANGING = 0x46;
        private const int HTCLIENT = 1, HTCAPTION = 2, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x, y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS { public IntPtr hwnd, after; public int x, y, cx, cy, flags; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO { public POINT reserved, maxSize, maxPosition, minTrack, maxTrack; }

        private bool shifted;
        private bool active = true;
        private int hot = -1, down = -1;
        private Rectangle[] buttons = new Rectangle[3]; // minimise, maximise, close
        private LunaMenuBar menuBar;
        private MainMenu pendingMenu;
        private static int S(int v) { return Dpi.S(v); }

        protected bool Framed
        {
            get
            {
                return Custom && FormBorderStyle != FormBorderStyle.None && FormBorderStyle != FormBorderStyle.FixedToolWindow && FormBorderStyle != FormBorderStyle.SizableToolWindow;
            }
        }

        public LunaForm()
        {
            if (Headless.On) ShowInTaskbar = false;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        }

        // With the real Luna bitmaps the geometry is the theme's: a 29 px caption and 5 px frame, times the whole-number scale
        private int CaptionH { get { return LunaSkin.Available ? 29 * LunaSkin.K : S(30); } }
        private int FrameW { get { return LunaSkin.Available ? 5 * LunaSkin.K : S(3); } }
        private int regionVersion = -1;

        /// <summary>Use instead of Form.Menu: the menu is drawn in Luna style under the title bar.</summary>
        public void SetMainMenu(MainMenu menu)
        {
            if (!Framed) { Menu = menu; return; }
            pendingMenu = menu;
        }

        private Size designClient = Size.Empty;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                if (Headless.On) cp.ExStyle |= Headless.WS_EX_TOOLWINDOW; // no taskbar button, not in Alt+Tab
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Headless.On) { Opacity = 0; }
        }

        /// <summary>The client size the window was designed with, read before Windows adds its own caption and border to it.</summary>
        protected override void CreateHandle()
        {
            if (Framed && designClient.IsEmpty) designClient = ClientSize;
            base.CreateHandle();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (Framed && !shifted)
            {
                shifted = true;
                int c = CaptionH, f = FrameW;
                List<Control> loose = new List<Control>();
                List<AnchorStyles> anchors = new List<AnchorStyles>();
                List<Point> target = new List<Point>();
                foreach (Control k in Controls)
                {
                    if (k.Dock != DockStyle.None) continue;
                    loose.Add(k);
                    anchors.Add(k.Anchor);
                    target.Add(new Point(k.Left + f, k.Top + c));
                }
                Size min = MinimumSize;
                SuspendLayout();
                Size dc = designClient.IsEmpty ? ClientSize : designClient;
                Size = new Size(dc.Width + 2 * f, dc.Height + c + f); // not ClientSize: Windows would add the system caption and border again
                if (!min.IsEmpty) MinimumSize = new Size(min.Width, min.Height);
                Padding = new Padding(f, c, f, f);
                ResumeLayout(true);
                // Anchored controls are laid out relative to the padded area, which already moves some of them (labels and
                // other auto-sized ones); put every control exactly where the design had it, inside the frame, and
                // re-learn the anchor from there
                for (int i = 0; i < loose.Count; i++)
                {
                    loose[i].Anchor = AnchorStyles.None;
                    loose[i].Location = target[i];
                    loose[i].Anchor = anchors[i];
                }
                if (pendingMenu != null)
                {
                    menuBar = new LunaMenuBar(pendingMenu);
                    menuBar.Dock = DockStyle.Top;
                    Controls.Add(menuBar);
                }
                UpdateRegion();
                if (Environment.GetEnvironmentVariable("HEARTH_DEBUG_LAYOUT") != null)
                    foreach (Control k in Controls) Hearth.App.Paths.Log("layout " + GetType().Name + " " + k.GetType().Name + " " + k.Bounds + " client " + ClientSize + " size " + Size + " pad " + Padding);
            }
            Luna.StyleInputs(this);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr rgn, uint flags);

        /// <summary>Repaints the whole frame, caption and caption buttons now (RDW_INVALIDATE | RDW_FRAME | RDW_ALLCHILDREN | RDW_UPDATENOW).</summary>
        public void RedrawFrame()
        {
            if (IsHandleCreated && Visible && WindowState != FormWindowState.Minimized) RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x400 | 0x80 | 0x100);
        }

        private bool redrawQueued;

        private void QueueRedraw()
        {
            if (redrawQueued || !IsHandleCreated) return;
            redrawQueued = true;
            // once now and once after the layout that follows a resize has finished
            RedrawFrame();
            BeginInvoke(new MethodInvoker(delegate { redrawQueued = false; if (!IsDisposed) { UpdateRegion(); RedrawFrame(); } }));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (shifted) { UpdateRegion(); QueueRedraw(); }
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (shifted) QueueRedraw(); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); if (shifted) QueueRedraw(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (shifted && Visible) QueueRedraw(); }

        private void UpdateRegion()
        {
            if (!Framed) return;
            regionVersion = Scheme.Version;
            if (WindowState == FormWindowState.Maximized) { Region = null; return; }
            if (LunaSkin.Available)
            {
                // the curve is the caption bitmap's own transparent corner pixels: nothing is drawn outside it
                Region rg = LunaSkin.WindowRegion(Width, Height);
                if (rg != null) { Region = rg; return; }
            }
            int r = S(8);
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddArc(0, 0, r * 2, r * 2, 180, 90);
                gp.AddArc(Width - r * 2, 0, r * 2, r * 2, 270, 90);
                gp.AddLine(Width, r, Width, Height);
                gp.AddLine(Width, Height, 0, Height);
                gp.CloseFigure();
                Region = new Region(gp);
            }
        }

        /// <summary>Windows stick to the edges of the screen's work area when dragged within 12 px of them (Aero Snap does the rest on 7 and later).</summary>
        private void SnapToEdges(ref Message m)
        {
            if (WindowState != FormWindowState.Normal || !Visible) return;
            WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
            if ((wp.flags & 0x2) != 0 || (wp.flags & 0x1) == 0 && wp.cx != Width) return; // SWP_NOMOVE, or being resized
            Rectangle wa = Screen.FromRectangle(new Rectangle(wp.x, wp.y, wp.cx, wp.cy)).WorkingArea;
            int d = S(12);
            if (Math.Abs(wp.x - wa.Left) < d) wp.x = wa.Left;
            else if (Math.Abs(wp.x + wp.cx - wa.Right) < d) wp.x = wa.Right - wp.cx;
            if (Math.Abs(wp.y - wa.Top) < d) wp.y = wa.Top;
            else if (Math.Abs(wp.y + wp.cy - wa.Bottom) < d) wp.y = wa.Bottom - wp.cy;
            Marshal.StructureToPtr(wp, m.LParam, false);
        }

        protected override void WndProc(ref Message m)
        {
            if (Custom && m.Msg == WM_WINDOWPOSCHANGING && !Capture) SnapToEdges(ref m);
            if (Framed)
            {
                switch (m.Msg)
                {
                    case WM_NCCALCSIZE:
                        m.Result = IntPtr.Zero; // no non-client area: the whole window is client, we draw the frame
                        return;
                    case WM_NCPAINT:
                        m.Result = IntPtr.Zero;
                        return;
                    case WM_NCACTIVATE:
                        active = m.WParam != IntPtr.Zero;
                        if (LunaSkin.Active) Invalidate(); // the frame sides and bottom have an inactive look too
                        else Invalidate(new Rectangle(0, 0, Width, CaptionH + S(2)));
                        m.LParam = (IntPtr)(-1); // do not let Windows paint its own caption
                        base.WndProc(ref m);
                        return;
                    case WM_NCHITTEST:
                        {
                            int hit = HitTest(m);
                            if (hit != 0) { m.Result = (IntPtr)hit; return; }
                            break;
                        }
                    case WM_GETMINMAXINFO:
                        {
                            base.WndProc(ref m);
                            MINMAXINFO mmi = (MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(MINMAXINFO));
                            Screen sc = Screen.FromHandle(Handle);
                            Rectangle wa = sc.WorkingArea;
                            mmi.maxPosition.x = wa.X - sc.Bounds.X;
                            mmi.maxPosition.y = wa.Y - sc.Bounds.Y;
                            mmi.maxSize.x = wa.Width;
                            mmi.maxSize.y = wa.Height;
                            Marshal.StructureToPtr(mmi, m.LParam, true);
                            return;
                        }
                }
            }
            base.WndProc(ref m);
        }

        private int HitTest(Message m)
        {
            int x = (short)((long)m.LParam & 0xFFFF), y = (short)(((long)m.LParam >> 16) & 0xFFFF);
            Point p = PointToClient(new Point(x, y));
            bool sizable = FormBorderStyle == FormBorderStyle.Sizable && WindowState == FormWindowState.Normal;
            if (sizable)
            {
                int g = Math.Max(FrameW + 1, S(5)), corner = S(12);
                bool l = p.X < g, r = p.X >= Width - g, t = p.Y < g, b = p.Y >= Height - g;
                if (t && p.X < corner || l && p.Y < corner) return HTTOPLEFT;
                if (t && p.X >= Width - corner || r && p.Y < corner) return HTTOPRIGHT;
                if (b && p.X < corner || l && p.Y >= Height - corner) return HTBOTTOMLEFT;
                if (b && p.X >= Width - corner || r && p.Y >= Height - corner) return HTBOTTOMRIGHT;
                if (l) return HTLEFT;
                if (r) return HTRIGHT;
                if (t) return HTTOP;
                if (b) return HTBOTTOM;
            }
            if (p.Y >= 0 && p.Y < CaptionH)
            {
                LayoutButtons();
                for (int i = 0; i < 3; i++) if (!buttons[i].IsEmpty && buttons[i].Contains(p)) return HTCLIENT;
                return HTCAPTION;
            }
            return 0;
        }

        private void LayoutButtons()
        {
            int sz = S(21), gap = S(2), y = S(5);
            int x = Width - FrameW - S(3) - sz;
            if (LunaSkin.Available)
            {
                int k = LunaSkin.K;
                sz = 21 * k; gap = 3 * k; y = 5 * k;
                x = Width - 4 * k - sz;
            }
            buttons[2] = ControlBox ? new Rectangle(x, y, sz, sz) : Rectangle.Empty;
            if (ControlBox) x -= sz + gap;
            bool canMax = ControlBox && MaximizeBox && FormBorderStyle == FormBorderStyle.Sizable;
            buttons[1] = canMax ? new Rectangle(x, y, sz, sz) : Rectangle.Empty;
            if (canMax) x -= sz + gap;
            buttons[0] = ControlBox && MinimizeBox ? new Rectangle(x, y, sz, sz) : Rectangle.Empty;
        }

        // ------------------------------------------------------------ drawing

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (shifted) Invalidate(new Rectangle(0, 0, Width, CaptionH));
        }

        /// <summary>The width of the area inside the frame (what a subclass's own drawing sees as its width).</summary>
        /// <summary>Top-left of the area inside the frame: TextRenderer ignores the graphics transform, so text positions add this.</summary>
        protected Point Origin { get { return Framed && shifted ? new Point(FrameW, CaptionH) : Point.Empty; } }

        protected int InnerWidth { get { return Framed && shifted ? Width - 2 * FrameW : ClientSize.Width; } }

        /// <summary>
        /// Paints the frame and caption first, then clips to the area inside the frame and moves the origin there, so a form that draws its
        /// own content in OnPaint (or a Paint handler) works in design coordinates and can never paint over the caption.
        /// </summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Framed && shifted)
            {
                PaintChrome(e.Graphics);
                int f = FrameW, c = CaptionH;
                e.Graphics.SetClip(new Rectangle(f, c, Width - 2 * f, Height - c - f));
                e.Graphics.TranslateTransform(f, c);
            }
            base.OnPaint(e);
        }

        private void PaintChrome(Graphics g)
        {
            if (regionVersion != Scheme.Version) UpdateRegion();
            if (LunaSkin.Active) { PaintSkinned(g); return; }
            int cap = CaptionH, f = FrameW;
            Color[] stops = active
                ? new Color[] { Luna.M(3, 101, 241), Luna.M(0, 88, 233), Luna.M(0, 83, 225), Luna.M(0, 85, 234), Luna.M(0, 96, 248), Luna.M(0, 101, 253), Luna.M(0, 70, 224) }
                : new Color[] { Luna.M(138, 166, 245), Luna.M(119, 150, 240), Luna.M(105, 143, 240), Luna.M(95, 138, 242), Luna.M(78, 122, 231), Luna.M(72, 116, 224) };
            float[] pos = active ? new float[] { 0f, 0.10f, 0.32f, 0.56f, 0.78f, 0.92f, 1f } : new float[] { 0f, 0.18f, 0.45f, 0.70f, 0.92f, 1f };
            Rectangle bar = new Rectangle(0, 0, Width, cap);
            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, -1, Width, cap + 2), stops[0], stops[stops.Length - 1], 90f))
            {
                ColorBlend cb = new ColorBlend();
                cb.Positions = pos;
                cb.Colors = stops;
                b.InterpolationColors = cb;
                g.FillRectangle(b, bar);
            }
            Color frame = active ? Luna.M(0, 85, 234) : Luna.M(101, 130, 245);
            Color frameDark = active ? Luna.M(0, 60, 220) : Luna.M(76, 95, 200);
            using (SolidBrush fb = new SolidBrush(frame))
            {
                g.FillRectangle(fb, 0, cap, f, Height - cap);
                g.FillRectangle(fb, Width - f, cap, f, Height - cap);
                g.FillRectangle(fb, 0, Height - f, Width, f);
            }
            // the inner edge lines (the web frame's inset highlight and shade)
            using (Pen pl = new Pen(active ? Luna.M(58, 134, 245) : frame)) g.DrawLine(pl, f - 1, cap, f - 1, Height - f);
            using (Pen pr = new Pen(active ? Luna.M(10, 63, 192) : frameDark)) g.DrawLine(pr, Width - f, cap, Width - f, Height - f);
            using (Pen top = new Pen(Color.FromArgb(active ? 105 : 70, 255, 255, 255))) g.DrawLine(top, 0, 1, Width - 1, 1); // straight 1px highlight
            using (Pen edge = new Pen(frameDark)) g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);

            Icon ic = Icon;
            int tx = S(8);
            if (ic != null)
            {
                int isz = S(16);
                g.DrawIcon(ic, new Rectangle(S(7), (cap - isz) / 2, isz, isz));
                tx = S(7) + isz + S(5);
            }
            LayoutButtons();
            int right = Width - S(10);
            for (int i = 0; i < 3; i++) if (!buttons[i].IsEmpty) right = Math.Min(right, buttons[i].Left - S(6));
            Rectangle tr = new Rectangle(tx, 0, Math.Max(10, right - tx), cap);
            using (Font tf = new Font("Trebuchet MS", 9.75f * (float)Dpi.FontFactor, FontStyle.Bold))
            {
                Rectangle sh = tr; sh.Offset(1, 1);
                TextRenderer.DrawText(g, Text, tf, sh, Luna.M(15, 16, 137), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(g, Text, tf, tr, active ? Color.White : Color.FromArgb(225, 232, 252), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
            for (int i = 0; i < 3; i++) if (!buttons[i].IsEmpty) DrawButton(g, i);
        }

        /// <summary>The frame and caption from the real Luna bitmaps (9-slice with the theme's margins, whole-pixel scaling).</summary>
        private void PaintSkinned(Graphics g)
        {
            int k = LunaSkin.K, cap = 29 * k, f = 5 * k;
            int a = active ? 0 : 1;
            bool max = WindowState == FormWindowState.Maximized;
            Bitmap cb = LunaSkin.Get(max ? "framemaximized" : "framecaption", a);
            if (cb != null) LunaSkin.Draw9(g, cb, new Rectangle(0, 0, Width, cap), LunaSkin.Sizing(max ? "window.maxcaption" : "window.caption"), false);
            Bitmap fl = LunaSkin.Get("frameleft", a), fr = LunaSkin.Get("frameright", a), fb = LunaSkin.Get("framebottom", a);
            if (fl != null) LunaSkin.Draw9(g, fl, new Rectangle(0, cap, f, Height - cap - f), LunaSkin.Sizing("window.frameleft"), false);
            if (fr != null) LunaSkin.Draw9(g, fr, new Rectangle(Width - f, cap, f, Height - cap - f), LunaSkin.Sizing("window.frameright"), false);
            if (fb != null) LunaSkin.Draw9(g, fb, new Rectangle(0, Height - f, Width, f), LunaSkin.Sizing("window.framebottom"), false);

            Icon ic = Icon;
            int tx = 6 * k;
            if (ic != null)
            {
                int isz = 16 * k;
                g.DrawIcon(ic, new Rectangle(6 * k, (cap - isz) / 2 + k, isz, isz));
                tx = 6 * k + isz + 4 * k;
            }
            LayoutButtons();
            int right = Width - 10 * k;
            for (int i = 0; i < 3; i++) if (!buttons[i].IsEmpty) right = Math.Min(right, buttons[i].Left - 4 * k);
            Rectangle tr = new Rectangle(tx, 4 * k, Math.Max(10, right - tx), 21 * k);
            Color text = active ? LunaSkin.Sys("captiontext", Color.White) : LunaSkin.Sys("inactivecaptiontext", Color.White);
            TextFormatFlags fl2 = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            using (Font tf = Luna.MakePx("Trebuchet MS", 13f * k, FontStyle.Bold))
            {
                if (active && LunaSkin.SysText("capshadowactive") == "1")
                {
                    Rectangle sh = tr; sh.Offset(k, k);
                    TextRenderer.DrawText(g, Text, tf, sh, LunaSkin.Sys("capshadow", Color.Black), fl2);
                }
                TextRenderer.DrawText(g, Text, tf, tr, text, fl2);
            }
            for (int i = 0; i < 3; i++)
            {
                if (buttons[i].IsEmpty) continue;
                int kind = i == 0 ? 0 : i == 2 ? 2 : (max ? 3 : 1);
                int st = (down == i && hot == i) ? 2 : hot == i ? 1 : 0;
                Bitmap bb = LunaSkin.CaptionButton(kind, st, active);
                if (bb != null) g.DrawImage(bb, buttons[i].X, buttons[i].Y, bb.Width, bb.Height);
            }
        }

        private void DrawButton(Graphics g, int i)
        {
            Rectangle r = buttons[i];
            bool isClose = i == 2, isHot = hot == i, isDown = down == i && hot == i;
            Color[] cols;
            Color border;
            if (isClose)
            {
                border = Color.FromArgb(204, 86, 54); // #cc5636
                cols = isDown ? new Color[] { Color.FromArgb(197, 69, 32), Color.FromArgb(178, 60, 25) }
                    : isHot ? new Color[] { Color.FromArgb(245, 161, 137), Color.FromArgb(238, 138, 111), Color.FromArgb(236, 122, 92), Color.FromArgb(233, 107, 68) }
                    : new Color[] { Color.FromArgb(236, 139, 111), Color.FromArgb(231, 115, 89), Color.FromArgb(228, 97, 67), Color.FromArgb(225, 86, 46) };
            }
            else
            {
                border = Luna.M(16, 69, 190);
                cols = isDown ? new Color[] { Luna.M(42, 95, 216), Luna.M(35, 88, 210) }
                    : isHot ? new Color[] { Luna.M(134, 169, 255), Luna.M(109, 149, 252), Luna.M(101, 144, 251), Luna.M(84, 132, 248) }
                    : new Color[] { Luna.M(95, 140, 247), Luna.M(70, 119, 245), Luna.M(59, 119, 245), Luna.M(42, 112, 242) };
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath gp = Luna.RoundRect(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), S(3)))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(r, cols[0], cols[cols.Length - 1], 90f))
                {
                    ColorBlend cb = new ColorBlend();
                    cb.Colors = cols;
                    cb.Positions = cols.Length == 2 ? new float[] { 0f, 1f } : new float[] { 0f, 0.4f, 0.7f, 1f };
                    b.InterpolationColors = cb;
                    g.FillPath(b, gp);
                }
                using (Pen p = new Pen(border)) g.DrawPath(p, gp);
            }
            g.SmoothingMode = SmoothingMode.None;
            using (Pen hi = new Pen(Color.FromArgb(110, 255, 255, 255))) g.DrawLine(hi, r.X + 2, r.Y + 1, r.Right - 3, r.Y + 1);
            using (Pen w = new Pen(Color.White, Math.Max(2, S(2))))
            {
                int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, h = S(4);
                if (i == 0) g.DrawLine(w, cx - h, cy + h - 1, cx + h - 1, cy + h - 1);
                else if (i == 1)
                {
                    if (WindowState == FormWindowState.Maximized)
                    {
                        g.DrawRectangle(w, cx - h + 2, cy - h - 1, h * 2 - 3, h * 2 - 3);
                        g.DrawRectangle(w, cx - h - 1, cy - h + 2, h * 2 - 3, h * 2 - 3);
                    }
                    else g.DrawRectangle(w, cx - h, cy - h, h * 2 - 1, h * 2 - 1);
                }
                else
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.DrawLine(w, cx - h, cy - h, cx + h, cy + h);
                    g.DrawLine(w, cx + h, cy - h, cx - h, cy + h);
                    g.SmoothingMode = SmoothingMode.None;
                }
            }
        }

        // ------------------------------------------------------------ caption buttons

        private int ButtonAt(Point p)
        {
            for (int i = 0; i < 3; i++) if (!buttons[i].IsEmpty && buttons[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!Framed) return;
            int h = e.Y < CaptionH ? ButtonAt(e.Location) : -1;
            if (h != hot) { hot = h; Invalidate(new Rectangle(0, 0, Width, CaptionH)); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot != -1) { hot = -1; Invalidate(new Rectangle(0, 0, Width, CaptionH)); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Framed && e.Button == MouseButtons.Left && e.Y < CaptionH)
            {
                down = ButtonAt(e.Location);
                if (down >= 0) { Capture = true; Invalidate(new Rectangle(0, 0, Width, CaptionH)); }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!Framed || down < 0) return;
            int d = down;
            down = -1;
            Capture = false;
            Invalidate(new Rectangle(0, 0, Width, CaptionH));
            if (ButtonAt(e.Location) != d) return;
            if (d == 0) WindowState = FormWindowState.Minimized;
            else if (d == 1) WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            else Close();
        }
    }

    /// <summary>The menu bar under the Luna title bar, drawn by hand; each title opens the original menu as a popup.</summary>
    public sealed class LunaMenuBar : Control
    {
        private readonly MainMenu menu;
        private readonly List<Rectangle> rects = new List<Rectangle>();
        private int hot = -1;
        private static int S(int v) { return Dpi.S(v); }

        public LunaMenuBar(MainMenu menu)
        {
            this.menu = menu;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = S(22);
            Font = Luna.Ui;
        }

        private static string Plain(string t) { return t.Replace("&", ""); }

        private Rectangle chevron = Rectangle.Empty;
        private int firstHidden = int.MaxValue; // menus from this index on do not fit and live behind the chevron

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Luna.FillGradient(g, ClientRectangle, Luna.PanelTop, Luna.PanelBottom);
            using (Pen p = new Pen(Luna.Border)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
            Layout();
            for (int i = 0; i < rects.Count && i < firstHidden; i++)
            {
                Rectangle r = rects[i];
                if (i == hot)
                {
                    using (SolidBrush b = new SolidBrush(Luna.Selected)) g.FillRectangle(b, r);
                    using (Pen p = new Pen(Luna.BlueSoft)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
                TextRenderer.DrawText(g, Plain(menu.MenuItems[i].Text), Font, r, Luna.BlueDeep, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            if (!chevron.IsEmpty)
            {
                if (hot == rects.Count)
                {
                    using (SolidBrush b = new SolidBrush(Luna.Selected)) g.FillRectangle(b, chevron);
                    using (Pen p = new Pen(Luna.BlueSoft)) g.DrawRectangle(p, chevron.X, chevron.Y, chevron.Width - 1, chevron.Height - 1);
                }
                // the double chevron, drawn as two small arrows pointing right (">>")
                int cx = chevron.X + chevron.Width / 2, cy = chevron.Y + chevron.Height / 2, s = Math.Max(2, S(3));
                using (Pen p = new Pen(Luna.BlueDeep, Math.Max(1, S(1))))
                {
                    for (int j = -1; j <= 0; j++)
                    {
                        int x = cx + j * S(4);
                        g.DrawLine(p, x - s / 2, cy - s, x + s / 2, cy);
                        g.DrawLine(p, x + s / 2, cy, x - s / 2, cy + s);
                    }
                }
            }
        }

        /// <summary>Lays the titles out; the ones that do not fit are left out and listed behind a chevron at the right end.</summary>
        private void Layout()
        {
            rects.Clear();
            chevron = Rectangle.Empty;
            firstHidden = int.MaxValue;
            int x = S(4), cw = S(18);
            for (int i = 0; i < menu.MenuItems.Count; i++)
            {
                string t = Plain(menu.MenuItems[i].Text);
                Size sz = TextRenderer.MeasureText(t, Font, new Size(1000, 100), TextFormatFlags.NoPadding);
                Rectangle r = new Rectangle(x, S(2), sz.Width + S(14), Height - S(5));
                rects.Add(r);
                x = r.Right + S(2);
            }
            // everything fits, or find the first title whose right edge crosses the space kept for the chevron
            if (rects.Count > 0 && rects[rects.Count - 1].Right > Width - S(2))
            {
                int limit = Width - cw - S(2);
                for (int i = 0; i < rects.Count; i++)
                    if (rects[i].Right > limit) { firstHidden = i; break; }
                chevron = new Rectangle(Width - cw - S(2), S(2), cw, Height - S(5));
            }
        }

        private int At(Point p)
        {
            for (int i = 0; i < rects.Count && i < firstHidden; i++) if (rects[i].Contains(p)) return i;
            if (!chevron.IsEmpty && chevron.Contains(p)) return rects.Count; // the chevron
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = At(e.Location);
            if (h != hot) { hot = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hot = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = At(e.Location);
            if (i < 0) return;
            ContextMenu cm = new ContextMenu();
            if (i == rects.Count)
            {
                // the hidden titles as sub menus of the chevron's menu
                for (int j = firstHidden; j < menu.MenuItems.Count; j++)
                {
                    MenuItem sub = new MenuItem(menu.MenuItems[j].Text);
                    foreach (MenuItem mi in menu.MenuItems[j].MenuItems) sub.MenuItems.Add(mi.CloneMenu());
                    cm.MenuItems.Add(sub);
                }
                cm.Show(this, new Point(chevron.Right - S(2), Height), LeftRightAlignment.Left);
                return;
            }
            foreach (MenuItem mi in menu.MenuItems[i].MenuItems) cm.MenuItems.Add(mi.CloneMenu());
            cm.Show(this, new Point(rects[i].X, Height));
        }
    }
}
