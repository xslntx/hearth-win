using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Model;
using Hearth.Net;

namespace Hearth.UI
{
    public delegate void MsgHandler(Msg m);
    public delegate void MsgEmojiHandler(Msg m, string emoji);
    public delegate void MsgAttachmentHandler(Msg m, Attachment a);

    /// <summary>
    /// The conversation: owner-drawn bubbles in the web client's palette, day separators,
    /// system lines, reply quotes, colour emoji, links with previews, inline pictures,
    /// file chips, reactions and delivery ticks. One scrollable surface, laid out by hand,
    /// every pixel constant scaled by the display scale.
    /// </summary>
    public sealed class ChatView : Control
    {
        private enum Kind { Older, Day, System, Message, Pending }

        private sealed class Hit
        {
            public Rectangle Rect;
            public string Action;     // react, save, image, link, preview, quote
            public string Emoji = "";
            public string Url = "";
            public Attachment Att;
            public string MsgId = "";
        }

        private sealed class Row
        {
            public Kind Kind;
            public int Top;
            public int Height;
            public string Text = "";
            public Msg Msg;
            public bool Mine;
            public bool First;
            public bool AllRead;
            public Rectangle Bubble;
            public Rectangle AvatarRect;
            public Rectangle NameRect;
            public RichBlock Rich;
            public Point TextPos;
            public Rectangle QuoteRect;
            public string QuoteName = "";
            public RichBlock QuoteRich;
            public Point ForwardPos;
            public Rectangle MetaRect;
            public string Meta = "";
            public string ShownText = "";
            public Rectangle PreviewRect;
            public LinkPreview Preview;
            public List<Hit> Hits = new List<Hit>();
            public List<Rectangle> AttachRects = new List<Rectangle>();
            public List<Attachment> AttachList = new List<Attachment>();
            public List<Rectangle> ReactRects = new List<Rectangle>();
            public List<string> ReactLabels = new List<string>();
            public List<string> ReactEmoji = new List<string>();
            public List<bool> ReactMine = new List<bool>();
            public PendingFile Pending;
        }

        /// <summary>
        /// One file in flight: the bubble that exists before the message does. Progress is
        /// bytes handed to the socket, never a timer; the bar is a plain left-anchored fill
        /// with no end marker of any kind.
        /// </summary>
        public sealed class PendingFile
        {
            public string Path = "";
            public string ClientId = "";
            public string Name = "";
            public long Total;
            public long Done;
            public int State;       // 0 sending, 1 finishing, 2 failed, 3 cancelled
            public bool Download;   // a failed download is not "not sent"
            public string Error = "";
            public Transfer Transfer;
        }

        public delegate void PendingHandler(PendingFile p);

        public Session Session;
        public string RoomId = "";
        public bool ShowTimestamps = true;

        public event MsgHandler ReplyRequested;
        public event MsgHandler EditRequested;
        public event MsgHandler DeleteRequested;
        public event MsgEmojiHandler ReactRequested;
        public event MsgAttachmentHandler SaveRequested;
        public event MsgAttachmentHandler OpenRequested;
        public event EventHandler OlderRequested;
        public event MsgHandler ForwardRequested;
        public event PendingHandler PendingCancelRequested;
        public event PendingHandler PendingRetryRequested;

        private readonly LunaScrollBar bar = new LunaScrollBar();
        private readonly List<Row> rows = new List<Row>();
        private readonly List<PendingFile> pending = new List<PendingFile>();
        private int contentHeight;
        private int scrollY;
        private bool stick = true;
        private bool hasOlder = true;
        private bool layingOut;
        private int oy;
        private string findText = "";
        private string findId = "";

        private static int S(int v) { return Dpi.S(v); }

        private static readonly string[] QuickReactions = new string[]
        {
            "👍", "❤️", "😂", "😮", "😢", "🔥", "🎉", "🙏"
        };

