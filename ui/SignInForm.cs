using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Hearth.App;

namespace Hearth.UI
{
    public delegate void SignInHandler(string server, string user, string password, bool remember);
    public delegate void RememberedHandler(RememberedPerson person);

    /// <summary>The sign-in window: the butterfly, server address, name, password, remember me.</summary>
    public sealed class SignInForm : LunaForm
    {
        public readonly LunaTextBox Server = new LunaTextBox();
        public readonly LunaTextBox User = new LunaTextBox();
        public readonly LunaTextBox Password = new LunaTextBox();
        public readonly LunaCheckBox Remember = new LunaCheckBox();
        private readonly GlossButton signIn = new GlossButton();
        private readonly Label status = new Label();
        private bool busy;
        private readonly List<Control> classic = new List<Control>();
        private readonly LinkLabel back = new LinkLabel();
        private List<RememberedPerson> people = new List<RememberedPerson>();
        private readonly Dictionary<string, Image> faces = new Dictionary<string, Image>();
        private bool tilesMode;
        private int hotRow = -1, hotForget = -1, firstRow;
        private const int RowH = 44, RowsTop = 132, MaxRows = 4;

        public event SignInHandler SignInRequested;
        /// <summary>A remembered person was clicked: sign in as them without a password.</summary>
        public event RememberedHandler RememberedSignIn;
        /// <summary>The small x beside a remembered person was clicked.</summary>
        public event RememberedHandler ForgetRequested;

        public SignInForm()
        {
            Text = "Hearth - Sign in";
            Icon = Luna.WindowIcon;
            Font = Luna.Ui;
            BackColor = Luna.Panel;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(340, 380);

            int x = 40, w = 260;
            Label l0 = MakeLabel("Server", x, 140);
            Server.SetBounds(x, 156, w, 21);
            Label l1 = MakeLabel("Name", x, 184);
            User.SetBounds(x, 200, w, 21);
            Label l2 = MakeLabel("Password", x, 228);
            Password.SetBounds(x, 244, w, 21);
            Password.UseSystemPasswordChar = true;
            Remember.Text = "Remember me on this computer";
            Remember.SetBounds(x, 274, w, 18);

            signIn.Text = "Sign in";
            signIn.SetBounds(x + w - 90, 304, 90, 26);
            signIn.Click += new EventHandler(DoSignIn);

            status.SetBounds(x, 336, w, 34);
            status.ForeColor = Luna.Meta;
            status.TextAlign = ContentAlignment.TopLeft;

            Controls.AddRange(new Control[] { l0, Server, l1, User, l2, Password, Remember, signIn });
            classic.AddRange(new Control[] { l0, Server, l1, User, l2, Password, Remember, signIn });
            back.Text = "Back to the people list";
            back.SetBounds(x, 308, w - 100, 16);
            back.Visible = false;
            back.LinkClicked += new LinkLabelLinkClickedEventHandler(delegate { ShowTiles(true); });
            Controls.Add(back);
            Controls.Add(status);
            AcceptButton = signIn;
            Dpi.Apply(this);
        }

        // ------------------------------------------------------------ the remembered people (the logon-screen tiles)

        /// <summary>The people to offer. With none the plain form shows; with some, the tiles do (click a face, or Other user...).</summary>
        public void SetPeople(List<RememberedPerson> list)
        {
            people = list ?? new List<RememberedPerson>();
            foreach (Image im in faces.Values) im.Dispose();
            faces.Clear();
            foreach (RememberedPerson p in people)
            {
                if (p.Avatar == null) continue;
                try { using (MemoryStream ms = new MemoryStream(p.Avatar)) using (Image raw = Image.FromStream(ms)) faces[p.Id] = new Bitmap(raw); }
                catch (Exception) { }
            }
            ShowTiles(people.Count > 0);
        }

        public void ShowTiles(bool on)
        {
            tilesMode = on && people.Count > 0;
            foreach (Control c in classic) c.Visible = !tilesMode;
            back.Visible = !tilesMode && people.Count > 0;
            firstRow = 0;
            Invalidate();
        }

        private int Rows { get { return Math.Min(MaxRows, people.Count + 1); } }

