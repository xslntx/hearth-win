using System;
using System.Drawing;
using System.Windows.Forms;
using Hearth.App;

namespace Hearth.UI
{
    /// <summary>
    /// Finds, downloads, verifies and offers updates (see UpdateClient). Checks after sign-in and every 6 hours; with "Update automatically" the download
    /// happens in the background, either way the person only sees a small non-modal notice: Restart to update / Later. A running call is never interrupted:
    /// the notice waits until the call has ended. Everything slow runs on worker threads.
    /// </summary>
    public delegate bool BoolFunc();
    public delegate Form FormFunc();

    public sealed class UpdateManager
    {
        private readonly Control sync;
        private readonly Settings settings;
        private readonly Timer sixHours = new Timer();
        private readonly Timer retry = new Timer();
        private Timer first, manualCheck;
        private bool stopped;
        private Session session;
        private UpdateInfo info;
        private string staged = "";
        private bool busy, manual;
        private string downloading = "";
        private UpdateNotice notice;

        /// <summary>Ask the application to exit so that the updater can swap the files.</summary>
        public event EventHandler RestartRequested;
        /// <summary>A short message for the tray (balloon) and the Check for updates dialog.</summary>
        public event EventHandler<UpdateMessageArgs> Message;
        public BoolFunc InCall;
        public FormFunc Owner;

        public UpdateManager(Control sync, Settings settings)
        {
            this.sync = sync;
            this.settings = settings;
            sixHours.Interval = 6 * 60 * 60 * 1000;
            sixHours.Tick += new EventHandler(delegate { if (settings.AutoUpdate) CheckNow(false); });
            retry.Interval = 30000;
            retry.Tick += new EventHandler(delegate { if (!Deferred()) { retry.Stop(); ShowReady(); } });
        }

        public string Staged { get { return staged; } }
        public UpdateInfo Info { get { return info; } }

        public void Start(Session s)
        {
            session = s;
            sixHours.Start();
            if (Environment.GetEnvironmentVariable("HEARTH_TEST_MANUAL_UPDATE") == "1") // test aid: press Check for updates a few seconds after sign-in
            {
                Timer m = new Timer();
                manualCheck = m;
                m.Interval = 6000;
                m.Tick += new EventHandler(delegate { m.Stop(); m.Dispose(); CheckNow(true); });
                m.Start();
            }
            if (settings.AutoUpdate)
            {
                first = new Timer();
                first.Interval = 20000; // let the windows come up first
                first.Tick += new EventHandler(delegate { first.Stop(); first.Dispose(); CheckNow(false); });
                first.Start();
            }
        }

        public void Stop()
        {
            stopped = true;
            sixHours.Stop();
            retry.Stop();
            session = null;
            sixHours.Dispose();
            retry.Dispose();
            if (first != null) { first.Stop(); first.Dispose(); first = null; }
            if (manualCheck != null) { manualCheck.Stop(); manualCheck.Dispose(); manualCheck = null; }
            if (notice != null && !notice.IsDisposed) notice.Close();
        }

        private bool Deferred() { return InCall != null && InCall(); }

        private void Say(string title, string text, bool dialog)
        {
            EventHandler<UpdateMessageArgs> h = Message;
            if (h != null) h(this, new UpdateMessageArgs(title, text, dialog));
        }

        /// <summary>The Check for updates menu item (manual = true) and the timers (false).</summary>
        public void CheckNow(bool isManual)
        {
            Session s = session;
            if (s == null || busy) { if (isManual && busy) Say("Hearth updates", "An update check is already running.", true); return; }
            if (info != null && staged.Length > 0) { ShowReady(); return; }
            busy = true;
            manual = isManual;
            if (isManual) ShowStatus("Looking for updates...");
            Async.Run(sync, delegate
            {
                UpdateInfo u = UpdateClient.Check(s.Api);
                if (u == null) return null;
                downloading = u.Version;
                lastPct = -1;
                Progress("Downloading version " + u.Version + " (0%)...");
                string zip = UpdateClient.Download(s.Api, u, new EventHandler(OnProgress));
                string dir = UpdateClient.Stage(zip, u.Version);
                try { System.IO.File.Delete(zip); } catch (Exception) { }
                return new object[] { u, dir };
            }, delegate(object result, Exception ex)
            {
                try { Finished(result, ex); }
                catch (Exception fx) { busy = false; Paths.Log("update: could not show the result: " + fx); if (manual) Say("Hearth updates", "Hearth found an update but could not show it: " + fx.Message, true); }
            });
        }

        private void Finished(object result, Exception ex)
        {
            if (stopped) return; // an old session's download must not reopen a notice after sign-out
            {
                busy = false;
                if (ex != null)
                {
                    Paths.Log("update check failed: " + ex.Message);
                    if (manual) ShowStatus("Hearth could not check for updates: " + ex.Message);
                    return;
                }
                if (result == null)
                {
                    if (manual) ShowStatus("You have the newest version of Hearth (" + AppVersion.Current + ").");
                    return;
                }
                object[] r = (object[])result;
                info = (UpdateInfo)r[0];
                staged = (string)r[1];
                if (Deferred()) { retry.Start(); Say("Hearth update", "Version " + info.Version + " is ready. It will be offered after your call.", false); return; }
                ShowReady();
            }
        }

        private int lastPct = -1;

