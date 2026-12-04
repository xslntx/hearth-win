using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Model;

namespace Hearth.UI
{
    public delegate void OpenMessageHandler(string roomId, string messageId);

    /// <summary>Common look for the small dialogs.</summary>
    public class LunaDialog : LunaForm
    {
        public LunaDialog(string title, int w, int h)
        {
            Text = title;
            Icon = Luna.WindowIcon;
            Font = Luna.Ui;
            BackColor = Luna.Panel;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(w, h);
        }

        public static Label Lbl(string text, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.SetBounds(x, y, w, h);
            return l;
        }

        public static GlossButton Btn(string text, int x, int y, int w, int h)
        {
            GlossButton b = new GlossButton();
            b.Text = text;
            b.SetBounds(x, y, w, h);
            return b;
        }
    }

    /// <summary>
    /// Search across conversations (by name) and messages, using the web client's search endpoint.
    /// The server can only search text it can read, so encrypted rooms are covered by the find
    /// bar inside a conversation (Ctrl+F), which searches the decrypted messages on screen.
    /// </summary>
    public sealed class SearchForm : LunaForm
    {
        private readonly Session session;
        private readonly LunaTextBox query = new LunaTextBox();
        private readonly ListView results = new ListView();
        private readonly Label status = new Label();
        private readonly GlossButton go = new GlossButton();
        private readonly List<string[]> targets = new List<string[]>(); // roomId, messageId

        public event OpenMessageHandler OpenRequested;

        public SearchForm(Session session)
        {
            this.session = session;
            Text = "Search Hearth";
            Icon = Luna.WindowIcon;
            Font = Luna.Ui;
            BackColor = Luna.Panel;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(480, 320);
            ClientSize = new Size(620, 440);

            Label l = LunaDialog.Lbl("Search conversations and messages", 10, 10, 400, 16);
            query.SetBounds(10, 30, 520, 21);
            query.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            go.Text = "Search";
            go.SetBounds(538, 28, 72, 24);
            go.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            go.Click += new EventHandler(delegate { Run(); });
            query.KeyDown += new KeyEventHandler(delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { Run(); e.SuppressKeyPress = true; } });