        private Rectangle RowRect(int i)
        {
            return new Rectangle(Dpi.S(24), Dpi.S(RowsTop + i * RowH), InnerWidth - Dpi.S(48), Dpi.S(RowH - 4));
        }

        private Rectangle ForgetRect(Rectangle row) { int d = Dpi.S(20); return new Rectangle(row.Right - d - Dpi.S(8), row.Y + (row.Height - d) / 2, d, d); }

        private int RowAt(Point p, out bool forget)
        {
            forget = false;
            p = new Point(p.X - Origin.X, p.Y - Origin.Y);
            if (!tilesMode) return -1;
            for (int i = 0; i < Rows; i++)
            {
                Rectangle r = RowRect(i);
                if (r.Contains(p))
                {
                    int idx = firstRow + i;
                    forget = idx < people.Count && ForgetRect(r).Contains(p);
                    return i;
                }
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!tilesMode) return;
            bool f;
            int r = RowAt(e.Location, out f);
            int fr = f ? r : -1;
            if (r != hotRow || fr != hotForget) { hotRow = r; hotForget = fr; Cursor = r >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hotRow != -1) { hotRow = -1; hotForget = -1; Invalidate(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!tilesMode || people.Count < MaxRows) return;
            int max = Math.Max(0, people.Count + 1 - MaxRows);
            firstRow = Math.Max(0, Math.Min(max, firstRow - Math.Sign(e.Delta)));
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!tilesMode || busy || e.Button != MouseButtons.Left) return;
            bool forget;
            int r = RowAt(e.Location, out forget);
            if (r < 0) return;
            int idx = firstRow + r;
            if (idx >= people.Count) { ShowTiles(false); Server.Focus(); return; } // Other user...
            if (forget) { if (ForgetRequested != null) ForgetRequested(people[idx]); return; }
            if (RememberedSignIn != null) RememberedSignIn(people[idx]);
        }

