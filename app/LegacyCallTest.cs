using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;
using Hearth.Calls;
using Hearth.Legacy;
using Hearth.Model;
using Hearth.UI;

namespace Hearth.App
{
    /// <summary>
    /// hearth.exe --legacycall SERVER USER PASS SECONDS: the compatibility call path (Windows XP and 7) end to end against a scratch server with
    /// the bridge on, without a microphone or speakers: a generated 600 Hz tone goes up, what comes down is measured. It starts a call in the
    /// first direct conversation, mutes for 3 seconds in the middle (the bridge unpublishes the microphone and republishes it), and leaves.
    /// Prints RESULT lines; tests/legacy-client-e2e.mjs plays the other participant (440 Hz) and checks the other side.
    /// </summary>
    public static class LegacyCallTest
    {
        private sealed class FakeTiles : Hearth.UI.ITileSource
        {
            public bool Has(string identity, bool screen) { return identity.EndsWith(":peer"); }
            public bool Draw(System.Drawing.Graphics g, string identity, bool screen, System.Drawing.Rectangle r)
            {
                if (!Has(identity, screen)) return false;
                int w = r.Width, h = r.Width * 9 / 16;
                if (h > r.Height) { h = r.Height; w = h * 16 / 9; }
                System.Drawing.Rectangle d = new System.Drawing.Rectangle(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
                using (System.Drawing.Drawing2D.LinearGradientBrush b = new System.Drawing.Drawing2D.LinearGradientBrush(d, System.Drawing.Color.FromArgb(40, 120, 200), System.Drawing.Color.FromArgb(10, 40, 90), 45f)) g.FillRectangle(b, d);
                return true;
            }
        }

