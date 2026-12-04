using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Hearth.App;
using Hearth.E2ee;
using Hearth.Model;
using Hearth.Net;

namespace Hearth.UI
{
    /// <summary>A Control-Panel-style options dialog: categories on the left, a page on the right.</summary>
    public sealed class OptionsForm : LunaForm
    {
        private readonly Settings settings;
        private readonly Session session;
        private readonly ListBox categories = new ListBox();
        private readonly Panel[] pages = new Panel[7];
        private readonly string[] names = new string[] { "General", "Alerts and sounds", "Account", "Security", "Encryption", "Calls", "About" };
        private readonly LunaTabPane host = new LunaTabPane();

        private LunaCheckBox startup, startMin, closeTray, stamps, autoUpdate;
        private LunaCheckBox balloon, balloonText, flash, quietBusy, sMsg, sNudge, sOnline;
        private ComboBox camQuality;
        private ComboBox soundStyle;
        private TrackBar volume;
        private LunaTextBox displayName;
        private Label encStatus, pictureNote;
        private PictureBox picture;
        private LunaTextBox passphrase;
        private ListBox pinList;

        public event EventHandler Applied;

        private static int S(int v) { return Dpi.S(v); }

        public OptionsForm(Settings settings, Session session)
        {
            this.settings = settings;
            this.session = session;
            Text = "Hearth Options";
            Icon = Luna.WindowIcon;
            Font = Luna.Ui;
            BackColor = Luna.Panel;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(520, 410);

            categories.Location = new Point(10, 10);
            categories.Size = new Size(140, 350);
            categories.DrawMode = DrawMode.OwnerDrawFixed;
            categories.ItemHeight = S(34);
            categories.BorderStyle = BorderStyle.FixedSingle;
            categories.BackColor = Luna.Bg;
            foreach (string n in names) categories.Items.Add(n);
            categories.DrawItem += new DrawItemEventHandler(DrawCategory);
            categories.SelectedIndexChanged += new EventHandler(delegate { ShowPage(categories.SelectedIndex); });

            host.Location = new Point(158, 10);
            host.Size = new Size(352, 350);
            host.BackColor = Luna.Bg;

            BuildGeneral();
            BuildAlerts();
            BuildAccount();
            BuildSecurity();
            BuildEncryption();
            BuildCalls();
            BuildAbout();

            GlossButton ok = new GlossButton(); ok.Text = "OK"; ok.SetBounds(260, 374, 75, 24);
            ok.Click += new EventHandler(delegate { Apply(); DialogResult = DialogResult.OK; });
            GlossButton cancel = new GlossButton(); cancel.Text = "Cancel"; cancel.SetBounds(341, 374, 75, 24); cancel.DialogResult = DialogResult.Cancel;
            GlossButton apply = new GlossButton(); apply.Text = "Apply"; apply.SetBounds(422, 374, 75, 24);
            apply.Click += new EventHandler(delegate { Apply(); });
            Controls.AddRange(new Control[] { categories, host, ok, cancel, apply });
            AcceptButton = ok;
            CancelButton = cancel;
            Dpi.Apply(this);
            categories.ItemHeight = S(34);
            categories.SelectedIndex = 0;
        }

        private void DrawCategory(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            Graphics g = e.Graphics;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush b = new SolidBrush(sel ? Luna.Selected : Luna.Bg)) g.FillRectangle(b, e.Bounds);
            int d = S(20);
            Rectangle ic = new Rectangle(e.Bounds.X + S(8), e.Bounds.Y + (e.Bounds.Height - d) / 2, d, d);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (LinearGradientBrush b = new LinearGradientBrush(ic, Luna.BlueSoft, Luna.BlueDeep, 90f)) g.FillEllipse(b, ic);
            g.SmoothingMode = SmoothingMode.None;
            TextRenderer.DrawText(g, (e.Index + 1).ToString(), Luna.UiBold, ic, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, names[e.Index], sel ? Luna.UiBold : Luna.Ui, new Rectangle(e.Bounds.X + S(36), e.Bounds.Y, e.Bounds.Width - S(36), e.Bounds.Height), Luna.NameBlue,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        private Panel NewPage(string title, string blurb)
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Luna.Bg;
            p.Visible = false;
            Label t = new Label();
            t.Text = title;
            t.Font = Luna.Heading;
            t.ForeColor = Luna.BlueDeep;
            t.SetBounds(12, 10, 320, 20);
            Label b = new Label();
            b.Text = blurb;
            b.ForeColor = Luna.Meta;
            b.SetBounds(12, 32, 326, 30);
            p.Controls.Add(t);
            p.Controls.Add(b);
            host.Controls.Add(p);
            return p;
        }

