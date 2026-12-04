using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;
using Hearth.Model;

namespace Hearth.UI
{
    /// <summary>
    /// The look: Windows XP Luna meets Windows Live Messenger, taken from the web
    /// client's palette (web/src/styles.css). Light blues, silver borders, Tahoma,
    /// Trebuchet for titles, glossy split-highlight buttons.
    /// </summary>
    public static class Luna
    {
        public static Color Panel = Luna.M(238, 243, 250);
        public static Color PanelTop = Luna.M(234, 244, 253);
        public static Color PanelBottom = Luna.M(211, 230, 247);
        public static Color Border = Luna.M(185, 208, 230);
        public static Color Silver = Luna.M(185, 200, 216);
        public static Color Blue = Luna.M(31, 111, 190);
        public static Color BlueDeep = Luna.M(20, 73, 126);
        public static Color BlueSoft = Luna.M(74, 151, 219);
        public static Color Ink = Luna.M(34, 48, 63);
        public static Color NameBlue = Luna.M(31, 78, 122);
        public static Color Section = Luna.M(47, 107, 168);
        public static Color Meta = Luna.M(76, 104, 132);
        public static Color Hover = Luna.M(229, 239, 249);
        public static Color Selected = Luna.M(207, 228, 247);
        public static Color BubbleBorder = Luna.M(185, 208, 230);
        public static Color MineTop = Luna.M(220, 236, 251);
        public static Color MineBottom = Luna.M(207, 228, 247);
        public static Color MineBorder = Luna.M(169, 201, 232);
        public static Color Link = Luna.M(11, 79, 179);
        public static Color ReadGreen = Luna.M(46, 139, 58);
        public static Color Badge = Luna.M(226, 89, 63);
        public static Color Online = Luna.M(58, 168, 58);
        public static Color Away = Luna.M(217, 154, 43);
        public static Color Busy = Luna.M(204, 59, 59);
        public static Color Offline = Luna.M(154, 166, 178);
        /// <summary>The window background (white in msn/light).</summary>
        public static Color Bg = Color.White;

        /// <summary>Card surfaces such as incoming bubbles (ink-700 in the web client).</summary>
        public static Color Card { get { return Scheme.Var("ink-700", Color.White); } }