        public ChatView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw, true);
            BackColor = Luna.Bg;
            bar.Dock = DockStyle.Right;
            bar.Scroll += new ScrollEventHandler(OnBar);
            Controls.Add(bar);
            Pictures.Loaded += new EventHandler(OnPictureLoaded);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Pictures.Loaded -= new EventHandler(OnPictureLoaded);
            base.Dispose(disposing);
        }

        private void OnPictureLoaded(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            bool was = stick;
            Relayout(was);
        }

        public bool HasOlder
        {
            get { return hasOlder; }
            set { hasOlder = value; Relayout(false); }
        }

        // ------------------------------------------------------------ pending uploads

        public PendingFile AddPending(string path, long total, string clientId, Transfer transfer)
        {
            return AddPending(path, total, clientId, transfer, false);
        }

        public PendingFile AddPending(string path, long total, string clientId, Transfer transfer, bool download)
        {
            PendingFile p = new PendingFile();
            p.Path = path;
            p.Name = System.IO.Path.GetFileName(path);
            p.Total = total;
            p.ClientId = clientId != null ? clientId : "";
            p.Transfer = transfer;
            p.Download = download;
            pending.Add(p);
            Reload();
            return p;
        }

        /// <summary>Bytes handed to the socket: monotonic, clamped, and the only input.</summary>
        public void PendingProgress(PendingFile p, long done, long total)
        {
            if (p == null) return;
            if (total > 0) p.Total = total;
            if (done < p.Done) done = p.Done;
            if (p.Total > 0 && done > p.Total) done = p.Total;
            p.Done = done;
            if (p.State == 0 && p.Total > 0 && p.Done >= p.Total) p.State = 1;
            if (!IsDisposed) Invalidate();
        }

        public void PendingFinished(PendingFile p)
        {
            if (p != null) pending.Remove(p);
            if (!IsDisposed) Reload();
        }

        public void PendingFailed(PendingFile p, string error, bool cancelled)
        {
            if (p == null) return;
            p.State = cancelled ? 3 : 2;
            p.Error = error != null ? error : "";
            if (!IsDisposed) Reload();
        }

        public void PendingForget(PendingFile p)
        {
            if (p != null) pending.Remove(p);
            if (!IsDisposed) Reload();
        }

        private static string SizeLabel(long n)
        {
            if (n <= 0) return "0 B";
            if (n < 1024) return n + " B";
            if (n < 1024 * 1024) return (n / 1024.0).ToString("0.0") + " KB";
            return (n / 1024.0 / 1024.0).ToString("0.0") + " MB";
        }

        /// <summary>
        /// The width of the fill for a transfer bar, in pixels. Zero bytes means zero pixels,
        /// which is the whole point: the old bars drew a marker at the right end so 0% looked
        /// like a filled tip. Nothing here can produce that, and a self-test checks it.
        /// </summary>
        public static int PendingFillWidth(int trackWidth, long done, long total, int state)
        {
            if (trackWidth <= 0) return 0;
            double frac = total > 0 ? (double)done / (double)total : 0.0;
            if (frac < 0.0) frac = 0.0;
            if (frac > 1.0) frac = 1.0;
            if (state == 1) frac = 1.0;   // every byte sent, waiting for the reply
            if (state == 2) frac = 0.0;   // failed: nothing pending, so nothing filled
            return (int)Math.Round(trackWidth * frac);
        }

        // ------------------------------------------------------------ model -> rows

        private static DateTime FromMs(long ms)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime();
        }

        private static string DayLabel(DateTime d)
        {
            DateTime today = DateTime.Now.Date;
            if (d.Date == today) return "Today";
            if (d.Date == today.AddDays(-1)) return "Yesterday";
            return d.ToString("dddd, d MMMM yyyy");
        }

        private List<Row> Build()
        {
            List<Row> list = new List<Row>();
            if (Session == null || RoomId.Length == 0) return list;
            RoomInfo room = Session.Room(RoomId);
            UserInfo me = Session.Me;
            List<Msg> msgs = Session.Messages(RoomId);
            List<Session.SystemLine> lines = Session.Lines(RoomId);

            if (hasOlder && msgs.Count > 0)
            {
                Row r = new Row();
                r.Kind = Kind.Older;
                r.Text = "Show older messages";
                list.Add(r);
            }

            int li = 0;
            DateTime lastDay = DateTime.MinValue;
            Msg prev = null;
            foreach (Msg m in msgs)
            {
                while (li < lines.Count && lines[li].At <= m.CreatedAt)
                {
                    AddSystem(list, lines[li], ref lastDay);
                    prev = null;
                    li++;
                }
                DateTime d = FromMs(m.CreatedAt);
                if (d.Date != lastDay)
                {
                    Row dr = new Row();
                    dr.Kind = Kind.Day;
                    dr.Text = DayLabel(d);
                    list.Add(dr);
                    lastDay = d.Date;
                    prev = null;
                }
                Row row = new Row();
                row.Kind = Kind.Message;
                row.Msg = m;
                row.Mine = me != null && m.UserId == me.Id;
                row.First = prev == null || prev.UserId != m.UserId || m.CreatedAt - prev.CreatedAt > 5 * 60 * 1000;
                if (room != null && me != null)
                {
                    bool all = true;
                    bool anyOther = false;
                    foreach (UserInfo u in room.Members)
                    {
                        if (u.Id == me.Id) continue;
                        anyOther = true;
                        long at;
                        if (!room.Reads.TryGetValue(u.Id, out at) || at < m.CreatedAt) { all = false; break; }
                    }
                    row.AllRead = anyOther && all;
                }
                list.Add(row);
                prev = m;
            }
            while (li < lines.Count)
            {
                AddSystem(list, lines[li], ref lastDay);
                li++;
            }
            foreach (PendingFile p in pending)
            {
                Row pr = new Row();
                pr.Kind = Kind.Pending;
                pr.Pending = p;
                pr.Mine = true;
                pr.First = true;
                list.Add(pr);
            }
            return list;
        }

        private void AddSystem(List<Row> list, Session.SystemLine line, ref DateTime lastDay)
        {
            DateTime d = FromMs(line.At);
            if (d.Date != lastDay)
            {
                Row dr = new Row();
                dr.Kind = Kind.Day;
                dr.Text = DayLabel(d);
                list.Add(dr);
                lastDay = d.Date;
            }
            Row r = new Row();
            r.Kind = Kind.System;
            r.Text = line.Text;
            list.Add(r);
        }

        /// <summary>Rebuild from the session. Keeps the position unless the view was at the bottom.</summary>
        public void Reload()
        {
            bool atBottom = stick || scrollY >= MaxScroll() - 4;
            rows.Clear();
            rows.AddRange(Build());
            Relayout(atBottom);
        }

        private int ViewWidth
        {
            get { return Math.Max(100, ClientSize.Width - bar.Width); }
        }

        private int MaxScroll()
        {
            return Math.Max(0, contentHeight - ClientSize.Height);
        }

        private void Relayout(bool toBottom)
        {
            if (layingOut) return;
            layingOut = true;
            try
            {
                int y = S(8);
                int w = ViewWidth;
                foreach (Row r in rows)
                {
                    r.Top = y;
                    LayoutRow(r, w);
                    y += r.Height;
                }
                contentHeight = y + S(8);
                int viewH = Math.Max(1, ClientSize.Height);
                if (toBottom) scrollY = MaxScroll();
                scrollY = Math.Max(0, Math.Min(scrollY, MaxScroll()));
                bar.Minimum = 0;
                bar.LargeChange = viewH;
                bar.SmallChange = S(24);
                bar.Maximum = Math.Max(contentHeight, viewH) - 1;
                bar.Enabled = contentHeight > viewH;
                bar.Value = Math.Min(scrollY, Math.Max(0, bar.Maximum - bar.LargeChange + 1));
                stick = scrollY >= MaxScroll() - 4;
                Invalidate();
            }
            finally
            {
                layingOut = false;
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (rows.Count > 0) Relayout(stick);
        }

        private void OnBar(object sender, ScrollEventArgs e)
        {
            scrollY = e.NewValue;
            stick = scrollY >= MaxScroll() - 4;
            Invalidate();
        }

        public void ScrollBy(int delta)
        {
            scrollY = Math.Max(0, Math.Min(MaxScroll(), scrollY + delta));
            stick = scrollY >= MaxScroll() - 4;
            if (bar.Enabled) bar.Value = Math.Min(scrollY, Math.Max(0, bar.Maximum - bar.LargeChange + 1));
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ScrollBy(-e.Delta / 120 * S(48));
            base.OnMouseWheel(e);
        }

        public void ScrollToTop()
        {
            scrollY = 0;
            stick = false;
            Relayout(false);
        }

        public void ScrollToBottom()
        {
            Relayout(true);
        }

        // ------------------------------------------------------------ find in this conversation

        public string FindText
        {
            get { return findText; }
            set { findText = value ?? ""; if (findText.Length == 0) findId = ""; Invalidate(); }
        }

        /// <summary>Move to the next (or previous) message containing FindText. Returns how many match, or -1 for none.</summary>
        public int FindStep(bool forward, out int position)
        {
            position = 0;
            if (findText.Length == 0) return -1;
            List<int> hits = new List<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Kind == Kind.Message && rows[i].ShownText.IndexOf(findText, StringComparison.CurrentCultureIgnoreCase) >= 0) hits.Add(i);
            }
            if (hits.Count == 0) { findId = ""; Invalidate(); return 0; }
            int cur = -1;
            for (int k = 0; k < hits.Count; k++) if (rows[hits[k]].Msg.Id == findId) cur = k;
            int next;
            if (cur < 0) next = forward ? hits.Count - 1 : hits.Count - 1; // start from the newest match
            else next = forward ? (cur - 1 + hits.Count) % hits.Count : (cur + 1) % hits.Count;
            Row r = rows[hits[next]];
            findId = r.Msg.Id;
            position = hits.Count - next;
            scrollY = Math.Max(0, Math.Min(MaxScroll(), r.Top - ClientSize.Height / 3));
            stick = false;
            if (bar.Enabled) bar.Value = Math.Min(scrollY, Math.Max(0, bar.Maximum - bar.LargeChange + 1));
            Invalidate();
            return hits.Count;
        }

        public void JumpToMessage(string id)
        {
            foreach (Row r in rows)
            {
                if (r.Kind == Kind.Message && r.Msg.Id == id)
                {
                    findId = id;
                    scrollY = Math.Max(0, Math.Min(MaxScroll(), r.Top - ClientSize.Height / 3));
                    stick = false;
                    if (bar.Enabled) bar.Value = Math.Min(scrollY, Math.Max(0, bar.Maximum - bar.LargeChange + 1));
                    Invalidate();
                    return;
                }
            }
        }

        // ------------------------------------------------------------ layout

        private const TextFormatFlags OneLine = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.EndEllipsis;
        private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top;

        private static string FormatSize(long n)
        {
            if (n < 1024) return n + " B";
            if (n < 1024 * 1024) return (n / 1024.0).ToString("0.0") + " KB";
            return (n / 1024.0 / 1024.0).ToString("0.0") + " MB";
        }

        private static readonly Font reactFont = Luna.Make("Tahoma", 8.25f, FontStyle.Regular);

        private bool IsImageAtt(Attachment a)
        {
            return a.Encrypted ? IsImageName(a.Filename) : a.Mime.StartsWith("image/");
        }

        private static bool IsImageName(string name)
        {
            string n = name.ToLowerInvariant();
            return n.EndsWith(".png") || n.EndsWith(".jpg") || n.EndsWith(".jpeg") || n.EndsWith(".gif") || n.EndsWith(".bmp");
        }

        private void LayoutRow(Row r, int width)
        {
            int pad = S(10);
            switch (r.Kind)
            {
                case Kind.Older:
                case Kind.Day:
                    r.Height = S(26);
                    return;
                case Kind.System:
                    {
                        RichBlock sb = RichBlock.Layout(r.Text, Luna.Small, width - S(80), false);
                        r.Height = sb.Size.Height + S(8);
                        return;
                    }
                case Kind.Pending:
                    {
                        int pbw = Math.Max(S(220), Math.Min((int)(width * 0.78), S(380)));
                        int pbh = S(64);
                        int ptop = S(14);
                        r.Bubble = new Rectangle(width - S(10) - pbw, ptop, pbw, pbh);
                        r.Height = r.Bubble.Bottom + S(3);
                        r.Hits.Clear();
                        if (r.Pending.State == 2)
                        {
                            // A failed bubble can always be removed; an upload can also be tried again with its clientId.
                            Hit xh = new Hit();
                            xh.Rect = new Rectangle(r.Bubble.X + pbw - S(56), r.Bubble.Y + S(6), S(48), S(14));
                            xh.Action = "pendingremove";
                            r.Hits.Add(xh);
                            if (!r.Pending.Download)
                            {
                                Hit rh = new Hit();
                                rh.Rect = new Rectangle(r.Bubble.X + pbw - S(118), r.Bubble.Y + S(6), S(58), S(14));
                                rh.Action = "pendingretry";
                                r.Hits.Add(rh);
                            }
                        }
                        else if (r.Pending.State == 0)
                        {
                            Hit ch = new Hit();
                            ch.Rect = new Rectangle(r.Bubble.X + pbw - S(52), r.Bubble.Y + S(6), S(44), S(14));
                            ch.Action = "pendingcancel";
                            r.Hits.Add(ch);
                        }
                        return;
                    }
            }

            Msg m = r.Msg;
            r.Hits.Clear();
            r.AttachRects.Clear();
            r.AttachList.Clear();
            r.ReactRects.Clear();
            r.ReactLabels.Clear();
            r.ReactEmoji.Clear();
            r.ReactMine.Clear();
            r.Preview = null;
            r.PreviewRect = Rectangle.Empty;

            int avatarCol = S(36);
            int bubbleMax = Math.Max(S(160), Math.Min((int)(width * 0.78), S(560)));
            int innerMax = bubbleMax - pad * 2;
            bool placeholder = m.Deleted || m.Locked || m.Failed;
            r.ShownText = Session.Display(m);
            bool hasText = r.ShownText.Length > 0;

            int contentW = 0;
            int y = S(6);

            r.QuoteRect = Rectangle.Empty;
            r.QuoteRich = null;
            if (m.Forwarded)
            {
                r.ForwardPos = new Point(0, y);
                y += S(14);
                contentW = Math.Max(contentW, S(70));
            }
            if (m.ReplyTo != null)
            {
                UserInfo qu = Session.User(m.ReplyTo.UserId);
                r.QuoteName = qu != null ? qu.Name : "Someone";
                string qt = m.ReplyTo.Deleted ? "Message deleted" : (m.ReplyTo.Text.Length > 0 ? m.ReplyTo.Text : "(encrypted)");
                if (qt.Length > 140) qt = qt.Substring(0, 140) + "...";
                RichBlock qb = RichBlock.Layout(qt, Luna.Small, innerMax - S(14), false);
                r.QuoteRich = qb;
                int qh = Math.Min(qb.Size.Height, qb.LineHeight * 2) + S(17);
                int qw = Math.Max(Math.Min(qb.Size.Width + S(14), innerMax), RichBlock.Measure(r.QuoteName, Luna.Small) + S(14));
                r.QuoteRect = new Rectangle(0, y, qw, qh);
                y += qh + S(4);
                contentW = Math.Max(contentW, qw);
            }

            r.Rich = null;
            if (hasText)
            {
                r.Rich = RichBlock.Layout(r.ShownText, placeholder ? Luna.Italic : Luna.Body, innerMax, !placeholder);
                r.TextPos = new Point(0, y);
                y += r.Rich.Size.Height + S(2);
                contentW = Math.Max(contentW, r.Rich.Size.Width);
                if (!placeholder)
                {
                    // links: hit rectangles come from the block itself, offset into the row later
                    foreach (RichLine l in r.Rich.Lines)
                    {
                        foreach (RichItem it in l.Items)
                        {
                            if (it.Link.Length == 0) continue;
                            Hit h = new Hit();
                            h.Rect = new Rectangle(it.Rect.X, r.TextPos.Y + it.Rect.Y, it.Rect.Width, it.Rect.Height);
                            h.Action = "link";
                            h.Url = it.Link;
                            r.Hits.Add(h);
                        }
                    }
                }
            }

            foreach (Attachment a in m.Attachments)
            {
                bool isImage = IsImageAtt(a);
                Rectangle ar;
                if (isImage && !m.Deleted && a.Size < 25L * 1024 * 1024)
                {
                    bool failed;
                    Image img = Pictures.Attachment(Session, m, a, out failed);
                    if (img != null)
                    {
                        int mw = Math.Min(innerMax, S(300)), mh = S(220);
                        double sc = Math.Min(1.0, Math.Min((double)mw / img.Width, (double)mh / img.Height));
                        // pictures are stored at most 520 px; on dense displays allow up-scaling to the box
                        sc = Math.Min(Math.Max(sc, 0.0), Math.Max(1.0, Dpi.Factor));
                        int iw = Math.Max(S(24), (int)(img.Width * sc)), ih = Math.Max(S(24), (int)(img.Height * sc));
                        ar = new Rectangle(0, y, iw, ih);
                        y += ih + S(2);
                        r.AttachRects.Add(ar);
                        r.AttachList.Add(a);
                        Hit h = new Hit();
                        h.Rect = ar; h.Action = "image"; h.Att = a;
                        r.Hits.Add(h);
                        Hit sh = new Hit();
                        sh.Rect = new Rectangle(0, y, S(70), S(14)); sh.Action = "save"; sh.Att = a;
                        r.Hits.Add(sh);
                        y += S(16);
                        contentW = Math.Max(contentW, iw);
                        continue;
                    }
                    if (!failed)
                    {
                        ar = new Rectangle(0, y, S(170), S(70));
                        y += S(74);
                        r.AttachRects.Add(ar);
                        r.AttachList.Add(a);
                        contentW = Math.Max(contentW, S(170));
                        continue;
                    }
                }
                ar = new Rectangle(0, y, Math.Min(innerMax, S(270)), S(40));
                y += S(44);
                r.AttachRects.Add(ar);
                r.AttachList.Add(a);
                Hit save = new Hit();
                save.Rect = new Rectangle(ar.Right - S(52), ar.Y + S(9), S(46), S(22));
                save.Action = "save"; save.Att = a;
                r.Hits.Add(save);
                contentW = Math.Max(contentW, ar.Width);
            }

            // link preview card (plain rooms only: the server would otherwise learn the URL)
            RoomInfo room = Session.Room(RoomId);
            if (hasText && !placeholder && room != null && !room.Encrypted)
            {
                string url = RichBlock.FirstUrl(m.Text);
                if (url != null)
                {
                    bool known;
                    LinkPreview pv = Pictures.Preview(Session, url, out known);
                    if (pv != null && (pv.Title.Length > 0 || pv.Description.Length > 0 || pv.Image.Length > 0))
                    {
                        r.Preview = pv;
                        int cw = Math.Min(innerMax, S(360));
                        int imgW = pv.Image.Length > 0 ? S(76) : 0;
                        int textW = cw - imgW - S(16);
                        int th = S(14);
                        int titleH = pv.Title.Length > 0 ? RichBlock.Layout(pv.Title, Luna.BodyBold, textW, false).Size.Height : 0;
                        int descH = pv.Description.Length > 0 ? Math.Min(RichBlock.Layout(pv.Description, Luna.Small, textW, false).Size.Height, Luna.Small.Height * 2 + S(4)) : 0;
                        int ch = Math.Max(imgW > 0 ? S(76) : 0, th + titleH + descH + S(10));
                        r.PreviewRect = new Rectangle(0, y, cw, ch);
                        y += ch + S(4);
                        contentW = Math.Max(contentW, cw);
                        Hit ph = new Hit();
                        ph.Rect = r.PreviewRect; ph.Action = "preview"; ph.Url = pv.Url.Length > 0 ? pv.Url : url;
                        r.Hits.Add(ph);
                    }
                }
            }

            DateTime when = FromMs(m.CreatedAt);
            string meta = "";
            if (m.EditedAt > 0 && !m.Deleted) meta = "edited  ";
            if (ShowTimestamps) meta += when.ToString("h:mm tt");
            if (r.Mine && !m.Deleted) meta += "  " + (r.AllRead ? "✓✓" : "✓");
            r.Meta = meta;
            int metaW = RichBlock.Measure(meta, Luna.Small);
            contentW = Math.Max(contentW, Math.Min(metaW + S(2), innerMax));
            int metaTop = y;
            y += S(13);
            int bw = contentW + pad * 2;
            int bh = y + S(3);
            r.MetaRect = new Rectangle(contentW - metaW, metaTop, metaW, S(13));

            int top = r.First ? S(14) : 0;
            int x = r.Mine ? width - S(10) - bw : S(10) + avatarCol + S(6);
            r.NameRect = Rectangle.Empty;
            int nameH = 0;
            if (!r.Mine && r.First)
            {
                nameH = S(15);
                r.NameRect = new Rectangle(x, top, S(300), S(14));
            }
            r.Bubble = new Rectangle(x, top + nameH, bw, bh);
            r.AvatarRect = (!r.Mine && r.First) ? new Rectangle(S(8), top + nameH - S(1), avatarCol, avatarCol) : Rectangle.Empty;

            // everything above was laid out relative to the bubble's content origin
            Offset(r, r.Bubble.X + pad, r.Bubble.Y);

            int rowH = r.Bubble.Bottom;
            if (m.Reactions.Count > 0 && !m.Deleted)
            {
                Dictionary<string, int> counts = new Dictionary<string, int>();
                Dictionary<string, bool> mine = new Dictionary<string, bool>();
                List<string> order = new List<string>();
                UserInfo meU = Session.Me;
                foreach (Reaction re in m.Reactions)
                {
                    if (!counts.ContainsKey(re.Emoji)) { counts[re.Emoji] = 0; order.Add(re.Emoji); mine[re.Emoji] = false; }
                    counts[re.Emoji]++;
                    if (meU != null && re.UserId == meU.Id) mine[re.Emoji] = true;
                }
                int chipH = S(20);
                int rx = r.Bubble.X;
                int ry = r.Bubble.Bottom + S(3);
                int total = 0;
                List<int> widths = new List<int>();
                foreach (string em in order)
                {
                    string count = counts[em] > 1 ? " " + counts[em] : "";
                    int cw = chipH - S(2) + (count.Length > 0 ? RichBlock.Measure(count, reactFont) : 0) + S(12);
                    widths.Add(cw);
                    total += cw + S(4);
                }
                if (r.Mine) rx = r.Bubble.Right - total + S(4);
                for (int k = 0; k < order.Count; k++)
                {
                    string em = order[k];
                    Rectangle cr = new Rectangle(rx, ry, widths[k], chipH);
                    r.ReactRects.Add(cr);
                    r.ReactLabels.Add(counts[em] > 1 ? counts[em].ToString() : "");
                    r.ReactEmoji.Add(em);
                    r.ReactMine.Add(mine[em]);
                    Hit h = new Hit();
                    h.Rect = cr; h.Action = "react"; h.Emoji = em;
                    r.Hits.Add(h);
                    rx += cr.Width + S(4);
                }
                rowH = ry + chipH;
            }
            r.Height = rowH + S(3);
        }

        private static void Offset(Row r, int dx, int dy)
        {
            r.TextPos = new Point(r.TextPos.X + dx, r.TextPos.Y + dy);
            r.ForwardPos = new Point(r.ForwardPos.X + dx, r.ForwardPos.Y + dy);
            if (!r.QuoteRect.IsEmpty) r.QuoteRect.Offset(dx, dy);
            if (!r.PreviewRect.IsEmpty) r.PreviewRect.Offset(dx, dy);
            r.MetaRect.Offset(dx, dy);
            for (int i = 0; i < r.AttachRects.Count; i++)
            {
                Rectangle a = r.AttachRects[i];
                a.Offset(dx, dy);
                r.AttachRects[i] = a;
            }
            foreach (Hit h in r.Hits) h.Rect.Offset(dx, dy);
        }

        // ------------------------------------------------------------ painting

        private Rectangle O(Rectangle r)
        {
            r.Offset(0, oy);
            return r;
        }

        private Point O(Point p)
        {
            return new Point(p.X, p.Y + oy);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Luna.Bg);
            if (Session == null) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = ViewWidth;
            foreach (Row r in rows)
            {
                int top = r.Top - scrollY;
                if (top + r.Height < 0 || top > ClientSize.Height) continue;
                oy = top;
                PaintRow(g, r, w);
            }
            if (rows.Count == 0)
            {
                TextRenderer.DrawText(g, "No messages yet. Say hello.", Luna.Italic, new Rectangle(0, S(20), ViewWidth, S(20)), Luna.Meta,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
            }
        }

        private void PaintRow(Graphics g, Row r, int width)
        {
            switch (r.Kind)
            {
                case Kind.Older:
                    {
                        Rectangle rr = O(new Rectangle(width / 2 - S(80), S(3), S(160), S(20)));
                        Luna.DrawGloss(g, rr, false, false, false, true, 3);
                        TextRenderer.DrawText(g, r.Text, Luna.Small, rr, Luna.T(27, 63, 115), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                        return;
                    }
                case Kind.Day:
                    {
                        Size s = TextRenderer.MeasureText(r.Text, Luna.Small);
                        int cx = width / 2;
                        int ly = S(13) + oy;
                        using (Pen p = new Pen(Luna.Border))
                        {
                            g.DrawLine(p, S(10), ly, cx - s.Width / 2 - S(8), ly);
                            g.DrawLine(p, cx + s.Width / 2 + S(8), ly, width - S(10), ly);
                        }
                        TextRenderer.DrawText(g, r.Text, Luna.Small, new Point(cx - s.Width / 2, ly - s.Height / 2), Luna.Meta, TextFormatFlags.NoPadding);
                        return;
                    }
                case Kind.System:
                    {
                        RichBlock sb = RichBlock.Layout(r.Text, Luna.Small, width - S(80), false);
                        sb.Draw(g, new Point((width - sb.Size.Width) / 2, S(4) + oy), Luna.Meta, Luna.Link);
                        return;
                    }
                case Kind.Pending:
                    {
                        PendingFile p = r.Pending;
                        Rectangle pb = O(r.Bubble);
                        using (GraphicsPath gp = Luna.RoundRect(pb, S(7), S(7), S(7), S(7)))
                        {
                            Region old = g.Clip;
                            g.SetClip(gp, CombineMode.Intersect);
                            Luna.FillGradient(g, pb, Luna.MineTop, Luna.MineBottom);
                            g.Clip = old;
                            using (Pen pen = new Pen(Luna.MineBorder)) g.DrawPath(pen, gp);
                        }
                        int x = pb.X + S(10);
                        int w = pb.Width - S(20);
                        TextRenderer.DrawText(g, p.Name, Luna.UiBold, new Rectangle(x, pb.Y + S(6), w - S(54), S(16)), Luna.Ink, OneLine);
                        TextRenderer.DrawText(g, SizeLabel(p.Total), Luna.Small, new Point(x, pb.Y + S(23)), Luna.Meta, TextFormatFlags.NoPadding);

                        // Track and a plain left-anchored fill. Nothing is drawn at the right end:
                        // no dot, no cap, no marker. At zero the track is empty, not tipped.
                        Rectangle track = new Rectangle(x, pb.Y + S(39), w, S(7));
                        using (SolidBrush tb = new SolidBrush(Luna.M(226, 236, 246))) g.FillRectangle(tb, track);
                        int fw = PendingFillWidth(track.Width, p.Done, p.Total, p.State);
                        if (fw > 0)
                        {
                            using (SolidBrush fb = new SolidBrush(Luna.Blue))
                                g.FillRectangle(fb, new Rectangle(track.X, track.Y, fw, track.Height));
                        }

                        string label2;
                        if (p.State == 2) label2 = p.Download ? "Download failed" : "Not sent";
                        else if (p.State == 3) label2 = "Cancelled";
                        else if (p.State == 1) label2 = "Finishing…";
                        else if (p.Total > 0) label2 = SizeLabel(p.Done) + " of " + SizeLabel(p.Total);
                        else label2 = p.Done > 0 ? SizeLabel(p.Done) : (p.Download ? "Downloading…" : "Sending…");
                        TextRenderer.DrawText(g, label2, Luna.Small, new Point(x, pb.Y + S(48)),
                            p.State == 2 ? Luna.M(170, 40, 40) : Luna.Meta, TextFormatFlags.NoPadding);

                        foreach (Hit h in r.Hits)
                        {
                            string t = h.Action == "pendingretry" ? "Try again" : h.Action == "pendingremove" ? "Remove" : "Cancel";
                            TextRenderer.DrawText(g, t, Luna.Small, O(h.Rect), Luna.Link, OneLine);
                        }
                        return;
                    }
            }

            Msg m = r.Msg;
            if (!r.AvatarRect.IsEmpty)
            {
                UserInfo u = Session.User(m.UserId) ?? m.User;
                Luna.DrawAvatar(g, O(r.AvatarRect), u, Pictures.Avatar(Session, u), true, false);
            }
            if (!r.NameRect.IsEmpty)
            {
                UserInfo u = Session.User(m.UserId) ?? m.User;
                TextRenderer.DrawText(g, u != null ? u.Name : "Someone", Luna.UiBold, O(r.NameRect), Luna.NameBlue, OneLine);
            }

            bool found = findId.Length > 0 && m.Id == findId;
            Rectangle b = O(r.Bubble);
            int small = S(2), big = S(7);
            int tl = (!r.Mine && r.First) ? small : big, tr = (r.Mine && r.First) ? small : big;
            using (GraphicsPath p = Luna.RoundRect(b, tl, tr, big, big))
            {
                if (r.Mine)
                {
                    Region old = g.Clip;
                    g.SetClip(p, CombineMode.Intersect);
                    Luna.FillGradient(g, b, Luna.MineTop, Luna.MineBottom);
                    g.Clip = old;
                    using (Pen pen = new Pen(found ? Luna.M(252, 168, 40) : Luna.MineBorder, found ? 2f : 1f)) g.DrawPath(pen, p);
                }
                else
                {
                    using (SolidBrush cardBrush = new SolidBrush(Luna.Card)) g.FillPath(cardBrush, p);
                    using (Pen pen = new Pen(found ? Luna.M(252, 168, 40) : Luna.BubbleBorder, found ? 2f : 1f)) g.DrawPath(pen, p);
                }
            }
            g.SmoothingMode = SmoothingMode.None;

            if (m.Forwarded)
            {
                TextRenderer.DrawText(g, "Forwarded", Luna.Small, O(r.ForwardPos), Luna.Meta, TextFormatFlags.NoPadding);
            }
            if (!r.QuoteRect.IsEmpty)
            {
                Rectangle q = O(r.QuoteRect);
                using (SolidBrush qb = new SolidBrush(Color.FromArgb(r.Mine ? 120 : 255, r.Mine ? Luna.Card : Luna.M(240, 246, 252))))
                    g.FillRectangle(qb, q);
                using (SolidBrush bar2 = new SolidBrush(Luna.BlueSoft)) g.FillRectangle(bar2, q.X, q.Y, S(3), q.Height);
                TextRenderer.DrawText(g, r.QuoteName, Luna.Small, new Rectangle(q.X + S(7), q.Y + S(2), q.Width - S(9), S(13)), Luna.Blue, OneLine);
                if (r.QuoteRich != null)
                {
                    Region old = g.Clip;
                    g.SetClip(new Rectangle(q.X + S(7), q.Y + S(15), q.Width - S(9), q.Height - S(16)), CombineMode.Intersect);
                    r.QuoteRich.Draw(g, new Point(q.X + S(7), q.Y + S(15)), Luna.Meta, Luna.Link);
                    g.Clip = old;
                }
            }
            if (r.Rich != null)
            {
                bool ph = m.Deleted || m.Locked || m.Failed;
                Point origin = O(r.TextPos);
                if (found && findText.Length > 0) PaintFindMarks(g, r.Rich, origin);
                r.Rich.Draw(g, origin, ph ? Luna.Meta : Luna.Ink, Luna.Link);
            }

            for (int i = 0; i < r.AttachRects.Count; i++)
            {
                Rectangle ar = O(r.AttachRects[i]);
                Attachment a = r.AttachList[i];
                bool failed = false;
                bool isImg = IsImageAtt(a) && !m.Deleted && a.Size < 25L * 1024 * 1024;
                Image img = isImg ? Pictures.Attachment(Session, m, a, out failed) : null;
                if (img != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(img, ar);
                    using (Pen pen = new Pen(Luna.BubbleBorder)) g.DrawRectangle(pen, ar.X, ar.Y, ar.Width - 1, ar.Height - 1);
                    foreach (Hit h in r.Hits)
                    {
                        if (h.Action == "save" && h.Att == a)
                            TextRenderer.DrawText(g, "Save picture", Luna.Small, O(h.Rect), Luna.Link, OneLine);
                    }
                }
                else if (isImg && !failed)
                {
                    using (SolidBrush sb = new SolidBrush(Luna.M(240, 246, 252))) g.FillRectangle(sb, ar);
                    using (Pen pen = new Pen(Luna.BubbleBorder)) g.DrawRectangle(pen, ar.X, ar.Y, ar.Width - 1, ar.Height - 1);
                    TextRenderer.DrawText(g, "Loading picture...", Luna.Small, ar, Luna.Meta, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                else
                {
                    using (SolidBrush sb = new SolidBrush(Luna.M(244, 248, 253))) g.FillRectangle(sb, ar);
                    using (Pen pen = new Pen(Luna.BubbleBorder)) g.DrawRectangle(pen, ar.X, ar.Y, ar.Width - 1, ar.Height - 1);
                    Rectangle ic = new Rectangle(ar.X + S(8), ar.Y + S(7), S(20), S(26));
                    g.FillRectangle(Brushes.White, ic);
                    using (Pen pen = new Pen(Luna.Section)) g.DrawRectangle(pen, ic.X, ic.Y, ic.Width - 1, ic.Height - 1);
                    using (Pen pen = new Pen(Luna.BlueSoft)) { for (int ly = 0; ly < 3; ly++) g.DrawLine(pen, ic.X + S(4), ic.Y + S(8) + ly * S(5), ic.Right - S(5), ic.Y + S(8) + ly * S(5)); }
                    TextRenderer.DrawText(g, a.Filename, Luna.UiBold, new Rectangle(ar.X + S(36), ar.Y + S(5), ar.Width - S(36) - S(56), S(15)), Luna.NameBlue, OneLine);
                    TextRenderer.DrawText(g, FormatSize(a.Size) + (a.Encrypted ? "  encrypted" : ""), Luna.Small, new Rectangle(ar.X + S(36), ar.Y + S(21), ar.Width - S(36) - S(56), S(13)), Luna.Meta, OneLine);
                    foreach (Hit h in r.Hits)
                    {
                        if (h.Action == "save" && h.Att == a)
                        {
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            Luna.DrawGloss(g, O(h.Rect), h == hoverHit, false, false, true, 3);
                            g.SmoothingMode = SmoothingMode.None;
                            TextRenderer.DrawText(g, "Save", Luna.Small, O(h.Rect), Luna.T(27, 63, 115), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                        }
                    }
                }
            }

            if (r.Preview != null) PaintPreview(g, r, O(r.PreviewRect));

            if (r.Meta.Length > 0)
            {
                string t = r.Meta;
                Point mp = O(new Point(r.MetaRect.X, r.MetaRect.Y));
                if (r.Mine && r.AllRead && t.EndsWith("✓✓"))
                {
                    string head = t.Substring(0, t.Length - 2);
                    int hw = RichBlock.Measure(head, Luna.Small);
                    TextRenderer.DrawText(g, head, Luna.Small, mp, Luna.Meta, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    TextRenderer.DrawText(g, "✓✓", Luna.UiBold, new Point(mp.X + hw - 2, mp.Y - 1), Luna.ReadGreen, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                }
                else
                {
                    TextRenderer.DrawText(g, t, Luna.Small, mp, Luna.Meta, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                }
            }

            for (int i = 0; i < r.ReactRects.Count; i++)
            {
                Rectangle cr = O(r.ReactRects[i]);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = Luna.RoundRect(cr, S(3)))
                {
                    using (SolidBrush fb = new SolidBrush(r.ReactMine[i] ? Luna.M(219, 232, 250) : Luna.Bg)) g.FillPath(fb, p);
                    using (Pen pen = new Pen(r.ReactMine[i] ? Luna.M(111, 150, 214) : Luna.BubbleBorder)) g.DrawPath(pen, p);
                }
                g.SmoothingMode = SmoothingMode.None;
                int es = cr.Height - S(4);
                RichBlock eb = RichBlock.Layout(r.ReactEmoji[i], reactFont, S(60), false);
                eb.Draw(g, new Point(cr.X + S(5), cr.Y + (cr.Height - eb.Size.Height) / 2), Luna.Ink, Luna.Link);
                if (r.ReactLabels[i].Length > 0)
                {
                    TextRenderer.DrawText(g, r.ReactLabels[i], reactFont, new Rectangle(cr.X + S(5) + eb.Size.Width + S(3), cr.Y, cr.Width, cr.Height), Luna.Ink,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                }
            }
        }

        private void PaintFindMarks(Graphics g, RichBlock block, Point origin)
        {
            string src = block.Source;
            int at = 0;
            while ((at = src.IndexOf(findText, at, StringComparison.CurrentCultureIgnoreCase)) >= 0)
            {
                int endAt = at + findText.Length;
                foreach (RichLine l in block.Lines)
                {
                    foreach (RichItem it in l.Items)
                    {
                        if (it.Text == " " || it.Start + it.Length <= at || it.Start >= endAt) continue;
                        int x0 = it.Rect.X, x1 = it.Rect.Right;
                        if (!it.IsEmoji)
                        {
                            Font f = it.Link.Length > 0 ? RichBlock.UnderlineOf(block.Font) : block.Font;
                            if (at > it.Start) x0 = it.Rect.X + RichBlock.Measure(src.Substring(it.Start, at - it.Start), f);
                            if (endAt < it.Start + it.Length) x1 = it.Rect.X + RichBlock.Measure(src.Substring(it.Start, endAt - it.Start), f);
                        }
                        using (SolidBrush hb = new SolidBrush(Luna.M(255, 235, 140)))
                            g.FillRectangle(hb, origin.X + x0, origin.Y + l.Top, Math.Max(2, x1 - x0), l.Height);
                    }
                }
                at = endAt;
            }
        }

        private void PaintPreview(Graphics g, Row r, Rectangle pr)
        {
            LinkPreview pv = r.Preview;
            using (SolidBrush fb = new SolidBrush(Luna.M(248, 251, 254))) g.FillRectangle(fb, pr);
            using (Pen pen = new Pen(Luna.BubbleBorder)) g.DrawRectangle(pen, pr.X, pr.Y, pr.Width - 1, pr.Height - 1);
            using (SolidBrush ab = new SolidBrush(Luna.BlueSoft)) g.FillRectangle(ab, pr.X, pr.Y, S(3), pr.Height);
            int x = pr.X + S(8);
            if (pv.Image.Length > 0)
            {
                Rectangle ir = new Rectangle(x, pr.Y + S(4), S(68), pr.Height - S(8));
                bool failed;
                Image pic = Pictures.External(Session, pv.Image, out failed);
                if (pic != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    Luna.DrawCover(g, pic, ir);
                }
                x = ir.Right + S(8);
            }
            int tw = pr.Right - x - S(6);
            int ty = pr.Y + S(4);
            if (pv.SiteName.Length > 0)
            {
                TextRenderer.DrawText(g, pv.SiteName.ToUpperInvariant(), Luna.Small, new Rectangle(x, ty, tw, S(12)), Luna.Meta, OneLine);
                ty += S(13);
            }
            if (pv.Title.Length > 0)
            {
                RichBlock tb = RichBlock.Layout(pv.Title, Luna.BodyBold, tw, false);
                Region old = g.Clip;
                g.SetClip(new Rectangle(x, ty, tw, tb.LineHeight * 2), CombineMode.Intersect);
                tb.Draw(g, new Point(x, ty), Luna.NameBlue, Luna.Link);
                g.Clip = old;
                ty += Math.Min(tb.Size.Height, tb.LineHeight * 2);
            }
            if (pv.Description.Length > 0)
            {
                RichBlock db = RichBlock.Layout(pv.Description, Luna.Small, tw, false);
                Region old = g.Clip;
                g.SetClip(new Rectangle(x, ty, tw, Math.Max(0, pr.Bottom - ty - S(3))), CombineMode.Intersect);
                db.Draw(g, new Point(x, ty), Luna.Meta, Luna.Link);
                g.Clip = old;
            }
        }

        // ------------------------------------------------------------ mouse

        private Hit hoverHit;

        private Row RowAt(int y, out int localY)
        {
            int ay = y + scrollY;
            foreach (Row r in rows)
            {
                if (ay >= r.Top && ay < r.Top + r.Height)
                {
                    localY = ay - r.Top;
                    return r;
                }
            }
            localY = 0;
            return null;
        }

        private Hit HitAt(Row r, Point local)
        {
            if (r == null) return null;
            foreach (Hit h in r.Hits)
            {
                if (h.Rect.Contains(local)) return h;
            }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int ly;
            Row r = RowAt(e.Y, out ly);
            Hit h = r != null ? HitAt(r, new Point(e.X, ly)) : null;
            bool older = r != null && r.Kind == Kind.Older;
            Cursor = (h != null || older) ? Cursors.Hand : Cursors.Default;
            if (h != hoverHit)
            {
                hoverHit = h;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hoverHit = null;
            base.OnMouseLeave(e);
        }

        public static void OpenUrl(string url)
        {
            // only web links: a message must never be able to start a program or open a file
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) return;
            try { System.Diagnostics.Process.Start(u.AbsoluteUri); } catch (Exception) { }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int ly;
            Row r = RowAt(e.Y, out ly);
            if (r == null) { base.OnMouseDown(e); return; }
            if (e.Button == MouseButtons.Left)
            {
                if (r.Kind == Kind.Older)
                {
                    if (OlderRequested != null) OlderRequested(this, EventArgs.Empty);
                }
                else if (r.Kind == Kind.Pending)
                {
                    Hit ph = HitAt(r, new Point(e.X, ly));
                    if (ph != null)
                    {
                        if (ph.Action == "pendingcancel" && PendingCancelRequested != null) PendingCancelRequested(r.Pending);
                        else if (ph.Action == "pendingretry" && PendingRetryRequested != null) PendingRetryRequested(r.Pending);
                        else if (ph.Action == "pendingremove") PendingForget(r.Pending);
                    }
                }
                else if (r.Kind == Kind.Message)
                {
                    Hit h = HitAt(r, new Point(e.X, ly));
                    if (h != null)
                    {
                        if (h.Action == "react" && ReactRequested != null) ReactRequested(r.Msg, h.Emoji);
                        else if (h.Action == "save" && SaveRequested != null) SaveRequested(r.Msg, h.Att);
                        else if (h.Action == "image" && OpenRequested != null) OpenRequested(r.Msg, h.Att);
                        else if (h.Action == "link" || h.Action == "preview") OpenUrl(h.Url);
                    }
                }
            }
            else if (e.Button == MouseButtons.Right && r.Kind == Kind.Message)
            {
                ShowMenu(r, e.Location);
            }
            base.OnMouseDown(e);
        }

        private void ShowMenu(Row r, Point at)
        {
            Msg m = r.Msg;
            ContextMenu menu = new ContextMenu();
            if (!m.Deleted)
            {
                menu.MenuItems.Add(new MenuItem("Reply", new EventHandler(delegate { if (ReplyRequested != null) ReplyRequested(m); })));
                MenuItem react = new MenuItem("React");
                foreach (string em in QuickReactions)
                {
                    string emoji = em;
                    react.MenuItems.Add(new MenuItem(emoji, new EventHandler(delegate { if (ReactRequested != null) ReactRequested(m, emoji); })));
                }
                menu.MenuItems.Add(react);
                if (r.ShownText.Length > 0 && !m.Locked && !m.Failed)
                {
                    menu.MenuItems.Add(new MenuItem("Copy text", new EventHandler(delegate
                    {
                        try { Clipboard.SetText(m.Text); } catch (Exception) { }
                    })));
                    if (ForwardRequested != null)
                    {
                        menu.MenuItems.Add(new MenuItem("Forward...", new EventHandler(delegate { ForwardRequested(m); })));
                    }
                    foreach (Hit h in r.Hits)
                    {
                        if (h.Action != "link") continue;
                        string url = h.Url;
                        string label = url.Length > 40 ? url.Substring(0, 40) + "..." : url;
                        menu.MenuItems.Add(new MenuItem("Open " + label, new EventHandler(delegate { OpenUrl(url); })));
                        break;
                    }
                }
                foreach (Attachment a in m.Attachments)
                {
                    Attachment att = a;
                    menu.MenuItems.Add(new MenuItem("Save " + a.Filename + "...", new EventHandler(delegate { if (SaveRequested != null) SaveRequested(m, att); })));
                }
                if (r.Mine)
                {
                    menu.MenuItems.Add(new MenuItem("-"));
                    if (m.Attachments.Count == 0)
                    {
                        menu.MenuItems.Add(new MenuItem("Edit", new EventHandler(delegate { if (EditRequested != null) EditRequested(m); })));
                    }
                    menu.MenuItems.Add(new MenuItem("Delete", new EventHandler(delegate { if (DeleteRequested != null) DeleteRequested(m); })));
                }
            }
            if (menu.MenuItems.Count > 0) menu.Show(this, at);
        }
    }
}