        private LunaCheckBox Check(Panel p, string text, int y, bool value)
        {
            LunaCheckBox c = new LunaCheckBox();
            c.Text = text;
            c.SetBounds(16, y, 320, 20);
            c.Checked = value;
            p.Controls.Add(c);
            return c;
        }

        private void BuildGeneral()
        {
            Panel p = NewPage("General", "How Hearth starts and what the window buttons do.");
            pages[0] = p;
            startup = Check(p, "Start Hearth when I sign in to Windows", 74, Native.GetStartWithWindows());
            startMin = Check(p, "Start minimised to the notification area", 98, settings.StartMinimized);
            closeTray = Check(p, "Closing the window keeps Hearth running in the tray", 122, settings.CloseToTray);
            stamps = Check(p, "Show the time on each message", 146, settings.ShowTimestamps);
            autoUpdate = Check(p, "Update Hearth automatically (" + Hearth.App.AppVersion.Current + ")", 164, settings.AutoUpdate);
            Label sl = new Label(); sl.Text = "Colour scheme"; sl.SetBounds(16, 184, 110, 18); p.Controls.Add(sl);
            ComboBox scheme = new ComboBox();
            scheme.DropDownStyle = ComboBoxStyle.DropDownList;
            scheme.SetBounds(128, 181, 130, 21);
            foreach (string l in Scheme.Labels) scheme.Items.Add(l);
            scheme.SelectedIndex = Math.Max(0, Array.IndexOf(Scheme.Names, Scheme.Name));
            p.Controls.Add(scheme);
            LunaCheckBox dark = Check(p, "Dark", 210, Scheme.Dark);
            dark.Left = 128;
            dark.Width = 130;
            EventHandler change = new EventHandler(delegate
            {
                string n = Scheme.Names[scheme.SelectedIndex];
                Scheme.Retheme(n, dark.Checked);
                settings.Set("ui.scheme", n);
                settings.Set("ui.dark", dark.Checked ? "1" : "0");
                settings.Save();
            });
            scheme.SelectedIndexChanged += change;
            dark.CheckedChanged += change;
            Label sh = new Label();
            sh.Text = "The same colour schemes as the web client: MSN Blue, Olive Green and Silver, in light or dark. They apply to every open window at once.";
            sh.ForeColor = Luna.Meta;
            sh.SetBounds(16, 238, 320, 44);
            p.Controls.Add(sh);
        }

        private void BuildAlerts()
        {
            Panel p = NewPage("Alerts and sounds", "What happens when someone writes to you or sends a nudge.");
            pages[1] = p;
            balloon = Check(p, "Show a balloon in the tray for new messages", 70, settings.BalloonNotify);
            balloonText = Check(p, "Include the message text in the balloon", 92, settings.BalloonPreview);
            flash = Check(p, "Flash the taskbar button", 114, settings.FlashTaskbar);
            quietBusy = Check(p, "No sounds or balloons while my status is Busy", 136, settings.QuietWhenBusy);
            sMsg = Check(p, "Play a sound for a new message", 166, settings.SoundMessage);
            sNudge = Check(p, "Play a sound for a nudge", 188, settings.SoundNudge);
            sOnline = Check(p, "Play a sound when a contact comes online", 210, settings.SoundOnline);
            Label l = new Label(); l.Text = "Sound set"; l.SetBounds(16, 242, 70, 16); p.Controls.Add(l);
            soundStyle = new ComboBox();
            soundStyle.DropDownStyle = ComboBoxStyle.DropDownList;
            soundStyle.Items.AddRange(new object[] { "Chime", "Bubble", "Soft" });
            soundStyle.SelectedIndex = Math.Max(0, Math.Min(2, settings.SoundStyle));
            soundStyle.SetBounds(90, 238, 110, 21);
            p.Controls.Add(soundStyle);
            Label lv = new Label(); lv.Text = "Volume"; lv.SetBounds(16, 272, 70, 16); p.Controls.Add(lv);
            volume = new TrackBar();
            volume.Minimum = 0; volume.Maximum = 100; volume.TickFrequency = 25;
            volume.Value = Math.Max(0, Math.Min(100, settings.SoundVolume));
            volume.SetBounds(86, 266, 200, 30);
            p.Controls.Add(volume);
            GlossButton t1 = new GlossButton(); t1.Text = "Test message"; t1.SetBounds(16, 306, 96, 24);
            t1.Click += new EventHandler(delegate { ApplySound(); Sounds.Play("message"); });
            GlossButton t2 = new GlossButton(); t2.Text = "Test nudge"; t2.SetBounds(118, 306, 96, 24);
            t2.Click += new EventHandler(delegate { ApplySound(); Sounds.Play("nudge"); });
            p.Controls.Add(t1);
            p.Controls.Add(t2);
        }