        /// <summary>Gives text boxes, lists and combo boxes the scheme's surface and text colours.</summary>
        public static void StyleInputs(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Label && (c.ForeColor == SystemColors.ControlText || c.ForeColor == SystemColors.WindowText)) c.ForeColor = Ink;
                if (c is TextBox || c is ComboBox || c is ListView || c is ListBox || c is NumericUpDown)
                {
                    c.BackColor = Bg;
                    c.ForeColor = Ink;
                }
                StyleInputs(c);
            }
        }

        /// <summary>A colour written in the msn/light scheme, in the current scheme.</summary>
        public static Color M(int r, int g, int b) { return Scheme.Map(Color.FromArgb(r, g, b), false); }
        public static Color M(Color c) { return Scheme.Map(c, false); }
        /// <summary>Same for text colours.</summary>
        public static Color T(int r, int g, int b) { return Scheme.Map(Color.FromArgb(r, g, b), true); }

        /// <summary>Recomputes the palette after the scheme changed.</summary>
        public static void Recolor()
        {
            Panel = M(238, 243, 250);
            PanelTop = M(234, 244, 253);
            PanelBottom = M(211, 230, 247);
            Border = M(185, 208, 230);
            Silver = M(185, 200, 216);
            Blue = M(31, 111, 190);
            BlueDeep = T(20, 73, 126);
            BlueSoft = M(74, 151, 219);
            Ink = T(34, 48, 63);
            NameBlue = T(31, 78, 122);
            Section = T(47, 107, 168);
            Meta = T(76, 104, 132);
            Hover = M(229, 239, 249);
            Selected = M(207, 228, 247);
            BubbleBorder = M(185, 208, 230);
            MineTop = M(220, 236, 251);
            MineBottom = M(207, 228, 247);
            MineBorder = M(169, 201, 232);
            Link = T(11, 79, 179);
            Bg = M(255, 255, 255);
            Silver = M(185, 200, 216);
        }

        public static readonly Font Ui = Make("Tahoma", 8.25f, FontStyle.Regular);
        public static readonly Font UiBold = Make("Tahoma", 8.25f, FontStyle.Bold);
        public static readonly Font Body = Make("Tahoma", 9f, FontStyle.Regular);
        public static readonly Font BodyBold = Make("Tahoma", 9f, FontStyle.Bold);
        public static readonly Font Small = Make("Tahoma", 7.5f, FontStyle.Regular);
        public static readonly Font Italic = Make("Tahoma", 8.25f, FontStyle.Italic);
        public static readonly Font Title = Make("Trebuchet MS", 11f, FontStyle.Bold);
        public static readonly Font Heading = Make("Trebuchet MS", 9.5f, FontStyle.Bold);

        private static string emojiFont;

        /// <summary>A font that can show emoji on this system (colour on Windows 8.1+, mono earlier, else null).</summary>
        public static string EmojiFamily
        {
            get
            {
                if (emojiFont == null)
                {
                    emojiFont = "";
                    string[] candidates = new string[] { "Segoe UI Emoji", "Segoe UI Symbol", "Arial Unicode MS" };
                    foreach (string c in candidates)
                    {
                        foreach (FontFamily f in FontFamily.Families)
                        {
                            if (f.Name == c)
                            {
                                emojiFont = c;
                                return emojiFont;
                            }
                        }
                    }
                }
                return emojiFont;
            }
        }

        public static Font Make(string family, float size, FontStyle style)
        {
            float pts = (float)(size * Dpi.FontFactor);
            try
            {
                Font f = new Font(family, pts, style);
                return f;
            }
            catch (Exception)
            {
                return new Font(SystemFonts.DefaultFont.FontFamily, pts, style);
            }
        }

        /// <summary>A font sized in device pixels (for sizes computed from a drawn rectangle).</summary>
        public static Font MakePx(string family, float px, FontStyle style)
        {
            try
            {
                return new Font(family, px, style, GraphicsUnit.Pixel);
            }
            catch (Exception)
            {
                return new Font(SystemFonts.DefaultFont.FontFamily, px, style, GraphicsUnit.Pixel);
            }
        }

        public static string StatusLabel(string status)
        {
            switch (status)
            {
                case "online": return "Online";
                case "away": return "Away";
                case "busy": return "Busy";
                case "invisible": return "Appear Offline";
                default: return "Offline";
            }
        }

        public static Color StatusColor(string status)
        {
            switch (status)
            {
                case "online": return Online;
                case "away": return Away;
                case "busy": return Busy;
                default: return Offline;
            }
        }

        // ------------------------------------------------------------ shapes

        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            return RoundRect(r, radius, radius, radius, radius);
        }

        public static GraphicsPath RoundRect(Rectangle r, int tl, int tr, int br, int bl)
        {
            GraphicsPath p = new GraphicsPath();
            int right = r.Right - 1, bottom = r.Bottom - 1;
            if (tl > 0) p.AddArc(r.X, r.Y, tl * 2, tl * 2, 180, 90); else p.AddLine(r.X, r.Y, r.X, r.Y);
            if (tr > 0) p.AddArc(right - tr * 2, r.Y, tr * 2, tr * 2, 270, 90); else p.AddLine(right, r.Y, right, r.Y);
            if (br > 0) p.AddArc(right - br * 2, bottom - br * 2, br * 2, br * 2, 0, 90); else p.AddLine(right, bottom, right, bottom);
            if (bl > 0) p.AddArc(r.X, bottom - bl * 2, bl * 2, bl * 2, 90, 90); else p.AddLine(r.X, bottom, r.X, bottom);
            p.CloseFigure();
            return p;
        }

        public static void FillGradient(Graphics g, Rectangle r, Color top, Color bottom)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(r.X, r.Y - 1, r.Width, r.Height + 2), top, bottom, 90f))
            {
                g.FillRectangle(b, r);
            }
        }

        /// <summary>The Messenger button: pale blue, a hard split highlight at the middle.</summary>
        public static void DrawGloss(Graphics g, Rectangle r, bool hot, bool down, bool isDefault, bool enabled, int radius)
        {
            radius = Math.Max(2, Dpi.S(radius));
            Color b0, b1, b2, b3, border;
            if (!enabled)
            {
                using (GraphicsPath p = RoundRect(r, radius))
                using (SolidBrush sb = new SolidBrush(Luna.M(242, 245, 249)))
                using (Pen pen = new Pen(Luna.M(198, 210, 224)))
                {
                    g.FillPath(sb, p);
                    g.DrawPath(pen, p);
                }
                return;
            }
            if (down)
            {
                b0 = Luna.M(185, 209, 238); b1 = Luna.M(207, 224, 245);
                b2 = Luna.M(194, 216, 241); b3 = Luna.M(214, 230, 248);
                border = Luna.M(58, 111, 174);
            }
            else if (hot)
            {
                b0 = Luna.M(255, 255, 255); b1 = Luna.M(228, 240, 252);
                b2 = Luna.M(205, 227, 250); b3 = Luna.M(182, 214, 247);
                border = Luna.M(59, 127, 196);
            }
            else
            {
                b0 = Luna.M(253, 254, 255); b1 = Luna.M(236, 243, 252);
                b2 = Luna.M(217, 231, 248); b3 = Luna.M(201, 220, 243);
                border = isDefault ? Luna.M(47, 111, 184) : Luna.M(140, 171, 214);
            }
            Rectangle top = new Rectangle(r.X, r.Y, r.Width, r.Height / 2);
            Rectangle bot = new Rectangle(r.X, r.Y + r.Height / 2, r.Width, r.Height - r.Height / 2);
            using (GraphicsPath p = RoundRect(r, radius))
            {
                Region old = g.Clip;
                g.SetClip(p, CombineMode.Intersect);
                FillGradient(g, top, b0, b1);
                FillGradient(g, bot, b2, b3);
                g.Clip = old;
                if (isDefault || hot)
                {
                    Rectangle inner = new Rectangle(r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3);
                    using (GraphicsPath ip = RoundRect(inner, Math.Max(0, radius - 1)))
                    using (Pen glow = new Pen(Color.FromArgb(hot ? 200 : 170, 130, 195, 255)))
                    {
                        g.DrawPath(glow, ip);
                    }
                }
                using (Pen pen = new Pen(border))
                {
                    g.DrawPath(pen, p);
                }
            }
        }

        // ------------------------------------------------------------ people

        public static Color ParseHex(string hex, Color fallback)
        {
            try
            {
                if (hex != null && hex.Length == 7 && hex[0] == '#')
                {
                    return Color.FromArgb(Convert.ToInt32(hex.Substring(1, 2), 16), Convert.ToInt32(hex.Substring(3, 2), 16), Convert.ToInt32(hex.Substring(5, 2), 16));
                }
            }
            catch (FormatException)
            {
            }
            return fallback;
        }

        private static Image frame1, frame2, defaultBuddy;
        private static readonly Dictionary<int, Image> tinted = new Dictionary<int, Image>();

        private static Image Resource(string name)
        {
            try
            {
                using (Stream st = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Hearth." + name))
                {
                    if (st == null) return null;
                    using (Image raw = Image.FromStream(st))
                    {
                        return new Bitmap(raw);
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The default display picture (the web client's buddy), rotated to the user's accent colour.</summary>
        private static Image DefaultPicture(UserInfo u)
        {
            if (defaultBuddy == null) defaultBuddy = Resource("pp.png");
            if (defaultBuddy == null) return null;
            Color c = ParseHex(u != null ? u.AvatarColor : "", Luna.M(46, 131, 212));
            float hue = c.GetHue();
            int delta = (int)Math.Round(hue - 210f);
            if (delta == 0) return defaultBuddy;
            lock (tinted)
            {
                Image t;
                if (tinted.TryGetValue(delta, out t)) return t;
                double a = delta * Math.PI / 180.0, cos = Math.Cos(a), sin = Math.Sin(a);
                // the same matrix CSS hue-rotate() uses
                float[][] m = new float[][]
                {
                    new float[] { (float)(0.213 + cos * 0.787 - sin * 0.213), (float)(0.213 - cos * 0.213 + sin * 0.143), (float)(0.213 - cos * 0.213 - sin * 0.787), 0, 0 },
                    new float[] { (float)(0.715 - cos * 0.715 - sin * 0.715), (float)(0.715 + cos * 0.285 + sin * 0.140), (float)(0.715 - cos * 0.715 + sin * 0.715), 0, 0 },
                    new float[] { (float)(0.072 - cos * 0.072 + sin * 0.928), (float)(0.072 - cos * 0.072 - sin * 0.283), (float)(0.072 + cos * 0.928 + sin * 0.072), 0, 0 },
                    new float[] { 0, 0, 0, 1, 0 },
                    new float[] { 0, 0, 0, 0, 1 },
                };
                Bitmap bmp = new Bitmap(defaultBuddy.Width, defaultBuddy.Height);
                using (Graphics g = Graphics.FromImage(bmp))
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(new ColorMatrix(m));
                    g.DrawImage(defaultBuddy, new Rectangle(0, 0, bmp.Width, bmp.Height), 0, 0, defaultBuddy.Width, defaultBuddy.Height, GraphicsUnit.Pixel, ia);
                }
                tinted[delta] = bmp;
                return bmp;
            }
        }

        /// <summary>
        /// A display picture. Framed, it sits in the original Windows Live Messenger frame
        /// (border-wlm.png): the picture window is 73.44% by 74.02% of the frame art, starting
        /// 11.72% across and 10.24% down, like web/src/components/Avatar.tsx. r is the whole frame.
        /// </summary>
        public static void DrawAvatar(Graphics g, Rectangle r, UserInfo u, Image img, bool framed, bool showStatus)
        {
            Image pic = img != null ? img : DefaultPicture(u);
            InterpolationMode old = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (framed)
            {
                Rectangle hole = new Rectangle(r.X + (int)Math.Round(r.Width * 0.1172), r.Y + (int)Math.Round(r.Height * 0.1024),
                    (int)Math.Round(r.Width * 0.7344), (int)Math.Round(r.Height * 0.7402));
                if (pic != null) DrawCover(g, pic, hole);
                else { using (SolidBrush b = new SolidBrush(BlueSoft)) g.FillRectangle(b, hole); }
                Image frame;
                if (r.Width > 128)
                {
                    if (frame2 == null) frame2 = Resource("border-wlm@2x.png");
                    frame = frame2;
                }
                else
                {
                    if (frame1 == null) frame1 = Resource("border-wlm.png");
                    frame = frame1;
                }
                if (frame != null) g.DrawImage(frame, r);
                else using (Pen p = new Pen(Luna.M(120, 150, 190))) g.DrawRectangle(p, hole);
            }
            else if (pic != null)
            {
                DrawCover(g, pic, r);
            }
            g.InterpolationMode = old;
            if (showStatus && u != null)
            {
                // bottom-left, as in the web client
                // Avatar.tsx: max(9, round(size * 0.21)) css px, at -bottom-0.5 -left-0.5 (2 px out of the corner)
                int d = Math.Max(Dpi.S(9), (int)Math.Round(r.Width * 0.21));
                StatusIcons.Draw(g, r.X - Dpi.S(2), r.Bottom - d + Dpi.S(2), d, u.Status, true);
            }
        }

        /// <summary>Fill a rectangle with a picture, cropping to keep the aspect ratio (object-fit: cover).</summary>
        public static void DrawCover(Graphics g, Image pic, Rectangle dest)
        {
            double sx = (double)dest.Width / pic.Width, sy = (double)dest.Height / pic.Height;
            double sc = Math.Max(sx, sy);
            int sw = (int)Math.Round(dest.Width / sc), sh = (int)Math.Round(dest.Height / sc);
            Rectangle src = new Rectangle((pic.Width - sw) / 2, (pic.Height - sh) / 2, sw, sh);
            g.DrawImage(pic, dest, src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel);
        }

        public static void DrawStatusDot(Graphics g, Point center, string status, int size)
        {
            StatusIcons.Draw(g, center.X - size / 2, center.Y - size / 2, size, status, true);
        }

        // ------------------------------------------------------------ branding

        /// <summary>The Hearth butterfly: two pairs of wings in Luna blues, a body and feelers.</summary>
        public static void DrawButterfly(Graphics g, Rectangle r)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float w = r.Width, h = r.Height;
            GraphicsState st = g.Save();
            g.TranslateTransform(r.X, r.Y);
            g.ScaleTransform(w / 100f, h / 100f);

            using (GraphicsPath upper = new GraphicsPath())
            using (GraphicsPath lower = new GraphicsPath())
            {
                // right wings (drawn then mirrored)
                for (int side = 0; side < 2; side++)
                {
                    Matrix m = new Matrix();
                    if (side == 1)
                    {
                        m.Scale(-1, 1);
                        m.Translate(-100, 0);
                    }
                    upper.Reset();
                    upper.AddBezier(new PointF(50, 46), new PointF(58, 12), new PointF(84, 2), new PointF(95, 14));
                    upper.AddBezier(new PointF(95, 14), new PointF(102, 30), new PointF(78, 52), new PointF(52, 54));
                    upper.CloseFigure();
                    lower.Reset();
                    lower.AddBezier(new PointF(52, 54), new PointF(80, 52), new PointF(92, 66), new PointF(82, 82));
                    lower.AddBezier(new PointF(82, 82), new PointF(72, 94), new PointF(56, 80), new PointF(50, 60));
                    lower.CloseFigure();
                    upper.Transform(m);
                    lower.Transform(m);
                    using (LinearGradientBrush ub = new LinearGradientBrush(new RectangleF(0, 0, 100, 60), Luna.M(120, 190, 255), Luna.M(18, 92, 200), 70f))
                    using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(0, 50, 100, 45), Luna.M(90, 165, 245), Luna.M(12, 70, 170), 80f))
                    using (Pen edge = new Pen(Luna.M(10, 52, 130), 1.6f))
                    {
                        g.FillPath(ub, upper);
                        g.FillPath(lb, lower);
                        g.DrawPath(edge, upper);
                        g.DrawPath(edge, lower);
                    }
                    // a soft highlight on the big wing
                    using (GraphicsPath hl = new GraphicsPath())
                    {
                        hl.AddBezier(new PointF(56, 40), new PointF(62, 20), new PointF(78, 10), new PointF(88, 16));
                        hl.AddBezier(new PointF(88, 16), new PointF(76, 22), new PointF(66, 34), new PointF(56, 40));
                        hl.Transform(m);
                        using (SolidBrush wb = new SolidBrush(Color.FromArgb(120, 255, 255, 255)))
                        {
                            g.FillPath(wb, hl);
                        }
                    }
                }
            }
            using (GraphicsPath body = new GraphicsPath())
            {
                body.AddEllipse(46.5f, 30, 7, 52);
                using (LinearGradientBrush bb = new LinearGradientBrush(new RectangleF(44, 30, 12, 52), Luna.M(70, 80, 100), Luna.M(20, 30, 50), 0f))
                {
                    g.FillPath(bb, body);
                }
            }
            using (Pen feeler = new Pen(Luna.M(20, 30, 50), 1.6f))
            {
                g.DrawBezier(feeler, new PointF(49, 32), new PointF(46, 20), new PointF(40, 14), new PointF(34, 12));
                g.DrawBezier(feeler, new PointF(51, 32), new PointF(54, 20), new PointF(60, 14), new PointF(66, 12));
            }
            g.Restore(st);
            g.SmoothingMode = old;
        }

        public static Bitmap ButterflyBitmap(int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                DrawButterfly(g, new Rectangle(0, 0, size, size));
            }
            return bmp;
        }

        private static Icon appIcon;

        /// <summary>The window and tray icon: the executable's own icon when it has one, otherwise drawn.</summary>
        public static Icon AppIcon(int size)
        {
            try
            {
                using (Bitmap b = ButterflyBitmap(size))
                {
                    return Icon.FromHandle(b.GetHicon());
                }
            }
            catch (Exception)
            {
                return SystemIcons.Application;
            }
        }

        public static Icon WindowIcon
        {
            get
            {
                if (appIcon == null)
                {
                    appIcon = AppIcon(32);
                }
                return appIcon;
            }
        }
    }

    /// <summary>The glossy Messenger push button. Supports Enter/Esc via IButtonControl.</summary>
    public class GlossButton : Control, IButtonControl
    {
        private bool hot;
        private bool down;
        private bool isDefault;
        private DialogResult dialogResult = DialogResult.None;
        public Image Glyph;
        /// <summary>The banded Luna Start-button green (the web client's .wlm-startbtn), for the call actions.</summary>
        public bool Green;

        public GlossButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            Size = new Size(75, 23);
            Font = Luna.Ui;
            Cursor = Cursors.Default;
        }

        public DialogResult DialogResult
        {
            get { return dialogResult; }
            set { dialogResult = value; }
        }

        /// <summary>For the parts sheet (--skin-sheet): fixes the hot and pressed look without a mouse.</summary>
        public void ForceState(bool isHot, bool isDown) { hot = isHot; down = isDown; Invalidate(); }

        public void NotifyDefault(bool value)
        {
            isDefault = value;
            Invalidate();
        }

        public void PerformClick()
        {
            if (Enabled)
            {
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (dialogResult != DialogResult.None)
            {
                Form f = FindForm();
                if (f != null) f.DialogResult = dialogResult;
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Focus(); Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Enter || keyData == Keys.Space || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                PerformClick();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        /// <summary>
        /// The call actions: an ordinary Luna push button (same bitmap or gloss as every toolbar button, same height) with a green
        /// telephone handset in front of the label. Returns the rectangle left for the label.
        /// </summary>
        private Rectangle DrawCallGlyph(Graphics g, Rectangle tr, Color textColor)
        {
            double sc = Math.Max(1.0, Dpi.Factor);
            int sz = (int)Math.Round(Math.Min(Height - 12 * sc, 12 * sc)); // the whole handset, caps included, stays clear of the top and bottom edges
            Size ts = TextRenderer.MeasureText(Text, Font, new Size(1000, 100), TextFormatFlags.NoPadding);
            int gap = (int)Math.Round(5 * sc);
            int total = sz + gap + ts.Width;
            int x = tr.X + Math.Max(4, (tr.Width - total) / 2), y = tr.Y + (int)Math.Round(tr.Height / 2.0 - 0.55 * sz); // the drawn handset spans 0.05 to 1.05 of sz vertically: centre that span
            Color c = Enabled ? (Scheme.Dark ? Color.FromArgb(86, 214, 86) : Color.FromArgb(22, 150, 22)) : Luna.M(170, 182, 196);
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // a handset: a curved grip between an earpiece and a mouthpiece, each a short fat bar pointing at the centre of the curve
            float R = sz * 0.78f;
            PointF ctr = new PointF(x + sz * 0.80f, y + sz * 0.20f);
            float a0 = 112f * (float)Math.PI / 180f, a1 = 178f * (float)Math.PI / 180f;
            using (Pen grip = new Pen(c, Math.Max(2f, sz * 0.20f)))
            using (Pen cap = new Pen(c, Math.Max(3f, sz * 0.34f)))
            {
                grip.StartCap = LineCap.Round; grip.EndCap = LineCap.Round;
                cap.StartCap = LineCap.Round; cap.EndCap = LineCap.Round;
                g.DrawArc(grip, ctr.X - R, ctr.Y - R, 2 * R, 2 * R, 112f, 66f);
                float[] ang = new float[] { a0, a1 };
                for (int i = 0; i < 2; i++)
                {
                    PointF p0 = new PointF(ctr.X + R * (float)Math.Cos(ang[i]), ctr.Y + R * (float)Math.Sin(ang[i]));
                    PointF p1 = new PointF(ctr.X + (R - sz * 0.26f) * (float)Math.Cos(ang[i]), ctr.Y + (R - sz * 0.26f) * (float)Math.Sin(ang[i]));
                    g.DrawLine(cap, p0, p1);
                }
            }
            g.SmoothingMode = old;
            return new Rectangle(x + sz + gap, tr.Y, ts.Width + 2, tr.Height);
        }

        /// <summary>The real Luna push button (5 states) or, for the call actions, the Start-button bitmap (3 states).</summary>
        private void PaintSkin(Graphics g)
        {
            int k = LunaSkin.K;
            Rectangle r = new Rectangle(0, 0, Width, Height);
            Color text;
            bool green = Green && Enabled;
            {
                int idx = !Enabled ? 3 : down && hot ? 2 : hot ? 1 : (isDefault || Focused) ? 4 : 0;
                Bitmap bb = LunaSkin.Get("button", idx);
                if (bb != null) LunaSkin.Draw9(g, bb, r, LunaSkin.Sizing("button.pushbutton"), false);
                text = LunaSkin.PartText("button.pushbutton", !Enabled, Enabled ? Color.Black : Color.Gray);
            }
            Rectangle tr = r;
            if (down && hot) tr.Offset(k, k);
            if (Glyph != null)
            {
                g.DrawImage(Glyph, new Rectangle(tr.X + 6, tr.Y + (tr.Height - 16) / 2, 16, 16));
                tr = new Rectangle(tr.X + 22, tr.Y, tr.Width - 22, tr.Height);
            }
            TextFormatFlags fl = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            if (Green) tr = DrawCallGlyph(g, tr, text);
            TextRenderer.DrawText(g, Text, Font, tr, text, fl);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Luna.Panel);
            if (LunaSkin.Active) { PaintSkin(g); return; }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width, Height);
            Luna.DrawGloss(g, r, hot && !down, down, isDefault || Focused, Enabled, 3);
            g.SmoothingMode = SmoothingMode.None;
            Rectangle tr = r;
            if (down) tr.Offset(0, 1);
            if (Glyph != null)
            {
                g.DrawImage(Glyph, new Rectangle(tr.X + 6, tr.Y + (tr.Height - 16) / 2, 16, 16));
                tr = new Rectangle(tr.X + 22, tr.Y, tr.Width - 22, tr.Height);
            }
            if (Green) tr = DrawCallGlyph(g, tr, Enabled ? Luna.M(27, 63, 115) : Luna.M(154, 168, 186));
            TextRenderer.DrawText(g, Text, Font, tr, Enabled ? Luna.M(27, 63, 115) : Luna.M(154, 168, 186),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}
