using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using Timer = System.Windows.Forms.Timer;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Model;

namespace Hearth.UI
{
    /// <summary>
    /// hearth.exe --shot DIR --server URL --user U --pass P [--room NAME]: drives
    /// the real windows through sign-in, contacts, a chat and the options, and saves
    /// PNGs of each (screen captures, so the real window frame is included). A
    /// debugging aid for reviewing the look; it is not part of normal use.
    /// </summary>
    public sealed class Shots
    {
        private readonly AppController app;
        private readonly string dir;
        private readonly string server, user, pass, roomName;
        private readonly Timer timer = new Timer();
        private bool busy;
        private int step;
        private int wait;
        private ChatForm chat;
        private string callRoom = "";
        private Session peer;
        private Hearth.Calls.CallEngine peerEngine;
        private Form callForm;

        public Shots(AppController app, string[] args)
        {
            this.app = app;
            dir = Arg(args, "--shot", "shots");
            server = Arg(args, "--server", "http://localhost:8097");
            user = Arg(args, "--user", "me");
            pass = Arg(args, "--pass", "password123");
            roomName = Arg(args, "--room", "Alex");
            Directory.CreateDirectory(dir);
            timer.Interval = 500;
            timer.Tick += new EventHandler(Tick);
        }

        private static string Arg(string[] a, string name, string fallback)
        {
            int i = Array.IndexOf(a, name);
            return i >= 0 && i + 1 < a.Length ? a[i + 1] : fallback;
        }

        public void Start()
        {
            timer.Start();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        public static void Capture(Form f, string path)
        {
            f.Activate();
            Application.DoEvents();
            Thread.Sleep(250);
            Application.DoEvents();
            Rectangle r = f.Bounds;
            using (Bitmap b = new Bitmap(r.Width, r.Height))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    IntPtr hdc = g.GetHdc();
                    bool ok = PrintWindow(f.Handle, hdc, 2);
                    g.ReleaseHdc(hdc);
                    if (!ok) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                }
                b.Save(path, ImageFormat.Png);
            }
            using (Bitmap c = new Bitmap(f.ClientSize.Width, f.ClientSize.Height))
            {
                f.DrawToBitmap(c, new Rectangle(0, 0, c.Width, c.Height));
                c.Save(path.Replace(".png", "-client.png"), ImageFormat.Png);
            }
        }

        private void Tick(object sender, EventArgs e)
        {
            if (busy) return;
            busy = true;
            try { Step(); }
            catch (Exception ex) { Hearth.App.Paths.Log("shot step " + step + " failed: " + ex); step = 99; }
            finally { busy = false; }
        }