        private void ApplySound()
        {
            Sounds.Style = soundStyle.SelectedIndex;
            Sounds.Volume = volume.Value;
        }

        private void BuildAccount()
        {
            Panel p = NewPage("Account", "Signed in to " + session.Server + " as " + (session.Me != null ? session.Me.Username : "") + ".");
            pages[2] = p;
            Label l = new Label(); l.Text = "Display name"; l.SetBounds(16, 72, 200, 14); p.Controls.Add(l);
            displayName = new LunaTextBox(); displayName.SetBounds(16, 90, 300, 21);
            displayName.Text = session.Me != null ? session.Me.DisplayName : "";
            p.Controls.Add(displayName);
            Label lp = new Label(); lp.Text = "Display picture"; lp.SetBounds(16, 126, 200, 14); p.Controls.Add(lp);
            picture = new PictureBox();
            picture.SetBounds(16, 144, 72, 72);
            picture.Paint += new PaintEventHandler(PaintPicture);
            p.Controls.Add(picture);
            GlossButton change = new GlossButton(); change.Text = "Change picture..."; change.SetBounds(100, 150, 120, 24);
            change.Click += new EventHandler(delegate { ChoosePicture(); });
            GlossButton remove = new GlossButton(); remove.Text = "Remove"; remove.SetBounds(226, 150, 90, 24);
            remove.Click += new EventHandler(delegate { RemovePicture(); });
            pictureNote = new Label(); pictureNote.SetBounds(100, 182, 236, 40); pictureNote.ForeColor = Luna.Meta;
            pictureNote.Text = "PNG, JPEG, WebP or GIF, up to 4 MB.";
            p.Controls.AddRange(new Control[] { change, remove, pictureNote });
            GlossButton inv = new GlossButton(); inv.Text = "Invite a friend..."; inv.SetBounds(16, 236, 140, 24);
            inv.Click += new EventHandler(delegate
            {
                using (InviteForm f = new InviteForm(session)) f.ShowDialog(this);
            });
            p.Controls.Add(inv);
            Label t = new Label();
            t.SetBounds(16, 276, 320, 60);
            t.ForeColor = Luna.Meta;
            string tls = Transport.LastTlsKind.Length > 0 ? Transport.LastTlsKind : "plain http on a private network";
            t.Text = "Connection: " + tls + "\r\nRuntime: .NET " + Environment.Version + (Dpi.Aware ? "   (DPI aware, " + (int)(Dpi.Factor * 100) + "%)" : "");
            p.Controls.Add(t);
        }

        private void PaintPicture(object sender, PaintEventArgs e)
        {
            e.Graphics.Clear(Luna.Bg);
            UserInfo me = session.Me;
            Luna.DrawAvatar(e.Graphics, new Rectangle(0, 0, picture.Width, picture.Height), me, Pictures.Avatar(session, me), true, false);
        }