            results.SetBounds(10, 62, 600, 340);
            results.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            results.View = View.Details;
            results.FullRowSelect = true;
            results.HideSelection = false;
            results.Columns.Add("Conversation", 130);
            results.Columns.Add("From", 90);
            results.Columns.Add("Message", 290);
            results.Columns.Add("When", 80);
            results.DoubleClick += new EventHandler(delegate { OpenSelected(); });
            results.KeyDown += new KeyEventHandler(delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) OpenSelected(); });

            status.SetBounds(10, 408, 600, 28);
            status.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            status.ForeColor = Luna.Meta;
            status.Text = "Double-click a result to open it. The server searches unencrypted rooms; use Ctrl+F inside an encrypted conversation.";

            Controls.AddRange(new Control[] { l, query, go, results, status });
            AcceptButton = go;
            Dpi.Apply(this);
            ColumnsFit();
            Resize += new EventHandler(delegate { ColumnsFit(); });
        }

        private void ColumnsFit()
        {
            int w = results.ClientSize.Width;
            if (w <= 0 || results.Columns.Count < 4) return;
            results.Columns[0].Width = w * 22 / 100;
            results.Columns[1].Width = w * 15 / 100;
            results.Columns[3].Width = w * 14 / 100;
            results.Columns[2].Width = w - results.Columns[0].Width - results.Columns[1].Width - results.Columns[3].Width - SystemInformation.VerticalScrollBarWidth - 4;
        }

        private static string When(long ms)
        {
            DateTime d = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime();
            return d.Date == DateTime.Now.Date ? d.ToString("h:mm tt") : d.ToString("d MMM yyyy");
        }

        private void Run()
        {
            string q = query.Text.Trim();
            if (q.Length < 2) { status.Text = "Type at least two characters."; return; }
            status.Text = "Searching...";
            go.Enabled = false;
            Async.Run(this, delegate
            {
                // conversations first (their names are known locally), then messages from the server
                List<string[]> rows = new List<string[]>();
                UserInfo me = session.Me;
                foreach (RoomInfo r in session.Rooms())
                {
                    string title = r.Title(me.Id);
                    if (title.ToLowerInvariant().IndexOf(q.ToLowerInvariant()) >= 0)
                        rows.Add(new string[] { title, "", "(conversation)", "", r.Id, "" });
                }
                foreach (Api.SearchHit h in session.Api.SearchHits(q))
                {
                    UserInfo u = session.User(h.Message.UserId);
                    RoomInfo room = session.Room(h.RoomId);
                    string title = room != null ? room.Title(me.Id) : (h.RoomName.Length > 0 ? h.RoomName : "Conversation");
                    string body = h.Message.Body.Replace("\r", " ").Replace("\n", " ");
                    rows.Add(new string[] { title, u != null ? u.Name : "", body, When(h.Message.CreatedAt), h.RoomId, h.Message.Id });
                }
                return rows;
            }, delegate(object o, Exception ex)
            {
                go.Enabled = true;
                if (ex != null) { status.Text = "Search failed: " + ex.Message; return; }
                List<string[]> rows = (List<string[]>)o;
                results.Items.Clear();
                targets.Clear();
                foreach (string[] r in rows)
                {
                    ListViewItem it = new ListViewItem(new string[] { r[0], r[1], r[2], r[3] });
                    results.Items.Add(it);
                    targets.Add(new string[] { r[4], r[5] });
                }
                status.Text = rows.Count == 0 ? "Nothing found." : rows.Count + " result" + (rows.Count == 1 ? "" : "s") + ". Double-click to open.";
            });
        }

        private void OpenSelected()
        {
            if (results.SelectedIndices.Count == 0) return;
            string[] t = targets[results.SelectedIndices[0]];
            if (OpenRequested != null) OpenRequested(t[0], t[1]);
        }

        public void FocusQuery()
        {
            query.Focus();
        }

        /// <summary>Fills in the box and searches (used by the screenshot tool).</summary>
        public void RunQuery(string text)
        {
            query.Text = text;
            Run();
        }
    }

    /// <summary>Group details: rename, topic, the members, encryption, leave.</summary>
    public sealed class GroupForm : LunaDialog
    {
        private readonly Session session;
        private readonly string roomId;
        private readonly LunaTextBox name = new LunaTextBox();
        private readonly LunaTextBox topic = new LunaTextBox();
        private readonly LunaCheckBox encrypted = new LunaCheckBox();
        private readonly ListView members = new ListView();
        private readonly ComboBox muteBox = new ComboBox();
        private readonly ComboBox notifyBox = new ComboBox();
        private readonly Label status = new Label();
        private RoomInfo room;
        private int muteAtOpen;
        private int notifyAtOpen;

        public GroupForm(Session session, string roomId) : base("Group details", 400, 520)
        {
            this.session = session;
            this.roomId = roomId;
            room = session.Room(roomId);
            Controls.Add(Lbl("Name", 12, 12, 200, 14));
            name.SetBounds(12, 28, 376, 21); name.MaxLength = 80; name.Text = room != null ? room.Name : "";
            Controls.Add(name);
            Controls.Add(Lbl("Topic", 12, 58, 200, 14));
            topic.SetBounds(12, 74, 376, 21); topic.MaxLength = 200; topic.Text = room != null ? room.Topic : "";
            Controls.Add(topic);
            encrypted.Text = "End-to-end encrypted";
            encrypted.SetBounds(12, 104, 376, 20);
            encrypted.Checked = room != null && room.Encrypted;
            Controls.Add(encrypted);
            Controls.Add(Lbl("Members - right-click one to remove or hand over the group", 12, 132, 376, 14));
            members.SetBounds(12, 148, 376, 190);
            members.View = View.Details;
            members.FullRowSelect = true;
            members.HideSelection = false;
            members.Columns.Add("Name", 210);
            members.Columns.Add("Status", 130);
            ImageList statusImages = new ImageList();
            statusImages.ColorDepth = ColorDepth.Depth32Bit;
            statusImages.ImageSize = new Size(Dpi.S(14), Dpi.S(14));
            foreach (string stn in new string[] { "online", "away", "busy", "offline" }) statusImages.Images.Add(stn, StatusIcons.Make(stn, Dpi.S(14)));
            members.SmallImageList = statusImages;
            Controls.Add(members);

            ContextMenuStrip memberMenu = new ContextMenuStrip();
            ToolStripMenuItem removeItem = new ToolStripMenuItem("Remove from group");
            ToolStripMenuItem ownerItem = new ToolStripMenuItem("Make owner");
            memberMenu.Items.Add(removeItem);
            memberMenu.Items.Add(ownerItem);
            members.ContextMenuStrip = memberMenu;
            memberMenu.Opening += delegate
            {
                bool ok = CanManage() && OneOtherSelected();
                removeItem.Enabled = ok;
                ownerItem.Enabled = ok;
            };
            removeItem.Click += delegate { RemoveSelected(); };
            ownerItem.Click += delegate { MakeOwnerSelected(); };

            Controls.Add(Lbl("Mute this chat", 12, 346, 180, 14));
            muteBox.SetBounds(12, 362, 190, 21);
            muteBox.DropDownStyle = ComboBoxStyle.DropDownList;
            muteBox.Items.Add("Off");
            muteBox.Items.Add("1 hour");
            muteBox.Items.Add("8 hours");
            muteBox.Items.Add("1 week");
            muteBox.Items.Add("Until I turn it off");
            muteAtOpen = MuteIndexOf(room);
            muteBox.SelectedIndex = muteAtOpen;
            Controls.Add(muteBox);

            Controls.Add(Lbl("Notify me", 222, 346, 160, 14));
            notifyBox.SetBounds(222, 362, 166, 21);
            notifyBox.DropDownStyle = ComboBoxStyle.DropDownList;
            notifyBox.Items.Add("Every message");
            notifyBox.Items.Add("Mentions only");
            notifyBox.Items.Add("Nothing");
            notifyAtOpen = NotifyIndexOf(room);
            notifyBox.SelectedIndex = notifyAtOpen;
            Controls.Add(notifyBox);

            status.SetBounds(12, 390, 376, 24);
            status.ForeColor = Luna.Meta;
            Controls.Add(status);
            RebuildMembers();
            GlossButton save = Btn("Save", 12, 482, 80, 26);
            save.Click += new EventHandler(delegate { Save(); });
            GlossButton leave = Btn("Leave group", 98, 482, 90, 26);
            leave.Click += new EventHandler(delegate { Leave(); });
            GlossButton close = Btn("Close", 308, 482, 80, 26);
            close.DialogResult = DialogResult.Cancel;
            Controls.AddRange(new Control[] { save, leave, close });
            CancelButton = close;
            Dpi.Apply(this);
        }

        private void RebuildMembers()
        {
            members.BeginUpdate();
            members.Items.Clear();
            if (room != null)
            {
                foreach (UserInfo m in room.Members)
                {
                    UserInfo u = session.User(m.Id) != null ? session.User(m.Id) : m;
                    string label = u.Name + (session.Me != null && u.Id == session.Me.Id ? " (you)" : "");
                    if (room.CreatedBy == u.Id) label += " - made this group";
                    ListViewItem row = new ListViewItem(new string[] { label, Luna.StatusLabel(u.Status) });
                    row.ImageKey = u.Status == "online" || u.Status == "away" || u.Status == "busy" ? u.Status : "offline";
                    row.Tag = u.Id;
                    members.Items.Add(row);
                }
            }
            members.EndUpdate();
        }

        private bool CanManage()
        {
            if (room == null || session.Me == null) return false;
            return room.CreatedBy.Length == 0 || room.CreatedBy == session.Me.Id;
        }

        private bool OneOtherSelected()
        {
            if (members.SelectedItems.Count != 1) return false;
            string id = members.SelectedItems[0].Tag as string;
            return id != null && session.Me != null && id != session.Me.Id;
        }

        private void RemoveSelected()
        {
            string id = members.SelectedItems[0].Tag as string;
            if (id == null) return;
            if (LunaMessageBox.Show(this, "Remove this person from the group?", "Hearth", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            status.Text = "Removing...";
            Async.Run(this, delegate { session.RemoveMember(roomId, id); return null; }, delegate(object o, Exception ex) { AfterChange(ex, "Removed."); });
        }

        private void MakeOwnerSelected()
        {
            string id = members.SelectedItems[0].Tag as string;
            if (id == null) return;
            if (LunaMessageBox.Show(this, "Hand this group to them? They will be able to remove people from then on, and you will not.", "Hearth", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            status.Text = "Handing over...";
            Async.Run(this, delegate { session.SetOwner(roomId, id); return null; }, delegate(object o, Exception ex) { AfterChange(ex, "They are the owner now."); });
        }

        private void AfterChange(Exception ex, string okText)
        {
            status.ForeColor = ex != null ? Luna.Busy : Luna.Meta;
            if (ex != null) { status.Text = ex.Message; return; }
            room = session.Room(roomId);
            RebuildMembers();
            status.Text = okText;
        }

        private static long UntilFor(int index)
        {
            long now = RoomInfo.NowMs();
            if (index == 1) return now + 60L * 60L * 1000L;
            if (index == 2) return now + 8L * 60L * 60L * 1000L;
            if (index == 3) return now + 7L * 24L * 60L * 60L * 1000L;
            if (index == 4) return -1;
            return 0;
        }

        private static int MuteIndexOf(RoomInfo r)
        {
            if (r == null || r.MutedUntil == 0) return 0;
            if (r.MutedUntil == -1) return 4;
            long left = r.MutedUntil - RoomInfo.NowMs();
            if (left <= 2L * 60L * 60L * 1000L) return 1;
            if (left <= 12L * 60L * 60L * 1000L) return 2;
            return 3;
        }

        private static string NotifyFor(int index)
        {
            if (index == 1) return "mentions";
            if (index == 2) return "none";
            return "all";
        }

        private static int NotifyIndexOf(RoomInfo r)
        {
            if (r == null) return 0;
            if (r.NotifyLevel == "mentions") return 1;
            if (r.NotifyLevel == "none") return 2;
            return 0;
        }

        private void Save()
        {
            RoomInfo r = session.Room(roomId);
            if (r == null) return;
            string n = name.Text.Trim(), t = topic.Text.Trim();
            bool enc = encrypted.Checked;
            int mi = muteBox.SelectedIndex;
            int ni = notifyBox.SelectedIndex;
            status.Text = "Saving...";
            Async.Run(this, delegate
            {
                if (n.Length > 0 && (n != r.Name || t != r.Topic)) session.ChangeRoom(roomId, n, t);
                if (enc != r.Encrypted) session.SetRoomEncrypted(roomId, enc);
                if (mi != muteAtOpen) session.SetMuted(roomId, UntilFor(mi));
                if (ni != notifyAtOpen) session.SetNotifyLevel(roomId, NotifyFor(ni));
                return null;
            }, delegate(object o, Exception ex)
            {
                status.ForeColor = ex != null ? Luna.Busy : Luna.Meta;
                status.Text = ex != null ? ex.Message : "Saved.";
                if (ex == null)
                {
                    room = session.Room(roomId);
                    muteAtOpen = MuteIndexOf(room);
                    notifyAtOpen = NotifyIndexOf(room);
                }
            });
        }

        private void Leave()
        {
            if (LunaMessageBox.Show(this, "Leave this group? You will stop receiving its messages.", "Hearth", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Async.Run(this, delegate { session.Api.LeaveRoom(roomId); return null; }, delegate(object o, Exception ex)
            {
                if (ex != null) { status.ForeColor = Luna.Busy; status.Text = ex.Message; }
                else Close();
            });
        }
    }

    /// <summary>Pick a conversation to forward a message to.</summary>
    public sealed class ForwardForm : LunaDialog
    {
        private readonly ListBox list = new ListBox();
        private readonly List<string> ids = new List<string>();
        public string TargetRoomId = "";

        public ForwardForm(Session session, string currentRoom) : base("Forward message", 320, 340)
        {
            Controls.Add(Lbl("Forward to", 12, 10, 280, 14));
            list.SetBounds(12, 28, 296, 260);
            UserInfo me = session.Me;
            foreach (RoomInfo r in session.Rooms())
            {
                if (r.Id == currentRoom) continue;
                list.Items.Add(r.Title(me.Id) + (r.Encrypted ? "  (encrypted)" : ""));
                ids.Add(r.Id);
            }
            list.DoubleClick += new EventHandler(delegate { Pick(); });
            Controls.Add(list);
            GlossButton ok = Btn("Forward", 152, 300, 76, 26);
            ok.Click += new EventHandler(delegate { Pick(); });
            GlossButton cancel = Btn("Cancel", 234, 300, 74, 26);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.AddRange(new Control[] { ok, cancel });
            CancelButton = cancel;
            Dpi.Apply(this);
        }

        private void Pick()
        {
            if (list.SelectedIndex < 0) return;
            TargetRoomId = ids[list.SelectedIndex];
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>Invitations: create a link, copy it, see who used which, delete unused ones.</summary>
    public sealed class InviteForm : LunaDialog
    {
        private readonly Session session;
        private readonly ListView list = new ListView();
        private readonly LunaTextBox link = new LunaTextBox();
        private readonly Label status = new Label();
        private List<Api.InviteInfo> invites = new List<Api.InviteInfo>();

        public InviteForm(Session session) : base("Invite a friend", 460, 380)
        {
            this.session = session;
            Controls.Add(Lbl("Create an invitation link and send it to the person you want to add. Each link works once.", 12, 10, 436, 30));
            list.SetBounds(12, 44, 436, 170);
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.Columns.Add("Code", 170);
            list.Columns.Add("Created", 110);
            list.Columns.Add("Used by", 140);
            list.SelectedIndexChanged += new EventHandler(delegate { ShowSelected(); });
            Controls.Add(list);
            link.SetBounds(12, 224, 436, 21);
            link.ReadOnly = true;
            Controls.Add(link);
            GlossButton create = Btn("Create link", 12, 254, 96, 26);
            create.Click += new EventHandler(delegate { Create(); });
            GlossButton copy = Btn("Copy link", 114, 254, 90, 26);
            copy.Click += new EventHandler(delegate { Copy(); });
            GlossButton del = Btn("Delete", 210, 254, 80, 26);
            del.Click += new EventHandler(delegate { Delete(); });
            GlossButton close = Btn("Close", 368, 340, 80, 26);
            close.DialogResult = DialogResult.Cancel;
            status.SetBounds(12, 290, 436, 40);
            status.ForeColor = Luna.Meta;
            Controls.AddRange(new Control[] { create, copy, del, close, status });
            CancelButton = close;
            Dpi.Apply(this);
            Reload();
        }

        private static string When(long ms)
        {
            if (ms == 0) return "";
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime().ToString("d MMM yyyy");
        }

        private void Reload()
        {
            Async.Run(this, delegate { return session.Api.Invites(); }, delegate(object o, Exception ex)
            {
                if (ex != null) { status.ForeColor = Luna.Busy; status.Text = ex.Message; return; }
                invites = (List<Api.InviteInfo>)o;
                list.Items.Clear();
                foreach (Api.InviteInfo i in invites)
                    list.Items.Add(new ListViewItem(new string[] { i.Code, When(i.CreatedAt), i.UsedAt != 0 ? (i.UsedBy.Length > 0 ? i.UsedBy : "used") : "not used yet" }));
            });
        }

        private void ShowSelected()
        {
            if (list.SelectedIndices.Count == 0) return;
            link.Text = session.Api.InviteLink(invites[list.SelectedIndices[0]].Code);
        }

        private void Create()
        {
            Async.Run(this, delegate { return session.Api.CreateInvite(); }, delegate(object o, Exception ex)
            {
                if (ex != null) { status.ForeColor = Luna.Busy; status.Text = ex.Message; return; }
                string url = session.Api.InviteLink((string)o);
                link.Text = url;
                bool copied = false;
                try { Clipboard.SetText(url); copied = true; } catch (Exception) { }
                status.ForeColor = Luna.Meta;
                status.Text = copied ? "Invitation link created and copied to the clipboard." : "Invitation link created. Copy it from the box above.";
                Reload();
            });
        }

        private void Copy()
        {
            if (link.Text.Length == 0) return;
            try { Clipboard.SetText(link.Text); status.ForeColor = Luna.Meta; status.Text = "Copied."; } catch (Exception) { status.Text = "The clipboard is busy; try again."; }
        }

        private void Delete()
        {
            if (list.SelectedIndices.Count == 0) return;
            string code = invites[list.SelectedIndices[0]].Code;
            Async.Run(this, delegate { session.Api.DeleteInvite(code); return null; }, delegate(object o, Exception ex)
            {
                if (ex != null) { status.ForeColor = Luna.Busy; status.Text = ex.Message; return; }
                link.Text = "";
                Reload();
            });
        }
    }

    /// <summary>
    /// The certificate pin dialog. Windows could not verify the server's certificate chain, so the
    /// user is asked, in plain words, whether to trust this one certificate. The Trust button stays
    /// disabled until the fingerprint has been confirmed, and Cancel is the default.
    /// </summary>
    public sealed class PinForm : LunaDialog
    {
        private readonly LunaCheckBox confirm = new LunaCheckBox();
        private readonly GlossButton trust;

        public PinForm(string host, string fingerprint, string reason) : base("This server's certificate can't be verified", 480, 360)
        {
            string shown = "";
            for (int i = 0; i < fingerprint.Length; i += 2) shown += (i > 0 ? ":" : "") + fingerprint.Substring(i, Math.Min(2, fingerprint.Length - i));
            Label head = Lbl("Windows could not check the certificate of " + host + ".", 12, 12, 456, 18);
            head.Font = Luna.UiBold;
            Controls.Add(head);
            Controls.Add(Lbl("Normally Hearth only connects to a server whose certificate chains to a root that Windows trusts. " +
                "That check failed (" + Short(reason) + "). This is expected on very old Windows versions, which cannot verify modern certificates, " +
                "and it can also mean someone is intercepting the connection.", 12, 36, 456, 62));
            Controls.Add(Lbl("Certificate fingerprint (SHA-256):", 12, 104, 456, 14));
            LunaTextBox fp = new LunaTextBox();
            fp.SetBounds(12, 120, 456, 56);
            fp.Multiline = true;
            fp.ReadOnly = true;
            fp.Text = shown;
            fp.Font = Luna.Make("Consolas", 8.5f, FontStyle.Regular);
            Controls.Add(fp);
            Controls.Add(Lbl("To be sure, ask the person who runs the server to read you the fingerprint, or compare it with the one shown in their browser's certificate details.", 12, 184, 456, 44));
            confirm.Text = "I have compared this fingerprint with the server's owner";
            confirm.SetBounds(12, 232, 456, 20);
            confirm.CheckedChanged += new EventHandler(delegate { trust.Enabled = confirm.Checked; });
            Controls.Add(confirm);
            Controls.Add(Lbl("If you trust it, Hearth remembers this exact certificate for " + host + ". If the server's certificate ever changes you will be asked again.", 12, 258, 456, 40));
            trust = Btn("Trust this certificate", 218, 316, 150, 28);
            trust.Enabled = false;
            trust.DialogResult = DialogResult.Yes;
            GlossButton cancel = Btn("Don't connect", 374, 316, 94, 28);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.AddRange(new Control[] { trust, cancel });
            CancelButton = cancel;
            AcceptButton = cancel;
            Dpi.Apply(this);
        }

        private static string Short(string r)
        {
            if (r.Length > 140) r = r.Substring(0, 140) + "...";
            return r;
        }
    }
}
