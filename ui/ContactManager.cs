using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Model;

namespace Hearth.UI
{
    /// <summary>
    /// Who this account knows. Hearth is not a directory: people see each other only when they have added each other (or share a chat),
    /// so this is where a contact is added by username, a request is answered, and a contact is removed. The same screen the web client has.
    /// </summary>
    public sealed class ContactManagerForm : LunaDialog
    {
        private readonly Session session;
        private readonly LunaTextBox username = new LunaTextBox();
        private readonly ListView list = new ListView();
        private readonly Label status = new Label();
        private readonly GlossButton accept;
        private readonly GlossButton remove;
        private readonly List<UserInfo> shown = new List<UserInfo>();
        private readonly List<string> kinds = new List<string>(); // "incoming", "outgoing" or "contact", parallel to shown

        public ContactManagerForm(Session session) : base("Contacts", 440, 430)
        {
            this.session = session;
            Controls.Add(Lbl("Add a contact by username", 12, 10, 300, 14));
            username.SetBounds(12, 28, 308, 21);
            username.MaxLength = 64;
            username.KeyDown += new KeyEventHandler(delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Send(); }
            });
            Controls.Add(username);
            GlossButton send = Btn("Send request", 328, 26, 100, 26);
            send.Click += new EventHandler(delegate { Send(); });
            Controls.Add(send);

            status.SetBounds(12, 56, 416, 30);
            status.ForeColor = Luna.Meta;
            Controls.Add(status);

            list.SetBounds(12, 90, 416, 270);
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = false;
            list.Columns.Add("Name", 170);
            list.Columns.Add("Username", 110);
            list.Columns.Add("", 120);
            list.SelectedIndexChanged += new EventHandler(delegate { UpdateButtons(); });
            Controls.Add(list);

            accept = Btn("Accept", 12, 372, 80, 26);
            accept.Click += new EventHandler(delegate { Accept(); });
            remove = Btn("Remove", 98, 372, 90, 26);
            remove.Click += new EventHandler(delegate { RemoveSelected(); });
            GlossButton close = Btn("Close", 348, 372, 80, 26);
            close.DialogResult = DialogResult.Cancel;
            Controls.AddRange(new Control[] { accept, remove, close });
            CancelButton = close;
            AcceptButton = null;
            Dpi.Apply(this);

            session.Changed += new SessionHandler(OnSession);
            Rebuild();
            Async.Run(this, delegate { session.ReloadContacts(); return null; }, null);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            session.Changed -= new SessionHandler(OnSession);
            base.OnFormClosed(e);
        }

        private void OnSession(SessionEvent e)
        {
            if (IsDisposed) return;
            if (e.Kind == SessionEventKind.Contacts) Rebuild();
        }

        private void Rebuild()
        {
            string keep = list.SelectedIndices.Count > 0 && list.SelectedIndices[0] < shown.Count ? shown[list.SelectedIndices[0]].Id : "";
            list.Items.Clear();
            shown.Clear();
            kinds.Clear();
            foreach (UserInfo u in session.IncomingRequests()) Add(u, "incoming", "Wants to add you");
            foreach (UserInfo u in session.OutgoingRequests()) Add(u, "outgoing", "Waiting for an answer");
            foreach (UserInfo u in session.ContactPeople()) Add(u, "contact", "Contact");
            for (int i = 0; i < shown.Count; i++) if (shown[i].Id == keep) { list.Items[i].Selected = true; break; }
            UpdateButtons();
        }

        private void Add(UserInfo u, string kind, string text)
        {
            shown.Add(u);
            kinds.Add(kind);
            list.Items.Add(new ListViewItem(new string[] { u.Name, u.Username, text }));
        }

        private int Selected()
        {
            return list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : -1;
        }

        private void UpdateButtons()
        {
            int i = Selected();
            string kind = i >= 0 && i < kinds.Count ? kinds[i] : "";
            accept.Enabled = kind == "incoming";
            remove.Enabled = kind.Length > 0;
            remove.Text = kind == "incoming" ? "Decline" : kind == "outgoing" ? "Cancel request" : "Remove";
        }

        private void Fail(Exception ex)
        {
            status.ForeColor = Luna.Busy;
            status.Text = ex.Message;
        }

        private void Send()
        {
            string name = username.Text.Trim();
            if (name.StartsWith("@")) name = name.Substring(1);
            if (name.Length == 0) return;
            status.ForeColor = Luna.Meta;
            status.Text = "Sending...";
            Async.Run(this, delegate { session.Api.AddContact(name); session.ReloadContacts(); return null; }, delegate(object o, Exception ex)
            {
                if (ex != null) { Fail(ex); return; }
                username.Text = "";
                // The same words whether or not that username exists: this screen must not reveal who is on the server.
                status.ForeColor = Luna.Meta;
                status.Text = "Request sent. If they are here, they will see it and can accept.";
            });
        }

        private void Accept()
        {
            int i = Selected();
            if (i < 0 || kinds[i] != "incoming") return;
            string id = shown[i].Id;
            Async.Run(this, delegate { session.Api.AcceptContact(id); session.ReloadContacts(); return null; }, delegate(object o, Exception ex)
            {
                if (ex != null) Fail(ex);
                else { status.ForeColor = Luna.Meta; status.Text = "Added."; }
            });
        }

        private void RemoveSelected()
        {
            int i = Selected();
            if (i < 0) return;
            string id = shown[i].Id;
            if (kinds[i] == "contact" &&
                LunaMessageBox.Show(this, "Remove " + shown[i].Name + " from your contacts? Chats you share stay.", "Hearth", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Async.Run(this, delegate { session.Api.RemoveContact(id); session.ReloadContacts(); return null; }, delegate(object o, Exception ex)
            {
                if (ex != null) Fail(ex);
                else { status.ForeColor = Luna.Meta; status.Text = ""; }
            });
        }
    }
}
