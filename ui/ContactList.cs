using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Model;

namespace Hearth.UI
{
    public delegate void ContactHandler(RoomInfo room, UserInfo user);

    /// <summary>
    /// The Messenger buddy list: Favorites (people you talk to), Groups, then Available and
    /// Offline contacts, owner-drawn with framed display pictures, presence dots and unread
    /// badges. All sizes scale with the display.
    /// </summary>
    public sealed class ContactList : Control
    {
        private enum ItemKind { Section, Room, User }

        private sealed class Item
        {
            public ItemKind Kind;
            public string Label = "";
            public int Count;
            public string Key = "";
            public RoomInfo Room;
            public UserInfo User;
            public int Top;
            public int Height;
        }

        public Session Session;
        public string Filter = "";
        public event ContactHandler Open;
        public event ContactHandler ContextRequested;

        private readonly LunaScrollBar bar = new LunaScrollBar();
        private readonly List<Item> items = new List<Item>();
        private readonly Dictionary<string, bool> collapsed = new Dictionary<string, bool>();
        private int total;
        private int scrollY;
        private int hover = -1;
        private int selected = -1;

        private static int S(int v) { return Dpi.S(v); }

        public ContactList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Luna.Bg;
            TabStop = true;
            bar.Dock = DockStyle.Right;
            bar.Scroll += new ScrollEventHandler(delegate(object s, ScrollEventArgs e) { scrollY = e.NewValue; Invalidate(); });
            Controls.Add(bar);
            Pictures.Loaded += new EventHandler(OnPictureLoaded);
        }

        private void OnPictureLoaded(object s, EventArgs e) { if (!IsDisposed) Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            // Pictures.Loaded is static: a handler left on it keeps this list, its window and the whole session alive after sign-out.
            if (disposing) Pictures.Loaded -= new EventHandler(OnPictureLoaded);
            base.Dispose(disposing);
        }

