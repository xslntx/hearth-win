using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Model;
using Hearth.Net;

namespace Hearth.UI
{
    /// <summary>One conversation window.</summary>
    public sealed class ChatForm : LunaForm
    {
        public readonly string RoomId;
        private readonly Session session;
        private readonly Settings settings;

        private readonly Panel header = new BufferedPanel();
        private readonly Panel findBar = new BufferedPanel();
        private readonly LunaTextBox findBox = new LunaTextBox();
        private readonly Label findInfo = new Label();
        private readonly ChatView view = new ChatView();
        private readonly Panel replyBar = new BufferedPanel();
        private readonly Label replyText = new Label();
        private readonly Label replyClose = new Label();
        private readonly Panel transferPanel = new BufferedPanel();
        private readonly Label transferLabel = new Label();
        private readonly LunaProgress transferBar = new LunaProgress();
        private readonly GlossButton transferCancel = new GlossButton();
        private readonly Label statusLine = new Label();
        private readonly Panel composerPanel = new BufferedPanel();
        private readonly EmojiEdit input = new EmojiEdit();
        private readonly GlossButton send = new GlossButton();
        private readonly GlossButton emoji = new GlossButton();
        private readonly GlossButton attach = new GlossButton();
        private readonly GlossButton nudge = new GlossButton();
        private readonly GlossButton details = new GlossButton();
        private readonly GlossButton doodle = new GlossButton();
        private readonly InkPad ink = new InkPad();
        private readonly ToolTip tips = new ToolTip();
        private readonly GlossButton call = new GlossButton();
        public event EventHandler CallRequested;
        private readonly Timer tick = new Timer();
        private readonly Timer shakeTimer = new Timer();

        private Msg replyingTo;
        private Msg editing;
        private DateTime lastTypingSent = DateTime.MinValue;
        private DateTime lastNudge = DateTime.MinValue;
        private string notice = "";
        private DateTime noticeUntil = DateTime.MinValue;
        private Point shakeOrigin;
        private int shakeStep;
        private bool viewingOn;
        private bool loaded;
        private bool typingOn;
        private Transfer currentTransfer;

        private static int S(int v) { return Dpi.S(v); }

