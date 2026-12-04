using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Model;

namespace Hearth.UI
{
    /// <summary>The Contacts window: me, search, the buddy list, a footer.</summary>
    public sealed class ContactsForm : LunaForm
    {
        private readonly Session session;
        private readonly Settings settings;
        private readonly Panel mePanel = new BufferedPanel();
        private readonly Panel searchPanel = new BufferedPanel();
        private readonly LunaTextBox search = new LunaTextBox();
        private readonly Label searchHint = new Label();
        private readonly GlossButton newGroup = new GlossButton();
        private readonly ContactList list = new ContactList();
        private readonly Panel footer = new BufferedPanel();
        private readonly Panel whatsNew = new BufferedPanel();
        private readonly LunaTextBox pmEdit = new LunaTextBox();
        private Rectangle nameHit, pmHit;

        public event EventHandler SignOutRequested;
        public event EventHandler CheckUpdatesRequested;
        public event EventHandler ExitRequested;
        public event EventHandler OptionsRequested;
        public event ContactHandler OpenRequested;
        public event EventHandler NewGroupRequested;
        public event EventHandler SearchRequested;
        public event EventHandler InviteRequested;
        public event EventHandler ContactManagerRequested;
        private MenuItem manageContacts;
        public event ContactHandler CallRequested;

        private static int S(int v) { return Dpi.S(v); }