        private void OnProgress(object o, EventArgs e)
        {
            ProgressStream ps = (ProgressStream)o;
            int pct = ps.Total > 0 ? (int)(ps.Written * 100 / ps.Total) : 0;
            if (pct == lastPct) return;
            lastPct = pct;
            if (manual) Progress("Downloading version " + downloading + " (" + pct + "%)...");
        }

        /// <summary>From a worker thread: the text of the open notice follows the download.</summary>
        private void Progress(string text)
        {
            if (!manual) return;
            try { sync.BeginInvoke(new MethodInvoker(delegate { if (busy && !stopped) ShowStatus(text); })); } catch (Exception) { }
        }

        /// <summary>Shows a plain status in the notice (no Restart button): a manual check always answers where the person can see it.</summary>
        private void ShowStatus(string text)
        {
            if (!text.StartsWith("Downloading")) Paths.Log("update: notice says: " + text);
            if (notice == null || notice.IsDisposed)
            {
                Form owner = Owner != null ? Owner() : null;
                notice = new UpdateNotice("", "");
                notice.RestartClicked += new EventHandler(delegate { RestartNow(); });
                notice.Status(text);
                if (owner != null && owner.Visible) notice.Show(owner); else notice.Show();
            }
            else notice.Status(text);
            notice.BringToFront();
        }

        private void ShowReady()
        {
            if (stopped || info == null || staged.Length == 0) return;
            if (Deferred()) { retry.Start(); Say("Hearth update", "Version " + info.Version + " is ready. It will be offered after your call.", false); return; }
            Say("Hearth update", "A new version of Hearth is available (" + info.Version + ").", false);
            if (notice != null && !notice.IsDisposed) { notice.Ready(info.Version, info.Notes); notice.BringToFront(); Paths.Log("update: the notice offers " + info.Version + ", visible " + notice.Visible); return; }
            Form owner = Owner != null ? Owner() : null;
            notice = new UpdateNotice(info.Version, info.Notes);
            notice.RestartClicked += new EventHandler(delegate { RestartNow(); });
            if (owner != null && owner.Visible) notice.Show(owner); else notice.Show();
            notice.BringToFront();
            Paths.Log("update: the notice for " + info.Version + " is on screen at " + notice.Bounds + ", visible " + notice.Visible);
        }

        /// <summary>Starts the updater and asks the application to exit (the notice's Restart to update).</summary>
        public void RestartNow()
        {
            if (stopped || info == null || staged.Length == 0) return;
            // A call may have started after the update notice was shown.
            if (Deferred()) { retry.Start(); ShowStatus("The update is ready. It will be offered after your call."); return; }
            try
            {
                bool moved;
                string target = UpdateClient.TargetDir(out moved);
                if (moved) Say("Hearth update", "This folder is read-only, so the new version is installed under " + target + ". Start Hearth from there afterwards.", false);
                UpdateClient.LaunchUpdater(staged, info.Version, null);
            }
            catch (Exception ex)
            {
                Paths.Log("could not start the updater: " + ex.Message);
                Say("Hearth updates", "The update could not be installed: " + ex.Message, true);
                return;
            }
            EventHandler h = RestartRequested;
            if (h != null) h(this, EventArgs.Empty);
        }
    }

    public sealed class UpdateMessageArgs : EventArgs
    {
        public readonly string Title, Text;
        public readonly bool Dialog;
        public UpdateMessageArgs(string t, string x, bool d) { Title = t; Text = x; Dialog = d; }
    }

    /// <summary>The non-modal notice: "A new version of Hearth is available (x.y.z)" with Restart to update and Later.</summary>
    public sealed class UpdateNotice : LunaDialog
    {
        public event EventHandler RestartClicked;
        private string text;
        private GlossButton go, later;

        /// <summary>A plain message with only a Close button (checking, downloading, nothing new, a failure).</summary>
        public void Status(string t)
        {
            text = t;
            go.Visible = false;
            later.Text = "Close";
            Invalidate();
        }

        /// <summary>The update is downloaded, checked and unpacked: offer it.</summary>
        public void Ready(string version, string notes)
        {
            text = Message(version, notes);
            go.Visible = true;
            later.Text = "Later";
            Invalidate();
        }

        private static string Message(string version, string notes)
        {
            return "A new version of Hearth is available (" + version + ")." + (notes.Length > 0 ? "\n" + notes : "");
        }

        public UpdateNotice(string version, string notes) : base("Hearth update", 360, 128)
        {
            text = Message(version, notes);
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            go = Btn("Restart to update", 112, 82, 130, 26);
            go.Click += new EventHandler(delegate { Close(); if (RestartClicked != null) RestartClicked(this, EventArgs.Empty); });
            later = Btn("Later", 250, 82, 90, 26);
            later.Click += new EventHandler(delegate { Close(); });
            Controls.Add(go);
            Controls.Add(later);
            Dpi.Apply(this);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - Dpi.S(16), wa.Bottom - Height - Dpi.S(16));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Luna.DrawButterfly(g, new Rectangle(Dpi.S(14), Dpi.S(14), Dpi.S(40), Dpi.S(40)));
            TextRenderer.DrawText(g, text, Luna.Ui, new Rectangle(Dpi.S(66) + Origin.X, Dpi.S(14) + Origin.Y, Dpi.S(280), Dpi.S(60)), Luna.Ink, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        }
    }
}