        public ChatForm(Session session, Settings settings, string roomId)
        {
            this.session = session;
            this.settings = settings;
            RoomId = roomId;
            Icon = Luna.WindowIcon;
            BackColor = Luna.Panel;
            Font = Luna.Ui;
            MinimumSize = new Size(400, 400);
            Size = new Size(580, 540);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            KeyPreview = true;

            header.Dock = DockStyle.Top;
            header.Height = 62;
            header.Paint += new PaintEventHandler(PaintHeader);
            header.BackColor = Luna.PanelTop;
            details.Text = "Group details";
            details.Size = new Size(92, 22);
            details.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            details.Location = new Point(470, 34);
            details.Visible = false;
            details.Click += new EventHandler(delegate { ShowDetails(); });
            header.Controls.Add(details);

            findBar.Dock = DockStyle.Top;
            findBar.Height = 28;
            findBar.Visible = false;
            findBar.BackColor = Luna.M(225, 238, 251);
            Label fl = new Label(); fl.Text = "Find"; fl.Location = new Point(8, 7); fl.AutoSize = true;
            findBox.Location = new Point(40, 4); findBox.Width = 200;
            findBox.TextChanged += new EventHandler(delegate { view.FindText = findBox.Text; DoFind(true, true); });
            findBox.KeyDown += new KeyEventHandler(delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { DoFind(!e.Shift, false); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { CloseFind(); e.SuppressKeyPress = true; }
            });
            GlossButton prev = new GlossButton(); prev.Text = "Older"; prev.Size = new Size(52, 21); prev.Location = new Point(246, 3);
            prev.Click += new EventHandler(delegate { DoFind(false, false); });
            GlossButton next = new GlossButton(); next.Text = "Newer"; next.Size = new Size(52, 21); next.Location = new Point(302, 3);
            next.Click += new EventHandler(delegate { DoFind(true, false); });
            findInfo.Location = new Point(360, 7); findInfo.AutoSize = true; findInfo.ForeColor = Luna.Meta;
            GlossButton fclose = new GlossButton(); fclose.Text = "Close"; fclose.Size = new Size(52, 21); fclose.Location = new Point(520, 3);
            fclose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            fclose.Click += new EventHandler(delegate { CloseFind(); });
            findBar.Controls.AddRange(new Control[] { fl, findBox, prev, next, findInfo, fclose });

            view.Dock = DockStyle.Fill;
            view.Session = session;
            view.RoomId = roomId;
            view.ShowTimestamps = settings.ShowTimestamps;
            view.ReplyRequested += new MsgHandler(StartReply);
            view.EditRequested += new MsgHandler(StartEdit);
            view.DeleteRequested += new MsgHandler(DoDelete);
            view.ReactRequested += new MsgEmojiHandler(DoReact);
            view.SaveRequested += new MsgAttachmentHandler(DoSave);
            view.OpenRequested += new MsgAttachmentHandler(DoOpen);
            view.PendingCancelRequested += new ChatView.PendingHandler(delegate(ChatView.PendingFile p)
            {
                if (p != null && p.Transfer != null) p.Transfer.Cancelled = true;
            });
            view.PendingRetryRequested += new ChatView.PendingHandler(delegate(ChatView.PendingFile p)
            {
                if (p == null) return;
                string room = RoomId;
                view.PendingForget(p);
                StartUpload(room, p.Path, p.ClientId);
            });
            view.OlderRequested += new EventHandler(LoadOlder);
            view.ForwardRequested += new MsgHandler(DoForward);

            replyBar.Dock = DockStyle.Bottom;
            replyBar.Height = 22;
            replyBar.Visible = false;
            replyBar.BackColor = Luna.M(225, 238, 251);
            replyText.AutoSize = false;
            replyText.Location = new Point(8, 3);
            replyText.Size = new Size(400, 16);
            replyText.ForeColor = Luna.BlueDeep;
            replyClose.Text = "x";
            replyClose.AutoSize = false;
            replyClose.Size = new Size(18, 16);
            replyClose.TextAlign = ContentAlignment.MiddleCenter;
            replyClose.Cursor = Cursors.Hand;
            replyClose.ForeColor = Luna.BlueDeep;
            replyClose.Font = Luna.UiBold;
            replyClose.Click += new EventHandler(delegate { CancelReplyOrEdit(); });
            replyBar.Controls.Add(replyText);
            replyBar.Controls.Add(replyClose);
            replyBar.Resize += new EventHandler(delegate
            {
                replyClose.Location = new Point(replyBar.Width - S(24), S(3));
                replyText.Width = replyBar.Width - S(40);
            });

            transferPanel.Dock = DockStyle.Bottom;
            transferPanel.Height = 26;
            transferPanel.Visible = false;
            transferPanel.BackColor = Luna.M(240, 246, 252);
            transferLabel.Location = new Point(8, 6);
            transferLabel.Size = new Size(200, 16);
            transferBar.Location = new Point(212, 5);
            transferBar.Size = new Size(200, 16);
            transferBar.Maximum = 1000;
            transferCancel.Text = "Cancel";
            transferCancel.Size = new Size(60, 20);
            transferCancel.Location = new Point(420, 3);
            transferCancel.Click += new EventHandler(delegate { if (currentTransfer != null) currentTransfer.Cancelled = true; });
            transferPanel.Controls.AddRange(new Control[] { transferLabel, transferBar, transferCancel });

            statusLine.Dock = DockStyle.Bottom;
            statusLine.Height = 17;
            statusLine.ForeColor = Luna.Meta;
            statusLine.Padding = new Padding(8, 2, 0, 0);
            statusLine.Font = Luna.Italic;

            composerPanel.Dock = DockStyle.Bottom;
            composerPanel.Height = 96;
            composerPanel.BackColor = Luna.Panel;
            composerPanel.Paint += new PaintEventHandler(delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Luna.Border)) e.Graphics.DrawLine(p, 0, 0, composerPanel.Width, 0);
            });

            // Toolbar glyphs instead of words: the pictures are drawn in code (Glyphs), the tooltip keeps them
            // discoverable, and the row stays the same height as before.
            emoji.Text = "";
            attach.Text = "";
            nudge.Text = "";
            send.Text = "Send";
            emoji.Glyph = Glyphs.Smiley();
            attach.Glyph = Glyphs.Clip();
            nudge.Glyph = Glyphs.Hand();
            emoji.Size = new Size(28, 22);
            attach.Size = new Size(28, 22);
            nudge.Size = new Size(28, 22);
            emoji.Location = new Point(8, 6);
            attach.Location = new Point(40, 6);
            nudge.Location = new Point(72, 6);
            emoji.Click += new EventHandler(ShowEmoji);
            attach.Click += new EventHandler(PickFile);
            nudge.Click += new EventHandler(SendNudge);
            call.Text = "";
            call.Glyph = Glyphs.Phone();
            call.Green = false;
            call.Size = new Size(28, 22);
            call.Location = new Point(104, 6);
            call.Click += new EventHandler(delegate { if (CallRequested != null) CallRequested(this, EventArgs.Empty); });

            doodle.Text = "";
            doodle.Glyph = Glyphs.Pen();
            doodle.Size = new Size(28, 22);
            doodle.Location = new Point(136, 6);
            doodle.Click += new EventHandler(delegate
            {
                ink.Visible = !ink.Visible;
                input.Visible = !ink.Visible;
                if (ink.Visible) { ink.Focus(); Notice("Draw with the mouse, then press Send."); }
                else input.Focus();
            });

            tips.SetToolTip(emoji, "Emoticons");
            tips.SetToolTip(attach, "Send a file");
            tips.SetToolTip(nudge, "Nudge");
            tips.SetToolTip(call, "Call");
            tips.SetToolTip(doodle, "Doodle: draw and send a picture");

            input.Location = new Point(8, 34);
            input.Size = new Size(composerPanel.Width - 100, 56);
            input.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top | AnchorStyles.Bottom;
            input.SendRequested += new EventHandler(delegate { DoSend(); });
            input.TextChanged += new EventHandler(InputChanged);
            input.Escaped += new EventHandler(delegate { if (replyingTo != null || editing != null) CancelReplyOrEdit(); });
            input.FilesPasted += new FilesHandler(UploadFiles);
            input.MouseWheel += new MouseEventHandler(delegate(object s, MouseEventArgs e) { });

            send.Size = new Size(76, 56);
            send.Location = new Point(composerPanel.Width - 84, 34);
            send.Anchor = AnchorStyles.Right | AnchorStyles.Top | AnchorStyles.Bottom;
            send.Click += new EventHandler(delegate { DoSend(); });
            ink.Bounds = input.Bounds;
            ink.Anchor = input.Anchor;
            ink.Visible = false;
            composerPanel.Controls.Add(emoji);
            composerPanel.Controls.Add(attach);
            composerPanel.Controls.Add(nudge);
            composerPanel.Controls.Add(call);
            composerPanel.Controls.Add(doodle);
            composerPanel.Controls.Add(ink);
            composerPanel.Controls.Add(input);
            composerPanel.Controls.Add(send);

            Controls.Add(view);
            Controls.Add(replyBar);
            Controls.Add(transferPanel);
            Controls.Add(statusLine);
            Controls.Add(composerPanel);
            Controls.Add(findBar);
            Controls.Add(header);

            Dpi.Apply(this);

            tick.Interval = 1000;
            tick.Tick += new EventHandler(OnTick);
            shakeTimer.Interval = 25;
            shakeTimer.Tick += new EventHandler(OnShake);

            session.Changed += new SessionHandler(OnSession);
            DragEnter += new DragEventHandler(OnDragEnter);
            DragDrop += new DragEventHandler(OnDrop);

            RefreshTitle();
            ApplySavedBounds();
        }

        private RoomInfo Room
        {
            get { return session.Room(RoomId); }
        }

        private void ApplySavedBounds()
        {
            bool max;
            Rectangle r = settings.LoadBounds("chat-" + RoomId, out max);
            if (r.IsEmpty) r = settings.LoadBounds("chat", out max);
            if (!r.IsEmpty)
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = r;
                if (max) WindowState = FormWindowState.Maximized;
            }
        }

        private void SaveBounds()
        {
            Rectangle r = WindowState == FormWindowState.Normal ? Bounds : base.RestoreBounds;
            settings.SaveBounds("chat-" + RoomId, r, WindowState == FormWindowState.Maximized);
            settings.SaveBounds("chat", r, false);
            settings.Save();
        }

        private void RefreshTitle()
        {
            RoomInfo r = Room;
            UserInfo me = session.Me;
            string name = r != null && me != null ? r.Title(me.Id) : "Conversation";
            Text = name + " - Conversation";
            details.Visible = r != null && r.Kind == "group";
            header.Invalidate();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            tick.Start();
            Async.Run(this, delegate
            {
                session.OpenRoom(RoomId, 60);
                return null;
            }, delegate(object o, Exception ex)
            {
                loaded = true;
                if (ex != null) Notice("Could not load messages: " + ex.Message);
                view.HasOlder = session.Messages(RoomId).Count >= 60;
                view.Reload();
                view.ScrollToBottom();
                BeginViewing();
            });
            input.Focus();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            input.Focus();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F)) { ShowFind(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ------------------------------------------------------------ in-chat search

        public void ShowFind()
        {
            findBar.Visible = true;
            findBox.Focus();
            findBox.SelectAll();
        }

        private void CloseFind()
        {
            findBar.Visible = false;
            findBox.Text = "";
            view.FindText = "";
            input.Focus();
        }

        private void DoFind(bool newer, bool fromTyping)
        {
            if (findBox.Text.Length == 0) { findInfo.Text = ""; return; }
            int pos;
            // typing restarts from the newest match; Enter/buttons step through the matches
            int n = view.FindStep(newer, out pos);
            findInfo.Text = n < 0 ? "" : (n == 0 ? "No matches in the loaded messages" : pos + " of " + n);
        }

        // ------------------------------------------------------------ reading state

        private void BeginViewing()
        {
            if (viewingOn || !loaded || !ContainsFocus && !Native.IsForeground(this)) return;
            viewingOn = true;
            session.SetViewing(RoomId, true);
            RoomInfo r = Room;
            if (r != null && r.Unread > 0)
            {
                string id = RoomId;
                Async.Run(this, delegate { session.MarkRead(id); return null; }, null);
            }
            Native.StopFlash(this);
        }

        private void EndViewing()
        {
            if (!viewingOn) return;
            viewingOn = false;
            session.SetViewing(RoomId, false);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            CallController.RefreshMicrophone();
            BeginViewing();
            Native.StopFlash(this);
            input.Focus();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            EndViewing();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            EndViewing();
            tick.Stop();
            shakeTimer.Stop();
            if (currentTransfer != null) currentTransfer.Cancelled = true;
            session.Changed -= new SessionHandler(OnSession);
            if (typingOn) { try { session.Typing(RoomId, false); } catch (Exception) { } }
            base.OnFormClosed(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveBounds();
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------ session events

        private void OnSession(SessionEvent e)
        {
            if (IsDisposed) return;
            switch (e.Kind)
            {
                case SessionEventKind.Message:
                case SessionEventKind.MessageUpdated:
                    if (e.RoomId == RoomId && loaded)
                    {
                        view.Reload();
                        if (e.Kind == SessionEventKind.Message && !e.Mine && ContainsFocus) { BeginViewing(); }
                    }
                    break;
                case SessionEventKind.Read:
                case SessionEventKind.RoomEvent:
                    if (e.RoomId == RoomId && loaded) ScheduleReload();
                    break;
                case SessionEventKind.Rooms:
                case SessionEventKind.Presence:
                    RefreshTitle();
                    break;
                case SessionEventKind.Typing:
                    if (e.RoomId == RoomId) UpdateStatusLine();
                    break;
                case SessionEventKind.Nudge:
                    if (e.RoomId == RoomId)
                    {
                        ScheduleReload();
                        if (!e.Mine) Shake(); // our own nudges shook the window when the button was clicked
                    }
                    break;
                case SessionEventKind.RoomRemoved:
                    if (e.RoomId == RoomId) Close();
                    break;
                case SessionEventKind.Connection:
                    UpdateStatusLine();
                    break;
            }
        }

        private void Notice(string text)
        {
            notice = text;
            noticeUntil = DateTime.UtcNow.AddSeconds(6);
            UpdateStatusLine();
        }

        private void UpdateStatusLine()
        {
            string t = "";
            if (!session.Connected)
            {
                t = session.ConnectionText + "... messages will send when you are back online.";
            }
            else if (notice.Length > 0 && DateTime.UtcNow < noticeUntil)
            {
                t = notice;
            }
            else
            {
                List<UserInfo> typers = session.Typers(RoomId);
                if (typers.Count == 1) t = typers[0].Name + " is typing...";
                else if (typers.Count > 1) t = typers.Count + " people are typing...";
            }
            if (statusLine.Text != t) statusLine.Text = t;
        }

        private void UpdateCallButton()
        {
            string t;
            if (CallController.InCallRoomId == RoomId) t = "In call";
            else
            {
                ActiveCall ac = session.CallIn(RoomId);
                t = ac != null && ac.Participants.Count > 0 ? "Join call" : "Call";
            }
            if (tips.GetToolTip(call) != t) tips.SetToolTip(call, t);
        }

        private void OnTick(object sender, EventArgs e)
        {
            UpdateStatusLine();
            UpdateCallButton();
            if (typingOn && input.TextLength == 0)
            {
                typingOn = false;
                string id = RoomId;
                Async.Run(this, delegate { session.Typing(id, false); return null; }, null);
            }
            header.Invalidate();
        }

        // ------------------------------------------------------------ header

        private void PaintHeader(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = header.ClientRectangle;
            Luna.FillGradient(g, r, Luna.PanelTop, Luna.PanelBottom);
            using (Pen p = new Pen(Luna.Border)) g.DrawLine(p, 0, r.Height - 1, r.Width, r.Height - 1);
            RoomInfo room = Room;
            UserInfo me = session.Me;
            if (room == null || me == null) return;
            UserInfo other = room.Kind == "dm" ? room.Other(me.Id) : null;
            other = other != null ? (session.User(other.Id) ?? other) : null;
            int fs = S(54);
            Rectangle av = new Rectangle(S(6), (r.Height - fs) / 2, fs, fs);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (other != null)
            {
                Luna.DrawAvatar(g, av, other, Pictures.Avatar(session, other), true, true);
            }
            else
            {
                Rectangle tile = new Rectangle(av.X + S(7), av.Y + S(6), S(40), S(40));
                using (SolidBrush w = new SolidBrush(Luna.Bg)) g.FillRectangle(w, tile);
                using (Pen p = new Pen(Luna.M(120, 150, 190))) g.DrawRectangle(p, tile.X, tile.Y, tile.Width - 1, tile.Height - 1);
                TextRenderer.DrawText(g, "#", Luna.Title, tile, Luna.Blue, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            g.SmoothingMode = SmoothingMode.None;
            string name = room.Title(me.Id);
            int x = av.Right + S(6);
            string statusText;
            if (other != null)
            {
                statusText = "(" + Luna.StatusLabel(other.Status) + ")" + (other.StatusMessage.Length > 0 ? "  " + other.StatusMessage : "");
            }
            else
            {
                statusText = room.Members.Count + " members" + (room.Topic.Length > 0 ? "  -  " + room.Topic : "");
            }
            int right = header.Width - S(140);
            TextRenderer.DrawText(g, name, Luna.Heading, new Rectangle(x, S(9), right - x, S(20)), Luna.BlueDeep, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            RichBlock sb = RichBlock.Layout(statusText, Luna.Ui, 100000, false);
            Region old = g.Clip;
            g.SetClip(new Rectangle(x, S(32), right - x, S(18)), CombineMode.Intersect);
            sb.Draw(g, new Point(x, S(32)), Luna.Meta, Luna.Meta);
            g.Clip = old;
            if (room.Encrypted)
            {
                bool ready = session.Keys != null && session.Keys.Ready;
                string label = ready ? "End-to-end encrypted" : "Encrypted (locked)";
                Size ls = TextRenderer.MeasureText(label, Luna.Small);
                int lx = header.Width - ls.Width - S(14);
                DrawPadlock(g, new Rectangle(lx - S(14), S(10), S(11), S(12)), ready);
                TextRenderer.DrawText(g, label, Luna.Small, new Point(lx, S(10)), ready ? Luna.ReadGreen : Luna.Away, TextFormatFlags.NoPadding);
            }
            if (!session.Connected)
            {
                TextRenderer.DrawText(g, "Offline", Luna.Small, new Point(header.Width - S(50), S(14) + ls0()), Luna.Busy, TextFormatFlags.NoPadding);
            }
        }

        private static int ls0() { return S(0); }

        private static void DrawPadlock(Graphics g, Rectangle r, bool locked)
        {
            Color c = locked ? Luna.ReadGreen : Luna.Away;
            using (Pen p = new Pen(c, 1.5f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawArc(p, r.X + r.Width / 6, r.Y, r.Width * 2 / 3, r.Height * 3 / 4, 180, 180);
                g.DrawLine(p, r.X + r.Width / 6, r.Y + r.Height / 3, r.X + r.Width / 6, r.Y + r.Height / 2);
                g.DrawLine(p, r.Right - r.Width / 6, r.Y + r.Height / 3, r.Right - r.Width / 6, r.Y + r.Height / 2);
                g.SmoothingMode = SmoothingMode.None;
            }
            using (SolidBrush b = new SolidBrush(c)) g.FillRectangle(b, r.X, r.Y + r.Height / 2, r.Width, r.Height / 2 + 1);
        }

        // ------------------------------------------------------------ composing

        private void InputChanged(object sender, EventArgs e)
        {
            if (input.TextLength > 0 && (DateTime.UtcNow - lastTypingSent).TotalSeconds > 3)
            {
                lastTypingSent = DateTime.UtcNow;
                typingOn = true;
                string id = RoomId;
                Async.Run(this, delegate { session.Typing(id, true); return null; }, null);
            }
        }

        private void DoSend()
        {
            // Doodle mode: Send uploads the drawing instead of the (hidden) text box.
            if (ink.Visible)
            {
                if (ink.Empty) { Notice("Nothing drawn yet."); return; }
                string drawing;
                try { drawing = ink.SavePng(); }
                catch (Exception ex) { Notice("Could not save the drawing: " + ex.Message); return; }
                ink.Clear();
                UploadFiles(new string[] { drawing });
                return;
            }
            string text = input.Text.Trim();
            if (text.Length == 0) return;
            string room = RoomId;
            Msg replyTarget = replyingTo;
            Msg editTarget = editing;
            input.Clear();
            CancelReplyOrEdit();
            typingOn = false;
            Async.Run(this, delegate
            {
                if (editTarget != null) return session.Edit(editTarget, text);
                return session.SendText(room, text, replyTarget != null ? replyTarget.Id : null);
            }, delegate(object o, Exception ex)
            {
                if (ex != null)
                {
                    input.Text = text;
                    Notice((editTarget != null ? "Could not edit: " : "Not sent: ") + ex.Message);
                }
                else
                {
                    view.Reload();
                    view.ScrollToBottom();
                }
            });
        }

        private void StartReply(Msg m)
        {
            editing = null;
            replyingTo = m;
            UserInfo u = session.User(m.UserId);
            replyText.Text = "Replying to " + (u != null ? u.Name : "message") + ": " + Short(Session.Display(m));
            replyBar.Visible = true;
            input.Focus();
        }

        private void StartEdit(Msg m)
        {
            replyingTo = null;
            editing = m;
            replyText.Text = "Editing message: " + Short(m.Text);
            replyBar.Visible = true;
            input.Text = m.Text;
            input.Focus();
        }

        private static string Short(string s)
        {
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length > 70 ? s.Substring(0, 70) + "..." : s;
        }

        private void CancelReplyOrEdit()
        {
            if (editing != null) input.Clear();
            replyingTo = null;
            editing = null;
            replyBar.Visible = false;
            input.Focus();
        }

        private void DoDelete(Msg m)
        {
            if (LunaMessageBox.Show(this, "Delete this message for everyone?", "Hearth", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Async.Run(this, delegate { session.Delete(m); return null; }, delegate(object o, Exception ex)
            {
                if (ex != null) Notice("Could not delete: " + ex.Message);
                else view.Reload();
            });
        }

        private void DoReact(Msg m, string em)
        {
            Async.Run(this, delegate { return session.React(m, em); }, delegate(object o, Exception ex)
            {
                if (ex != null) Notice("Could not react: " + ex.Message);
                else view.Reload();
            });
        }

        private void DoForward(Msg m)
        {
            using (ForwardForm d = new ForwardForm(session, RoomId))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.TargetRoomId.Length == 0) return;
                string target = d.TargetRoomId;
                Async.Run(this, delegate { return session.Forward(m, target); }, delegate(object o, Exception ex)
                {
                    Notice(ex != null ? "Could not forward: " + ex.Message : "Forwarded.");
                });
            }
        }

        private void LoadOlder(object sender, EventArgs e)
        {
            Async.Run(this, delegate { return session.LoadOlder(RoomId, 60); }, delegate(object o, Exception ex)
            {
                if (ex != null) { Notice("Could not load older messages: " + ex.Message); return; }
                int added = (int)o;
                if (added < 60) view.HasOlder = false;
                view.Reload();
            });
        }

        private void ShowDetails()
        {
            RoomInfo r = Room;
            if (r == null) return;
            using (GroupForm d = new GroupForm(session, r.Id))
            {
                d.ShowDialog(this);
            }
            RefreshTitle();
        }

        // ------------------------------------------------------------ transfers

        private void ShowTransfer(string text, Transfer t)
        {
            currentTransfer = t;
            transferLabel.Text = text;
            transferBar.Value = 0;
            transferPanel.Visible = true;
            t.Progress = new ProgressHandler(delegate(long done, long total)
            {
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        if (currentTransfer != t) return;
                        if (total > 0) transferBar.Value = (int)Math.Min(1000, done * 1000 / total);
                        transferLabel.Text = text + "  " + FormatBytes(done) + (total > 0 ? " of " + FormatBytes(total) : "");
                    }));
                }
                catch (InvalidOperationException) { }
            });
        }

        private void HideTransfer(Transfer t)
        {
            if (currentTransfer == t) { currentTransfer = null; transferPanel.Visible = false; }
        }

        private static string FormatBytes(long n)
        {
            if (n < 1024) return n + " B";
            if (n < 1024 * 1024) return (n / 1024.0).ToString("0.#") + " KB";
            return (n / 1024.0 / 1024.0).ToString("0.#") + " MB";
        }

        private void PickFile(object sender, EventArgs e)
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Send a file";
                d.Multiselect = true;
                if (d.ShowDialog(this) == DialogResult.OK) UploadFiles(d.FileNames);
            }
        }

        private void UploadFiles(string[] paths)
        {
            List<string> ok = new List<string>();
            foreach (string path in paths)
            {
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists || fi.Length == 0) { Notice(Path.GetFileName(path) + " is empty or missing, so it was skipped."); continue; }
                if (fi.Length > 200L * 1024 * 1024) { Notice(fi.Name + " is larger than the 200 MB limit."); continue; }
                ok.Add(path);
            }
            if (ok.Count == 0) return;
            string room = RoomId;
            foreach (string path in ok) StartUpload(room, path, null);
        }

        /// <summary>
        /// One file, one bubble, one idempotency id. The bubble is created before the first
        /// byte leaves, the bar is bytes handed to the socket, and a retry reuses the same
        /// clientId so the server collapses it instead of making a second message.
        /// </summary>
        private void StartUpload(string room, string path, string clientId)
        {
            FileInfo fi = new FileInfo(path);
            if (!fi.Exists) { Notice(Path.GetFileName(path) + " is missing, so it was skipped."); return; }
            Transfer t = new Transfer();
            t.Total = fi.Length;
            string cid = (clientId != null && clientId.Length > 0) ? clientId : Api.NewClientId();
            ChatView.PendingFile p = view.AddPending(path, fi.Length, cid, t);
            WirePending(p, t);
            view.ScrollToBottom();
            Async.Run(this, delegate
            {
                return session.SendFile(room, path, null, t, cid);
            }, delegate(object o, Exception ex)
            {
                if (ex != null)
                {
                    if (t.Cancelled) { view.PendingForget(p); Notice("Sending cancelled."); return; }
                    view.PendingFailed(p, ex.Message, false);
                    Notice("Could not send " + Path.GetFileName(path) + ": " + ex.Message);
                    return;
                }
                view.PendingFinished(p);
                view.Reload();
                view.ScrollToBottom();
            });
        }

        /// <summary>Progress belongs to the transfer and is pushed to the bubble, never timed.</summary>
        private void WirePending(ChatView.PendingFile p, Transfer t)
        {
            t.Progress = new ProgressHandler(delegate(long done, long total)
            {
                try
                {
                    BeginInvoke(new MethodInvoker(delegate { view.PendingProgress(p, done, total); }));
                }
                catch (InvalidOperationException) { }
            });
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null) UploadFiles(files);
        }

        private void DoSave(Msg m, Attachment a)
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.FileName = a.Filename;
                d.Title = "Save attachment";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string target = d.FileName;
                Transfer t = new Transfer();
                t.Total = a.Size;
                ChatView.PendingFile p = view.AddPending(a.Filename, a.Size, "", t, true);
                WirePending(p, t);
                Async.Run(this, delegate
                {
                    session.FetchAttachmentToFile(m, a, target, t);
                    return null;
                }, delegate(object o, Exception ex)
                {
                    if (ex != null)
                    {
                        view.PendingFailed(p, ex.Message, false);
                        Notice("Could not save: " + ex.Message);
                        return;
                    }
                    view.PendingFinished(p);
                    Notice("Saved " + Path.GetFileName(target) + ".");
                });
            }
        }

        private void DoOpen(Msg m, Attachment a)
        {
            Transfer t = new Transfer();
            t.Total = a.Size;
            ChatView.PendingFile p = view.AddPending(a.Filename, a.Size, "", t, true);
            WirePending(p, t);
            Async.Run(this, delegate
            {
                string dir = Path.Combine(Path.GetTempPath(), "hearth-open");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, a.Id + "-" + a.Filename);
                session.FetchAttachmentToFile(m, a, path, t);
                return path;
            }, delegate(object o, Exception ex)
            {
                if (ex != null)
                {
                    view.PendingFailed(p, ex.Message, false);
                    Notice("Could not open: " + ex.Message);
                    return;
                }
                view.PendingFinished(p);
                try { Process.Start((string)o); } catch (Exception ex2) { Notice("No program to open this: " + ex2.Message); }
            });
        }

        // ------------------------------------------------------------ extras

        private void ShowEmoji(object sender, EventArgs e)
        {
            if (Environment.TickCount - EmojiPicker.ClosedAt < 300) return; // the click that just closed the popup
            EmojiPicker p = new EmojiPicker();
            p.Picked += new EmojiPicked(delegate(string em)
            {
                input.InsertText(em);
                input.Focus();
            });
            p.ShowNear(this, emoji);
        }

        /// <summary>Every click nudges: the sound and the shake happen at once, the request goes out on a worker thread, nothing waits and nothing is refused.</summary>
        private void SendNudge(object sender, EventArgs e)
        {
            session.QueueNudge(RoomId);
            if (settings != null && !settings.SoundNudge) { } else Sounds.Play("nudge");
            Shake();
        }

        private Timer reloadTimer;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // timers made in code are not part of the form's components: each one would keep a hidden window handle alive after the chat closes
                tick.Dispose();
                shakeTimer.Dispose();
                if (reloadTimer != null) reloadTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        /// <summary>
        /// A burst of events (twenty nudges, a run of read receipts) repaints the conversation once, a moment after the last one,
        /// instead of rebuilding it for every event.
        /// </summary>
        private void ScheduleReload()
        {
            if (reloadTimer == null)
            {
                reloadTimer = new Timer();
                reloadTimer.Interval = 90;
                reloadTimer.Tick += new EventHandler(delegate { reloadTimer.Stop(); if (!IsDisposed) view.Reload(); });
            }
            reloadTimer.Stop();
            reloadTimer.Start();
        }

        /// <summary>How many times the window was shaken (for the nudge test).</summary>
        public long Shakes;

        public void Shake()
        {
            Shakes++;
            if (WindowState != FormWindowState.Normal) return;
            if (!shakeTimer.Enabled) shakeOrigin = Location; // a nudge during a shake restarts it from the same spot
            shakeStep = 0;
            shakeTimer.Start();
        }

        private void OnShake(object sender, EventArgs e)
        {
            shakeStep++;
            if (shakeStep > 24 || WindowState != FormWindowState.Normal)
            {
                shakeTimer.Stop();
                if (WindowState == FormWindowState.Normal) Location = shakeOrigin;
                return;
            }
            int amp = S(9) - shakeStep * S(1) / 3;
            int dx = (shakeStep % 2 == 0 ? 1 : -1) * amp;
            int dy = (shakeStep % 4 < 2 ? 1 : -1) * (amp / 2);
            Location = new Point(shakeOrigin.X + dx, shakeOrigin.Y + dy);
        }

        public void FocusInput()
        {
            input.Focus();
        }

        public void ScrollPixels(int d)
        {
            view.ScrollBy(d);
        }

        public void ScrollTop()
        {
            view.ScrollToTop();
        }

        public void JumpTo(string messageId)
        {
            view.JumpToMessage(messageId);
        }

        public void SetComposerText(string text)
        {
            input.Text = text;
        }

        public bool IsViewing
        {
            get { return viewingOn; }
        }
    }
}