        public ContactsForm(Session session, Settings settings)
        {
            this.session = session;
            this.settings = settings;
            Text = "Hearth";
            Icon = Luna.WindowIcon;
            Font = Luna.Ui;
            BackColor = Luna.Panel;
            MinimumSize = new Size(230, 380);
            Size = new Size(300, 640);
            StartPosition = FormStartPosition.Manual;

            MainMenu menu = new MainMenu();
            MenuItem file = new MenuItem("&File");
            file.MenuItems.Add(new MenuItem("Sign &out", new EventHandler(delegate { if (SignOutRequested != null) SignOutRequested(this, EventArgs.Empty); })));
            file.MenuItems.Add(new MenuItem("-"));
            file.MenuItems.Add(new MenuItem("E&xit", new EventHandler(delegate { if (ExitRequested != null) ExitRequested(this, EventArgs.Empty); })));
            MenuItem contacts = new MenuItem("&Contacts");
            manageContacts = new MenuItem("&Add a contact...", new EventHandler(delegate { if (ContactManagerRequested != null) ContactManagerRequested(this, EventArgs.Empty); }));
            contacts.MenuItems.Add(manageContacts);
            contacts.MenuItems.Add(new MenuItem("&New group...", new EventHandler(delegate { if (NewGroupRequested != null) NewGroupRequested(this, EventArgs.Empty); })));
            contacts.MenuItems.Add(new MenuItem("&Search messages...", new EventHandler(delegate { if (SearchRequested != null) SearchRequested(this, EventArgs.Empty); }), Shortcut.CtrlShiftF));
            contacts.MenuItems.Add(new MenuItem("&Invite a friend...", new EventHandler(delegate { if (InviteRequested != null) InviteRequested(this, EventArgs.Empty); })));
            contacts.MenuItems.Add(new MenuItem("-"));
            contacts.MenuItems.Add(new MenuItem("&Refresh", new EventHandler(delegate { Refresh2(); })));
            MenuItem status = new MenuItem("&Status");
            AddStatusItems(status.MenuItems);
            MenuItem tools = new MenuItem("&Tools");
            tools.MenuItems.Add(new MenuItem("&Options...", new EventHandler(delegate { if (OptionsRequested != null) OptionsRequested(this, EventArgs.Empty); })));
            tools.MenuItems.Add(new MenuItem("Check for &updates...", new EventHandler(delegate { if (CheckUpdatesRequested != null) CheckUpdatesRequested(this, EventArgs.Empty); })));
            MenuItem help = new MenuItem("&Help");
            help.MenuItems.Add(new MenuItem("&About Hearth", new EventHandler(delegate
            {
                LunaMessageBox.Show(this, "Hearth for Windows " + Hearth.App.AppVersion.Current + "\nA native client for your Hearth server (" + session.Server + ").\n\nBuilt on the .NET Framework 2.0 base library.",
                    "About Hearth", MessageBoxButtons.OK, MessageBoxIcon.Information);
            })));
            menu.MenuItems.Add(file);
            menu.MenuItems.Add(contacts);
            menu.MenuItems.Add(status);
            menu.MenuItems.Add(tools);
            menu.MenuItems.Add(help);
            SetMainMenu(menu);

            mePanel.Dock = DockStyle.Top;
            mePanel.Height = 82;
            mePanel.Paint += new PaintEventHandler(PaintMe);
            mePanel.MouseDown += new MouseEventHandler(MeClick);
            mePanel.MouseMove += new MouseEventHandler(MeMove);

            pmEdit.Visible = false;
            pmEdit.BorderStyle = BorderStyle.FixedSingle;
            pmEdit.Font = Luna.Ui;
            pmEdit.KeyDown += new KeyEventHandler(PmKey);
            pmEdit.Leave += new EventHandler(delegate { pmEdit.Visible = false; });
            mePanel.Controls.Add(pmEdit);

            searchPanel.Dock = DockStyle.Top;
            searchPanel.Height = 32;
            searchPanel.BackColor = Luna.Panel;
            searchPanel.Paint += new PaintEventHandler(delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Luna.Border)) e.Graphics.DrawLine(p, 0, 0, searchPanel.Width, 0);
                using (Pen p = new Pen(Luna.Border)) e.Graphics.DrawLine(p, 0, searchPanel.Height - 1, searchPanel.Width, searchPanel.Height - 1);
            });
            search.Location = new Point(6, 6);
            search.Width = 190;
            search.TextChanged += new EventHandler(delegate
            {
                list.Filter = search.Text;
                searchHint.Visible = search.Text.Length == 0;
                list.Rebuild();
            });
            searchHint.Text = "Search contacts...";
            searchHint.ForeColor = Luna.T(150, 165, 182);
            searchHint.BackColor = Luna.Bg;
            searchHint.AutoSize = false;
            searchHint.Size = new Size(150, 14);
            searchHint.Location = new Point(10, 9);
            searchHint.Click += new EventHandler(delegate { search.Focus(); });
            newGroup.Text = "New group";
            newGroup.Size = new Size(72, 22);
            newGroup.Location = new Point(220, 5);
            newGroup.Click += new EventHandler(delegate { if (NewGroupRequested != null) NewGroupRequested(this, EventArgs.Empty); });
            searchPanel.Controls.Add(searchHint);
            searchPanel.Controls.Add(search);
            searchPanel.Controls.Add(newGroup);
            searchHint.BringToFront();

            list.Dock = DockStyle.Fill;
            list.Session = session;
            list.Open += new ContactHandler(OnOpen);
            list.ContextRequested += new ContactHandler(OnContext);

            footer.Dock = DockStyle.Bottom;
            footer.Height = 24;
            footer.Paint += new PaintEventHandler(PaintFooter);

            whatsNew.Dock = DockStyle.Bottom;
            whatsNew.Height = 22;
            whatsNew.Paint += new PaintEventHandler(PaintWhatsNew);

            Controls.Add(list);
            Controls.Add(searchPanel);
            Controls.Add(mePanel);
            Controls.Add(whatsNew);
            Controls.Add(footer);
            list.BringToFront();

            Dpi.Apply(this);
            Location = new Point(Math.Max(0, Screen.PrimaryScreen.WorkingArea.Right - Width - S(40)), S(60));

            session.Changed += new SessionHandler(OnSession);
            // The search row lays itself out from its own size: the form's Resize arrives before docking has resized the row, so the button was
            // placed from the width the row had one step earlier (cut off when the window shrank, short of the edge when it grew).
            searchPanel.Resize += new EventHandler(delegate { LayoutSearch(); searchPanel.Invalidate(); });
            Resize += new EventHandler(delegate { LayoutSearch(); });
            LayoutSearch();
            ApplySavedBounds();
            list.Rebuild();
        }

        private void LayoutSearch()
        {
            newGroup.Location = new Point(searchPanel.Width - newGroup.Width - S(6), (searchPanel.Height - newGroup.Height) / 2);
            search.Width = Math.Max(S(60), newGroup.Left - S(10) - search.Left);
            search.Top = (searchPanel.Height - search.Height) / 2;
            searchHint.Location = new Point(search.Left + S(4), search.Top + (search.Height - searchHint.Height) / 2);
            searchHint.Width = search.Width - S(8);
        }

        private void AddStatusItems(Menu.MenuItemCollection items)
        {
            string[] ids = new string[] { "online", "away", "busy", "invisible" };
            foreach (string id in ids)
            {
                string sid = id;
                items.Add(StatusIcons.MenuItem(id, new EventHandler(delegate { SetStatus(sid); })));
            }
        }

        private void SetStatus(string status)
        {
            Async.Run(this, delegate { session.SetPresence(status, null); return null; }, null);
        }

        private void ApplySavedBounds()
        {
            bool max;
            Rectangle r = settings.LoadBounds("contacts", out max);
            if (!r.IsEmpty) Bounds = r;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            settings.SaveBounds("contacts", WindowState == FormWindowState.Normal ? Bounds : base.RestoreBounds, false);
            settings.Save();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            session.Changed -= new SessionHandler(OnSession);
            base.OnFormClosed(e);
        }

        public void Refresh2()
        {
            Async.Run(this, delegate { session.Load(); return null; }, null);
        }

        private void OnSession(SessionEvent e)
        {
            if (IsDisposed) return;
            switch (e.Kind)
            {
                case SessionEventKind.Rooms:
                case SessionEventKind.Presence:
                case SessionEventKind.Typing:
                case SessionEventKind.Message:
                case SessionEventKind.RoomRemoved:
                case SessionEventKind.CallActive:
                case SessionEventKind.CallEnd:
                    list.Rebuild();
                    break;
                case SessionEventKind.Connection:
                    footer.Invalidate();
                    break;
                case SessionEventKind.Contacts:
                    {
                        int waiting = session.IncomingRequests().Count;
                        manageContacts.Text = waiting > 0 ? "&Contacts (" + waiting + " waiting)..." : "&Add a contact...";
                        list.Rebuild();
                        break;
                    }
            }
            if (e.Kind == SessionEventKind.Me || e.Kind == SessionEventKind.Presence) mePanel.Invalidate();
            whatsNew.Invalidate();
        }

        private void OnOpen(RoomInfo room, UserInfo user)
        {
            if (OpenRequested != null) OpenRequested(room, user);
        }

        private void OnContext(RoomInfo room, UserInfo user)
        {
            ContextMenu m = new ContextMenu();
            m.MenuItems.Add(new MenuItem("Send an instant message", new EventHandler(delegate { OnOpen(room, user); })));
            ActiveCall live = room != null ? session.CallIn(room.Id) : null;
            m.MenuItems.Add(new MenuItem(live != null && live.Participants.Count > 0 ? "Join the call" : "Start a call", new EventHandler(delegate { if (CallRequested != null) CallRequested(room, user); })));
            if (room != null && room.Kind == "group")
            {
                m.MenuItems.Add(new MenuItem("-"));
                m.MenuItems.Add(new MenuItem("Leave group", new EventHandler(delegate
                {
                    if (LunaMessageBox.Show(this, "Leave \"" + room.Name + "\"?", "Hearth", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    string id = room.Id;
                    Async.Run(this, delegate { session.Api.LeaveRoom(id); return null; }, null);
                })));
            }
            m.Show(list, list.PointToClient(Cursor.Position));
        }

        // ------------------------------------------------------------ me panel

        private void PaintMe(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = mePanel.ClientRectangle;
            Luna.FillGradient(g, r, Luna.PanelTop, Luna.PanelBottom);
            using (Pen p = new Pen(Luna.Border)) g.DrawLine(p, 0, r.Height - 1, r.Width, r.Height - 1);
            UserInfo me = session.Me;
            if (me == null) return;
            int fs = S(64);
            Rectangle av = new Rectangle(S(8), (r.Height - fs) / 2, fs, fs);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Luna.DrawAvatar(g, av, me, Pictures.Avatar(session, me), true, true);
            g.SmoothingMode = SmoothingMode.None;
            string st = "(" + Luna.StatusLabel(me.Status) + ")";
            int x = av.Right + S(6);
            Size ns = TextRenderer.MeasureText(me.Name, Luna.BodyBold);
            Size ss = TextRenderer.MeasureText(st, Luna.Ui);
            int avail = r.Width - x - S(8);
            Rectangle nameRect = new Rectangle(x, S(12), Math.Min(ns.Width, avail - ss.Width - S(14)), S(17));
            TextRenderer.DrawText(g, me.Name, Luna.BodyBold, nameRect, Luna.BlueDeep, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, st + " ▾", Luna.Ui, new Point(nameRect.Right + S(4), S(13)), Luna.BlueDeep, TextFormatFlags.NoPadding);
            nameHit = new Rectangle(x, S(8), avail, S(24));
            Rectangle pmRect = new Rectangle(x, S(36), avail, S(34));
            if (me.StatusMessage.Length > 0)
            {
                RichBlock pb = RichBlock.Layout(me.StatusMessage, Luna.Italic, avail, false);
                Region old = g.Clip;
                g.SetClip(pmRect, CombineMode.Intersect);
                pb.Draw(g, new Point(pmRect.X, pmRect.Y), Luna.Meta, Luna.Meta);
                g.Clip = old;
            }
            else
            {
                TextRenderer.DrawText(g, "Click here to set a personal message", Luna.Italic, pmRect, Luna.T(120, 140, 165),
                    TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
            pmHit = pmRect;
        }

        private void MeMove(object sender, MouseEventArgs e)
        {
            mePanel.Cursor = (nameHit.Contains(e.Location) || pmHit.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        }

        private void MeClick(object sender, MouseEventArgs e)
        {
            if (nameHit.Contains(e.Location))
            {
                // a small window owned by this one (no taskbar button, closes with it), not a free-floating menu
                UserInfo me0 = session.Me;
                StatusPopup sp = new StatusPopup(me0 != null ? me0.Status : "online");
                sp.Chosen += new EventHandler<StatusChosenEventArgs>(delegate(object so, StatusChosenEventArgs ce) { SetStatus(ce.Status); });
                sp.ShowBelow(this, mePanel, new Point(nameHit.X, nameHit.Bottom));
            }
            else if (pmHit.Contains(e.Location))
            {
                UserInfo me = session.Me;
                pmEdit.Text = me != null ? me.StatusMessage : "";
                pmEdit.Bounds = new Rectangle(pmHit.X, pmHit.Y, pmHit.Width, S(21));
                pmEdit.MaxLength = 160;
                pmEdit.Visible = true;
                pmEdit.BringToFront();
                pmEdit.Focus();
                pmEdit.SelectAll();
            }
        }

        private void PmKey(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                string text = pmEdit.Text;
                pmEdit.Visible = false;
                UserInfo me = session.Me;
                string status = me != null ? me.Status : "online";
                if (status == "offline") status = "online";
                Async.Run(this, delegate { session.SetPresence(status, text); return null; }, null);
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                pmEdit.Visible = false;
                e.SuppressKeyPress = true;
            }
        }

        // ------------------------------------------------------------ footer

        /// <summary>The web client's "What's new" bar: a line about what happened among your contacts.</summary>
        private void PaintWhatsNew(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = whatsNew.ClientRectangle;
            Luna.FillGradient(g, r, Luna.PanelTop, Luna.PanelBottom);
            using (Pen p = new Pen(Luna.Border)) g.DrawLine(p, 0, 0, r.Width, 0);
            int unread = 0;
            foreach (RoomInfo room in session.Rooms()) unread += room.Unread;
            string tail = unread > 0 ? unread + " unread message" + (unread == 1 ? "" : "s") + " waiting for you." : "No new activities from your contacts.";
            Size ws = TextRenderer.MeasureText("What's new", Luna.UiBold, new Size(1000, 100), TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "What's new", Luna.UiBold, new Point(S(8), (r.Height - ws.Height) / 2), Luna.Section, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, tail, Luna.Ui, new Rectangle(S(8) + ws.Width + S(6), 0, r.Width - ws.Width - S(20), r.Height), Luna.Meta,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        private void PaintFooter(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = footer.ClientRectangle;
            Luna.FillGradient(g, r, Luna.PanelTop, Luna.PanelBottom);
            using (Pen p = new Pen(Luna.Border)) g.DrawLine(p, 0, 0, r.Width, 0);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Luna.DrawButterfly(g, new Rectangle(S(8), (r.Height - S(17)) / 2, S(17), S(17)));
            g.SmoothingMode = SmoothingMode.None;
            TextRenderer.DrawText(g, "Hearth Messenger", Luna.UiBold, new Point(S(30), (r.Height - Luna.UiBold.Height) / 2), Luna.Section, TextFormatFlags.NoPadding);
            string c = session.Connected ? "Connected" : session.ConnectionText;
            Size cs = TextRenderer.MeasureText(c, Luna.Small);
            TextRenderer.DrawText(g, c, Luna.Small, new Point(r.Width - cs.Width - S(8), (r.Height - cs.Height) / 2), session.Connected ? Luna.Meta : Luna.Busy, TextFormatFlags.NoPadding);
        }
    }

    /// <summary>Create a group: a name, members, and whether it is end-to-end encrypted.</summary>
    public sealed class NewGroupForm : LunaForm
    {
        private readonly LunaTextBox name = new LunaTextBox();
        private readonly CheckedListBox members = new CheckedListBox();
        private readonly LunaCheckBox encrypted = new LunaCheckBox();
        private readonly List<UserInfo> users;

        public NewGroupForm(List<UserInfo> candidates)
        {
            users = candidates;
            Text = "New group";
            Icon = Luna.WindowIcon;
            Font = Luna.Ui;
            BackColor = Luna.Panel;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(320, 360);

            Label l1 = new Label(); l1.Text = "Group name"; l1.Location = new Point(12, 12); l1.AutoSize = true;
            name.Location = new Point(12, 30); name.Width = 296; name.MaxLength = 80;
            Label l2 = new Label(); l2.Text = "Members"; l2.Location = new Point(12, 62); l2.AutoSize = true;
            members.Location = new Point(12, 80); members.Size = new Size(296, 190); members.CheckOnClick = true;
            foreach (UserInfo u in candidates) members.Items.Add(u.Name);
            encrypted.Text = "End-to-end encrypted (the server cannot read it)";
            encrypted.Location = new Point(12, 280); encrypted.AutoSize = true;
            GlossButton ok = new GlossButton(); ok.Text = "Create"; ok.Location = new Point(152, 320); ok.Size = new Size(75, 24); ok.DialogResult = DialogResult.OK;
            GlossButton cancel = new GlossButton(); cancel.Text = "Cancel"; cancel.Location = new Point(233, 320); cancel.Size = new Size(75, 24); cancel.DialogResult = DialogResult.Cancel;
            Controls.AddRange(new Control[] { l1, name, l2, members, encrypted, ok, cancel });
            AcceptButton = ok;
            CancelButton = cancel;
            Dpi.Apply(this);
        }

        public string GroupName { get { return name.Text.Trim(); } }
        public bool Encrypted { get { return encrypted.Checked; } }

        public List<string> SelectedIds()
        {
            List<string> ids = new List<string>();
            for (int i = 0; i < members.Items.Count; i++)
            {
                if (members.GetItemChecked(i)) ids.Add(users[i].Id);
            }
            return ids;
        }
    }
}
