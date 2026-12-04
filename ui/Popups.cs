using System;
using System.Drawing;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// Keeps a popup window (the status picker, the emoticon picker) tied to the window it belongs to: it is owned by it (so it never has a
    /// taskbar button and is always above it, not above other programs), and it closes when that window is minimised, hidden, moved, resized,
    /// closed or loses the focus to another window, and when the application exits.
    /// </summary>
    public static class PopupGuard
    {
        public static void Attach(Form popup, Form owner)
        {
            if (owner == null) return;
            EventHandler onChange = null;
            FormClosingEventHandler onClosing = null;
            onChange = delegate
            {
                if (popup.IsDisposed) return;
                if (owner.IsDisposed || !owner.Visible || owner.WindowState == FormWindowState.Minimized) popup.Close();
            };
            EventHandler onMove = delegate { if (!popup.IsDisposed) popup.Close(); };
            onClosing = delegate { if (!popup.IsDisposed) popup.Close(); };
            owner.VisibleChanged += onChange;
            owner.Resize += onChange;
            owner.LocationChanged += onMove;
            owner.SizeChanged += onMove;
            owner.FormClosing += onClosing;
            // Application.ApplicationExit is static: a handler left on it after the popup closed keeps the popup, its owner window and the
            // whole session alive for the rest of the run (every status or emoticon pick leaked a window until sign-out stopped freeing them).
            EventHandler onExit = delegate { if (!popup.IsDisposed) popup.Close(); };
            Application.ApplicationExit += onExit;
            popup.FormClosed += delegate
            {
                Application.ApplicationExit -= onExit;
                owner.VisibleChanged -= onChange;
                owner.Resize -= onChange;
                owner.LocationChanged -= onMove;
                owner.SizeChanged -= onMove;
                owner.FormClosing -= onClosing;
            };
            // the whole application going away (or to the tray with no window left) takes every popup with it
            popup.Deactivate += delegate { if (!popup.IsDisposed) popup.BeginInvoke(new MethodInvoker(delegate { if (!popup.IsDisposed && Form.ActiveForm != popup) popup.Close(); })); };
        }

        /// <summary>Open popups (for the tests and the sign-out path): every owned popup form of the given type.</summary>
        public static int CloseAll(Form owner)
        {
            int n = 0;
            foreach (Form f in owner.OwnedForms) { if (f is StatusPopup || f is EmojiPicker) { f.Close(); n++; } }
            return n;
        }
    }

    /// <summary>
    /// The status picker (Online, Away, Busy, Appear Offline) with the web client's icons: a small borderless window owned by the contacts
    /// window, no taskbar button, never topmost. It closes on a click anywhere else, on Escape, and whenever its owner is minimised, hidden or
    /// closed.
    /// </summary>
    public sealed class StatusPopup : Form
    {
        private static readonly string[] Ids = new string[] { "online", "away", "busy", "invisible" };
        private readonly string current;
        private int hot = -1;
        public event EventHandler<StatusChosenEventArgs> Chosen;
        private static int S(int v) { return Dpi.S(v); }

        public StatusPopup(string currentStatus)
        {
            current = currentStatus;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            BackColor = Luna.Bg;
            Font = Luna.Ui;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            Headless.Apply(this);
            int w = 0;
            foreach (string id in Ids) w = Math.Max(w, TextRenderer.MeasureText(Luna.StatusLabel(id), Luna.Ui).Width);
            ClientSize = new Size(w + S(8 + 14 + 8 + 28), Ids.Length * S(24) + S(4));
        }

        protected override bool ShowWithoutActivation { get { return false; } }

        public void ShowBelow(Form owner, Control anchor, Point at)
        {
            Point p = anchor.PointToScreen(at);
            Rectangle wa = Screen.FromControl(anchor).WorkingArea;
            if (p.X + Width > wa.Right) p.X = wa.Right - Width;
            if (p.Y + Height > wa.Bottom) p.Y = anchor.PointToScreen(new Point(at.X, 0)).Y - Height;
            Location = p;
            PopupGuard.Attach(this, owner);
            Show(owner);
            Activate();
        }

        private Rectangle Row(int i) { return new Rectangle(S(2), S(2) + i * S(24), ClientSize.Width - S(4), S(24)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Luna.Bg);
            for (int i = 0; i < Ids.Length; i++)
            {
                Rectangle r = Row(i);
                if (i == hot)
                {
                    using (SolidBrush b = new SolidBrush(Luna.Selected)) g.FillRectangle(b, r);
                    using (Pen p = new Pen(Luna.BlueSoft)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
                int sz = S(14);
                StatusIcons.Draw(g, r.X + S(8), r.Y + (r.Height - sz) / 2, sz, Ids[i], false);
                TextRenderer.DrawText(g, Luna.StatusLabel(Ids[i]), Luna.Ui, new Rectangle(r.X + S(8) + sz + S(8), r.Y, r.Width, r.Height), Luna.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                if (Ids[i] == current || (current == "offline" && Ids[i] == "invisible"))
                    TextRenderer.DrawText(g, "✓", Luna.UiBold, new Rectangle(r.Right - S(20), r.Y, S(16), r.Height), Luna.BlueDeep, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            using (Pen p = new Pen(Luna.Silver)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = -1;
            for (int i = 0; i < Ids.Length; i++) if (Row(i).Contains(e.Location)) h = i;
            if (h != hot) { hot = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = -1; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            for (int i = 0; i < Ids.Length; i++)
                if (Row(i).Contains(e.Location))
                {
                    string id = Ids[i];
                    Close();
                    if (Chosen != null) Chosen(this, new StatusChosenEventArgs(id));
                    return;
                }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { Close(); return; }
            if (e.KeyCode == Keys.Down) { hot = Math.Min(Ids.Length - 1, hot + 1); Invalidate(); }
            else if (e.KeyCode == Keys.Up) { hot = Math.Max(0, hot - 1); Invalidate(); }
            else if (e.KeyCode == Keys.Enter && hot >= 0) { string id = Ids[hot]; Close(); if (Chosen != null) Chosen(this, new StatusChosenEventArgs(id)); }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                cp.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW: never a taskbar button or an Alt+Tab entry
                return cp;
            }
        }
    }

    public sealed class StatusChosenEventArgs : EventArgs
    {
        public readonly string Status;
        public StatusChosenEventArgs(string s) { Status = s; }
    }
}