        private void Step()
        {
            if (wait > 0) { wait--; return; }
            Session s = app.CurrentSession;
            switch (step)
            {
                case 0:
                    {
                        SignInForm f = app.SignInWindow;
                        if (f == null) return;
                        f.Server.Text = server;
                        f.User.Text = user;
                        f.Location = new Point(60, 40);
                        Capture(f, Path.Combine(dir, "signin.png"));
                        app.DoSignIn(server, user, pass, false);
                        step = 1;
                        wait = 5;
                        return;
                    }
                case 1:
                    {
                        if (app.ContactsWindow == null || s == null || s.Me == null) return;
                        ContactsForm c = app.ContactsWindow;
                        c.Location = new Point(40, 30);
                        c.Size = new Size(320, 640);
                        wait = 4;
                        step = 2;
                        return;
                    }
                case 2:
                    {
                        Capture(app.ContactsWindow, Path.Combine(dir, "contacts.png"));
                        {
                            // the narrowest the window can be: the menu bar must overflow into a chevron, not clip
                            ContactsForm cf = app.ContactsWindow;
                            Size keep = cf.Size;
                            cf.Size = new Size(cf.MinimumSize.Width, keep.Height);
                            Application.DoEvents();
                            Capture(cf, Path.Combine(dir, "contacts-narrow.png"));
                            cf.Size = keep;
                            Application.DoEvents();
                            // stretched step by step, as when the window is dragged wider: nothing may be cut off or left behind
                            foreach (int w in new int[] { 420, 560, 760, 1000, 1300 })
                            {
                                cf.Size = new Size(w, keep.Height);
                                Application.DoEvents();
                                Capture(cf, Path.Combine(dir, "contacts-w" + w + ".png"));
                            }
                            cf.Size = keep;
                            Application.DoEvents();
                            // a drag: many small steps, painting in between, so anything that is not redrawn after each step shows as a leftover
                            for (int w = keep.Width; w <= 1100; w += 6)
                            {
                                cf.Size = new Size(w, keep.Height);
                                Application.DoEvents();
                            }
                            Capture(cf, Path.Combine(dir, "contacts-dragged.png"));
                            cf.WindowState = FormWindowState.Maximized;
                            Application.DoEvents();
                            Application.DoEvents();
                            Capture(cf, Path.Combine(dir, "contacts-maximised.png"));
                            cf.WindowState = FormWindowState.Normal;
                            Application.DoEvents();
                            cf.Size = keep;
                            Application.DoEvents();
                        }
                        RoomInfo target = null;
                        foreach (RoomInfo r in s.Rooms()) if (r.Title(s.Me.Id) == roomName) target = r;
                        if (target == null && s.Rooms().Count > 0) target = s.Rooms()[0];
                        if (target == null) { step = 99; return; }
                        chat = app.OpenChat(target.Id, true);
                        chat.Location = new Point(380, 30);
                        chat.Size = new Size(640, 640);
                        step = 3;
                        wait = 16;
                        return;
                    }
                case 3:
                    Capture(chat, Path.Combine(dir, "chat.png"));
                    chat.ScrollTop();
                    Capture(chat, Path.Combine(dir, "chat-top.png"));
                    chat.ScrollPixels(430);
                    Capture(chat, Path.Combine(dir, "chat-mid.png"));
                    chat.ScrollPixels(430);
                    Capture(chat, Path.Combine(dir, "chat-mid2.png"));
                    step = 4;
                    return;
                case 4:
                    {
                        EmojiPicker ep = new EmojiPicker();
                        ep.StartPosition = FormStartPosition.Manual;
                        ep.Location = new Point(400, 250);
                        ep.Show(chat);
                        wait = 4;
                        step = 5;
                        return;
                    }
                case 5:
                    {
                        foreach (Form f in Application.OpenForms) if (f is EmojiPicker) { Capture(f, Path.Combine(dir, "picker.png")); f.Close(); break; }
                        RoomInfo grp = null;
                        foreach (RoomInfo r in s.Rooms()) if (r.Title(s.Me.Id) == "Weekend plans") grp = r;
                        if (grp != null)
                        {
                            ChatForm gf = app.OpenChat(grp.Id, true);
                            gf.Location = new Point(420, 60);
                            gf.Size = new Size(620, 600);
                            chat = gf;
                        }
                        step = 6;
                        wait = 10;
                        return;
                    }
                case 6:
                    {
                        Capture(chat, Path.Combine(dir, "group-chat.png"));
                        GroupForm gd = new GroupForm(s, chat.RoomId);
                        gd.StartPosition = FormStartPosition.Manual;
                        gd.Location = new Point(300, 100);
                        gd.Show();
                        Capture(gd, Path.Combine(dir, "group-details.png"));
                        gd.Close();
                        List<UserInfo> others = new List<UserInfo>(s.Users());
                        NewGroupForm ng = new NewGroupForm(others);
                        ng.StartPosition = FormStartPosition.Manual;
                        ng.Location = new Point(300, 100);
                        ng.Show();
                        Capture(ng, Path.Combine(dir, "new-group.png"));
                        ng.Close();
                        InviteForm inv = new InviteForm(s);
                        inv.StartPosition = FormStartPosition.Manual;
                        inv.Location = new Point(300, 100);
                        inv.Show();
                        step = 7;
                        wait = 6;
                        return;
                    }
                case 7:
                    {
                        foreach (Form f in Application.OpenForms) if (f is InviteForm) { Capture(f, Path.Combine(dir, "invite.png")); f.Close(); break; }
                        SearchForm sf = new SearchForm(s);
                        sf.StartPosition = FormStartPosition.Manual;
                        sf.Location = new Point(200, 120);
                        sf.Show();
                        sf.RunQuery("hike");
                        step = 8;
                        wait = 8;
                        return;
                    }
                case 8:
                    {
                        foreach (Form f in Application.OpenForms) if (f is SearchForm) { Capture(f, Path.Combine(dir, "search.png")); f.Close(); break; }
                        OptionsForm o = new OptionsForm(app.Prefs, s);
                        o.StartPosition = FormStartPosition.Manual;
                        o.Location = new Point(200, 120);
                        o.Show();
                        Capture(o, Path.Combine(dir, "options.png"));
                        o.ShowPage(2);
                        Capture(o, Path.Combine(dir, "options-account.png"));
                        o.Close();
                        step = 20;
                        return;
                    }
                case 20:
                    {
                        // the smaller dialogs: message boxes, certificate pin, forward, microphone and speakers, the status menu
                        Form[] extra = new Form[] {
                            LunaMessageBox.Preview("Delete this message for everyone?", "Hearth", MessageBoxButtons.YesNo, MessageBoxIcon.Question),
                            LunaMessageBox.Preview("You are already in a call. Leave it before starting another.", "Voice calls", MessageBoxButtons.OK, MessageBoxIcon.Information),
                            new PinForm("demo.example", "AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89", "The certificate chain could not be verified."),
                            new ForwardForm(s, ""),
                            new DeviceForm(app.Prefs, new Hearth.Calls.CallEngine()) };
                        string[] names = new string[] { "msgbox-yesno", "msgbox-ok", "pin", "forward", "devices" };
                        for (int i = 0; i < extra.Length; i++)
                        {
                            extra[i].StartPosition = FormStartPosition.Manual;
                            extra[i].Location = new Point(120 + i * 30, 60 + i * 30);
                            extra[i].Show();
                            Capture(extra[i], Path.Combine(dir, names[i] + ".png"));
                            extra[i].Close();
                        }
                        {
                            // the logon window with remembered people (tiles) and with the plain form
                            RememberedPerson p1 = new RememberedPerson();
                            p1.Server = server; p1.Id = "a"; p1.Token = "t"; p1.Username = s.Me.Username; p1.DisplayName = s.Me.DisplayName; p1.AvatarColor = s.Me.AvatarColor; p1.LastUsed = 2;
                            RememberedPerson p2 = new RememberedPerson();
                            p2.Server = server; p2.Id = "b"; p2.Token = "t"; p2.Username = "alex"; p2.DisplayName = "Alex Rivera"; p2.AvatarColor = "#d9712b"; p2.LastUsed = 1;
                            SignInForm lf = new SignInForm();
                            lf.SetPeople(new List<RememberedPerson>(new RememberedPerson[] { p1, p2 }));
                            lf.StartPosition = FormStartPosition.Manual;
                            lf.Location = new Point(520, 40);
                            lf.Show();
                            Capture(lf, Path.Combine(dir, "logon-tiles.png"));
                            lf.ShowTiles(false);
                            Capture(lf, Path.Combine(dir, "logon-other-user.png"));
                            lf.Close();
                        }
                        {
                            // the call window while sharing (indicator, Stop sharing, Share screen button) and the ringing window
                            string rid0 = s.Rooms()[0].Id;
                            CallForm cfm = new CallForm(s, rid0, "Native Tester", false);
                            cfm.StartPosition = FormStartPosition.Manual;
                            cfm.Location = new Point(300, 60);
                            cfm.Show();
                            cfm.MarkConnected();
                            cfm.SetSharing(true);
                            Capture(cfm, Path.Combine(dir, "call-sharing.png"));
                            cfm.SetSharing(false);
                            Capture(cfm, Path.Combine(dir, "call-window-idle.png"));
                            // the frame must repaint completely after the call UI changes the layout: wider, maximised, restored
                            cfm.Width += 90;
                            Capture(cfm, Path.Combine(dir, "call-resized.png"));
                            cfm.WindowState = FormWindowState.Maximized;
                            Capture(cfm, Path.Combine(dir, "call-maximised.png"));
                            cfm.WindowState = FormWindowState.Normal;
                            Capture(cfm, Path.Combine(dir, "call-restored.png"));
                            cfm.Close();
                            IncomingCallForm inc = new IncomingCallForm(s, rid0, s.Me, "Native Tester", null);
                            inc.Show();
                            for (int q = 0; q < 6; q++) { Application.DoEvents(); Thread.Sleep(80); }
                            Capture(inc, Path.Combine(dir, "call-ringing.png"));
                            inc.Close();
                        }
                        {
                            UpdateNotice un = new UpdateNotice("1.0.1", "Faster video, a spammable nudge.");
                            un.Show();
                            for (int q = 0; q < 5; q++) { Application.DoEvents(); Thread.Sleep(60); }
                            Capture(un, Path.Combine(dir, "update-notice.png"));
                            un.Close();
                        }
                        ContactsForm cf2 = app.ContactsWindow;
                        cf2.Location = new Point(40, 30);
                        cf2.Activate();
                        Application.DoEvents();
                        ContextMenu sm = new ContextMenu();
                        foreach (string id in new string[] { "online", "away", "busy", "invisible" }) sm.MenuItems.Add(StatusIcons.MenuItem(id, null));
                        sm.MenuItems[1].Checked = true;
                        Timer shotTimer = new Timer();
                        shotTimer.Interval = 700;
                        shotTimer.Tick += new EventHandler(delegate
                        {
                            shotTimer.Stop();
                            Rectangle r = new Rectangle(cf2.Left + 60, cf2.Top + 70, 220, 140);
                            using (Bitmap b = new Bitmap(r.Width, r.Height))
                            {
                                using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                                b.Save(Path.Combine(dir, "status-menu.png"), ImageFormat.Png);
                            }
                            SendKeys.Send("{ESC}");
                        });
                        shotTimer.Start();
                        sm.Show(cf2, new Point(60, 40));
                        step = Array.IndexOf(Environment.GetCommandLineArgs(), "--shot-calls") >= 0 ? 9 : 99;
                        return;
                    }
                case 9:
                    {
                        // the other account starts a call: the ringing window appears
                        RoomInfo dm = null;
                        foreach (RoomInfo r in s.Rooms()) if (r.Kind == "dm") dm = r;
                        callRoom = dm.Id;
                        peer = ProtocolSelfTest.SecondSession(server, user, pass);
                        peer.Load();
                        peer.StartRealtime();
                        wait = 4;
                        step = 10;
                        return;
                    }
                case 10:
                    {
                        s.EndCall(callRoom);
                        step = 101;
                        wait = 3;
                        return;
                    }
                case 101:
                    {
                        peer.StartCall(callRoom);
                        step = 11;
                        wait = 6;
                        return;
                    }
                case 11:
                    {
                        foreach (Form f in Application.OpenForms) if (f is IncomingCallForm) { Capture(f, Path.Combine(dir, "call-incoming.png")); break; }
                        // the peer joins the room with a quiet tone, we answer
                        CallToken pt = peer.Api.GetCallToken(callRoom);
                        peerEngine = new Hearth.Calls.CallEngine();
                        Hearth.Calls.CallOptions po = new Hearth.Calls.CallOptions();
                        po.UseDevices = false; po.TestToneHz = 600; po.TestToneAmplitude = 0.02;
                        peerEngine.Join(pt.Url, pt.Token, po);
                        peer.AcceptCall(callRoom);
                        app.Calls.AnswerIncoming(callRoom);
                        step = 12;
                        wait = 10;
                        return;
                    }
                case 12:
                    {
                        foreach (Form f in Application.OpenForms) if (f is CallForm) { callForm = f; f.Location = new Point(200, 80); }
                        if (callForm != null) Capture(callForm, Path.Combine(dir, "call-window.png"));
                        peerEngine.StartTestCamera(320, 240);
                        app.Calls.ToggleCameraNow();
                        step = 102;
                        wait = 8;
                        return;
                    }
                case 102:
                    {
                        if (callForm != null) Capture(callForm, Path.Combine(dir, "call-video.png"));
                        peerEngine.SetMuted(true);
                        step = 13;
                        wait = 4;
                        return;
                    }
                case 13:
                    {
                        if (callForm != null) Capture(callForm, Path.Combine(dir, "call-window-peer-muted.png"));
                        app.Calls.ToggleMuteNow();
                        step = 14;
                        wait = 4;
                        return;
                    }
                case 14:
                    {
                        if (callForm != null) Capture(callForm, Path.Combine(dir, "call-window-both-muted.png"));
                        Capture(app.ContactsWindow, Path.Combine(dir, "contacts-in-call.png"));
                        app.Calls.Leave();
                        peerEngine.Leave();
                        peer.EndCall(callRoom);
                        peer.Stop();
                        step = 99;
                        wait = 4;
                        return;
                    }
                default:
                    timer.Stop();
                    app.ExitApp();
                    return;
            }
        }
    }
}