        private void ChoosePicture()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Choose a display picture";
                d.Filter = "Pictures (*.png;*.jpg;*.jpeg;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.gif;*.webp";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string path = d.FileName;
                if (new FileInfo(path).Length > 4 * 1024 * 1024) { pictureNote.ForeColor = Luna.Busy; pictureNote.Text = "That picture is larger than 4 MB."; return; }
                pictureNote.ForeColor = Luna.Meta; pictureNote.Text = "Uploading...";
                Async.Run(this, delegate { session.SetAvatar(path); return null; }, delegate(object o, Exception ex)
                {
                    pictureNote.ForeColor = ex != null ? Luna.Busy : Luna.Meta;
                    pictureNote.Text = ex != null ? ex.Message : "Picture updated.";
                    picture.Invalidate();
                });
            }
        }

        private void RemovePicture()
        {
            pictureNote.ForeColor = Luna.Meta; pictureNote.Text = "Removing...";
            Async.Run(this, delegate { session.SetAvatar(null); return null; }, delegate(object o, Exception ex)
            {
                pictureNote.ForeColor = ex != null ? Luna.Busy : Luna.Meta;
                pictureNote.Text = ex != null ? ex.Message : "Picture removed.";
                picture.Invalidate();
            });
        }

        private void BuildSecurity()
        {
            Panel p = NewPage("Security", "Hearth only connects over https to servers on the internet, and checks the server's certificate with Windows.");
            pages[3] = p;
            Label l = new Label(); l.Text = "Certificates you chose to trust (pinned):"; l.SetBounds(16, 72, 320, 14); p.Controls.Add(l);
            pinList = new ListBox();
            pinList.SetBounds(16, 90, 316, 120);
            p.Controls.Add(pinList);
            GlossButton rem = new GlossButton(); rem.Text = "Stop trusting"; rem.SetBounds(16, 216, 110, 24);
            rem.Click += new EventHandler(delegate
            {
                string sel = pinList.SelectedItem as string;
                if (sel == null) return;
                string host = sel.Split(' ')[0];
                settings.Remove("tls.pin." + host);
                settings.Save();
                PinStore.Reload(settings);
                RefreshPins();
            });
            p.Controls.Add(rem);
            Label n = new Label(); n.SetBounds(16, 254, 320, 70); n.ForeColor = Luna.Meta;
            n.Text = "A pin is added only when you confirm a certificate fingerprint in the sign-in dialog. It applies to that exact certificate: if the server's certificate changes, Hearth asks again.";
            p.Controls.Add(n);
            RefreshPins();
        }

        private void RefreshPins()
        {
            pinList.Items.Clear();
            foreach (string k in settings.Keys())
            {
                if (!k.StartsWith("tls.pin.")) continue;
                string fp = settings.Get(k, "");
                pinList.Items.Add(k.Substring(8) + "  " + (fp.Length > 16 ? fp.Substring(0, 16) + "..." : fp));
            }
        }

        private void BuildEncryption()
        {
            Panel p = NewPage("Encryption", "End-to-end encrypted rooms. The server only ever stores ciphertext.");
            pages[4] = p;
            encStatus = new Label();
            encStatus.SetBounds(16, 70, 316, 100);
            p.Controls.Add(encStatus);
            GlossButton check = new GlossButton(); check.Text = "Check again"; check.SetBounds(16, 178, 96, 24);
            check.Click += new EventHandler(delegate { RunKeys(false, false); });
            GlossButton create = new GlossButton(); create.Text = "Create / join"; create.SetBounds(118, 178, 96, 24);
            create.Click += new EventHandler(delegate { RunKeys(true, false); });
            GlossButton rotate = new GlossButton(); rotate.Text = "Rotate key"; rotate.SetBounds(220, 178, 96, 24);
            rotate.Click += new EventHandler(delegate { RunKeys(false, true); });
            p.Controls.AddRange(new Control[] { check, create, rotate });
            Label l = new Label(); l.Text = "Legacy passphrase (older rooms only)"; l.SetBounds(16, 222, 316, 14); p.Controls.Add(l);
            passphrase = new LunaTextBox(); passphrase.SetBounds(16, 240, 220, 21); passphrase.UseSystemPasswordChar = true; p.Controls.Add(passphrase);
            GlossButton set = new GlossButton(); set.Text = "Unlock"; set.SetBounds(244, 238, 84, 24);
            set.Click += new EventHandler(UnlockPassphrase);
            p.Controls.Add(set);
            RefreshEnc();
        }

        private void BuildCalls()
        {
            Panel p = NewPage("Calls", "Voice and video calls.");
            pages[5] = p;
            string why = Hearth.Calls.CallSupport.WhyNot();
            Label l = new Label();
            l.SetBounds(16, 70, 320, 70);
            l.Text = why == null ? "Calls are available on this computer (" + Hearth.Calls.CallSupport.WindowsName() + ")." : why;
            l.ForeColor = why == null ? Luna.ReadGreen : Luna.Busy;
            p.Controls.Add(l);
            GlossButton dev = new GlossButton();
            dev.Text = "Microphone and speakers...";
            dev.SetBounds(16, 150, 190, 26);
            dev.Enabled = why == null;
            dev.Click += new EventHandler(delegate { using (DeviceForm d = new DeviceForm(settings, null)) d.ShowDialog(this); });
            p.Controls.Add(dev);
            Label n = new Label();
            n.SetBounds(16, 226, 320, 70);
            n.ForeColor = Luna.Meta;
            n.Text = "Cameras are read through DirectShow and screens with GDI, so sharing works on every Windows that can place calls. Echo cancellation and noise suppression are on. Camera quality changes your own outgoing picture only.";
            p.Controls.Add(n);
            Label cq = new Label();
            cq.Text = "Camera quality";
            cq.SetBounds(16, 196, 110, 16);
            p.Controls.Add(cq);
            camQuality = new ComboBox();
            camQuality.DropDownStyle = ComboBoxStyle.DropDownList;
            camQuality.Items.AddRange(new object[]
            {
                "Automatic (recommended)",
                "High - 720p, 30 a second",
                "Standard - 540p, 30 a second",
                "Data saver - 360p, 15 a second",
            });
            camQuality.SelectedIndex = Math.Max(0, Math.Min(3, settings.CamQuality));
            camQuality.SetBounds(130, 192, 220, 21);
            camQuality.Enabled = why == null;
            p.Controls.Add(camQuality);
        }

        private void BuildAbout()
        {
            Panel p = NewPage("About", "Hearth for Windows, a native client.");
            pages[6] = p;
            Label t = new Label();
            t.SetBounds(16, 70, 316, 200);
            t.Text = "Hearth for Windows: " + Hearth.App.AppVersion.Current + "\r\n" +
                "Server: " + session.Server + "\r\n" +
                ".NET runtime: " + Environment.Version + "\r\n" +
                "Windows: " + Environment.OSVersion.Version + "\r\n" +
                "Display scale: " + (int)Math.Round(Dpi.Factor * 100) + "%" + (Dpi.Aware ? " (DPI aware)" : " (not DPI aware)") + "\r\n" +
                "Emoji pack: " + (Emoji.PackAvailable ? Emoji.Catalog.Count + " in the picker, others fetched from the server when needed" : "not found, using system glyphs") + "\r\n" +
                "Data folder: " + Paths.Dir;
            p.Controls.Add(t);
        }

        private void RefreshEnc()
        {
            E2eeKeys k = session.Keys;
            if (k == null) { encStatus.Text = "Not available."; return; }
            string s;
            switch (k.Status)
            {
                case "ready": s = "Ready. This device holds the group key (id " + k.LatestKid + ")."; break;
                case "waiting": s = "Waiting. Another device holds the group key; open Hearth there and it will add this one."; break;
                default: s = "No group key yet. Press Create / join to start the encrypted group from this device."; break;
            }
            encStatus.Text = s + "\r\n\r\nDevice " + k.DeviceId + "\r\nPrivate key stored " + (k.UsedDpapi ? "protected with Windows DPAPI." : "in your profile folder (DPAPI not available).") +
                (k.Passphrase != null ? "\r\nLegacy passphrase unlocked (id " + k.Passphrase.Kid + ")." : "");
        }

        private void RunKeys(bool create, bool rotate)
        {
            encStatus.Text = "Working...";
            Async.Run(this, delegate
            {
                if (rotate) session.Keys.Rotate(session.Api); else session.Keys.Ensure(session.Api, create);
                return null;
            }, delegate(object o, Exception ex)
            {
                RefreshEnc();
                if (ex != null) encStatus.Text += "\r\n\r\n" + ex.Message;
            });
        }

        private void UnlockPassphrase(object sender, EventArgs e)
        {
            string pw = passphrase.Text;
            if (pw.Length == 0) return;
            encStatus.Text = "Deriving the key (Argon2id, 64 MB, a few seconds)...";
            Async.Run(this, delegate { session.Keys.SetPassphrase(pw); return null; }, delegate(object o, Exception ex)
            {
                passphrase.Text = "";
                RefreshEnc();
                if (ex != null) encStatus.Text += "\r\n\r\n" + ex.Message;
            });
        }

        public void ShowPage(int i)
        {
            for (int k = 0; k < pages.Length; k++) if (pages[k] != null) pages[k].Visible = k == i;
            if (categories.SelectedIndex != i) categories.SelectedIndex = i;
        }

        private void Apply()
        {
            settings.StartMinimized = startMin.Checked;
            settings.CloseToTray = closeTray.Checked;
            settings.ShowTimestamps = stamps.Checked;
            settings.AutoUpdate = autoUpdate.Checked;
            settings.BalloonNotify = balloon.Checked;
            settings.BalloonPreview = balloonText.Checked;
            settings.FlashTaskbar = flash.Checked;
            settings.QuietWhenBusy = quietBusy.Checked;
            settings.SoundMessage = sMsg.Checked;
            settings.SoundNudge = sNudge.Checked;
            settings.SoundOnline = sOnline.Checked;
            settings.SoundStyle = soundStyle.SelectedIndex;
            settings.SoundVolume = volume.Value;
            if (camQuality != null) settings.CamQuality = camQuality.SelectedIndex;
            ApplySound();
            settings.StartWithWindows = startup.Checked;
            Native.SetStartWithWindows(startup.Checked);
            settings.Save();
            string dn = displayName.Text.Trim();
            if (dn.Length > 0 && session.Me != null && dn != session.Me.DisplayName)
            {
                Async.Run(this, delegate { session.UpdateProfile(dn); return null; }, null);
            }
            if (Applied != null) Applied(this, EventArgs.Empty);
        }
    }
}