        /// <summary>hearth.exe --legacyshot FILE: the compatibility call window with two people, one with a camera picture, saved as a PNG (nothing is shown on screen).</summary>
        public static int Shot(string[] args)
        {
            Application.EnableVisualStyles();
            Dpi.Init();
            Scheme.Apply("msn", false);
            Luna.Recolor();
            Session s = new Session("http://localhost:1");
            CallForm f = new CallForm(s, "room", "Alex", false);
            f.UseLegacyLayout();
            f.SetTileSource(new FakeTiles());
            f.Show();
            for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(30); }
            f.MarkConnected();
            f.SetStatus("Connected (compatibility call: audio and small video, use a headset)");
            List<CallParticipant> list = new List<CallParticipant>();
            CallParticipant me = new CallParticipant(); me.Local = true; me.Identity = "u1:xp"; me.Name = "Me"; me.HasMic = true; me.Speaking = true; list.Add(me);
            CallParticipant al = new CallParticipant(); al.Identity = "u2:peer"; al.Name = "Alex"; al.HasMic = true; al.HasCamera = true; list.Add(al);
            f.SetPeople(list);
            for (int i = 0; i < 8; i++) { Application.DoEvents(); Thread.Sleep(30); }
            using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
            }
            Console.WriteLine("RESULT saved " + args[1]);
            f.Close();
            return 0;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private struct WAVEINCAPS { public ushort wMid, wPid; public uint vDriverVersion; [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname; public uint dwFormats; public ushort wChannels, wReserved1; }
        [System.Runtime.InteropServices.DllImport("winmm.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)] private static extern int waveInGetDevCaps(IntPtr dev, ref WAVEINCAPS caps, int size);
        [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern int waveInGetNumDevs();

        /// <summary>hearth.exe --micmeter [seconds]: lists the recording devices winmm sees and reports the loudness of what the default one delivers (speak or clap).</summary>
        public static int MicMeter(string[] args)
        {
            int seconds = args.Length > 1 ? int.Parse(args[1]) : 4;
            int n = waveInGetNumDevs();
            Console.WriteLine("RESULT recording devices: " + n);
            for (int i = 0; i < n; i++)
            {
                WAVEINCAPS caps = new WAVEINCAPS();
                waveInGetDevCaps((IntPtr)i, ref caps, System.Runtime.InteropServices.Marshal.SizeOf(typeof(WAVEINCAPS)));
                Console.WriteLine("RESULT   " + i + ": " + caps.szPname + " (winmm shortens names to 31 characters)");
            }
            WaveCapture cap = new WaveCapture();
            double peak = 0, sum = 0; long frames = 0;
            cap.Frame += new PcmHandler(delegate(short[] pcm)
            {
                double e = 0; foreach (short v in pcm) { e += (double)v * v; if (Math.Abs((int)v) > peak) peak = Math.Abs((int)v); }
                sum += Math.Sqrt(e / pcm.Length); frames++;
            });
            if (!cap.Start()) { Console.WriteLine("RESULT could not open the default recording device: " + cap.Error); return 2; }
            Thread.Sleep(seconds * 1000);
            cap.Stop();
            Console.WriteLine("RESULT default device delivered " + frames + " frames, peak " + peak + " of 32768, average level " + (frames > 0 ? (sum / frames).ToString("0.0") : "0"));
            return 0;
        }

        /// <summary>
        /// hearth.exe --echoreplay FILE [mu]: replays a recording made with HEARTH_LEGACY_ECHODUMP through the echo canceller, offline, and reports the
        /// level of the microphone before and after (over the last half of the recording). The canceller is deterministic given the recorded clock.
        /// </summary>
        public static int EchoReplay(string[] args)
        {
            double inE = 0, outE = 0; long cnt = 0;
            System.Collections.Generic.List<long> micClock = new System.Collections.Generic.List<long>();
            System.Collections.Generic.List<short[]> micFrames = new System.Collections.Generic.List<short[]>();
            System.Collections.Generic.List<long> farClock = new System.Collections.Generic.List<long>();
            System.Collections.Generic.List<short[]> farFrames = new System.Collections.Generic.List<short[]>();
            using (System.IO.BinaryReader r = new System.IO.BinaryReader(System.IO.File.OpenRead(args[1])))
            {
                while (r.BaseStream.Position < r.BaseStream.Length)
                {
                    byte t = r.ReadByte(); long at = r.ReadInt64(); int len = r.ReadInt32();
                    short[] f = new short[len];
                    for (int i = 0; i < len; i++) f[i] = r.ReadInt16();
                    if (t == 1) { farClock.Add(at); farFrames.Add(f); } else { micClock.Add(at); micFrames.Add(f); }
                }
            }
            Console.WriteLine("RESULT recording: " + micFrames.Count + " microphone frames, " + farFrames.Count + " far frames");
            string[] names = new string[] { "as shipped", "no adaptation (mu 0)", "mu 0.05", "mu 0.01", "as shipped, fixed delay 100 ms", "mu 0.05, fixed delay 100 ms" };
            float[] mus = new float[] { 0.25f, 0f, 0.05f, 0.01f, 0.25f, 0.05f };
            int[] fixedD = new int[] { -1, -1, -1, -1, 1600, 1600 };
            for (int v = 0; v < names.Length; v++)
            {
                EchoCanceller ec = new EchoCanceller();
                ec.Mu = mus[v];
                if (fixedD[v] >= 0) ec.UseFixedDelay(fixedD[v]);
                int fi = 0, half = micFrames.Count / 2;
                inE = 0; outE = 0; cnt = 0;
                for (int m = 0; m < micFrames.Count; m++)
                {
                    while (fi < farFrames.Count && farClock[fi] <= micClock[m]) { ec.ManualClock = farClock[fi]; ec.Far(farFrames[fi]); fi++; }
                    ec.ManualClock = micClock[m];
                    short[] o = ec.Process(micFrames[m]);
                    if (m >= half) { for (int i = 0; i < o.Length; i++) { inE += (double)micFrames[m][i] * micFrames[m][i]; outE += (double)o[i] * o[i]; cnt++; } }
                }
                double a = 10 * Math.Log10(Math.Max(1, inE / Math.Max(1, cnt)) / (32768.0 * 32768.0)), b = 10 * Math.Log10(Math.Max(1, outE / Math.Max(1, cnt)) / (32768.0 * 32768.0));
                Console.WriteLine("RESULT " + names[v] + ": microphone " + a.ToString("0.0") + " dBFS, after " + b.ToString("0.0") + " dBFS (change " + (b - a).ToString("0.0") + " dB); delay " + (ec.DelayKnown ? ec.DelayMs + " ms" : "not found") + ", coupling " + ec.Coupling.ToString("0.00") + ", |w|^2 " + ec.WeightEnergy.ToString("0.0000"));
            }
            return 0;
        }

        /// <summary>hearth.exe --cammeter [seconds]: opens the first camera the way a call does and reports its real picture size, the pictures per second it delivers, and what preparing one for sending costs.</summary>
        public static int CamMeter(string[] args)
        {
            int seconds = args.Length > 1 ? int.Parse(args[1]) : 5;
            Application.EnableVisualStyles();
            Control sync = new Control(); sync.CreateControl(); IntPtr hh = sync.Handle;
            if (args.Length > 2 && args[2] == "list") { Console.WriteLine(Hearth.Calls.DsCamera.Describe(0)); }
            Hearth.App.Settings meterSettings = Hearth.App.Settings.Open();
            int meterQuality = Hearth.Calls.CamQuality.Clamp(meterSettings.CamQuality);
            Hearth.Calls.Camera cam = new Hearth.Calls.Camera();
            if (!cam.Start(sync, 0, meterQuality)) { Console.WriteLine("RESULT camera could not be opened: " + cam.Error); return 2; }
            Console.WriteLine("RESULT camera: " + cam.Name + " (quality " + Hearth.Calls.CamQuality.ShortLabels[meterQuality] + ")");
            int frames = 0, w0 = 0, h0 = 0; long prepTicks = 0; long first = 0, last = 0; double brightness = 0;
            long tick0 = System.Diagnostics.Stopwatch.GetTimestamp();
            cam.Frame += new CameraFrameHandler(delegate(byte[] bgra, int w, int h)
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (frames == 0) first = now;
                last = now; w0 = w; h0 = h; frames++;
                long t = System.Diagnostics.Stopwatch.GetTimestamp();
                if (frames % 10 == 1) { long sum = 0; int cntp = 0; for (int i = 0; i < bgra.Length; i += 4 * 997) { sum += (bgra[i] + bgra[i + 1] * 6 + bgra[i + 2] * 3) / 10; cntp++; } brightness = (double)sum / cntp; }
                Jpeg.EncodeBgra(bgra, w, h, 320, 240, 60);
                prepTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t;
            });
            DateTime end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(10); }
            Console.WriteLine("RESULT camera clock: " + cam.Stats());
            Console.WriteLine("RESULT picture brightness " + brightness.ToString("0") + " of 255 (a well lit scene is 100 to 160)");
            cam.Stop();
            double span = frames > 1 ? (last - first) / (double)System.Diagnostics.Stopwatch.Frequency : 1;
            Console.WriteLine("RESULT delivered " + frames + " pictures of " + w0 + "x" + h0 + " in " + seconds + " s: " + (frames > 1 ? ((frames - 1) / span).ToString("0.0") : "0") + " pictures a second; preparing one for sending takes " + (frames > 0 ? (prepTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / frames).ToString("0.0") : "0") + " ms");
            return 0;
        }

        public static int Run(string[] args)
        {
            string server = args[1], user = args[2], pass = args[3];
            int seconds = args.Length > 4 ? int.Parse(args[4]) : 14;
            Application.EnableVisualStyles();
            Dpi.Init();
            Scheme.Apply("msn", false);
            Luna.Recolor();
            Session a = new Session(server);
            a.SignIn(user, pass);
            a.Load();
            a.StartRealtime();
            ProtocolSelfTest.WaitFor(delegate { return a.Connected; }, 8000);
            RoomInfo dm = null;
            foreach (RoomInfo r in a.Rooms()) if (r.Kind == "dm") { dm = r; break; }
            if (dm == null) { Console.WriteLine("RESULT no direct conversation"); return 2; }
            Pictures.Owner = new Control(); Pictures.Owner.CreateControl(); IntPtr hh = Pictures.Owner.Handle;
            Control sync = Pictures.Owner;
            a.StartCall(dm.Id);
            LegacyCallRunner run = new LegacyCallRunner(a, sync, dm.Id, "test");
            // HEARTH_LEGACY_REAL=1: the real microphone and speakers (for the hardware echo test); otherwise a generated tone and no devices
            run.TestToneHz = Environment.GetEnvironmentVariable("HEARTH_LEGACY_REAL") == "1" ? 0 : 600;
            run.NoEcho = Environment.GetEnvironmentVariable("HEARTH_LEGACY_NOAEC") == "1";
            run.TestVideo = Environment.GetEnvironmentVariable("HEARTH_LEGACY_TEST_VIDEO") == "1";
            bool finished = false;
            run.Finished += new EventHandler(delegate { finished = true; });
            run.Begin(false);
            Console.WriteLine("RESULT started");
            DateTime t0 = DateTime.UtcNow;
            bool muted = false, unmuted = false;
            int sawOthers = 0;
            while ((DateTime.UtcNow - t0).TotalSeconds < seconds && !finished)
            {
                Application.DoEvents();
                Thread.Sleep(20);
                double t = (DateTime.UtcNow - t0).TotalSeconds;
                if (run.Others.Count > sawOthers) sawOthers = run.Others.Count;
                if (!muted && t > seconds / 2.0 - 1.5) { muted = true; Console.WriteLine("RESULT muting at " + t.ToString("0.0")); run.ToggleMute(); }
                if (muted && !unmuted && t > seconds / 2.0 + 1.5) { unmuted = true; Console.WriteLine("RESULT unmuting at " + t.ToString("0.0")); run.ToggleMute(); }
            }
            string names = "";
            foreach (CallParticipant p in run.Others) names += p.Name + (p.HasMic ? "(mic)" : "(muted)") + " ";
            Console.WriteLine("RESULT joined=" + run.Joined + " others=" + sawOthers + " " + names.Trim());
            Console.WriteLine("RESULT heard " + run.Heard.Count + " samples, 440 Hz " + run.Heard.Ratio(440).ToString("0.000") + ", 600 Hz " + run.Heard.Ratio(600).ToString("0.000"));
            LegacyCallClient c = run.Client;
            if (c != null) Console.WriteLine("RESULT audio sent " + c.AudioSent + " received " + c.AudioReceived);
            if (c != null)
            {
                Console.WriteLine("RESULT video sent " + c.VideoSent + " tiles received " + c.TilesReceived);
                foreach (string id in c.TileIds())
                {
                    System.Drawing.Bitmap b = c.Tile(id);
                    if (b == null) continue;
                    long r = 0, g = 0, bl = 0; int n = 0;
                    for (int y = 0; y < b.Height; y += 8) for (int x = 0; x < b.Width; x += 8) { System.Drawing.Color px = b.GetPixel(x, y); r += px.R; g += px.G; bl += px.B; n++; }
                    Console.WriteLine("RESULT tile " + id + " " + b.Width + "x" + b.Height + " average color " + (r / n) + "," + (g / n) + "," + (bl / n));
                    b.Dispose();
                }
            }
            if (c != null) Console.WriteLine("RESULT echo control " + (c.Echo.Enabled ? "on" : "off") + ": delay " + (c.Echo.DelayKnown ? c.Echo.DelayMs + " ms" : "not found") + ", coupling " + c.Echo.Coupling.ToString("0.00") + ", gain " + c.Echo.Gain.ToString("0.00"));
            run.Leave();
            for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(30); }
            Console.WriteLine("RESULT left");
            a.Stop();
            return 0;
        }
    }
}
