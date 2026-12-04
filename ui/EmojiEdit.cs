using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace Hearth.UI
{
    public delegate void FilesHandler(string[] paths);

    /// <summary>
    /// The message composer. A plain TextBox cannot show colour emoji, so this is a small
    /// multi-line editor drawn with the same RichBlock layout as the message bubbles: typing,
    /// caret and selection (keyboard and mouse), cut/copy/paste, undo, word wrap, scrolling,
    /// and emoji as images. Enter sends, Shift+Enter makes a new line. Pasted pictures and
    /// files are offered to the window as attachments.
    /// </summary>
    public sealed class EmojiEdit : Control
    {
        private string text = "";
        private int caret;
        private int anchor;
        private RichBlock block;
        private int scrollY;
        private readonly LunaScrollBar bar = new LunaScrollBar();
        private readonly Timer blink = new Timer();
        private bool caretOn = true;
        private int wantX = -1;
        private readonly List<string> undo = new List<string>();
        private readonly List<int> undoCaret = new List<int>();
        private bool dragging;

        public event EventHandler SendRequested;
        public event FilesHandler FilesPasted;
        public event EventHandler Escaped;

        private static int S(int v) { return Dpi.S(v); }

        public EmojiEdit()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            TabStop = true;
            BackColor = Luna.Bg;
            Font = Luna.Body;
            Cursor = Cursors.IBeam;
            AllowDrop = true;
            bar.Dock = DockStyle.Right;
            bar.Scroll += new ScrollEventHandler(delegate(object s, ScrollEventArgs e) { scrollY = e.NewValue; Invalidate(); });
            Controls.Add(bar);
            blink.Interval = 530;
            blink.Tick += new EventHandler(delegate { caretOn = !caretOn; Invalidate(); });
            Pictures.Loaded += new EventHandler(OnPictureLoaded);
            ContextMenu = BuildMenu();
        }

        private void OnPictureLoaded(object s, EventArgs e) { if (!IsDisposed) Relayout(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { blink.Dispose(); Pictures.Loaded -= new EventHandler(OnPictureLoaded); } // static event: see ContactList
            base.Dispose(disposing);
        }

        public override string Text
        {
            get { return text; }
            set
            {
                text = (value ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
                caret = anchor = text.Length;
                undo.Clear(); undoCaret.Clear();
                Relayout();
                OnTextChanged(EventArgs.Empty);
            }
        }

        public int TextLength { get { return text.Length; } }

        private int Pad { get { return S(4); } }

        private int LayoutWidth
        {
            get { return Math.Max(40, ClientSize.Width - bar.Width - Pad * 2); }
        }

        private void Relayout()
        {
            block = RichBlock.Layout(text, Font, LayoutWidth, false);
            // a trailing newline leaves an empty last line; the layout already has it
            int view = ClientSize.Height - Pad * 2;
            int total = block.Size.Height;
            bar.Minimum = 0;
            bar.Maximum = Math.Max(total, view) - 1;
            bar.LargeChange = Math.Max(1, view);
            bar.SmallChange = block.LineHeight;
            bar.Visible = total > view;
            EnsureCaretVisible();
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (block != null) Relayout();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            Relayout();
        }

        private void EnsureCaretVisible()
        {
            if (block == null) return;
            int li;
            Point cp = block.CaretPoint(caret, out li);
            int view = ClientSize.Height - Pad * 2;
            if (cp.Y < scrollY) scrollY = cp.Y;
            else if (cp.Y + block.LineHeight > scrollY + view) scrollY = cp.Y + block.LineHeight - view;
            scrollY = Math.Max(0, Math.Min(scrollY, Math.Max(0, block.Size.Height - view)));
            if (bar.Visible) bar.Value = Math.Min(scrollY, Math.Max(0, bar.Maximum - bar.LargeChange + 1));
        }

        // ------------------------------------------------------------ editing primitives

        private int SelStart { get { return Math.Min(caret, anchor); } }
        private int SelEnd { get { return Math.Max(caret, anchor); } }

        private void PushUndo()
        {
            undo.Add(text);
            undoCaret.Add(caret);
            if (undo.Count > 60) { undo.RemoveAt(0); undoCaret.RemoveAt(0); }
        }

        private void Replace(int start, int end, string with)
        {
            PushUndo();
            text = text.Substring(0, start) + with + text.Substring(end);
            caret = anchor = start + with.Length;
            wantX = -1;
            Relayout();
            OnTextChanged(EventArgs.Empty);
        }

        public void InsertText(string s)
        {
            s = s.Replace("\r\n", "\n").Replace('\r', '\n');
            Replace(SelStart, SelEnd, s);
        }

        public void Clear()
        {
            Text = "";
        }

        private int PrevCluster(int i)
        {
            if (i <= 0) return 0;
            // an emoji cluster that ends exactly at i
            for (int start = Math.Max(0, i - 40); start < i; start++)
            {
                int len = Emoji.ClusterLength(text, start);
                if (len > 0 && start + len == i) return start;
            }
            if (i >= 2 && char.IsLowSurrogate(text[i - 1]) && char.IsHighSurrogate(text[i - 2])) return i - 2;
            return i - 1;
        }

        private int NextCluster(int i)
        {
            if (i >= text.Length) return text.Length;
            int len = Emoji.ClusterLength(text, i);
            if (len > 0) return i + len;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length) return i + 2;
            return i + 1;
        }

        private void Move(int to, bool extend)
        {
            caret = Math.Max(0, Math.Min(text.Length, to));
            if (!extend) anchor = caret;
            caretOn = true;
            EnsureCaretVisible();
            Invalidate();
        }

        // ------------------------------------------------------------ keyboard

        protected override bool IsInputKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || k == Keys.Home || k == Keys.End ||
                k == Keys.Enter || k == Keys.Back || k == Keys.Delete || k == Keys.PageUp || k == Keys.PageDown || k == Keys.Escape)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            bool shift = e.Shift, ctrl = e.Control;
            switch (e.KeyCode)
            {
                case Keys.Enter:
                    if (shift || ctrl) InsertText("\n");
                    else if (SendRequested != null) SendRequested(this, EventArgs.Empty);
                    e.Handled = true; e.SuppressKeyPress = true;
                    return;
                case Keys.Escape:
                    if (Escaped != null) Escaped(this, EventArgs.Empty);
                    e.Handled = true;
                    return;
                case Keys.Back:
                    if (SelStart != SelEnd) Replace(SelStart, SelEnd, "");
                    else if (caret > 0)
                    {
                        int from = ctrl ? WordStart(caret) : PrevCluster(caret);
                        Replace(from, caret, "");
                    }
                    e.Handled = true; e.SuppressKeyPress = true;
                    return;
                case Keys.Delete:
                    if (SelStart != SelEnd) Replace(SelStart, SelEnd, "");
                    else if (caret < text.Length) Replace(caret, NextCluster(caret), "");
                    e.Handled = true; e.SuppressKeyPress = true;
                    return;
                case Keys.Left:
                    if (!shift && SelStart != SelEnd) Move(SelStart, false);
                    else Move(ctrl ? WordStart(caret) : PrevCluster(caret), shift);
                    wantX = -1; e.Handled = true; return;
                case Keys.Right:
                    if (!shift && SelStart != SelEnd) Move(SelEnd, false);
                    else Move(ctrl ? WordEnd(caret) : NextCluster(caret), shift);
                    wantX = -1; e.Handled = true; return;
                case Keys.Up:
                    MoveLine(-1, shift); e.Handled = true; return;
                case Keys.Down:
                    MoveLine(1, shift); e.Handled = true; return;
                case Keys.PageUp:
                    for (int i = 0; i < 3; i++) MoveLine(-1, shift);
                    e.Handled = true; return;
                case Keys.PageDown:
                    for (int i = 0; i < 3; i++) MoveLine(1, shift);
                    e.Handled = true; return;
                case Keys.Home:
                    {
                        if (ctrl) { Move(0, shift); }
                        else
                        {
                            int li; block.CaretPoint(caret, out li);
                            Move(block.Lines[li].Start, shift);
                        }
                        wantX = -1; e.Handled = true; return;
                    }
                case Keys.End:
                    {
                        if (ctrl) { Move(text.Length, shift); }
                        else
                        {
                            int li; block.CaretPoint(caret, out li);
                            int end = block.Lines[li].End;
                            // stay before a hard line break
                            if (end > block.Lines[li].Start && end <= text.Length && end > 0 && end - 1 < text.Length && text[end - 1] == '\n') end--;
                            Move(end, shift);
                        }
                        wantX = -1; e.Handled = true; return;
                    }
            }
            if (ctrl)
            {
                if (e.KeyCode == Keys.A) { anchor = 0; Move(text.Length, true); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.C) { CopySel(); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.X) { CopySel(); if (SelStart != SelEnd) Replace(SelStart, SelEnd, ""); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.V) { Paste(); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.Z) { DoUndo(); e.Handled = true; e.SuppressKeyPress = true; return; }
            }
            else if (e.Shift && e.KeyCode == Keys.Insert) { Paste(); e.Handled = true; e.SuppressKeyPress = true; return; }
            base.OnKeyDown(e);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            char c = e.KeyChar;
            if (c >= ' ' && c != 127)
            {
                InsertText(c.ToString());
                e.Handled = true;
            }
            else if (c == '\t')
            {
                InsertText("    ");
                e.Handled = true;
            }
            base.OnKeyPress(e);
        }

        private bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }

        private int WordStart(int i)
        {
            while (i > 0 && !IsWordChar(text[i - 1])) i--;
            while (i > 0 && IsWordChar(text[i - 1])) i--;
            return i;
        }

        private int WordEnd(int i)
        {
            while (i < text.Length && !IsWordChar(text[i])) i++;
            while (i < text.Length && IsWordChar(text[i])) i++;
            return i;
        }

        private void MoveLine(int dir, bool extend)
        {
            int li;
            Point cp = block.CaretPoint(caret, out li);
            if (wantX < 0) wantX = cp.X;
            int target = li + dir;
            if (target < 0) { Move(0, extend); return; }
            if (target >= block.Lines.Count) { Move(text.Length, extend); return; }
            RichLine l = block.Lines[target];
            int idx = block.IndexAt(new Point(wantX, l.Top + l.Height / 2));
            int max = l.End;
            if (max > l.Start && max - 1 < text.Length && text[max - 1] == '\n') max--;
            Move(Math.Min(idx, max), extend);
        }

        private void CopySel()
        {
            if (SelStart == SelEnd) return;
            try { Clipboard.SetText(text.Substring(SelStart, SelEnd - SelStart).Replace("\n", "\r\n")); } catch (Exception) { }
        }

        private void Paste()
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    System.Collections.Specialized.StringCollection files = Clipboard.GetFileDropList();
                    string[] arr = new string[files.Count];
                    files.CopyTo(arr, 0);
                    if (FilesPasted != null && arr.Length > 0) { FilesPasted(arr); return; }
                }
                if (Clipboard.ContainsText())
                {
                    InsertText(Clipboard.GetText());
                    return;
                }
                if (Clipboard.ContainsImage() && FilesPasted != null)
                {
                    using (Image img = Clipboard.GetImage())
                    {
                        string path = Path.Combine(Path.GetTempPath(), "image-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                        img.Save(path, ImageFormat.Png);
                        FilesPasted(new string[] { path });
                    }
                }
            }
            catch (Exception)
            {
                // the clipboard can be locked by another program; ignore this attempt
            }
        }

        private void DoUndo()
        {
            if (undo.Count == 0) return;
            text = undo[undo.Count - 1];
            caret = anchor = Math.Min(undoCaret[undoCaret.Count - 1], text.Length);
            undo.RemoveAt(undo.Count - 1);
            undoCaret.RemoveAt(undoCaret.Count - 1);
            Relayout();
            OnTextChanged(EventArgs.Empty);
        }

        private ContextMenu BuildMenu()
        {
            ContextMenu m = new ContextMenu();
            m.MenuItems.Add(new MenuItem("Undo", new EventHandler(delegate { DoUndo(); })));
            m.MenuItems.Add(new MenuItem("-"));
            m.MenuItems.Add(new MenuItem("Cut", new EventHandler(delegate { CopySel(); if (SelStart != SelEnd) Replace(SelStart, SelEnd, ""); })));
            m.MenuItems.Add(new MenuItem("Copy", new EventHandler(delegate { CopySel(); })));
            m.MenuItems.Add(new MenuItem("Paste", new EventHandler(delegate { Paste(); })));
            m.MenuItems.Add(new MenuItem("Select all", new EventHandler(delegate { anchor = 0; Move(text.Length, true); })));
            m.Popup += new EventHandler(delegate
            {
                bool sel = SelStart != SelEnd;
                m.MenuItems[0].Enabled = undo.Count > 0;
                m.MenuItems[2].Enabled = sel;
                m.MenuItems[3].Enabled = sel;
            });
            return m;
        }

        // ------------------------------------------------------------ mouse

        private int IndexFromPoint(Point p)
        {
            if (block == null) return 0;
            return block.IndexAt(new Point(p.X - Pad, p.Y - Pad + scrollY));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                Capture = true;
                int idx = IndexFromPoint(e.Location);
                Move(idx, (ModifierKeys & Keys.Shift) != 0);
                wantX = -1;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging) Move(IndexFromPoint(e.Location), true);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            dragging = false;
            Capture = false;
            base.OnMouseUp(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int idx = IndexFromPoint(e.Location);
            anchor = WordStartAt(idx);
            Move(WordEnd(Math.Max(anchor, 0)), true);
            base.OnMouseDoubleClick(e);
        }

        private int WordStartAt(int i)
        {
            while (i > 0 && IsWordChar(text[i - 1])) i--;
            return i;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!bar.Visible) { base.OnMouseWheel(e); return; }
            int view = ClientSize.Height - Pad * 2;
            scrollY = Math.Max(0, Math.Min(Math.Max(0, block.Size.Height - view), scrollY - e.Delta / 120 * block.LineHeight * 2));
            bar.Value = Math.Min(scrollY, Math.Max(0, bar.Maximum - bar.LargeChange + 1));
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            caretOn = true;
            blink.Start();
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            blink.Stop();
            caretOn = false;
            Invalidate();
            base.OnLostFocus(e);
        }

        // ------------------------------------------------------------ painting

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Luna.Bg);
            using (Pen p = new Pen(Focused ? Luna.BlueSoft : Luna.Silver))
                g.DrawRectangle(p, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            if (block == null) Relayout();
            Region old = g.Clip;
            g.SetClip(new Rectangle(1, 1, ClientSize.Width - 2 - (bar.Visible ? bar.Width : 0), ClientSize.Height - 2), System.Drawing.Drawing2D.CombineMode.Intersect);
            Point origin = new Point(Pad, Pad - scrollY);
            // selection
            if (SelStart != SelEnd)
            {
                using (SolidBrush sb = new SolidBrush(Luna.M(180, 205, 240)))
                {
                    foreach (RichLine l in block.Lines)
                    {
                        int x0 = -1, x1 = -1;
                        foreach (RichItem it in l.Items)
                        {
                            if (it.Start + it.Length <= SelStart || it.Start >= SelEnd) continue;
                            int a = it.Rect.X, b = it.Rect.Right;
                            if (!it.IsEmoji && it.Text != " ")
                            {
                                if (SelStart > it.Start) a = it.Rect.X + RichBlock.Measure(text.Substring(it.Start, SelStart - it.Start), Font);
                                if (SelEnd < it.Start + it.Length) b = it.Rect.X + RichBlock.Measure(text.Substring(it.Start, SelEnd - it.Start), Font);
                            }
                            if (x0 < 0 || a < x0) x0 = a;
                            if (b > x1) x1 = b;
                        }
                        if (x0 >= 0) g.FillRectangle(sb, origin.X + x0, origin.Y + l.Top, x1 - x0, l.Height);
                    }
                }
            }
            block.Draw(g, origin, Luna.Ink, Luna.Link);
            if (Focused && caretOn && SelStart == SelEnd)
            {
                int li;
                Point cp = block.CaretPoint(caret, out li);
                using (Pen p = new Pen(Luna.Ink))
                    g.DrawLine(p, origin.X + cp.X, origin.Y + cp.Y + 1, origin.X + cp.X, origin.Y + cp.Y + block.LineHeight - 2);
            }
            g.Clip = old;
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && FilesPasted != null) FilesPasted(files);
        }
    }
}