        private void PaintTiles(Graphics g)
        {
            Rectangle area = new Rectangle(Dpi.S(24), Dpi.S(RowsTop - 6), InnerWidth - Dpi.S(48), Dpi.S(14));
            TextRenderer.DrawText(g, "Click your picture to sign in", Luna.UiBold, new Rectangle(area.X + Origin.X, area.Y + Origin.Y, area.Width, area.Height), Luna.BlueDeep, TextFormatFlags.NoPadding);
            for (int i = 0; i < Rows; i++)
            {
                int idx = firstRow + i;
                Rectangle r = RowRect(i);
                r.Y += Dpi.S(10);
                bool hot = i == hotRow;
                if (hot)
                {
                    using (SolidBrush b = new SolidBrush(Luna.Selected)) g.FillRectangle(b, r);
                    using (Pen p = new Pen(Luna.BlueSoft)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
                int fs = r.Height - Dpi.S(6);
                Rectangle face = new Rectangle(r.X + Dpi.S(5), r.Y + Dpi.S(3), fs, fs);
                Rectangle text = new Rectangle(face.Right + Dpi.S(8) + Origin.X, r.Y + Origin.Y, r.Right - face.Right - Dpi.S(40), r.Height);
                if (idx < people.Count)
                {
                    RememberedPerson p = people[idx];
                    Hearth.Model.UserInfo u = new Hearth.Model.UserInfo();
                    u.DisplayName = p.DisplayName.Length > 0 ? p.DisplayName : p.Username;
                    u.AvatarColor = p.AvatarColor;
                    Image img;
                    faces.TryGetValue(p.Id, out img);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Luna.DrawAvatar(g, face, u, img, true, false);
                    g.SmoothingMode = SmoothingMode.None;
                    string host = p.Server.Replace("https://", "").Replace("http://", "").TrimEnd('/');
                    TextRenderer.DrawText(g, u.DisplayName, Luna.BodyBold, new Rectangle(text.X, text.Y + Dpi.S(4), text.Width, Dpi.S(16)), Luna.NameBlue, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                    TextRenderer.DrawText(g, p.Username + " on " + host, Luna.Ui, new Rectangle(text.X, text.Y + Dpi.S(21), text.Width, Dpi.S(14)), Luna.Meta, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                    if (hot)
                    {
                        Rectangle fr = ForgetRect(r);
                        bool fh = i == hotForget;
                        if (fh) using (SolidBrush b = new SolidBrush(Luna.Badge)) g.FillRectangle(b, fr);
                        using (Pen pen = new Pen(fh ? Color.White : Luna.Meta, Math.Max(1.5f, Dpi.S(1.6f))))
                        {
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            int m = Dpi.S(6);
                            g.DrawLine(pen, fr.X + m, fr.Y + m, fr.Right - m, fr.Bottom - m);
                            g.DrawLine(pen, fr.Right - m, fr.Y + m, fr.X + m, fr.Bottom - m);
                            g.SmoothingMode = SmoothingMode.None;
                        }
                        if (fh) TextRenderer.DrawText(g, "Forget", Luna.Small, new Rectangle(fr.X - Dpi.S(40) + Origin.X, fr.Y + Origin.Y, Dpi.S(38), fr.Height), Luna.Badge, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                }
                else
                {
                    // Other user...: a plain silhouette tile
                    using (SolidBrush b = new SolidBrush(Luna.M(226, 236, 248))) g.FillRectangle(b, face);
                    using (Pen p = new Pen(Luna.Border)) g.DrawRectangle(p, face.X, face.Y, face.Width - 1, face.Height - 1);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (SolidBrush b = new SolidBrush(Luna.BlueSoft))
                    {
                        g.FillEllipse(b, face.X + face.Width * 3 / 10, face.Y + face.Height / 6, face.Width * 4 / 10, face.Height * 4 / 10);
                        g.FillEllipse(b, face.X + face.Width / 6, face.Y + face.Height * 11 / 20, face.Width * 2 / 3, face.Height * 7 / 10);
                    }
                    g.SmoothingMode = SmoothingMode.None;
                    TextRenderer.DrawText(g, "Other user...", Luna.BodyBold, new Rectangle(text.X, text.Y, text.Width, text.Height), Luna.NameBlue, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
        }

        private Label MakeLabel(string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.SetBounds(x, y, 200, 14);
            l.ForeColor = Luna.BlueDeep;
            return l;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Rectangle band = new Rectangle(0, 0, InnerWidth, Dpi.S(124));
            Luna.FillGradient(g, band, Luna.M(246, 251, 255), Luna.PanelBottom);
            using (Pen p = new Pen(Luna.Border)) g.DrawLine(p, 0, band.Bottom, band.Width, band.Bottom);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Luna.DrawButterfly(g, new Rectangle(InnerWidth / 2 - Dpi.S(38), Dpi.S(8), Dpi.S(76), Dpi.S(76)));
            g.SmoothingMode = SmoothingMode.None;
            if (tilesMode) PaintTiles(g);
            TextRenderer.DrawText(g, "Hearth Messenger", Luna.Title, new Rectangle(Origin.X, Dpi.S(88) + Origin.Y, InnerWidth, Dpi.S(24)), Luna.BlueDeep,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        }

        public void SetBusy(bool on, string text)
        {
            busy = on;
            signIn.Enabled = !on;
            Server.Enabled = !on;
            User.Enabled = !on;
            Password.Enabled = !on;
            status.ForeColor = Luna.Meta;
            status.Text = text;
        }

        public void ShowError(string text)
        {
            busy = false;
            signIn.Enabled = true;
            Server.Enabled = true;
            User.Enabled = true;
            Password.Enabled = true;
            status.ForeColor = Luna.Busy;
            status.Text = text;
        }

        private void DoSignIn(object sender, EventArgs e)
        {
            if (busy) return;
            string error;
            string url = ServerUrl.Normalize(Server.Text, out error);
            if (url == null)
            {
                ShowError(error);
                Server.Focus();
                return;
            }
            if (User.Text.Trim().Length == 0 || Password.Text.Length == 0)
            {
                ShowError("Enter your name and password.");
                return;
            }
            Server.Text = url;
            SetBusy(true, "Signing in...");
            if (SignInRequested != null) SignInRequested(url, User.Text.Trim(), Password.Text, Remember.Checked);
        }
    }
}
