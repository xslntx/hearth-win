using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Calls;
using Hearth.Model;

namespace Hearth.UI
{
    /// <summary>The people in a call: a framed picture, the name, who is speaking, who is muted and a level meter.</summary>
    /// <summary>Pictures that do not come from the native call engine (the compatibility call path: small JPEG tiles from the server's bridge).</summary>
    public interface ITileSource
    {
        bool Has(string identity, bool screen);
        bool Draw(Graphics g, string identity, bool screen, Rectangle dest);
    }

    public sealed class CallParticipantList : Control
    {
        public Session Session;
        public ITileSource Tiles;

        /// <summary>A new picture for this tile (identity plus "|cam" or "|scr"): only that tile is repainted.</summary>
        public void TileChanged(string key) { OnVideoFrame(key); }
        private CallEngine engine;
        private readonly List<string> dirty = new List<string>();
        private bool flushPending;
        private string lastSig = "";

        /// <summary>
        /// The call engine. Pictures reach the tiles on their own path: the engine raises VideoFrame on the receiving thread, and one
        /// queued call per burst invalidates only the rectangles of the tiles that have a new picture (never the whole window), so the
        /// drawing rate follows the pictures, not a timer.
        /// </summary>
        public CallEngine Engine
        {
            get { return engine; }
            set
            {
                if (engine != null) engine.VideoFrame -= new VideoFrameHandler(OnVideoFrame);
                engine = value;
                if (engine != null) engine.VideoFrame += new VideoFrameHandler(OnVideoFrame);
            }
        }

        private void OnVideoFrame(string key)
        {
            lock (dirty)
            {
                if (!dirty.Contains(key)) dirty.Add(key);
                if (flushPending || !IsHandleCreated || IsDisposed) return;
                flushPending = true;
            }
            try { BeginInvoke(new MethodInvoker(FlushDirty)); }
            catch (Exception) { lock (dirty) { flushPending = false; } }
        }

        private void FlushDirty()
        {
            List<string> keys;
            lock (dirty) { keys = new List<string>(dirty); dirty.Clear(); flushPending = false; }
            if (IsDisposed) return;
            if (!TileMode || tiles.Count == 0) { Invalidate(); return; }
            foreach (string k in keys)
            {
                bool found = false;
                foreach (Tile t in tiles)
                    if (KeyOf(t) == k) { Invalidate(t.Rect); found = true; }
                if (!found) Invalidate();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Engine = null;
            base.Dispose(disposing);
        }
        /// <summary>The local microphone level, 0..1, from the winmm meter.</summary>
        public double LocalLevel;
        private List<CallParticipant> people = new List<CallParticipant>();
        private sealed class Tile { public string Identity; public bool Screen; public Rectangle Rect; public CallParticipant P; }
        private readonly List<Tile> tiles = new List<Tile>();
        private string focusKey = "";
        private int stripOffset;
        private bool lastTileMode;

        /// <summary>True while anyone sends video: the list turns into a tile grid (or a focus layout after a click).</summary>
        public bool TileMode
        {
            get
            {
                foreach (CallParticipant p in people) if (p.HasCamera || p.HasScreen) return true;
                return false;
            }
        }
        private static int S(int v) { return Dpi.S(v); }

        public CallParticipantList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Luna.Bg;
        }

        public void SetPeople(List<CallParticipant> list)
        {
            people = list;
            FocusScreenShare();
            // the tile grid only repaints for what it shows (who is there, speaking, muted, sharing); pictures repaint their own tile
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (CallParticipant p in list) sb.Append(p.Identity).Append(p.Name).Append(p.Speaking ? 'S' : 's').Append(p.MicMuted ? 'M' : 'm').Append(p.HasCamera ? 'C' : 'c').Append(p.HasScreen ? 'X' : 'x').Append(p.HasMic ? 'H' : 'h').Append('|');
            string sig = sb.ToString();
            bool same = sig == lastSig && TileMode;
            lastSig = sig;
            if (!same) Invalidate();
        }

        public int Count { get { return people.Count; } }

        /// <summary>Paint passes and the time they took (for the video bench).</summary>
        public long Paints, PaintTicks;
        public readonly long[] Seg = new long[10];
        private long segT;
        private void Mark(int i) { long n = System.Diagnostics.Stopwatch.GetTimestamp(); Seg[i] += n - segT; segT = n; }

