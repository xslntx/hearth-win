using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Hearth.UI
{
    public delegate void EmojiPicked(string emoji);

    /// <summary>
    /// The emoticon popup: a Messenger-style panel that opens next to its button (above it when there is room, kept on the
    /// screen), with a search box, category tabs (smileys, people, nature, food, activities, travel, objects, symbols, flags),
    /// a recently-used row, a grid of 32 px cells of the Apple emoji images, a skin-tone choice, and a preview of the emoji
    /// under the pointer or the keyboard selection. Arrow keys move, Enter inserts, Escape or a click outside closes it.
    /// Scaled images are cached and only the visible rows are drawn. Without the emoji folder it falls back to a short list
    /// of characters drawn with the system font.
    /// </summary>
    public sealed class EmojiPicker : Form
    {
        public static readonly string[] Fallback = new string[]
        {
            "😀", "😃", "😄", "😁", "😆", "😅", "😂", "🙂",
            "😉", "😊", "😇", "😍", "😘", "😋", "😜", "🤔",
            "😢", "😭", "😡", "😱", "😎", "👍", "👎", "🙏",
            "❤️", "🔥", "⭐", "🎉", "✅", "☕", "🍕", "🐱"
        };

        /// <summary>Environment.TickCount when a picker last closed: a click on the button that closed it must not reopen it.</summary>
        public static int ClosedAt = -10000;

        public event EmojiPicked Picked;

        private static readonly string[] CategoryOrder = new string[] { "Smileys & Emotion", "People & Body", "Animals & Nature", "Food & Drink", "Activities", "Travel & Places", "Objects", "Symbols", "Flags" };
        private static readonly string[] CategoryLabel = new string[] { "Smileys", "People", "Nature", "Food", "Activities", "Travel", "Objects", "Symbols", "Flags" };
        private static readonly Color[] ToneColors = new Color[] { Color.FromArgb(255, 204, 51), Color.FromArgb(247, 218, 190), Color.FromArgb(226, 184, 140), Color.FromArgb(190, 140, 96), Color.FromArgb(140, 94, 62), Color.FromArgb(88, 60, 42) };

        private static readonly List<string> recent = new List<string>(); // image files, newest first
        private static int tone; // 0 default, 1..5 light to dark
        private static bool stateLoaded;

        private readonly LunaTextBox search = new LunaTextBox();
        private readonly Surface surface;
        private static int S(int v) { return Dpi.S(v); }

        private static string StatePath(string name) { return Path.Combine(Hearth.App.Paths.Dir, name); }

        private static void LoadState()
        {
            if (stateLoaded) return;
            stateLoaded = true;
            try
            {
                if (File.Exists(StatePath("emoji-recent.txt")))
                    foreach (string l in File.ReadAllLines(StatePath("emoji-recent.txt"))) if (l.Trim().Length > 0 && recent.Count < 16) recent.Add(l.Trim());
                if (File.Exists(StatePath("emoji-tone.txt"))) int.TryParse(File.ReadAllText(StatePath("emoji-tone.txt")).Trim(), out tone);
                if (tone < 0 || tone > 5) tone = 0;
            }
            catch (Exception) { }
        }

        private static void SaveState()
        {
            try
            {
                File.WriteAllLines(StatePath("emoji-recent.txt"), recent.ToArray());
                File.WriteAllText(StatePath("emoji-tone.txt"), tone.ToString());
            }
            catch (Exception) { }
        }

        public EmojiPicker()
        {
            LoadState();
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "Emoticons";
            BackColor = Luna.Bg;
            Font = Luna.Ui;
            Headless.Apply(this);
            AutoScaleMode = AutoScaleMode.None; // every size here is already scaled by hand
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);

            int cols = 8, cell = S(32), sbw = LunaScrollBar.ThemeWidth, pad = S(6);
            int gridW = cols * cell + sbw;
            int w = gridW + 2;
            search.SetBounds(1 + pad, 1 + pad, gridW - 2 * pad, S(22));
            search.HandleCreated += new EventHandler(delegate { Native.SetCue(search, "Search emoticons..."); });
            search.TextChanged += new EventHandler(delegate { surface.SetFilter(search.Text); });
            surface = new Surface(this, cols, cell, sbw);
            int top = 1 + pad + S(22) + pad;
            surface.SetBounds(1, top, gridW, surface.TotalHeight);
            ClientSize = new Size(w, top + surface.TotalHeight + 1);
            Controls.Add(surface);
            Controls.Add(search);
            surface.PickRequested += new EmojiPicked(DoPick);
        }

        private void DoPick(string file)
        {
            string native = file.StartsWith("fallback:") ? file.Substring(9) : Emoji.FromFile(file);
            if (!file.StartsWith("fallback:"))
            {
                recent.Remove(file);
                recent.Insert(0, file);
                while (recent.Count > 16) recent.RemoveAt(recent.Count - 1);
                SaveState();
            }
            Close();
            if (Picked != null) Picked(native);
        }

        /// <summary>Opens the picker beside the button: above it when there is room, else below, always inside the screen.</summary>
        public void ShowNear(Form owner, Control button)
        {
            Rectangle b = button.RectangleToScreen(new Rectangle(0, 0, button.Width, button.Height));
            Rectangle wa = Screen.FromControl(button).WorkingArea;
            int x = b.Left, y = b.Top - Height - S(2);
            if (y < wa.Top) y = b.Bottom + S(2);
            if (y + Height > wa.Bottom) y = Math.Max(wa.Top, wa.Bottom - Height);
            if (x + Width > wa.Right) x = wa.Right - Width;
            if (x < wa.Left) x = wa.Left;
            Location = new Point(x, y);
            PopupGuard.Attach(this, owner);
            Show(owner);
            search.Focus();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Hearth.App.Paths.Log("picker size " + Size + " client " + ClientSize + " surface " + surface.Bounds + " dpi " + Dpi.Factor);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!IsDisposed) Close();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            ClosedAt = Environment.TickCount;
            base.OnFormClosed(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Luna.Bg);
            base.OnPaint(e);
            using (Pen p = new Pen(Luna.Silver)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if ((keyData & (Keys.Control | Keys.Alt)) == 0)
            {
                if (k == Keys.Escape) { Close(); return true; }
                if (k == Keys.Enter) { surface.PickSelected(); return true; }
                bool caretKeys = search.Text.Length > 0;
                if (k == Keys.Up || k == Keys.Down || k == Keys.PageUp || k == Keys.PageDown) { surface.Move(k); return true; }
                if ((k == Keys.Left || k == Keys.Right) && !caretKeys) { surface.Move(k); return true; }
                if (k == Keys.Tab) { surface.NextTab((keyData & Keys.Shift) != 0 ? -1 : 1); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ------------------------------------------------------------ the panel

        private sealed class Cell
        {
            public string File;   // image file (tone applied), or "fallback:<characters>"
            public string Name;
            public string Code;
        }

        private sealed class Surface : Control
        {
            public event EmojiPicked PickRequested;
            private readonly EmojiPicker owner;
            private readonly int cols, cell, sbw;
            private readonly LunaScrollBar bar = new LunaScrollBar();
            private readonly List<Cell> shown = new List<Cell>();
            private readonly List<string> cats = new List<string>();   // catalog category names present, in display order
            private readonly List<string> labels = new List<string>();
            private string category = "";
            private string filter = "";
            private int scrollY, hover = -1, sel = -1, hoverRecent = -1, hoverTab = -1, hoverTone = -1;
            private static readonly Dictionary<string, Bitmap> scaled = new Dictionary<string, Bitmap>();
            private static int scaledSize;

            // section geometry
            private int tabsH, recentH, gridH, previewH;

            public Surface(EmojiPicker owner, int cols, int cell, int sbw)
            {
                this.owner = owner;
                this.cols = cols; this.cell = cell; this.sbw = sbw;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                BackColor = Luna.Bg;
                tabsH = S(30);
                recentH = S(18) + cell + S(4);
                gridH = cell * 6;
                previewH = S(46);
                for (int i = 0; i < CategoryOrder.Length; i++)
                {
                    foreach (EmojiItem it in Emoji.Catalog) if (it.Category == CategoryOrder[i]) { cats.Add(CategoryOrder[i]); labels.Add(CategoryLabel[i]); break; }
                }
                if (cats.Count > 0) category = cats[0];
                bar.Parent = this;
                bar.SetBounds(cols * cell, tabsH + recentH, sbw, gridH);
                bar.Scroll += new ScrollEventHandler(delegate(object s, ScrollEventArgs e) { scrollY = e.NewValue; Invalidate(GridRect); });
                Pictures.Loaded += new EventHandler(OnLoaded);
                Rebuild();
            }

            public int TotalHeight { get { return tabsH + recentH + gridH + previewH; } }

            private void OnLoaded(object s, EventArgs e) { if (!IsDisposed) Invalidate(); }

            protected override void Dispose(bool disposing)
            {
                if (disposing) Pictures.Loaded -= new EventHandler(OnLoaded);
                base.Dispose(disposing);
            }

            private Rectangle GridRect { get { return new Rectangle(0, tabsH + recentH, cols * cell, gridH); } }
            private Rectangle PreviewRect { get { return new Rectangle(0, tabsH + recentH + gridH, Width, previewH); } }

            // ---------------------------------------------------- data

            private Cell Make(EmojiItem it)
            {
                Cell c = new Cell();
                c.Name = it.Name;
                c.Code = it.Keywords.Length > 0 ? ":" + it.Keywords.Split(' ')[0] + ":" : "";
                c.File = it.Tones != null && tone >= 1 ? it.Tones[tone - 1] : it.File;
                return c;
            }

            private void Rebuild()
            {
                shown.Clear();
                if (Emoji.Catalog.Count == 0)
                {
                    foreach (string f in EmojiPicker.Fallback) { Cell c = new Cell(); c.File = "fallback:" + f; c.Name = ""; c.Code = ""; shown.Add(c); }
                }
                else
                {
                    foreach (EmojiItem it in Emoji.Catalog)
                    {
                        if (filter.Length > 0)
                        {
                            if (it.Name.IndexOf(filter) < 0 && it.Keywords.IndexOf(filter) < 0) continue;
                        }
                        else if (it.Category != category) continue;
                        shown.Add(Make(it));
                    }
                }
                sel = -1; hover = -1; scrollY = 0;
                LayoutBar();
                Invalidate();
            }

            public void SetFilter(string text)
            {
                filter = text.Trim().ToLowerInvariant();
                Rebuild();
            }

            public void NextTab(int d)
            {
                if (cats.Count == 0 || filter.Length > 0) return;
                int i = (cats.IndexOf(category) + d + cats.Count) % cats.Count;
                category = cats[i];
                Rebuild();
            }

            private int Rows { get { return (shown.Count + cols - 1) / cols; } }

            private void LayoutBar()
            {
                int total = Rows * cell;
                bar.Minimum = 0;
                bar.LargeChange = gridH;
                bar.SmallChange = cell;
                bar.Maximum = Math.Max(total, gridH) - 1;
                bar.Enabled = total > gridH;
                bar.Visible = true;
                scrollY = Math.Max(0, Math.Min(scrollY, Math.Max(0, total - gridH)));
                bar.Value = scrollY;
            }

            private void SetScroll(int v)
            {
                int max = Math.Max(0, Rows * cell - gridH);
                v = Math.Max(0, Math.Min(max, v));
                if (v == scrollY) return;
                scrollY = v;
                bar.Value = v;
                Invalidate(GridRect);
            }

            // ---------------------------------------------------- keyboard

            public void Move(Keys k)
            {
                if (shown.Count == 0) return;
                int n = shown.Count;
                if (sel < 0) sel = Math.Max(0, Math.Min(n - 1, (scrollY / cell) * cols));
                else if (k == Keys.Left) sel = Math.Max(0, sel - 1);
                else if (k == Keys.Right) sel = Math.Min(n - 1, sel + 1);
                else if (k == Keys.Up) sel = sel - cols >= 0 ? sel - cols : sel;
                else if (k == Keys.Down) sel = sel + cols < n ? sel + cols : (sel / cols < (n - 1) / cols ? n - 1 : sel);
                else if (k == Keys.PageUp) sel = Math.Max(0, sel - cols * 5);
                else if (k == Keys.PageDown) sel = Math.Min(n - 1, sel + cols * 5);
                hover = -1;
                int top = (sel / cols) * cell;
                if (top < scrollY) SetScroll(top);
                else if (top + cell > scrollY + gridH) SetScroll(top + cell - gridH);
                Invalidate();
            }

            public void PickSelected()
            {
                int i = sel >= 0 ? sel : hover;
                if (i < 0 && shown.Count > 0) i = 0;
                if (i >= 0 && i < shown.Count && PickRequested != null) PickRequested(shown[i].File);
            }

            // ---------------------------------------------------- mouse

            private int GridIndexAt(Point p)
            {
                Rectangle g = GridRect;
                if (!g.Contains(p)) return -1;
                int i = ((p.Y - g.Y + scrollY) / cell) * cols + p.X / cell;
                return i < shown.Count ? i : -1;
            }

            private int RecentAt(Point p)
            {
                Rectangle r = new Rectangle(0, tabsH + S(18), cols * cell, cell);
                if (!r.Contains(p)) return -1;
                int i = p.X / cell;
                return i < recent.Count && i < cols ? i : -1;
            }

            private Rectangle TabRect(int i) { int w = (cols * cell + sbw) / Math.Max(1, cats.Count); return new Rectangle(i * w, 0, w, tabsH); }

            private int TabAt(Point p)
            {
                for (int i = 0; i < cats.Count; i++) if (TabRect(i).Contains(p)) return i;
                return -1;
            }

            private Rectangle ToneRect(int i)
            {
                int d = S(13), gap = S(3);
                int total = 6 * d + 5 * gap;
                PreviewRectCache = PreviewRect;
                return new Rectangle(Width - total - S(8) + i * (d + gap), PreviewRect.Y + (previewH - d) / 2, d, d);
            }
            private Rectangle PreviewRectCache;

            private int ToneAt(Point p)
            {
                for (int i = 0; i < 6; i++) if (ToneRect(i).Contains(p)) return i;
                return -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int g = GridIndexAt(e.Location), r = RecentAt(e.Location), t = TabAt(e.Location), tn = ToneAt(e.Location);
                if (g != hover || r != hoverRecent || t != hoverTab || tn != hoverTone)
                {
                    hover = g; hoverRecent = r; hoverTab = t; hoverTone = tn;
                    if (g >= 0) sel = -1;
                    Invalidate();
                    Cursor = (g >= 0 || r >= 0 || t >= 0 || tn >= 0) ? Cursors.Hand : Cursors.Default;
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                hover = -1; hoverRecent = -1; hoverTab = -1; hoverTone = -1;
                Invalidate();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                int t = TabAt(e.Location);
                if (t >= 0)
                {
                    owner.search.Text = "";
                    filter = "";
                    category = cats[t];
                    Rebuild();
                    return;
                }
                int tn = ToneAt(e.Location);
                if (tn >= 0)
                {
                    tone = tn;
                    SaveState();
                    Rebuild();
                    return;
                }
                int r = RecentAt(e.Location);
                if (r >= 0 && PickRequested != null) { PickRequested(recent[r]); return; }
                int g = GridIndexAt(e.Location);
                if (g >= 0 && PickRequested != null) PickRequested(shown[g].File);
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                SetScroll(scrollY - e.Delta / 120 * cell);
            }

            // ---------------------------------------------------- painting

            private static Bitmap Icon(string file, int size)
            {
                if (scaledSize != size) { foreach (Bitmap b in scaled.Values) b.Dispose(); scaled.Clear(); scaledSize = size; }
                Bitmap bmp;
                if (scaled.TryGetValue(file, out bmp)) return bmp;
                Image src = Emoji.Get(file);
                if (src == null) return null;
                bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, size, size));
                }
                scaled[file] = bmp;
                return bmp;
            }

            private void DrawEmoji(Graphics g, string file, Rectangle box, int size)
            {
                if (file.StartsWith("fallback:"))
                {
                    RichBlock b = RichBlock.Layout(file.Substring(9), Luna.Title, S(60), false);
                    b.Draw(g, new Point(box.X + (box.Width - b.Size.Width) / 2, box.Y + (box.Height - b.Size.Height) / 2), Luna.Ink, Luna.Link);
                    return;
                }
                Bitmap bmp = Icon(file, size);
                if (bmp != null) g.DrawImageUnscaled(bmp, box.X + (box.Width - size) / 2, box.Y + (box.Height - size) / 2);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Rectangle clip = e.ClipRectangle;
                g.Clear(Luna.Bg);
                int icon = S(24), small = S(20);
                // tabs
                if (clip.Top < tabsH)
                {
                    Luna.FillGradient(g, new Rectangle(0, 0, Width, tabsH), Luna.PanelTop, Luna.PanelBottom);
                    for (int i = 0; i < cats.Count; i++)
                    {
                        Rectangle r = TabRect(i);
                        bool on = filter.Length == 0 && cats[i] == category;
                        if (on)
                        {
                            using (SolidBrush b = new SolidBrush(Luna.Bg)) g.FillRectangle(b, r.X, r.Y + S(3), r.Width, r.Height - S(3));
                            using (Pen p = new Pen(Luna.Border)) { g.DrawLine(p, r.X, r.Y + S(3), r.X, r.Bottom); g.DrawLine(p, r.Right - 1, r.Y + S(3), r.Right - 1, r.Bottom); g.DrawLine(p, r.X, r.Y + S(3), r.Right - 1, r.Y + S(3)); }
                        }
                        else if (i == hoverTab)
                        {
                            using (SolidBrush b = new SolidBrush(Luna.Hover)) g.FillRectangle(b, r.X, r.Y + S(3), r.Width, r.Height - S(3));
                        }
                        foreach (EmojiItem it in Emoji.Catalog)
                            if (it.Category == cats[i]) { DrawEmoji(g, it.File, new Rectangle(r.X, r.Y + S(2), r.Width, r.Height - S(2)), small); break; }
                    }
                    using (Pen p = new Pen(Luna.Border)) g.DrawLine(p, 0, tabsH - 1, Width, tabsH - 1);
                    // tab hint: tooltip-like label is shown in the preview strip
                }
                // recently used
                Rectangle rr = new Rectangle(0, tabsH, Width, recentH);
                if (clip.IntersectsWith(rr))
                {
                    TextRenderer.DrawText(g, "Recently used", Luna.UiBold, new Rectangle(S(8), tabsH + S(2), Width, S(14)), Luna.Meta, TextFormatFlags.NoPadding);
                    if (recent.Count == 0)
                        TextRenderer.DrawText(g, "Emoticons you use show up here.", Luna.Italic, new Rectangle(S(8), tabsH + S(18), Width - S(16), cell), Luna.Meta, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    for (int i = 0; i < recent.Count && i < cols; i++)
                    {
                        Rectangle r = new Rectangle(i * cell, tabsH + S(18), cell, cell);
                        if (i == hoverRecent) DrawHot(g, r);
                        DrawEmoji(g, recent[i], r, icon);
                    }
                    using (Pen p = new Pen(Luna.Border)) g.DrawLine(p, 0, tabsH + recentH - 1, Width, tabsH + recentH - 1);
                }
                // grid: only the visible rows
                Rectangle gr = GridRect;
                if (clip.IntersectsWith(gr))
                {
                    Region old = g.Clip;
                    g.SetClip(gr, CombineMode.Intersect);
                    if (shown.Count == 0)
                        TextRenderer.DrawText(g, "No emoticons found.", Luna.Italic, new Rectangle(gr.X, gr.Y + S(20), gr.Width, S(20)), Luna.Meta, TextFormatFlags.HorizontalCenter);
                    int first = Math.Max(0, scrollY / cell), last = Math.Min(Rows - 1, (scrollY + gridH) / cell);
                    for (int row = first; row <= last; row++)
                        for (int c = 0; c < cols; c++)
                        {
                            int i = row * cols + c;
                            if (i >= shown.Count) break;
                            Rectangle r = new Rectangle(c * cell, gr.Y + row * cell - scrollY, cell, cell);
                            if (i == hover || i == sel) DrawHot(g, r);
                            DrawEmoji(g, shown[i].File, r, icon);
                        }
                    g.Clip = old;
                }
                // preview strip
                Rectangle pr = PreviewRect;
                if (clip.IntersectsWith(pr))
                {
                    Luna.FillGradient(g, pr, Luna.PanelTop, Luna.PanelBottom);
                    using (Pen p = new Pen(Luna.Border)) g.DrawLine(p, 0, pr.Y, Width, pr.Y);
                    Cell pv = null;
                    if (hoverRecent >= 0) { pv = new Cell(); pv.File = recent[hoverRecent]; pv.Name = NameOf(pv.File); pv.Code = ""; }
                    else if (hover >= 0) pv = shown[hover];
                    else if (sel >= 0 && sel < shown.Count) pv = shown[sel];
                    int big = S(32);
                    if (pv != null)
                    {
                        DrawEmoji(g, pv.File, new Rectangle(S(8), pr.Y + (previewH - big) / 2, big, big), big);
                        string nm = pv.Name.Length > 0 ? char.ToUpper(pv.Name[0]) + pv.Name.Substring(1) : "";
                        TextRenderer.DrawText(g, nm, Luna.UiBold, new Rectangle(S(8) + big + S(6), pr.Y + S(6), Width - big - S(130), S(16)), Luna.NameBlue, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                        TextRenderer.DrawText(g, pv.Code, Luna.Ui, new Rectangle(S(8) + big + S(6), pr.Y + S(24), Width - big - S(130), S(14)), Luna.Meta, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                    }
                    else if (hoverTab >= 0)
                        TextRenderer.DrawText(g, labels[hoverTab], Luna.UiBold, new Rectangle(S(10), pr.Y, Width - S(130), previewH), Luna.NameBlue, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    else
                        TextRenderer.DrawText(g, "Pick an emoticon", Luna.Ui, new Rectangle(S(10), pr.Y, Width - S(130), previewH), Luna.Meta, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    // skin tones
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    for (int i = 0; i < 6; i++)
                    {
                        Rectangle r = ToneRect(i);
                        using (SolidBrush b = new SolidBrush(ToneColors[i])) g.FillEllipse(b, r);
                        using (Pen p = new Pen(i == tone ? Luna.BlueDeep : Luna.Silver, i == tone ? Math.Max(2f, S(2)) : 1f)) g.DrawEllipse(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                        if (i == hoverTone && i != tone) using (Pen p = new Pen(Luna.BlueSoft)) g.DrawEllipse(p, r.X - 1, r.Y - 1, r.Width + 1, r.Height + 1);
                    }
                    g.SmoothingMode = SmoothingMode.None;
                }
            }

            private string NameOf(string file)
            {
                foreach (EmojiItem it in Emoji.Catalog)
                {
                    if (it.File == file) return it.Name;
                    if (it.Tones != null && Array.IndexOf(it.Tones, file) >= 0) return it.Name;
                }
                return "";
            }

            private void DrawHot(Graphics g, Rectangle r)
            {
                r.Inflate(-S(1), -S(1));
                using (SolidBrush b = new SolidBrush(Luna.Selected)) g.FillRectangle(b, r);
                using (Pen p = new Pen(Luna.BlueSoft)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            }
        }
    }
}
