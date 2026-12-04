using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Hearth.E2ee;
using Hearth.UI;

namespace Hearth.App
{
    /// <summary>Offline checks of the client's own rules: server addresses, settings, window memory, start with Windows.</summary>
    public static class AppSelfTest
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        public static void Run(Checks c)
        {
            CallResourceSelfTest.Run(c);
            c.Section("Link preview cache recovery");
            DateTime previewTime = new DateTime(2026, 10, 24);
            LinkPreviewCache previewCache = new LinkPreviewCache(new PreviewClock(delegate { return previewTime; }));
            Hearth.Model.LinkPreview cachedPreview;
            previewCache.Set("temporary failure", new Hearth.Model.LinkPreview());
            c.Ok("an empty preview is briefly cached to avoid repeated requests", previewCache.TryGet("temporary failure", out cachedPreview));
            previewTime = previewTime.AddSeconds(31);
            c.Ok("a temporary preview failure is retried after thirty seconds", !previewCache.TryGet("temporary failure", out cachedPreview));
            Hearth.Model.LinkPreview goodPreview = new Hearth.Model.LinkPreview(); goodPreview.Title = "Recovered title";
            previewCache.Set("temporary failure", goodPreview);
            c.Ok("a later successful preview replaces the failure", previewCache.TryGet("temporary failure", out cachedPreview) && cachedPreview.Title == "Recovered title");
            previewTime = previewTime.AddMinutes(16);
            c.Ok("successful previews also expire so updated metadata can load", !previewCache.TryGet("temporary failure", out cachedPreview));
            for (int i = 0; i < 300; i++) previewCache.Set("url-" + i, goodPreview);
            c.Ok("preview memory is bounded", previewCache.Count == 256);
            previewCache.Clear();
            c.Ok("sign-out clears cached previews", previewCache.Count == 0);
            c.Section("Your own camera picture");
            using (Bitmap canvas = new Bitmap(40, 10))
            using (Graphics mg = Graphics.FromImage(canvas))
            {
                mg.Clear(Color.White);
                Rectangle tile = new Rectangle(0, 0, 40, 10);
                GraphicsState mirrored = CallParticipantList.BeginMirror(mg, tile);
                mg.FillRectangle(Brushes.Red, 0, 0, 10, 10); // drawn at the left of the tile
                mg.Restore(mirrored);
                mg.FillRectangle(Brushes.Blue, 0, 0, 5, 5); // drawn after restoring: not flipped
                c.Ok("a picture drawn at the left of your own tile comes out at the right", canvas.GetPixel(35, 5).ToArgb() == Color.Red.ToArgb() && canvas.GetPixel(5, 8).ToArgb() == Color.White.ToArgb());
                c.Ok("restoring puts drawing back to normal", canvas.GetPixel(2, 2).ToArgb() == Color.Blue.ToArgb());
            }
            using (Bitmap canvas2 = new Bitmap(60, 10))
            using (Graphics mg2 = Graphics.FromImage(canvas2))
            {
                mg2.Clear(Color.White);
                Rectangle second = new Rectangle(20, 0, 30, 10); // a tile that does not start at the left edge flips around its own centre
                GraphicsState st = CallParticipantList.BeginMirror(mg2, second);
                mg2.FillRectangle(Brushes.Red, 20, 0, 5, 10);
                mg2.Restore(st);
                c.Ok("a tile away from the left edge flips around its own centre", canvas2.GetPixel(47, 5).ToArgb() == Color.Red.ToArgb() && canvas2.GetPixel(22, 5).ToArgb() == Color.White.ToArgb());
            }
            c.Section("Server address rules");
            string err;
            c.Eq("bare public host gets https", ServerUrl.Normalize("chat.example.com", out err), "https://chat.example.com");
            c.Eq("bare localhost gets http", ServerUrl.Normalize("localhost:8097", out err), "http://localhost:8097");
            c.Eq("private LAN address may use http", ServerUrl.Normalize("http://192.168.1.20:8080", out err), "http://192.168.1.20:8080");
            c.Eq("10.x may use http", ServerUrl.Normalize("http://10.0.0.5", out err), "http://10.0.0.5");
            c.Eq("172.16 may use http", ServerUrl.Normalize("http://172.16.4.1", out err), "http://172.16.4.1");
            c.Ok("172.32 is public, http refused", ServerUrl.Normalize("http://172.32.0.1", out err) == null && err.IndexOf("https") >= 0);
            c.Ok("public host over http is refused", ServerUrl.Normalize("http://call.cdsrv.com", out err) == null);
            c.Ok("public IP over http is refused", ServerUrl.Normalize("http://8.8.8.8", out err) == null);
            c.Eq("single-label name (a NAS) may use http", ServerUrl.Normalize("http://omv", out err), "http://omv");
            c.Eq("https is always fine", ServerUrl.Normalize("https://call.cdsrv.com/", out err), "https://call.cdsrv.com");
            c.Ok("garbage is refused", ServerUrl.Normalize("ftp://x", out err) == null);
            c.Ok("empty is refused", ServerUrl.Normalize("  ", out err) == null);

            c.Section("Nudge sound (the web client's nudge.mp3)");
            byte[] nw = Hearth.UI.Sounds.NudgeWav(1.0);
            // A build without assets\nudge.wav (the recording is Microsoft's and is not handed out with the source) synthesises the nudge instead.
            if (nw == null) Console.WriteLine("  skipped: this build has no nudge recording (assets\\nudge.wav), the nudge is synthesised");
            else c.Ok("the nudge sound is embedded", nw.Length > 1000);
            if (nw != null)
            {
                int di = 12;
                while (di + 8 < nw.Length && !(nw[di] == 'd' && nw[di + 1] == 'a' && nw[di + 2] == 't' && nw[di + 3] == 'a')) di += 8 + BitConverter.ToInt32(nw, di + 4);
                byte[] pcm = new byte[BitConverter.ToInt32(nw, di + 4)];
                Array.Copy(nw, di + 8, pcm, 0, pcm.Length);
                System.Security.Cryptography.SHA256Managed sha = new System.Security.Cryptography.SHA256Managed();
                string hex = BitConverter.ToString(sha.ComputeHash(pcm)).Replace("-", "").ToLowerInvariant();
                Console.WriteLine("  decoded sample data: " + pcm.Length + " bytes, sha256 " + hex);
                c.Ok("16-bit PCM, 44.1 kHz stereo", BitConverter.ToInt16(nw, 20) == 1 && BitConverter.ToInt16(nw, 34) == 16 && BitConverter.ToInt32(nw, 24) == 44100 && BitConverter.ToInt16(nw, 22) == 2);
                c.Ok("the samples are exactly what ffmpeg decodes from web/public/assets/sounds/nudge.mp3", hex == "f064d74a4ffeea09fb24d5584df58ad51399b62d808054e8a7230a302840fd27");
            }
            c.Section("Popups stay tied to their window (status picker, emoticon picker)");
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                Hearth.UI.Dpi.Init();
                string[] kinds = new string[] { "status", "emoticons" };
                string[] ways = new string[] { "owner minimised", "owner closed", "owner hidden", "another window activated", "Escape" };
                foreach (string kind in kinds)
                {
                    foreach (string way in ways)
                    {
                        if (kind == "emoticons" && way == "Escape") continue; // the emoticon picker has no Escape-to-close of its own besides losing focus: covered by "another window"
                        System.Windows.Forms.Form owner = new System.Windows.Forms.Form();
                        Hearth.UI.Headless.Apply(owner);
                        owner.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                        owner.Location = new System.Drawing.Point(60, 60);
                        owner.Size = new System.Drawing.Size(500, 400);
                        System.Windows.Forms.Button anchor = new System.Windows.Forms.Button();
                        anchor.SetBounds(20, 300, 80, 24);
                        owner.Controls.Add(anchor);
                        System.Windows.Forms.Form other = new System.Windows.Forms.Form();
                        Hearth.UI.Headless.Apply(other);
                        other.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                        other.Location = new System.Drawing.Point(700, 60);
                        other.Size = new System.Drawing.Size(200, 150);
                        owner.Show();
                        other.Show();
                        owner.Activate();
                        for (int i = 0; i < 6; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        System.Windows.Forms.Form popup;
                        if (kind == "status")
                        {
                            Hearth.UI.StatusPopup sp = new Hearth.UI.StatusPopup("online");
                            sp.ShowBelow(owner, anchor, new System.Drawing.Point(0, anchor.Height));
                            popup = sp;
                        }
                        else
                        {
                            Hearth.UI.EmojiPicker ep = new Hearth.UI.EmojiPicker();
                            ep.ShowNear(owner, anchor);
                            popup = ep;
                        }
                        for (int i = 0; i < 6; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                        bool opened = popup.Visible && popup.IsHandleCreated && popup.Owner == owner && !popup.ShowInTaskbar && !popup.TopMost;
                        IntPtr h = popup.Handle;
                        if (way == "owner minimised") owner.WindowState = System.Windows.Forms.FormWindowState.Minimized;
                        else if (way == "owner closed") owner.Close();
                        else if (way == "owner hidden") owner.Hide();
                        else if (way == "another window activated") other.Activate();
                        else SendMessage(h, 0x0100, (IntPtr)0x1B, IntPtr.Zero); // WM_KEYDOWN, VK_ESCAPE straight to the popup: SendKeys goes to whatever window is in front, which a hidden test window never is
                        for (int i = 0; i < 10; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(40); }
                        bool gone = popup.IsDisposed || !popup.Visible;
                        c.Ok(kind + " popup opens owned by its window, no taskbar button, not topmost; after \"" + way + "\" it is gone", opened && gone);
                        if (!popup.IsDisposed) popup.Close();
                        if (!owner.IsDisposed) owner.Close();
                        other.Close();
                    }
                }
            }

            c.Section("Settings and window memory");
            string tmp = Path.Combine(Path.GetTempPath(), "hearth-settings-" + Guid.NewGuid().ToString("N") + ".ini");
            Settings s = new Settings(tmp);
            c.Ok("defaults: close to tray on", s.CloseToTray);
            s.CloseToTray = false;
            s.SoundNudge = false;
            s.Set("account.user", "me");
            Rectangle on = Screen.PrimaryScreen.WorkingArea;
            s.SaveBounds("chat-x", new Rectangle(on.X + 40, on.Y + 40, 500, 420), true);
            s.SaveBounds("chat-off", new Rectangle(on.Right + 5000, on.Y + 5000, 500, 420), false);
            s.Save();
            Settings again = new Settings(tmp);
            c.Ok("options persist", !again.CloseToTray && !again.SoundNudge && again.SoundMessage && again.Get("account.user", "") == "me");
            bool max;
            Rectangle r = again.LoadBounds("chat-x", out max);
            c.Ok("window rectangle persists", r.Width == 500 && r.Height == 420 && max);
            c.Ok("a rectangle on a screen that is gone is ignored", again.LoadBounds("chat-off", out max).IsEmpty);
            File.Delete(tmp);

            c.Section("Camera quality (what mode the camera is asked for)");
            c.Eq("automatic asks for 640 wide", Hearth.Calls.CamQuality.TargetWidth(Hearth.Calls.CamQuality.Auto).ToString(), "640");
            c.Eq("automatic asks for 360 high", Hearth.Calls.CamQuality.TargetHeight(Hearth.Calls.CamQuality.Auto).ToString(), "360");
            c.Eq("automatic asks for 30 a second", Hearth.Calls.CamQuality.TargetFps(Hearth.Calls.CamQuality.Auto).ToString(), "30");
            c.Eq("high asks for 720p", Hearth.Calls.CamQuality.TargetWidth(Hearth.Calls.CamQuality.High) + "x" + Hearth.Calls.CamQuality.TargetHeight(Hearth.Calls.CamQuality.High), "1280x720");
            c.Eq("standard asks for 540p", Hearth.Calls.CamQuality.TargetWidth(Hearth.Calls.CamQuality.Standard) + "x" + Hearth.Calls.CamQuality.TargetHeight(Hearth.Calls.CamQuality.Standard), "960x540");
            c.Eq("data saver asks for 360p at 15 a second", Hearth.Calls.CamQuality.TargetWidth(Hearth.Calls.CamQuality.Saver) + "x" + Hearth.Calls.CamQuality.TargetHeight(Hearth.Calls.CamQuality.Saver) + " at " + Hearth.Calls.CamQuality.TargetFps(Hearth.Calls.CamQuality.Saver), "640x360 at 15");
            c.Eq("a rate of 30 a second caps the frame interval at 333333", Hearth.Calls.CamQuality.MaxFrameInterval(Hearth.Calls.CamQuality.Auto).ToString(), "333333");
            c.Eq("data saver caps it at 666666", Hearth.Calls.CamQuality.MaxFrameInterval(Hearth.Calls.CamQuality.Saver).ToString(), "666666");
            c.Eq("an out-of-range choice falls back to automatic", Hearth.Calls.CamQuality.Clamp(99).ToString(), "0");
            // The same camera offering three modes: each choice must pick its own.
            c.Ok("high picks the 720p mode", Hearth.Calls.CamQuality.Score(1280, 720, 30, Hearth.Calls.CamQuality.High) > Hearth.Calls.CamQuality.Score(640, 360, 30, Hearth.Calls.CamQuality.High));
            c.Ok("standard picks the 540p mode", Hearth.Calls.CamQuality.Score(960, 540, 30, Hearth.Calls.CamQuality.Standard) > Hearth.Calls.CamQuality.Score(1280, 720, 30, Hearth.Calls.CamQuality.Standard));
            c.Ok("data saver picks the 360p mode", Hearth.Calls.CamQuality.Score(640, 360, 30, Hearth.Calls.CamQuality.Saver) > Hearth.Calls.CamQuality.Score(1280, 720, 30, Hearth.Calls.CamQuality.Saver));
            c.Ok("automatic still prefers the small fast mode", Hearth.Calls.CamQuality.Score(640, 360, 30, Hearth.Calls.CamQuality.Auto) > Hearth.Calls.CamQuality.Score(1280, 720, 30, Hearth.Calls.CamQuality.Auto));
            c.Ok("a 60 a second mode is no better than a 30 a second one", Hearth.Calls.CamQuality.Score(640, 360, 60, Hearth.Calls.CamQuality.Auto) == Hearth.Calls.CamQuality.Score(640, 360, 30, Hearth.Calls.CamQuality.Auto));
            c.Ok("a mode below the target beats one far above it", Hearth.Calls.CamQuality.Score(640, 360, 30, Hearth.Calls.CamQuality.Standard) > Hearth.Calls.CamQuality.Score(1920, 1080, 30, Hearth.Calls.CamQuality.Standard));
            c.Ok("a tiny mode is never chosen", double.IsNegativeInfinity(Hearth.Calls.CamQuality.Score(160, 120, 30, Hearth.Calls.CamQuality.Auto)));
            c.Ok("a mode with no frame rate is never chosen", double.IsNegativeInfinity(Hearth.Calls.CamQuality.Score(640, 360, 0, Hearth.Calls.CamQuality.Auto)));

            c.Section("Start with Windows (HKCU Run key)");
            bool before = Native.GetStartWithWindows();
            c.Ok("registry key can be written", Native.SetStartWithWindows(true) && Native.GetStartWithWindows());
            c.Ok("and removed again", Native.SetStartWithWindows(false) && !Native.GetStartWithWindows());
            if (before) Native.SetStartWithWindows(true);

            c.Section("Transfer bar geometry");
            c.Ok("zero bytes draws no fill at all", Hearth.UI.ChatView.PendingFillWidth(100, 0, 100, 0) == 0);
            c.Ok("half the bytes draws half the track", Hearth.UI.ChatView.PendingFillWidth(100, 50, 100, 0) == 50);
            c.Ok("more bytes than declared never overshoot the track", Hearth.UI.ChatView.PendingFillWidth(100, 250, 100, 0) == 100);
            c.Ok("finishing keeps the track full while the reply is in flight", Hearth.UI.ChatView.PendingFillWidth(100, 40, 100, 1) == 100);
            c.Ok("an unknown length draws no fill", Hearth.UI.ChatView.PendingFillWidth(100, 10, 0, 0) == 0);
            c.Ok("a failed send clears the fill", Hearth.UI.ChatView.PendingFillWidth(100, 90, 100, 2) == 0);
        }

        public static int RunAlone()
        {
            Checks c = new Checks();
            Run(c);
            Console.WriteLine("app: " + c.Passed + " passed, " + c.Failed + " failed");
            return c.Failed == 0 ? 0 : 1;
        }
    }
}