        public void Rebuild()
        {
            items.Clear();
            if (Session == null || Session.Me == null) { Invalidate(); return; }
            UserInfo me = Session.Me;
            string q = Filter.Trim().ToLowerInvariant();
            List<RoomInfo> rooms = Session.Rooms();
            List<RoomInfo> dms = new List<RoomInfo>();
            List<RoomInfo> groups = new List<RoomInfo>();
            Dictionary<string, bool> dmPeers = new Dictionary<string, bool>();
            foreach (RoomInfo r in rooms)
            {
                if (r.Kind == "dm")
                {
                    UserInfo o = r.Other(me.Id);
                    if (o != null) dmPeers[o.Id] = true;
                }
                if (q.Length > 0 && r.Title(me.Id).ToLowerInvariant().IndexOf(q) < 0) continue;
                if (r.Kind == "dm") dms.Add(r); else groups.Add(r);
            }
            List<UserInfo> available = new List<UserInfo>();
            List<UserInfo> offline = new List<UserInfo>();
            foreach (UserInfo u in Session.Users())
            {
                if (u.Id == me.Id || dmPeers.ContainsKey(u.Id)) continue;
                if (q.Length > 0 && u.Name.ToLowerInvariant().IndexOf(q) < 0) continue;
                if (u.Status == "online" || u.Status == "away" || u.Status == "busy") available.Add(u); else offline.Add(u);
            }
            available.Sort(delegate(UserInfo a, UserInfo b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
            offline.Sort(delegate(UserInfo a, UserInfo b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });

            AddSection("fav", "Favorites", dms.Count);
            if (!IsCollapsed("fav")) foreach (RoomInfo r in dms) AddRoom(r);
            if (groups.Count > 0)
            {
                AddSection("groups", "Groups", groups.Count);
                if (!IsCollapsed("groups")) foreach (RoomInfo r in groups) AddRoom(r);
            }
            AddSection("avail", "Available", available.Count);
            if (!IsCollapsed("avail")) foreach (UserInfo u in available) AddUser(u);
            if (offline.Count > 0)
            {
                AddSection("off", "Offline", offline.Count);
                if (!IsCollapsed("off")) foreach (UserInfo u in offline) AddUser(u);
            }
            Layout2();
        }

        private bool IsCollapsed(string key)
        {
            bool c;
            return collapsed.TryGetValue(key, out c) && c;
        }

        private void AddSection(string key, string label, int count)
        {
            Item i = new Item();
            i.Kind = ItemKind.Section; i.Key = key; i.Label = label; i.Count = count; i.Height = S(22);
            items.Add(i);
        }

        private void AddRoom(RoomInfo r)
        {
            Item i = new Item();
            i.Kind = ItemKind.Room; i.Room = r; i.Height = S(44);
            items.Add(i);
        }

        private void AddUser(UserInfo u)
        {
            Item i = new Item();
            i.Kind = ItemKind.User; i.User = u; i.Height = S(38);
            items.Add(i);
        }

        private int ViewW
        {
            get { return Math.Max(50, ClientSize.Width - bar.Width); }
        }

        private void Layout2()
        {
            int y = S(2);
            foreach (Item i in items)
            {
                i.Top = y;
                y += i.Height;
            }
            total = y + S(4);
            int vh = Math.Max(1, ClientSize.Height);
            scrollY = Math.Max(0, Math.Min(scrollY, Math.Max(0, total - vh)));
            bar.Minimum = 0;
            bar.LargeChange = vh;
            bar.SmallChange = S(20);
            bar.Maximum = Math.Max(total, vh) - 1;
            bar.Enabled = total > vh;
            bar.Value = Math.Min(scrollY, Math.Max(0, bar.Maximum - bar.LargeChange + 1));
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Layout2();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            scrollY = Math.Max(0, Math.Min(Math.Max(0, total - ClientSize.Height), scrollY - e.Delta / 120 * S(40)));
            if (bar.Enabled) bar.Value = Math.Min(scrollY, Math.Max(0, bar.Maximum - bar.LargeChange + 1));
            Invalidate();
            base.OnMouseWheel(e);
        }

        private int IndexAt(int y)
        {
            int ay = y + scrollY;
            for (int i = 0; i < items.Count; i++)
            {
                if (ay >= items[i].Top && ay < items[i].Top + items[i].Height) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = IndexAt(e.Y);
            if (i != hover) { hover = i; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int i = IndexAt(e.Y);
            if (i < 0) return;
            Item it = items[i];
            if (it.Kind == ItemKind.Section)
            {
                collapsed[it.Key] = !IsCollapsed(it.Key);
                Rebuild();
                return;
            }
            selected = i;
            Invalidate();
            if (e.Button == MouseButtons.Right && ContextRequested != null) ContextRequested(it.Room, it.User);
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int i = IndexAt(e.Y);
            if (i >= 0 && items[i].Kind != ItemKind.Section && e.Button == MouseButtons.Left && Open != null) Open(items[i].Room, items[i].User);
            base.OnMouseDoubleClick(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Enter || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
            {
                int step = e.KeyCode == Keys.Down ? 1 : -1;
                int i = selected;
                do { i += step; } while (i >= 0 && i < items.Count && items[i].Kind == ItemKind.Section);
                if (i >= 0 && i < items.Count) { selected = i; EnsureVisible(i); Invalidate(); }
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter && selected >= 0 && selected < items.Count && Open != null)
            {
                Item it = items[selected];
                if (it.Kind != ItemKind.Section) Open(it.Room, it.User);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        private void EnsureVisible(int i)
        {
            Item it = items[i];
            if (it.Top < scrollY) scrollY = it.Top;
            else if (it.Top + it.Height > scrollY + ClientSize.Height) scrollY = it.Top + it.Height - ClientSize.Height;
            if (bar.Enabled) bar.Value = Math.Min(scrollY, Math.Max(0, bar.Maximum - bar.LargeChange + 1));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Luna.Bg);
            if (Session == null) return;
            int w = ViewW;
            for (int idx = 0; idx < items.Count; idx++)
            {
                Item it = items[idx];
                int top = it.Top - scrollY;
                if (top + it.Height < 0 || top > ClientSize.Height) continue;
                Rectangle r = new Rectangle(0, top, w, it.Height);
                if (it.Kind == ItemKind.Section)
                {
                    string arrow = IsCollapsed(it.Key) ? "▸ " : "▾ ";
                    TextRenderer.DrawText(g, arrow + it.Label + " (" + it.Count + ")", Luna.UiBold, new Rectangle(S(8), top + S(4), w - S(8), S(16)), Luna.Section,
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    continue;
                }
                if (idx == selected || idx == hover)
                {
                    using (SolidBrush b = new SolidBrush(idx == selected ? Luna.Selected : Luna.Hover)) g.FillRectangle(b, r);
                    if (idx == selected)
                    {
                        using (Pen p = new Pen(Luna.BlueSoft)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                    }
                }
                if (it.Kind == ItemKind.Room) PaintRoom(g, it, r); else PaintUser(g, it, r);
            }
        }

        private void PaintRoom(Graphics g, Item it, Rectangle r)
        {
            RoomInfo room = it.Room;
            UserInfo me = Session.Me;
            UserInfo other = room.Kind == "dm" ? room.Other(me.Id) : null;
            if (other != null) other = Session.User(other.Id) ?? other;
            int fs = S(40);
            Rectangle av = new Rectangle(r.X + S(6), r.Y + (r.Height - fs) / 2, fs, fs);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (other != null)
            {
                Luna.DrawAvatar(g, av, other, Pictures.Avatar(Session, other), true, true);
            }
            else
            {
                Rectangle tile = new Rectangle(av.X + S(5), av.Y + S(4), S(30), S(30));
                using (SolidBrush w = new SolidBrush(Luna.M(226, 236, 248))) g.FillRectangle(w, tile);
                using (Pen p = new Pen(Luna.Border)) g.DrawRectangle(p, tile.X, tile.Y, tile.Width - 1, tile.Height - 1);
                if (room.Encrypted && Luna.EmojiFamily.Length > 0)
                {
                    RichBlock lb = RichBlock.Layout("🔒", Luna.Body, S(40), false);
                    lb.Draw(g, new Point(tile.X + (tile.Width - lb.Size.Width) / 2, tile.Y + (tile.Height - lb.Size.Height) / 2), Luna.Blue, Luna.Link);
                }
                else
                {
                    TextRenderer.DrawText(g, "#", Luna.Title, tile, Luna.Blue, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
            g.SmoothingMode = SmoothingMode.None;
            string name = room.Title(me.Id);
            if (other != null && other.Status != "online" && other.Status != "offline") name += " (" + Luna.StatusLabel(other.Status) + ")";
            int textLeft = av.Right + S(4);
            int textRight = r.Right - S(8);
            if (room.Unread > 0) textRight -= S(28);
            TextRenderer.DrawText(g, name, Luna.BodyBold, new Rectangle(textLeft, r.Y + S(6), textRight - textLeft, S(17)), Luna.NameBlue,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            string sub = "";
            List<UserInfo> typers = Session.Typers(room.Id);
            ActiveCall live = Session.CallIn(room.Id);
            if (live != null && (live.Participants.Count > 0 || live.Ringing)) sub = live.Ringing && live.Participants.Count <= 1 ? "Calling..." : "In a call (" + live.Participants.Count + ")";
            else if (typers.Count > 0) sub = "typing...";
            else if (room.LastMessage != null)
            {
                Msg m = room.LastMessage;
                string body = m.Deleted ? "message deleted" : (m.Text.Length > 0 ? m.Text : (m.Attachments.Count > 0 ? "sent " + m.Attachments[0].Filename : (m.Locked || m.Failed ? "encrypted message" : "")));
                body = body.Replace("\r", " ").Replace("\n", " ");
                sub = (m.UserId == me.Id ? "You: " : "") + body;
            }
            else if (other != null) sub = other.StatusMessage;
            if (sub.Length == 0 && other != null) sub = other.StatusMessage;
            DrawPreviewLine(g, sub, new Rectangle(textLeft, r.Y + S(23), textRight - textLeft, S(15)));
            if (room.Unread > 0)
            {
                string n = room.Unread > 99 ? "99+" : room.Unread.ToString();
                Rectangle br = new Rectangle(r.Right - S(32), r.Y + (r.Height - S(17)) / 2, S(24), S(17));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = Luna.RoundRect(br, S(8)))
                using (SolidBrush b = new SolidBrush(Luna.Badge)) g.FillPath(b, p);
                g.SmoothingMode = SmoothingMode.None;
                TextRenderer.DrawText(g, n, Luna.Small, br, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        /// <summary>One line of text with colour emoji, clipped to the rectangle.</summary>
        private void DrawPreviewLine(Graphics g, string s, Rectangle r)
        {
            if (s.Length == 0) return;
            if (s.Length > 80) s = s.Substring(0, 80);
            RichBlock b = RichBlock.Layout(s, Luna.Ui, 100000, false);
            if (b.Size.Width > r.Width)
            {
                // too long for the row: shorten with an ellipsis instead of a hard cut (surrogate pairs are kept whole)
                int lo = 0, hi = s.Length;
                RichBlock best = null;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    int cut = mid < s.Length && char.IsLowSurrogate(s[mid]) ? mid - 1 : mid;
                    RichBlock t = RichBlock.Layout(s.Substring(0, cut).TrimEnd() + "…", Luna.Ui, 100000, false);
                    if (t.Size.Width <= r.Width) { best = t; lo = mid; } else hi = mid - 1;
                }
                if (best != null) b = best;
            }
            Region old = g.Clip;
            g.SetClip(r, CombineMode.Intersect);
            b.Draw(g, new Point(r.X, r.Y), Luna.Meta, Luna.Meta);
            g.Clip = old;
        }

        private void PaintUser(Graphics g, Item it, Rectangle r)
        {
            UserInfo u = it.User;
            int fs = S(32);
            Rectangle av = new Rectangle(r.X + S(12), r.Y + (r.Height - fs) / 2, fs, fs);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Luna.DrawAvatar(g, av, u, Pictures.Avatar(Session, u), true, true);
            g.SmoothingMode = SmoothingMode.None;
            string name = u.Name;
            if (u.Status == "away" || u.Status == "busy") name += " (" + Luna.StatusLabel(u.Status) + ")";
            bool off = u.Status == "offline";
            int textLeft = av.Right + S(4);
            TextRenderer.DrawText(g, name, Luna.BodyBold, new Rectangle(textLeft, r.Y + S(3), r.Width - textLeft - S(6), S(16)), off ? Luna.Meta : Luna.NameBlue,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            if (u.StatusMessage.Length > 0) DrawPreviewLine(g, u.StatusMessage, new Rectangle(textLeft, r.Y + S(19), r.Width - textLeft - S(6), S(15)));
        }
    }
}