        protected override void OnPaint(PaintEventArgs e)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Paints++;
            try { PaintInner(e); }
            finally { PaintTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0; }
        }

        private void PaintInner(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (Session != null && people.Count > 0 && TileMode) { PaintTiles(g); return; }
            g.Clear(Luna.Bg);
            if (Session == null) return;
            if (people.Count == 0)
            {
                TextRenderer.DrawText(g, "Connecting to the call...", Luna.Body, ClientRectangle, Luna.Meta, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            int rowH = S(60);
            for (int i = 0; i < people.Count; i++)
            {
                CallParticipant p = people[i];
                Rectangle r = new Rectangle(0, i * rowH, Width, rowH);
                if (r.Bottom < 0 || r.Top > Height) continue;
                UserInfo u = Session.User(p.UserId);
                if (u == null && Session.Me != null && p.UserId == Session.Me.Id) u = Session.Me;
                bool speaking = p.Speaking && !p.MicMuted;
                if (speaking)
                {
                    using (SolidBrush b = new SolidBrush(Luna.M(232, 246, 232))) g.FillRectangle(b, r);
                    using (Pen pen = new Pen(Luna.M(150, 205, 150))) g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
                else
                {
                    using (Pen pen = new Pen(Luna.M(232, 238, 245))) g.DrawLine(pen, S(8), r.Bottom - 1, r.Right - S(8), r.Bottom - 1);
                }
                int fs = S(48);
                Rectangle av = new Rectangle(S(8), r.Y + (rowH - fs) / 2, fs, fs);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                UserInfo shown = u;
                if (shown == null) { shown = new UserInfo(); shown.DisplayName = p.Name; }
                Luna.DrawAvatar(g, av, shown, u != null ? Pictures.Avatar(Session, u) : null, true, false);
                g.SmoothingMode = SmoothingMode.None;
                string name = u != null ? u.Name : p.Name;
                if (p.Local) name += " (you)";
                int tx = av.Right + S(6);
                int right = Width - S(10);
                int iconW = S(26);
                Rectangle nameRect = new Rectangle(tx, r.Y + S(10), right - tx - iconW - S(6), S(17));
                TextRenderer.DrawText(g, name, Luna.BodyBold, nameRect, Luna.NameBlue, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                string sub = p.MicMuted ? "Muted" : (!p.HasMic ? "Listening" : (speaking ? "Speaking" : "Connected"));
                TextRenderer.DrawText(g, sub, Luna.Ui, new Point(tx, r.Y + S(29)), p.MicMuted ? Luna.Busy : (speaking ? Luna.ReadGreen : Luna.Meta), TextFormatFlags.NoPadding);
                // level meter
                Rectangle meter = new Rectangle(tx, r.Y + S(44), Math.Max(S(20), right - tx - iconW - S(6)), S(5));
                using (SolidBrush b = new SolidBrush(Luna.M(226, 233, 241))) g.FillRectangle(b, meter);
                double lvl = p.MicMuted ? 0 : Math.Min(1.0, Math.Sqrt(p.Level) * 1.6);
                if (p.Local) lvl = p.MicMuted ? 0 : LocalLevel;
                if (lvl > 0.01)
                {
                    using (SolidBrush b = new SolidBrush(Luna.Online)) g.FillRectangle(b, meter.X, meter.Y, (int)(meter.Width * lvl), meter.Height);
                }
                DrawMic(g, new Rectangle(Width - S(10) - iconW + S(4), r.Y + (rowH - S(22)) / 2, S(18), S(22)), p.MicMuted || !p.HasMic ? Luna.Busy : Luna.Meta, p.MicMuted);
            }
        }

        private static string KeyOf(Tile t) { return t.Identity + (t.Screen ? "|scr" : "|cam"); }

        private void BuildTiles()
        {
            tiles.Clear();
            foreach (CallParticipant p in people)
            {
                Tile t = new Tile(); t.Identity = p.Identity; t.P = p; tiles.Add(t);
                if (p.HasScreen) { Tile sc = new Tile(); sc.Identity = p.Identity; sc.Screen = true; sc.P = p; tiles.Add(sc); }
            }
            Tile focus = null;
            foreach (Tile t in tiles) if (KeyOf(t) == focusKey) focus = t;
            int pad = S(4);
            Rectangle area = new Rectangle(pad, pad, Width - pad * 2, Height - pad * 2);
            if (focus != null && tiles.Count > 1)
            {
                int stripH = Math.Min(S(96), area.Height / 4);
                focus.Rect = new Rectangle(area.X, area.Y, area.Width, area.Height - stripH - pad);
                int n = tiles.Count - 1, i = 0;
                int w = Math.Max(S(96), Math.Min(S(140), (area.Width - pad * (n - 1)) / n));
                stripOffset = Math.Max(0, Math.Min(stripOffset, n * (w + pad) - pad - area.Width));
                foreach (Tile t in tiles)
                {
                    if (t == focus) continue;
                    t.Rect = new Rectangle(area.X + i * (w + pad) - stripOffset, area.Bottom - stripH, w, stripH);
                    i++;
                }
                return;
            }
            int cols = (int)Math.Ceiling(Math.Sqrt(tiles.Count));
            if (Width > Height * 1.4 && tiles.Count == 2) cols = 2;
            int rows = (tiles.Count + cols - 1) / cols;
            int tw = (area.Width - pad * (cols - 1)) / cols, th = (area.Height - pad * (rows - 1)) / rows;
            for (int i = 0; i < tiles.Count; i++) {
                int row = i / cols, inRow = Math.Min(cols, tiles.Count - row * cols);
                int left = area.X + (area.Width - (inRow * tw + (inRow - 1) * pad)) / 2;
                tiles[i].Rect = new Rectangle(left + (i % cols) * (tw + pad), area.Y + row * (th + pad), tw, th);
            }
        }

        private void PaintTiles(Graphics g)
        {
            segT = System.Diagnostics.Stopwatch.GetTimestamp();
            RectangleF clipBounds = g.ClipBounds;
            Rectangle paintClip = Rectangle.Ceiling(clipBounds); // a plain rectangle: text and fills through a complex region are slow
            g.Clear(Color.FromArgb(24, 32, 44));
            BuildTiles();
            Mark(0);
            foreach (Tile t in tiles)
            {
                Rectangle r = t.Rect;
                if (!clipBounds.IntersectsWith(r)) continue; // only the tiles that changed are painted
                g.SetClip(paintClip);
                CallParticipant p = t.P;
                bool speaking = p.Speaking && !p.MicMuted;
                bool live = (Engine != null && !(t.Screen && p.Local) && Engine.HasFrame(t.Identity, t.Screen)) || (Tiles != null && Tiles.Has(t.Identity, t.Screen));
                if (live)
                {
                    // the picture covers the tile: no background fill under it (the clear colour shows in any letterbox bars)
                }
                else
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath gp = Luna.RoundRect(r, S(4)))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(41, 54, 72))) g.FillPath(b, gp);
                    g.SmoothingMode = SmoothingMode.None;
                }
                Mark(1);
                g.SetClip(r, CombineMode.Intersect); // a plain rectangle: GDI+ blits much faster through it than through a rounded path
                g.InterpolationMode = InterpolationMode.Bilinear;
                bool mine = t.Screen && p.Local; // never mirror your own screen back at yourself
                // Your own camera is shown like a mirror (what the others receive is not flipped): left to right around the tile's centre.
                GraphicsState mirrorState = (p.Local && !t.Screen) ? BeginMirror(g, r) : null;
                bool drawn = !mine && ((Engine != null && Engine.DrawVideo(g, t.Identity, t.Screen, r)) || (Tiles != null && Tiles.Draw(g, t.Identity, t.Screen, r)));
                if (mirrorState != null) g.Restore(mirrorState);
                if (mine)
                {
                    TextRenderer.DrawText(g, "You are sharing your screen", Luna.BodyBold, r, Color.FromArgb(200, 215, 235), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                else if (!drawn)
                {
                    UserInfo u = Session.User(p.UserId);
                    if (u == null && Session.Me != null && p.UserId == Session.Me.Id) u = Session.Me;
                    UserInfo shown = u;
                    if (shown == null) { shown = new UserInfo(); shown.DisplayName = p.Name; }
                    int fs = Math.Min(S(72), Math.Min(r.Width, r.Height) * 6 / 10);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Luna.DrawAvatar(g, new Rectangle(r.X + (r.Width - fs) / 2, r.Y + (r.Height - fs) / 2 - S(8), fs, fs), shown, u != null ? Pictures.Avatar(Session, u) : null, true, false);
                    g.SmoothingMode = SmoothingMode.None;
                }
                Mark(2);
                g.SetClip(paintClip);
                Rectangle bar = new Rectangle(r.X, r.Bottom - S(20), r.Width, S(20));
                using (SolidBrush b = new SolidBrush(Color.FromArgb(150, 10, 20, 32))) g.FillRectangle(b, bar);
                Mark(4);
                UserInfo nu = Session.User(p.UserId);
                Mark(5);
                string name = t.Screen ? (p.Local ? "You are sharing your screen" : (nu != null ? nu.Name : p.Name) + " is sharing their screen") : (nu != null ? nu.Name : p.Name) + (p.Local ? " (you)" : "");
                TextRenderer.DrawText(g, name, Luna.UiBold, new Rectangle(bar.X + S(6), bar.Y + S(2), bar.Width - S(26), S(16)), Color.White, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                Mark(6);
                if (!t.Screen && (p.MicMuted || !p.HasMic)) DrawMic(g, new Rectangle(bar.Right - S(16), bar.Y + S(3), S(10), S(14)), Color.FromArgb(255, 120, 110), true);
                Mark(3);
                using (Pen pen = new Pen(speaking ? Luna.Online : (KeyOf(t) == focusKey ? Luna.BlueSoft : Color.FromArgb(70, 90, 115)), speaking ? 2.5f : 1f))
                {
                    if (live) g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
                    else
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (GraphicsPath gp = Luna.RoundRect(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), S(4))) g.DrawPath(pen, gp);
                        g.SmoothingMode = SmoothingMode.None;
                    }
                }
            }
        }

        /// <summary>Makes everything drawn next inside r come out flipped left to right (restore with g.Restore). Your own camera is shown this way.</summary>
        public static GraphicsState BeginMirror(Graphics g, Rectangle r)
        {
            GraphicsState state = g.Save();
            g.TranslateTransform(2 * r.X + r.Width, 0);
            g.ScaleTransform(-1, 1);
            return state;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!TileMode) return;
            foreach (Tile t in tiles)
            {
                if (!t.Rect.Contains(e.Location)) continue;
                string k = KeyOf(t);
                focusKey = focusKey == k ? "" : k; // click a tile to focus it, click the big one again for the grid
                Invalidate();
                return;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (focusKey.Length == 0) return;
            stripOffset = Math.Max(0, stripOffset - e.Delta / 120 * S(100));
            Invalidate();
        }

        public void FocusScreenShare()
        {
            foreach (CallParticipant p in people) if (p.HasScreen && focusKey.Length == 0 && !lastTileMode) { focusKey = p.Identity + "|scr"; }
            lastTileMode = TileMode;
        }

        private static void DrawMic(Graphics g, Rectangle r, Color c, bool slashed)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(c, Math.Max(1.5f, Dpi.S(1.6f))))
            using (SolidBrush b = new SolidBrush(c))
            {
                int bw = r.Width * 5 / 11;
                Rectangle body = new Rectangle(r.X + (r.Width - bw) / 2, r.Y, bw, r.Height * 11 / 22 + 1);
                using (GraphicsPath gp = Luna.RoundRect(body, bw / 2)) g.FillPath(b, gp);
                Rectangle arc = new Rectangle(r.X + r.Width / 8, r.Y + r.Height / 5, r.Width * 6 / 8, r.Height * 11 / 22);
                g.DrawArc(pen, arc, 0, 180);
                g.DrawLine(pen, r.X + r.Width / 2, arc.Bottom, r.X + r.Width / 2, r.Bottom - 1);
                g.DrawLine(pen, r.X + r.Width / 4, r.Bottom - 1, r.X + r.Width * 3 / 4, r.Bottom - 1);
                if (slashed)
                {
                    using (Pen sp = new Pen(Color.White, pen.Width + Dpi.S(2f))) g.DrawLine(sp, r.X, r.Bottom - 2, r.Right, r.Y + 1);
                    g.DrawLine(pen, r.X, r.Bottom - 2, r.Right, r.Y + 1);
                }
            }
            g.SmoothingMode = old;
        }
    }

    /// <summary>The call window: who is in it, how long it has run, mute and leave.</summary>
    public sealed class CallForm : LunaForm
    {
        private readonly Session session;
        private readonly string roomId;
        private readonly bool encrypted;
        private readonly Panel header = new BufferedPanel();
        private readonly CallParticipantList list = new CallParticipantList();
        private readonly Panel bar = new BufferedPanel();
        private readonly GlossButton mute = new GlossButton();
        private readonly GlossButton leave = new GlossButton();
        private readonly GlossButton more = new GlossButton();
        private readonly GlossButton camera = new GlossButton();
        private readonly GlossButton shareBtn = new GlossButton();
        private readonly Panel shareBar = new BufferedPanel();
        private readonly GlossButton stopShare = new GlossButton();
        private bool widened;
        private System.Threading.Timer clock;
        private int clockBusy;
        private DateTime startedAt = DateTime.MinValue;
        private string status = "Connecting...";
        private bool muted;
        private string title = "";

        public event EventHandler MuteClicked;
        public event EventHandler LeaveClicked;
        public event EventHandler CameraClicked;
        public event EventHandler ScreenClicked;
        public event EventHandler SettingsClicked;
        private bool sharing;
        public event EventHandler EndForEveryoneClicked;

        public string RoomId { get { return roomId; } }
        private static int S(int v) { return Dpi.S(v); }

        public CallForm(Session session, string roomId, string title, bool encrypted)
        {
            this.session = session;
            this.roomId = roomId;
            this.encrypted = encrypted;
            this.title = title;
            Text = "Call - " + title;
            Icon = Luna.WindowIcon;
            Font = Luna.Ui;
            BackColor = Luna.Panel;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(440, 300);
            ClientSize = new Size(440, 420);

            header.Dock = DockStyle.Top;
            header.Height = 62;
            header.Paint += new PaintEventHandler(PaintHeader);

            bar.Dock = DockStyle.Bottom;
            bar.Height = 52;
            bar.Paint += new PaintEventHandler(delegate(object s, PaintEventArgs e)
            {
                Luna.FillGradient(e.Graphics, bar.ClientRectangle, Luna.PanelTop, Luna.PanelBottom);
                using (Pen p = new Pen(Luna.Border)) e.Graphics.DrawLine(p, 0, 0, bar.Width, 0);
            });
            mute.Text = "Mute";
            mute.Size = new Size(78, 30);
            mute.Click += new EventHandler(delegate { if (MuteClicked != null) MuteClicked(this, EventArgs.Empty); });
            leave.Text = "Leave call";
            leave.Size = new Size(90, 30);
            leave.Click += new EventHandler(delegate { if (LeaveClicked != null) LeaveClicked(this, EventArgs.Empty); });
            camera.Text = "Camera";
            camera.Size = new Size(76, 30);
            camera.Click += new EventHandler(delegate { if (CameraClicked != null) CameraClicked(this, EventArgs.Empty); });
            bar.Controls.Add(camera);
            shareBtn.Text = "Share screen";
            shareBtn.Size = new Size(102, 30);
            shareBtn.Click += new EventHandler(delegate { if (ScreenClicked != null) ScreenClicked(this, EventArgs.Empty); });
            bar.Controls.Add(shareBtn);
            // shown while sharing: the indicator and the way out
            shareBar.Dock = DockStyle.Top;
            shareBar.Height = 30;
            shareBar.Visible = false;
            shareBar.Paint += new PaintEventHandler(delegate(object s, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Luna.FillGradient(g, shareBar.ClientRectangle, Luna.M(255, 232, 220), Luna.M(250, 205, 190));
                using (Pen p = new Pen(Luna.Badge)) g.DrawLine(p, 0, shareBar.Height - 1, shareBar.Width, shareBar.Height - 1);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(Luna.Badge)) g.FillEllipse(b, S(10), (shareBar.Height - S(10)) / 2, S(10), S(10));
                g.SmoothingMode = SmoothingMode.None;
                TextRenderer.DrawText(g, "You are sharing your screen", Luna.UiBold, new Rectangle(S(26), 0, shareBar.Width - S(150), shareBar.Height), Luna.M(120, 30, 10), TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            });
            stopShare.Text = "Stop sharing";
            stopShare.Size = new Size(96, 22);
            stopShare.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            stopShare.Click += new EventHandler(delegate { if (ScreenClicked != null) ScreenClicked(this, EventArgs.Empty); });
            shareBar.Controls.Add(stopShare);
            shareBar.Resize += new EventHandler(delegate { stopShare.Location = new Point(shareBar.Width - stopShare.Width - S(6), (shareBar.Height - stopShare.Height) / 2); });
            more.Text = "More";
            more.Size = new Size(58, 30);
            more.Click += new EventHandler(delegate
            {
                ContextMenu m = new ContextMenu();
                m.MenuItems.Add(new MenuItem(sharing ? "Stop sharing my screen" : "Share my screen", new EventHandler(delegate { if (ScreenClicked != null) ScreenClicked(this, EventArgs.Empty); })));
                m.MenuItems.Add(new MenuItem("Microphone and speakers...", new EventHandler(delegate { if (SettingsClicked != null) SettingsClicked(this, EventArgs.Empty); })));
                m.MenuItems.Add(new MenuItem("-"));
                m.MenuItems.Add(new MenuItem("End the call for everyone", new EventHandler(delegate { if (EndForEveryoneClicked != null) EndForEveryoneClicked(this, EventArgs.Empty); })));
                m.Show(more, new Point(0, more.Height));
            });
            bar.Controls.Add(mute);
            bar.Controls.Add(leave);
            bar.Controls.Add(more);
            bar.Resize += new EventHandler(delegate { LayoutBar(); });

            list.Dock = DockStyle.Fill;
            list.Session = session;

            Controls.Add(list);
            Controls.Add(shareBar);
            Controls.Add(bar);
            Controls.Add(header);
            // A WinForms Timer is a WM_TIMER and Windows only synthesizes those when the message queue is empty. With
            // video flowing it never is, so the call time froze and the tile list stopped being asked to repaint.
            // A threading timer posts its work as an ordinary message, which is always served.
            clock = new System.Threading.Timer(new System.Threading.TimerCallback(OnClockTimer), null, 500, 500);
            Dpi.Apply(this);
            LayoutBar();
        }

        private bool legacy;

        /// <summary>The compatibility call path (Windows XP and 7): audio and small pictures, so no screen sharing or device menu.</summary>
        public void UseLegacyLayout()
        {
            legacy = true;
            shareBtn.Visible = false;
            more.Visible = false;
            LayoutBar();
        }

        private void LayoutBar()
        {
            int gap = S(8);
            Control[] order = legacy ? new Control[] { mute, camera, leave } : new Control[] { mute, camera, shareBtn, leave, more };
            int total = gap * (order.Length - 1);
            foreach (Control c in order) total += c.Width;
            int x = Math.Max(S(4), (bar.Width - total) / 2);
            int y = (bar.Height - mute.Height) / 2;
            foreach (Control c in order)
            {
                c.Location = new Point(x, y);
                x += c.Width + gap;
            }
        }

        private bool statusBad;

        public void SetStatus(string text)
        {
            status = text;
            statusBad = text.IndexOf("could not", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("lost", StringComparison.OrdinalIgnoreCase) >= 0;
            header.Invalidate();
        }

        public void MarkConnected()
        {
            if (startedAt == DateTime.MinValue) startedAt = DateTime.UtcNow;
            status = encrypted ? "Connected, end-to-end encrypted" : "Connected";
            header.Invalidate();
        }

        public void SetMuted(bool value)
        {
            muted = value;
            mute.Text = value ? "Unmute" : "Mute";
            mute.Invalidate();
            list.Invalidate();
        }

        public void SetEngine(CallEngine e) { list.Engine = e; }

        /// <summary>The compatibility call path draws its tiles from here.</summary>
        public void SetTileSource(ITileSource t) { list.Tiles = t; }

        /// <summary>A tile picture arrived from the bridge: id is the participant's identity, plus "|screen" for a screen share.</summary>
        public void TileArrived(string id)
        {
            bool screen = id.EndsWith("|screen");
            list.TileChanged((screen ? id.Substring(0, id.Length - 7) : id) + (screen ? "|scr" : "|cam"));
        }

        public void SetSharing(bool on)
        {
            sharing = on;
            shareBtn.Text = on ? "Stop sharing" : "Share screen";
            shareBtn.Invalidate();
            shareBar.Visible = on;
            RedrawFrame();
        }

        public delegate void SourcePicked(Hearth.Calls.ScreenSource s);

        /// <summary>The picker: every screen, then a Window submenu with the open windows.</summary>
        public delegate void QualityPicked(string id);

        public void ShowSharePicker(List<Hearth.Calls.ScreenSource> screens, List<Hearth.Calls.ScreenSource> windows, SourcePicked picked, Hearth.Calls.ShareQuality current, QualityPicked qualityPicked)
        {
            ContextMenu m = new ContextMenu();
            foreach (Hearth.Calls.ScreenSource s in screens)
            {
                Hearth.Calls.ScreenSource src = s;
                m.MenuItems.Add(new MenuItem(s.Label, new EventHandler(delegate { picked(src); })));
            }
            MenuItem wm = new MenuItem("A window");
            if (windows.Count == 0) { MenuItem none = new MenuItem("(no other windows)"); none.Enabled = false; wm.MenuItems.Add(none); }
            foreach (Hearth.Calls.ScreenSource w in windows)
            {
                Hearth.Calls.ScreenSource src = w;
                wm.MenuItems.Add(new MenuItem(w.Label.Replace("&", "&&"), new EventHandler(delegate { picked(src); })));
            }
            m.MenuItems.Add(new MenuItem("-"));
            m.MenuItems.Add(wm);
            m.MenuItems.Add(new MenuItem("-"));
            foreach (Hearth.Calls.ShareQuality q in Hearth.Calls.ShareQuality.All)
            {
                Hearth.Calls.ShareQuality pick = q;
                MenuItem qi = new MenuItem(q.Label, new EventHandler(delegate { if (qualityPicked != null) qualityPicked(pick.Id); }));
                qi.RadioCheck = true;
                qi.Checked = q == current;
                m.MenuItems.Add(qi);
            }
            m.Show(shareBtn, new Point(0, 0), LeftRightAlignment.Right);
        }

        public void SetLocalLevel(double v)
        {
            if (Math.Abs(v - list.LocalLevel) < 0.02) return;
            list.LocalLevel = v;
            list.Invalidate();
        }

        public void SetCameraOn(bool on)
        {
            camera.Text = on ? "Camera off" : "Camera";
            camera.Invalidate();
        }

        public void SetPeople(List<CallParticipant> people)
        {
            list.SetPeople(people);
            if (!widened && list.TileMode)
            {
                widened = true;
                if (ClientSize.Width < S(560)) ClientSize = new Size(S(640), S(500));
            }
        }

        private string shownClock = "";

        private string ClockText()
        {
            if (startedAt == DateTime.MinValue) return "";
            TimeSpan t = DateTime.UtcNow - startedAt;
            return t.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds) : string.Format("{0:00}:{1:00}", t.Minutes, t.Seconds);
        }

        private void PaintHeader(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = header.ClientRectangle;
            Luna.FillGradient(g, r, Luna.PanelTop, Luna.PanelBottom);
            using (Pen p = new Pen(Luna.Border)) g.DrawLine(p, 0, r.Height - 1, r.Width, r.Height - 1);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Luna.DrawButterfly(g, new Rectangle(S(10), (r.Height - S(30)) / 2, S(30), S(30)));
            g.SmoothingMode = SmoothingMode.None;
            string clockText = ClockText();
            shownClock = clockText;
            int x = S(48);
            Size cs = clockText.Length > 0 ? TextRenderer.MeasureText(clockText, Luna.Title) : Size.Empty;
            TextRenderer.DrawText(g, title, Luna.Title, new Rectangle(x, S(8), r.Width - x - cs.Width - S(18), S(22)), Luna.BlueDeep, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            if (clockText.Length > 0) TextRenderer.DrawText(g, clockText, Luna.Title, new Point(r.Width - cs.Width - S(10), S(8)), Luna.BlueDeep, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, status, Luna.Ui, new Rectangle(x, S(34), r.Width - x - S(10), S(16)), statusBad ? Luna.Busy : Luna.Meta,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            CallController.RefreshMicrophone();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // closing the window leaves the call
            if (e.CloseReason == CloseReason.UserClosing && LeaveClicked != null && !leaving)
            {
                leaving = true;
                LeaveClicked(this, EventArgs.Empty);
            }
            base.OnFormClosing(e);
        }

        private bool leaving;

        private void OnClockTimer(object state)
        {
            if (System.Threading.Interlocked.CompareExchange(ref clockBusy, 1, 0) != 0) return;
            if (!IsHandleCreated || IsDisposed || leaving)
            {
                System.Threading.Interlocked.Exchange(ref clockBusy, 0);
                return;
            }
            try { BeginInvoke(new MethodInvoker(ClockOnce)); }
            catch (Exception) { System.Threading.Interlocked.Exchange(ref clockBusy, 0); }
        }

        private void ClockOnce()
        {
            try
            {
                // the header shows the call time: repaint it when the shown text changes (once a second), not on every tick
                string now = ClockText();
                if (now != shownClock) { shownClock = now; header.Invalidate(new Rectangle(0, 0, header.Width, header.Height)); }
                list.Invalidate();
            }
            finally { System.Threading.Interlocked.Exchange(ref clockBusy, 0); }
        }

        private void StopClock()
        {
            System.Threading.Timer t = clock;
            clock = null;
            if (t != null) { try { t.Dispose(); } catch (Exception) { } }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) StopClock();
            base.Dispose(disposing);
        }

        /// <summary>The controller has already left; close without asking again.</summary>
        public void CloseAfterLeave()
        {
            leaving = true;
            StopClock();
            Close();
        }
    }

    /// <summary>A small window that rings: who is calling, Answer or Decline.</summary>
    public sealed class IncomingCallForm : LunaForm
    {
        private readonly string callerName;
        private readonly UserInfo caller;
        private readonly Session session;
        private readonly Timer ring = new Timer();
        public readonly string RoomId;
        private readonly GlossButton answer = new GlossButton();
        private readonly GlossButton decline = new GlossButton();
        private readonly string reason;

        public event EventHandler Answered;
        public event EventHandler Declined;

        private static int S(int v) { return Dpi.S(v); }

        /// <summary>reason is null when this machine can answer, otherwise the sentence that says why not.</summary>
        public IncomingCallForm(Session session, string roomId, UserInfo caller, string callerName, string reason)
        {
            this.session = session;
            this.caller = caller;
            this.callerName = callerName;
            this.reason = reason;
            RoomId = roomId;
            Text = "Incoming call";
            Icon = Luna.WindowIcon;
            Font = Luna.Ui;
            BackColor = Luna.Panel;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            TopMost = !Headless.On;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(330, reason == null ? 112 : 150);

            answer.Text = "Answer";
            answer.Green = true;
            answer.Size = new Size(90, 28);
            answer.Location = new Point(122, reason == null ? 74 : 112);
            answer.Click += new EventHandler(delegate { if (Answered != null) Answered(this, EventArgs.Empty); });
            answer.Enabled = reason == null;
            decline.Text = reason == null ? "Decline" : "Dismiss";
            decline.Size = new Size(90, 28);
            decline.Location = new Point(222, reason == null ? 74 : 112);
            decline.Click += new EventHandler(delegate { if (Declined != null) Declined(this, EventArgs.Empty); });
            Controls.Add(answer);
            Controls.Add(decline);
            Dpi.Apply(this);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - S(16), wa.Bottom - Height - S(16));
            ring.Interval = 2200;
            ring.Tick += new EventHandler(delegate { if (reason == null) Sounds.Play("ring"); });
            ring.Start();
            if (reason == null) Sounds.Play("ring");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int fs = S(52);
            Rectangle av = new Rectangle(S(10), S(10), fs, fs);
            UserInfo u = caller;
            if (u == null) { u = new UserInfo(); u.DisplayName = callerName; }
            Luna.DrawAvatar(g, av, u, caller != null ? Pictures.Avatar(session, caller) : null, true, false);
            g.SmoothingMode = SmoothingMode.None;
            TextRenderer.DrawText(g, callerName + " is calling", Luna.Title, new Rectangle(av.Right + S(8) + Origin.X, S(12) + Origin.Y, InnerWidth - av.Right - S(24), S(22)), Luna.BlueDeep, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            string sub = reason == null ? "Voice call" : reason;
            TextRenderer.DrawText(g, sub, Luna.Ui, new Rectangle(av.Right + S(8) + Origin.X, S(36) + Origin.Y, InnerWidth - av.Right - S(24), reason == null ? S(16) : S(70)), Luna.Meta, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            ring.Stop();
            base.OnFormClosed(e);
        }
    }
}
