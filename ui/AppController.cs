using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using Hearth.App;
using Hearth.E2ee;
using Hearth.Model;

namespace Hearth.UI
{
    /// <summary>
    /// Owns the application's windows, the tray icon and the notification policy:
    /// sign-in, the contacts window, one chat window per conversation, balloons,
    /// taskbar flashing and sounds.
    /// </summary>
    public sealed class AppController : ApplicationContext
    {
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);

        private readonly Settings settings = Settings.Open();
        private UpdateManager updates;
        private readonly Control sync = new Control();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly Dictionary<string, ChatForm> chats = new Dictionary<string, ChatForm>();
        private readonly Timer unreadTimer = new Timer();
        private CallController calls;
        private SignInForm signIn;
        private ContactsForm contacts;
        private Session session;
        private bool exiting;
        private bool startMinimized;
        private string balloonRoom = "";
        private Icon iconPlain, iconUnread;
        private bool lastUnread;
        private bool trayHintShown;
        private MenuItem statusMenu;

        public Session CurrentSession { get { return session; } }
        public CallController Calls { get { return calls; } }
        public ContactsForm ContactsWindow { get { return contacts; } }
        public SignInForm SignInWindow { get { return signIn; } }
        public Settings Prefs { get { return settings; } }

        public AppController(string[] args)
        {
            LoadPins();
            string sch = Environment.GetEnvironmentVariable("HEARTH_SCHEME");
            string drk = Environment.GetEnvironmentVariable("HEARTH_DARK");
            Scheme.Apply(!string.IsNullOrEmpty(sch) ? sch : settings.Get("ui.scheme", "msn"), (!string.IsNullOrEmpty(drk) ? drk : settings.Get("ui.dark", "0")) == "1");
            Luna.Recolor();
            Remembered.Store = settings;
            sync.CreateControl();
            IntPtr force = sync.Handle;
            Pictures.Owner = sync;
            startMinimized = Array.IndexOf(args, "--minimized") >= 0 || settings.StartMinimized && settings.Get("account.cookie", "").Length > 0;

            iconPlain = MakeTrayIcon(false);
            iconUnread = MakeTrayIcon(true);
            tray.Icon = iconPlain;
            tray.Text = "Hearth";
            tray.Visible = !Headless.On;
            // on every way out the tray icon is removed and the windows are closed (a stale icon would stay until the mouse passes over it)
            AppDomain.CurrentDomain.ProcessExit += new EventHandler(delegate { CleanUpOnExit(); });
            AppDomain.CurrentDomain.UnhandledException += new UnhandledExceptionEventHandler(delegate { CleanUpOnExit(); });
            tray.DoubleClick += new EventHandler(delegate { ShowContacts(); });
            tray.BalloonTipClicked += new EventHandler(OnBalloonClicked);
            BuildTrayMenu();

            unreadTimer.Interval = 1500;
            unreadTimer.Tick += new EventHandler(delegate { UpdateTray(); });
            unreadTimer.Start();

            bool shot = HasFlag(args, "--shot");
            int li = Array.IndexOf(args, "--login");
            ShowSignIn(!shot && (settings.Get("account.cookie", "").Length > 0 || Remembered.List().Count > 0) && !HasFlag(args, "--no-resume"));
            StartCycleTest();
            if (shot)
            {
                Shots sh = new Shots(this, args);
                sh.Start();
            }
            else if (li >= 0 && li + 3 < args.Length)
            {
                // test aid: sign in without typing (used by the notification checks)
                DoSignIn(args[li + 1], args[li + 2], args[li + 3], false);
            }
        }

        private static bool HasFlag(string[] args, string f)
        {
            return Array.IndexOf(args, f) >= 0;
        }

        // ------------------------------------------------------------ tray

        private Icon MakeTrayIcon(bool unread)
        {
            using (Bitmap b = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    Luna.DrawButterfly(g, new Rectangle(0, 0, 32, 32));
                    if (unread)
                    {
                        using (SolidBrush w = new SolidBrush(Color.White)) g.FillEllipse(w, 17, 17, 15, 15);
                        using (SolidBrush r = new SolidBrush(Luna.Badge)) g.FillEllipse(r, 19, 19, 11, 11);
                    }
                }
                IntPtr h = b.GetHicon();
                Icon tmp = Icon.FromHandle(h);
                Icon copy = (Icon)tmp.Clone();
                tmp.Dispose();
                DestroyIcon(h);
                return copy;
            }
        }

        private void BuildTrayMenu()
        {
            ContextMenu m = new ContextMenu();
            m.MenuItems.Add(new MenuItem("Open Hearth", new EventHandler(delegate { ShowContacts(); })));
            statusMenu = new MenuItem("Status");
            string[] ids = new string[] { "online", "away", "busy", "invisible" };
            foreach (string id in ids)
            {
                string sid = id;
                statusMenu.MenuItems.Add(StatusIcons.MenuItem(id, new EventHandler(delegate
                {
                    if (session != null) Async.Run(sync, delegate { session.SetPresence(sid, null); return null; }, null);
                })));
            }
            m.MenuItems.Add(statusMenu);
            m.MenuItems.Add(new MenuItem("Options...", new EventHandler(delegate { ShowOptions(); })));
            m.MenuItems.Add(new MenuItem("-"));
            m.MenuItems.Add(new MenuItem("Sign out", new EventHandler(delegate { SignOut(); })));
            m.MenuItems.Add(new MenuItem("Exit", new EventHandler(delegate { ExitApp(); })));
            m.Popup += new EventHandler(delegate
            {
                bool inSession = session != null && contacts != null;
                statusMenu.Enabled = inSession;
                if (inSession && session.Me != null)
                {
                    foreach (MenuItem mi in statusMenu.MenuItems) mi.Checked = mi.Text == Luna.StatusLabel(session.Me.Status);
                }
            });
            tray.ContextMenu = m;
        }

        private void UpdateTray()
        {
            int unread = session != null ? session.TotalUnread() : 0;
            bool has = unread > 0;
            if (has != lastUnread)
            {
                tray.Icon = has ? iconUnread : iconPlain;
                lastUnread = has;
            }
            string t = session == null ? "Hearth (signed out)" : "Hearth" + (unread > 0 ? " - " + unread + " unread" : "") + (session.Connected ? "" : " (offline)");
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
        }

        // ------------------------------------------------------------ sign in

        private void ShowSignIn(bool tryResume)
        {
            if (signIn != null) { signIn.Show(); signIn.Activate(); return; }
            signIn = new SignInForm();
            signIn.Server.Text = settings.Get("account.server", "");
            signIn.User.Text = settings.Get("account.user", "");
            signIn.Remember.Checked = settings.GetBool("account.remember", true);
            signIn.SignInRequested += new SignInHandler(DoSignIn);
            signIn.RememberedSignIn += new RememberedHandler(DoRememberedSignIn);
            signIn.ForgetRequested += new RememberedHandler(DoForget);
            signIn.SetPeople(Remembered.List());
            signIn.FormClosed += new FormClosedEventHandler(delegate
            {
                bool wasActive = signIn != null && contacts == null;
                signIn = null;
                if (wasActive && !exiting) ExitApp();
            });
            List<RememberedPerson> known = Remembered.List();
            if (tryResume && known.Count > 0 && settings.Get("account.autologin", "1") != "0")
            {
                // start-up sign-in as the person who used this computer last: the same as clicking their picture
                if (!startMinimized) signIn.Show();
                DoRememberedSignIn(known[0]);
            }
            else if (tryResume && Unprotect(settings.Get("account.cookie", "")).Length > 0)
            {
                signIn.SetBusy(true, "Signing in...");
                if (!startMinimized) signIn.Show();
                string cookie = Unprotect(settings.Get("account.cookie", ""));
                string server = settings.Get("account.server", "");
                if (cookie.Length == 0 || server.Length == 0)
                {
                    signIn.ShowError("");
                    return;
                }
                Session s = new Session(server);
                Async.Run(sync, delegate
                {
                    s.Resume(cookie);
                    s.Load();
                    return s;
                }, delegate(object o, Exception ex)
                {
                    if (ex != null)
                    {
                        if (signIn != null)
                        {
                            signIn.ShowError(ex is ApiException && ((ApiException)ex).Status == 401
                                ? "Your saved sign-in has expired. Please sign in again."
                                : "Could not sign in automatically: " + ex.Message);
                            signIn.Show();
                            signIn.Activate();
                        }
                        return;
                    }
                    Enter(s, true);
                });
            }
            else
            {
                signIn.Show();
            }
        }

        /// <summary>The label the server shows for this remembered device.</summary>
        private static string DeviceLabel() { return "Hearth for Windows on " + Environment.MachineName; }

        /// <summary>A small PNG of the person's picture for their tile (null when they have none).</summary>
        private static byte[] FaceBytes(Session s, UserInfo u)
        {
            if (u == null || u.Avatar.Length == 0) return null;
            try
            {
                byte[] raw = s.AvatarBytes(u.Avatar);
                using (MemoryStream ms = new MemoryStream(raw))
                using (Image img = Image.FromStream(ms))
                using (Bitmap small = new Bitmap(96, 96))
                {
                    using (Graphics g = Graphics.FromImage(small))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        Luna.DrawCover(g, img, new Rectangle(0, 0, 96, 96));
                    }
                    using (MemoryStream o = new MemoryStream()) { small.Save(o, System.Drawing.Imaging.ImageFormat.Png); return o.ToArray(); }
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>Asks the server to remember this device and keeps the secret (DPAPI-protected) with a tile for the person. Never the password.</summary>
        private static void RememberDevice(Session s, string server)
        {
            string id, token;
            s.Api.Remember(DeviceLabel(), out id, out token);
            RememberedPerson p = new RememberedPerson();
            p.Server = server;
            p.Id = id;
            p.Token = token;
            p.Username = s.Me.Username;
            p.DisplayName = s.Me.DisplayName;
            p.AvatarColor = s.Me.AvatarColor;
            p.Avatar = FaceBytes(s, s.Me);
            p.LastUsed = Remembered.Now();
            Remembered.Save(p);
        }

        public void DoRememberedSignIn(RememberedPerson p)
        {
            Paths.Log("remembered sign-in for " + p.Username + " on " + p.Server);
            if (signIn != null) signIn.SetBusy(true, "Signing in as " + (p.DisplayName.Length > 0 ? p.DisplayName : p.Username) + "...");
            Session s = new Session(p.Server);
            Async.Run(sync, delegate
            {
                string next;
                s.SignInRemembered(p.Id, p.Token, out next);
                Remembered.Rotate(p.Server, p.Id, next, Remembered.Now()); // the secret just used is spent: keep the new one before anything else
                s.Load();
                return s;
            }, delegate(object o, Exception ex)
            {
                if (signIn == null) return;
                if (ex != null)
                {
                    ApiException ae = ex as ApiException;
                    if (ae != null && ae.Fingerprint.Length > 0 && AskToPin(ae)) { DoRememberedSignIn(p); return; }
                    if (ae != null && ae.Status == 401)
                    {
                        Remembered.Remove(p.Server, p.Id);
                        signIn.SetPeople(Remembered.List());
                        signIn.ShowError("This computer no longer remembers " + p.Username + ". Sign in with your password.");
                        signIn.Show();
                        return;
                    }
                    signIn.ShowError("Could not sign in: " + ex.Message);
                    signIn.Show();
                    signIn.Activate();
                    return;
                }
                settings.Set("account.server", p.Server);
                settings.Set("account.user", p.Username);
                settings.Set("account.autologin", "1");
                settings.Remove("account.cookie");
                settings.Save();
                Enter(s, false);
            });
        }

        public void DoForget(RememberedPerson p)
        {
            Remembered.Remove(p.Server, p.Id);
            if (signIn != null) signIn.SetPeople(Remembered.List());
            Async.Run(sync, delegate { new Api(p.Server).Forget(p.Id, p.Token); return null; }, null);
        }

        public void DoSignIn(string server, string user, string password, bool remember)
        {
            Paths.Log("sign-in started for " + server);
            Session s = new Session(server);
            Async.Run(sync, delegate
            {
                s.SignIn(user, password);
                if (remember)
                {
                    try { RememberDevice(s, server); }
                    catch (Exception rex) { Paths.Log("remember this computer failed: " + rex.Message); }
                }
                s.Load();
                return s;
            }, delegate(object o, Exception ex)
            {
                Paths.Log("sign-in finished: " + (ex == null ? "ok" : ex.Message) + (signIn == null ? " (no sign-in window)" : ""));
                if (signIn == null) return;
                if (ex != null)
                {
                    ApiException ae = ex as ApiException;
                    if (ae != null && ae.Fingerprint.Length > 0 && AskToPin(ae))
                    {
                        DoSignIn(server, user, password, remember);
                        return;
                    }
                    signIn.ShowError(ex.Message);
                    return;
                }
                settings.Set("account.server", server);
                settings.Set("account.user", user);
                settings.SetBool("account.remember", remember);
                settings.Remove("account.cookie"); // the session cookie is no longer kept: the remembered tile is
                settings.Set("account.autologin", remember ? "1" : "0");
                settings.Save();
                Enter(s, false);
            });
        }

        /// <summary>
        /// Windows could not verify the server certificate chain. That is expected on old
        /// systems whose crypto library cannot check modern certificates (Windows XP cannot
        /// verify ECDSA chains), so the user can pin this exact certificate after comparing
        /// its fingerprint with the server owner. Anything else is refused.
        /// </summary>
        private bool AskToPin(ApiException ae)
        {
            string fp = ae.Fingerprint;
            string shown = "";
            for (int i = 0; i < fp.Length; i += 2) shown += (i > 0 ? ":" : "") + fp.Substring(i, Math.Min(2, fp.Length - i));
            string text = "Windows could not verify the certificate of " + ae.CertHost + ".\n\n" +
                ae.Message + "\n\nSHA-256 fingerprint of the certificate:\n" + shown + "\n\n" +
                "Only continue if you have checked this fingerprint with the owner of the server. " +
                "Trust this exact certificate for " + ae.CertHost + " from now on?";
            if (LunaMessageBox.Show(signIn, text, "Untrusted certificate", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return false;
            }
            settings.Set("tls.pin." + ae.CertHost.ToLowerInvariant(), fp);
            settings.Save();
            LoadPins();
            return true;
        }

        private void LoadPins()
        {
            System.Collections.Generic.Dictionary<string, string> pins = new System.Collections.Generic.Dictionary<string, string>();
            foreach (string k in settings.Keys())
            {
                if (k.StartsWith("tls.pin.")) pins[k.Substring(8)] = settings.Get(k, "");
            }
            Hearth.Net.Transport.Pins = pins;
        }

        private static string Protect(string plain)
        {
            try
            {
                return "D:" + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception)
            {
                return "P:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
            }
        }

        private static string Unprotect(string stored)
        {
            try
            {
                if (stored.StartsWith("D:")) return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored.Substring(2)), null, DataProtectionScope.CurrentUser));
                if (stored.StartsWith("P:")) return Encoding.UTF8.GetString(Convert.FromBase64String(stored.Substring(2)));
            }
            catch (Exception)
            {
            }
            return "";
        }

        private void Enter(Session s, bool resumed)
        {
            session = s;
            session.Sync = sync;
            Emoji.Fetcher = delegate(string path) { return s.Api.Download(path); };
            session.Changed += new SessionHandler(OnSession);
            updates = new UpdateManager(sync, settings);
            updates.InCall = new BoolFunc(delegate { return CallController.InCallRoomId.Length > 0; });
            updates.Owner = new FormFunc(delegate { return contacts; });
            updates.Message += new EventHandler<UpdateMessageArgs>(delegate(object us, UpdateMessageArgs ua)
            {
                if (ua.Dialog) LunaMessageBox.Show(contacts, ua.Text, ua.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                else tray.ShowBalloonTip(5000, ua.Title, ua.Text, ToolTipIcon.Info);
            });
            updates.RestartRequested += new EventHandler(delegate { ExitApp(); });
            updates.Start(s);
            if (cycleTimer == null) StartCycleTest();
            contacts = new ContactsForm(session, settings);
            contacts.OpenRequested += new ContactHandler(OnOpenContact);
            contacts.SignOutRequested += new EventHandler(delegate { SignOut(); });
            contacts.CheckUpdatesRequested += new EventHandler(delegate { if (updates != null) updates.CheckNow(true); });
            contacts.ExitRequested += new EventHandler(delegate { ExitApp(); });
            contacts.OptionsRequested += new EventHandler(delegate { ShowOptions(); });
            contacts.NewGroupRequested += new EventHandler(delegate { NewGroup(); });
            calls = new CallController(session, sync, settings);
            calls.Notify += new NotifyHandler(delegate(string title, string text, string room)
            {
                if (!settings.BalloonNotify) return;
                balloonRoom = room;
                tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);
            });
            contacts.CallRequested += new ContactHandler(OnCallContact);
            contacts.SearchRequested += new EventHandler(delegate { ShowSearch(); });
            contacts.InviteRequested += new EventHandler(delegate { ShowInvite(); });
            contacts.ContactManagerRequested += new EventHandler(delegate { ShowContactManager(); });
            contacts.FormClosing += new FormClosingEventHandler(OnContactsClosing);
            MainForm = contacts;
            if (signIn != null)
            {
                SignInForm old = signIn;
                signIn = null;
                old.Close();
            }
            if (startMinimized)
            {
                contacts.ShowInTaskbar = false;
                contacts.WindowState = FormWindowState.Minimized;
                contacts.Show();
                contacts.Hide();
                contacts.ShowInTaskbar = true;
            }
            else
            {
                contacts.Show();
            }
            startMinimized = false;
            session.StartRealtime();
            UpdateTray();
        }

        private void OnContactsClosing(object sender, FormClosingEventArgs e)
        {
            Paths.Log("contacts closing: reason=" + e.CloseReason + " exiting=" + exiting + " closeToTray=" + settings.CloseToTray);
            if (exiting || e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.ApplicationExitCall) return;
            if (settings.CloseToTray)
            {
                e.Cancel = true;
                contacts.Hide();
                if (!trayHintShown && settings.BalloonNotify)
                {
                    trayHintShown = true;
                    tray.ShowBalloonTip(4000, "Hearth is still running", "Double-click the butterfly in the tray to open it again.", ToolTipIcon.Info);
                }
            }
            else
            {
                ExitApp();
            }
        }

        public void ShowContacts()
        {
            if (contacts == null)
            {
                if (signIn != null) { signIn.Show(); signIn.Activate(); }
                return;
            }
            if (!contacts.Visible) contacts.Show();
            if (contacts.WindowState == FormWindowState.Minimized) contacts.WindowState = FormWindowState.Normal;
            contacts.Activate();
            contacts.BringToFront();
        }

        // ---- test hook: HEARTH_TEST_CYCLES=N HEARTH_TEST_SERVER/USER/PASS: sign in (remembering), then N times open a chat, a popup and a nudge, sign out, and sign in again
        // by clicking the remembered person; logs each cycle with handle and thread counts (see tests\signout-cycles.sh)
        private Timer cycleTimer;
        private int cyclePhase = -1, cycleNo, cycleWait;

        private readonly List<WeakReference> cycleSessions = new List<WeakReference>();
        private readonly List<WeakReference> cycleForms = new List<WeakReference>();

        private void StartCycleTest()
        {
            int total;
            if (!int.TryParse(Environment.GetEnvironmentVariable("HEARTH_TEST_CYCLES"), out total) || total <= 0) return;
            cycleTimer = new Timer();
            cycleTimer.Interval = 1500;
            cycleTimer.Tick += new EventHandler(delegate
            {
                try
                {
                    if (cyclePhase == -1)
                    {
                        if (signIn == null) return;
                        cyclePhase = 0;
                        List<RememberedPerson> k0 = Remembered.List();
                        if (k0.Count > 0) { Paths.Log("CYCLE start: clicking the remembered person " + k0[0].Username); DoRememberedSignIn(k0[0]); }
                        else DoSignIn(Environment.GetEnvironmentVariable("HEARTH_TEST_SERVER"), Environment.GetEnvironmentVariable("HEARTH_TEST_USER"), Environment.GetEnvironmentVariable("HEARTH_TEST_PASS"), true);
                    }
                    else if (cyclePhase == 0)
                    {
                        if (session == null || contacts == null || session.Rooms().Count == 0) return;
                        RoomInfo r = session.Rooms()[0];
                        ChatForm cf = OpenChat(r.Id, true);
                        if (Environment.GetEnvironmentVariable("HEARTH_TEST_NOPOPUP") != "1")
                        {
                            StatusPopup sp = new StatusPopup("online");
                            sp.ShowBelow(contacts, contacts, new System.Drawing.Point(40, 60));
                            if (Environment.GetEnvironmentVariable("HEARTH_TEST_NOPOPUP") == "2") sp.Close(); // opened and used, then closed as a person would
                        }
                        session.QueueNudge(r.Id);
                        cf.Shake();
                        cyclePhase = 1;
                        cycleWait = 1;
                    }
                    else if (cyclePhase == 1)
                    {
                        if (cycleWait-- > 0) return;
                        cycleSessions.Add(new WeakReference(session));
                        cycleForms.Add(new WeakReference(contacts));
                        cycleForms.Add(new WeakReference(signIn));
                        SignOut();
                        cycleNo++;
                        System.Diagnostics.Process p = System.Diagnostics.Process.GetCurrentProcess();
                        Paths.Log("CYCLE " + cycleNo + " signed out: handles " + p.HandleCount + ", threads " + p.Threads.Count + ", private " + (p.PrivateMemorySize64 / 1048576) + " MB, tile(s) on the sign-in window: " + Remembered.List().Count);
                        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                        int sa = 0, fa = 0;
                        foreach (WeakReference w in cycleSessions) if (w.IsAlive) sa++;
                        string kinds = ""; foreach (WeakReference w in cycleForms) if (w.IsAlive) { fa++; Form af = w.Target as Form; kinds += (af == null ? "?" : af.GetType().Name + (af.IsDisposed ? "(disposed)" : "(open)")) + " "; }
                        Paths.Log("CYCLE " + cycleNo + " still alive after GC: " + sa + " of " + cycleSessions.Count + " sessions, " + fa + " of " + cycleForms.Count + " windows [" + kinds + "], handles " + p.HandleCount);
                        cyclePhase = 2;
                    }
                    else if (cyclePhase == 2)
                    {
                        if (cycleNo >= total) { Paths.Log("CYCLES DONE " + cycleNo); ExitApp(); return; }
                        List<RememberedPerson> known = Remembered.List();
                        if (signIn == null || known.Count == 0) { Paths.Log("CYCLE FAIL no sign-in window or no remembered person"); ExitApp(); return; }
                        DoRememberedSignIn(known[0]);
                        cyclePhase = 0;
                    }
                }
                catch (Exception ex) { Paths.Log("CYCLE TEST ERROR " + ex); }
            });
            cycleTimer.Start();
        }

        private void CleanUpOnExit()
        {
            try { tray.Visible = false; tray.Dispose(); } catch (Exception) { }
            try { foreach (Form f in new List<Form>(Application.OpenForms.Count > 0 ? ToArray(Application.OpenForms) : new Form[0])) { try { f.Close(); } catch (Exception) { } } } catch (Exception) { }
        }

        private static Form[] ToArray(FormCollection c) { Form[] a = new Form[c.Count]; for (int i = 0; i < a.Length; i++) a[i] = c[i]; return a; }

        public void SignOut()
        {
            if (session == null) return;
            Session s = session;
            session = null;
            if (updates != null) { updates.Stop(); updates = null; }
            settings.Remove("account.cookie");
            settings.Set("account.autologin", "0"); // signed out on purpose: the next start shows the people, it does not sign in
            settings.Save();
            s.Changed -= new SessionHandler(OnSession);
            Paths.Log("sign out: stopping the call");
            if (calls != null) { calls.Dispose(); calls = null; }
            Paths.Log("sign out: stopping the session");
            s.Stop();
            Async.Run(sync, delegate { s.Api.Logout(); return null; }, null);
            Paths.Log("sign out: closing windows");
            foreach (ChatForm c in new List<ChatForm>(chats.Values)) c.Close();
            chats.Clear();
            Pictures.Clear();
            if (contacts != null)
            {
                ContactsForm old = contacts;
                contacts = null;
                old.FormClosing -= new FormClosingEventHandler(OnContactsClosing);
                MainForm = null; // the contacts window is the main form: closing it while it is set ends the whole application (that was the sign-out "crash")
                old.Close();
            }
            Paths.Log("sign out: showing the sign-in window");
            ShowSignIn(false);
            UpdateTray();
            GC.Collect(); GC.WaitForPendingFinalizers(); // release the closed windows' and connections' handles now
            Paths.Log("sign out: done");
        }

        public void ExitApp()
        {
            if (exiting) return;
            exiting = true;
            tray.Visible = false;
            if (calls != null) { calls.Dispose(); calls = null; }
            if (session != null) session.Stop();
            foreach (ChatForm c in new List<ChatForm>(chats.Values)) c.Close();
            if (contacts != null) contacts.Close();
            if (signIn != null) signIn.Close();
            tray.Dispose();
            ExitThread();
        }

        // ------------------------------------------------------------ windows

        private void OnOpenContact(RoomInfo room, UserInfo user)
        {
            if (room != null) { OpenChat(room.Id, true); return; }
            if (user == null || session == null) return;
            Session s = session;
            Async.Run(sync, delegate { return s.OpenDm(user.Id); }, delegate(object o, Exception ex)
            {
                if (ex != null) { LunaMessageBox.Show(contacts, ex.Message, "Hearth", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                OpenChat(((RoomInfo)o).Id, true);
            });
        }

        private void OnCallContact(RoomInfo room, UserInfo user)
        {
            if (calls == null || session == null) return;
            if (room != null) { calls.Start(contacts, room.Id); return; }
            if (user == null) return;
            Session s = session;
            Async.Run(sync, delegate { return s.OpenDm(user.Id); }, delegate(object o, Exception ex)
            {
                if (ex != null) { LunaMessageBox.Show(contacts, ex.Message, "Hearth", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                if (calls != null) calls.Start(contacts, ((RoomInfo)o).Id);
            });
        }

        public ChatForm OpenChat(string roomId, bool activate)
        {
            ChatForm f;
            if (chats.TryGetValue(roomId, out f) && !f.IsDisposed)
            {
                if (activate)
                {
                    if (f.WindowState == FormWindowState.Minimized) f.WindowState = FormWindowState.Normal;
                    f.Show();
                    f.Activate();
                    f.FocusInput();
                }
                return f;
            }
            f = new ChatForm(session, settings, roomId);
            chats[roomId] = f;
            ChatForm callOwner = f;
            f.CallRequested += new EventHandler(delegate { if (calls != null) calls.Start(callOwner, callOwner.RoomId); });
            string rid = roomId;
            f.FormClosed += new FormClosedEventHandler(delegate { chats.Remove(rid); });
            if (activate)
            {
                f.Show();
                f.Activate();
            }
            else
            {
                f.WindowState = FormWindowState.Minimized;
                f.Show();
            }
            return f;
        }

        private void NewGroup()
        {
            if (session == null) return;
            List<UserInfo> others = new List<UserInfo>();
            foreach (UserInfo u in session.Users()) if (session.Me == null || u.Id != session.Me.Id) others.Add(u);
            others.Sort(delegate(UserInfo a, UserInfo b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
            using (NewGroupForm d = new NewGroupForm(others))
            {
                if (d.ShowDialog(contacts) != DialogResult.OK) return;
                if (d.GroupName.Length == 0) { LunaMessageBox.Show(contacts, "A group needs a name.", "Hearth"); return; }
                string name = d.GroupName;
                List<string> ids = d.SelectedIds();
                bool enc = d.Encrypted;
                Session s = session;
                Async.Run(sync, delegate { return s.CreateGroup(name, ids, enc); }, delegate(object o, Exception ex)
                {
                    if (ex != null) LunaMessageBox.Show(contacts, ex.Message, "Hearth", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    else OpenChat(((RoomInfo)o).Id, true);
                });
            }
        }

        private SearchForm searchForm;

        public void ShowSearch()
        {
            if (session == null) return;
            if (searchForm != null && !searchForm.IsDisposed)
            {
                searchForm.Show();
                searchForm.Activate();
                searchForm.FocusQuery();
                return;
            }
            searchForm = new SearchForm(session);
            searchForm.OpenRequested += new OpenMessageHandler(delegate(string roomId, string messageId)
            {
                ChatForm f = OpenChat(roomId, true);
                if (f != null && messageId.Length > 0) f.JumpTo(messageId);
            });
            searchForm.FormClosed += new FormClosedEventHandler(delegate { searchForm = null; });
            searchForm.Show();
            searchForm.FocusQuery();
        }

        public void ShowContactManager()
        {
            if (session == null) return;
            using (ContactManagerForm f = new ContactManagerForm(session))
            {
                f.ShowDialog(contacts);
            }
        }

        private int waitingRequests;

        public void ShowInvite()
        {
            if (session == null) return;
            using (InviteForm f = new InviteForm(session))
            {
                f.ShowDialog(contacts);
            }
        }

        public void ShowOptions()
        {
            if (session == null) return;
            OptionsForm o = new OptionsForm(settings, session);
            o.Applied += new EventHandler(delegate
            {
                foreach (ChatForm c in chats.Values) c.Invalidate(true);
            });
            Form owner = contacts != null && contacts.Visible ? (Form)contacts : null;
            o.ShowDialog(owner);
            o.Dispose();
        }

        private void OnBalloonClicked(object sender, EventArgs e)
        {
            if (balloonRoom.Length > 0 && session != null) OpenChat(balloonRoom, true);
            else ShowContacts();
        }

        // ------------------------------------------------------------ notifications

        private bool AnyChatForeground(string roomId)
        {
            ChatForm f;
            return chats.TryGetValue(roomId, out f) && f.IsViewing;
        }

        private void OnSession(SessionEvent e)
        {
            if (session == null) return;
            switch (e.Kind)
            {
                case SessionEventKind.Message:
                    if (!e.Mine && e.Message != null && !AnyChatForeground(e.RoomId)) NotifyMessage(e.Message);
                    break;
                case SessionEventKind.Nudge:
                    if (!e.Mine) NotifyNudge(e);
                    break;
                case SessionEventKind.Presence:
                    if (e.User != null && session.Me != null && e.User.Id != session.Me.Id && e.Text == "offline" &&
                        (e.User.Status == "online") && settings.SoundOnline)
                    {
                        Sounds.Play("online");
                    }
                    break;
                case SessionEventKind.Connection:
                    UpdateTray();
                    break;
                case SessionEventKind.Contacts:
                    {
                        List<UserInfo> waiting = session.IncomingRequests();
                        if (waiting.Count > waitingRequests && settings.BalloonNotify)
                        {
                            balloonRoom = "";
                            tray.ShowBalloonTip(5000, "Contact request", waiting[waiting.Count - 1].Name + " wants to add you. Open Contacts > Add a contact to answer.", ToolTipIcon.Info);
                        }
                        waitingRequests = waiting.Count;
                        break;
                    }
            }
        }

        private void NotifyMessage(Msg m)
        {
            RoomInfo room = session.Room(m.RoomId);
            if (room == null) return;
            if (settings.SoundMessage) Sounds.Play("message");
            ChatForm f = OpenChat(m.RoomId, false);
            if (settings.FlashTaskbar) Native.Flash(f);
            Paths.Log("notify message: room " + m.RoomId + " sound=" + settings.SoundMessage + " flash=" + settings.FlashTaskbar + " balloon=" + settings.BalloonNotify);
            UserInfo u = session.User(m.UserId);
            string who = u != null ? u.Name : "Someone";
            string title = room.Kind == "group" ? who + " in " + room.Title(session.Me.Id) : who;
            string body = Session.Display(m);
            if (body.Length == 0 && m.Attachments.Count > 0) body = "sent " + m.Attachments[0].Filename;
            if (m.Locked || m.Failed) body = "sent an encrypted message";
            if (body.Length > 120) body = body.Substring(0, 120) + "...";
            bool visibleUi = contacts != null && contacts.Visible && contacts.WindowState != FormWindowState.Minimized && Native.IsForeground(contacts);
            Paths.Log("balloon check: contactsVisible=" + (contacts != null && contacts.Visible) + " foreground=" + (contacts != null && Native.IsForeground(contacts)) + " visibleUi=" + visibleUi);
            if (settings.BalloonNotify && !visibleUi)
            {
                balloonRoom = m.RoomId;
                tray.ShowBalloonTip(5000, title, body, ToolTipIcon.Info);
                Paths.Log("balloon shown: " + title);
            }
            UpdateTray();
        }

        private void NotifyNudge(SessionEvent e)
        {
            if (settings.SoundNudge) Sounds.Play("nudge");
            ChatForm f = OpenChat(e.RoomId, false);
            if (settings.FlashTaskbar) Native.Flash(f);
            Paths.Log("notify nudge: room " + e.RoomId + " sound=" + settings.SoundNudge + " flash=" + settings.FlashTaskbar);
            if (settings.BalloonNotify && !Native.IsForeground(f))
            {
                balloonRoom = e.RoomId;
                tray.ShowBalloonTip(4000, (e.User != null ? e.User.Name : "Someone") + " sent you a nudge", "Click to answer.", ToolTipIcon.Info);
            }
        }
    }
}
