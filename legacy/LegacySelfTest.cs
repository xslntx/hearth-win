using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Hearth.App;
using Hearth.E2ee;
using Hearth.Net;

namespace Hearth.Legacy
{
    /// <summary>
    /// hearth.exe --selftest-legacy: the legacy call client against the stub bridge (tools\legacy-bridge-stub), over plain
    /// WebSocket and over TLS with the client's own TLS 1.2 stack (the one Windows XP has to use) pinned to a throw-away
    /// certificate. Needs Node and openssl (Git for Windows ships one). Nothing leaves the machine.
    /// </summary>
    public static class LegacySelfTest
    {
        private static string FindStub()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 6 && dir != null; i++)
            {
                string c = Path.Combine(Path.Combine(Path.Combine(dir, "tools"), "legacy-bridge-stub"), "bridge-stub.mjs");
                if (File.Exists(c)) return c;
                DirectoryInfo p = Directory.GetParent(dir);
                dir = p == null ? null : p.FullName;
            }
            return null;
        }

        private static double Goertzel(short[] x, double hz, double rate)
        {
            double w = 2 * Math.PI * hz / rate, c = 2 * Math.Cos(w), s1 = 0, s2 = 0, sum = 0;
            for (int i = 0; i < x.Length; i++) { double v = x[i] / 32768.0; double s0 = v + c * s1 - s2; s2 = s1; s1 = s0; sum += v * v; }
            double power = s1 * s1 + s2 * s2 - c * s1 * s2;
            return sum < 1e-9 ? 0 : Math.Min(1.0, (2.0 * power / x.Length) / sum);
        }

        public static int Run()
        {
            Checks c = new Checks();
            try { RunInner(c); }
            catch (Exception ex) { c.Ok("legacy tests threw " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace, false); }
            Console.WriteLine("legacy: " + c.Passed + " passed, " + c.Failed + " failed");
            return c.Failed == 0 ? 0 : 1;
        }

        private static void RunInner(Checks c)
        {
            EchoSelfTest.Run(c);
            c.Section("G.711 mu-law and JPEG video (no network)");
            c.Ok("mu-law of silence is 0xFF", MuLaw.Encode(0) == 0xFF);
            c.Ok("mu-law decodes silence to 0", MuLaw.Decode(0xFF) == 0);
            short[] tone = new short[3200];
            for (int i = 0; i < tone.Length; i++) tone[i] = (short)(Math.Sin(2 * Math.PI * 600 * i / 16000.0) * 12000);
            short[] back = MuLaw.Decode(MuLaw.Encode(tone));
            double sig = 0, err = 0;
            for (int i = 0; i < tone.Length; i++) { sig += (double)tone[i] * tone[i]; double d = tone[i] - back[i]; err += d * d; }
            double snr = 10 * Math.Log10(sig / err);
            c.Ok("mu-law round trip keeps the signal (SNR " + snr.ToString("0.0") + " dB)", snr > 30);
            int vw = 320, vh = 240;
            byte[] bgra = Pattern(vw, vh, 3);
            byte[] jpg = Jpeg.EncodeBgra(bgra, vw, vh, 320, 240, 70);
            using (Bitmap dec = Jpeg.Decode(jpg))
                c.Ok("a 320x240 frame becomes a JPEG of " + jpg.Length + " bytes that decodes at the same size", dec.Width == 320 && dec.Height == 240 && jpg.Length > 1000 && jpg.Length < 40000);
            byte[] big = Pattern(640, 480, 1);
            using (Bitmap dec2 = Jpeg.Decode(Jpeg.EncodeBgra(big, 640, 480, 320, 240, 70))) c.Ok("a 640x480 camera frame is scaled to 320x240", dec2.Width == 320 && dec2.Height == 240);

            string stub = FindStub();
            if (stub == null || !File.Exists(Path.Combine(Path.GetDirectoryName(stub), "bridge-stub.mjs")))
            {
                Console.WriteLine("  SKIPPED  tools\\legacy-bridge-stub not found");
                return;
            }
            string tmp = Path.Combine(Path.GetTempPath(), "hearth-legacy-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            Process plain = null, tls = null;
            try
            {
                string cert = Path.Combine(tmp, "cert.pem"), key = Path.Combine(tmp, "key.pem"), der = Path.Combine(tmp, "cert.der");
                Run("openssl", "req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -days 2 -subj /CN=localhost -addext subjectAltName=DNS:localhost -keyout \"" + key + "\" -out \"" + cert + "\"");
                Run("openssl", "x509 -in \"" + cert + "\" -outform der -out \"" + der + "\"");
                plain = Node(stub, "--port 18300");
                tls = Node(stub, "--port 18301 --tls \"" + cert + "\" \"" + key + "\"");
                Thread.Sleep(1500);

                c.Section("Legacy call client against the stub bridge: plain WebSocket");
                Exercise(c, "http://127.0.0.1:18300", false, null);

                c.Section("Legacy call client against the stub bridge: TLS with the client's own TLS 1.2 stack (as on Windows XP)");
                string fp = Hearth.Crypto.CertificateVerify.Fingerprint(File.ReadAllBytes(der));
                Transport.ForceOwnTls = true;
                System.Collections.Generic.Dictionary<string, string> pins = new System.Collections.Generic.Dictionary<string, string>();
                pins["localhost"] = fp;
                Transport.Pins = pins;
                Exercise(c, "https://localhost:18301", true, fp);
                Transport.ForceOwnTls = false;
            }
            finally
            {
                if (plain != null && !plain.HasExited) plain.Kill();
                if (tls != null && !tls.HasExited) tls.Kill();
                try { Directory.Delete(tmp, true); } catch (Exception) { }
            }
        }

        private static void Run(string exe, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardError = true; psi.RedirectStandardOutput = true;
            Process p = Process.Start(psi);
            p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
            p.WaitForExit(20000);
        }

        private static Process Node(string script, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo("node", "\"" + script + "\" " + args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardError = true; psi.RedirectStandardOutput = true;
            Process p = Process.Start(psi);
            p.OutputDataReceived += new DataReceivedEventHandler(delegate(object o, DataReceivedEventArgs e) { });
            p.ErrorDataReceived += new DataReceivedEventHandler(delegate(object o, DataReceivedEventArgs e) { });
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            return p;
        }

        private static byte[] Pattern(int w, int h, int n)
        {
            byte[] f = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    f[i] = (byte)(x * 255 / w); f[i + 1] = (byte)(y * 255 / h); f[i + 2] = (byte)((n * 20 + (x + y) / 3) & 255); f[i + 3] = 255;
                }
            return f;
        }

        private static void Exercise(Checks c, string baseUrl, bool tls, string fp)
        {
            LegacyCallClient cl = new LegacyCallClient();
            string err;
            bool ok = cl.Connect(baseUrl, "/legacycall", "", "room-test", out err);
            c.Ok("connects to the bridge" + (ok ? "" : " (" + err + ")"), ok);
            if (!ok) return;
            if (tls) c.Ok("the TLS session used the client's own TLS stack (" + Transport.LastTlsKind + ")", Transport.LastTlsKind.ToLowerInvariant().IndexOf("own") >= 0 || Transport.LastTlsKind.ToLowerInvariant().IndexOf("built") >= 0);
            c.Ok("the bridge answers HELLO", ProtocolSelfTest.WaitFor(delegate { return cl.Greeting.IndexOf("\"ok\":true") >= 0; }, 5000));
            if (Environment.GetEnvironmentVariable("HEARTH_TEST_CAMERA") == "1")
            {
                Hearth.Calls.Camera cam = new Hearth.Calls.Camera();
                byte[] latest = null; int lw = 0, lh = 0;
                cam.Frame += new Hearth.Calls.CameraFrameHandler(delegate(byte[] b, int fw, int fh) { latest = b; lw = fw; lh = fh; });
                bool opened = cam.Start(null, 0);
                c.Ok("the real camera opens for the legacy path (" + cam.Error + ")", opened);
                if (opened)
                {
                    c.Ok("a frame arrives", ProtocolSelfTest.WaitFor(delegate { return latest != null; }, 8000));
                    for (int i = 0; i < 12 && latest != null; i++) { cl.SendVideo(latest, lw, lh); Thread.Sleep(150); }
                    cam.Stop();
                    Thread.Sleep(500);
                    Bitmap rt = cl.Tile("echo");
                    c.Ok("the real camera picture came back through the bridge as a tile no bigger than 320x240 (" + (rt != null ? rt.Width + "x" + rt.Height : "none") + ")", rt != null && rt.Width <= 320 && rt.Height <= 240 && rt.Width >= 160);
                    if (rt != null)
                    {
                        int mn = 255, mx = 0;
                        for (int y = 0; y < rt.Height; y += 4) for (int x = 0; x < rt.Width; x += 4) { Color px = rt.GetPixel(x, y); int l = (px.R + px.G + px.B) / 3; if (l < mn) mn = l; if (l > mx) mx = l; }
                        c.Ok("the tile is not blank (luma " + mn + " to " + mx + ")", mx - mn > 40);
                        string dir = Environment.GetEnvironmentVariable("HEARTH_TEST_FRAME_DIR");
                        if (!string.IsNullOrEmpty(dir)) rt.Save(Path.Combine(dir, tls ? "legacy-tile-tls.png" : "legacy-tile.png"), System.Drawing.Imaging.ImageFormat.Png);
                        rt.Dispose();
                    }
                }
            }
            double hz = 600;
            double phase = 0;
            DateTime t0 = DateTime.UtcNow;
            for (int i = 0; i < 150; i++)
            {
                short[] f = new short[320];
                for (int k = 0; k < f.Length; k++) { f[k] = (short)(Math.Sin(phase) * 9000); phase += 2 * Math.PI * hz / 16000.0; }
                cl.SendAudio(f);
                if (i % 10 == 0) { byte[] v = Pattern(320, 240, i / 10); cl.SendVideo(v, 320, 240); }
                // 20 ms pacing
                int due = (i + 1) * 20 - (int)(DateTime.UtcNow - t0).TotalMilliseconds;
                if (due > 0) Thread.Sleep(due);
            }
            Thread.Sleep(1200);
            c.Ok("audio came back from the bridge (" + cl.AudioReceived + " of " + cl.AudioSent + " frames)", cl.AudioReceived >= 120);
            short[] heard = cl.LastPcm;
            double purity = heard != null ? Goertzel(heard, hz, 16000) : 0;
            c.Ok("the audio that came back is still the 600 Hz tone (purity " + purity.ToString("0.00") + ")", purity > 0.8);
            c.Ok("video tiles came back and decode (" + cl.TilesReceived + " tiles)", cl.TilesReceived >= 12);
            Bitmap tile = cl.Tile("echo");
            c.Ok("the echo participant's tile is 320x240", tile != null && tile.Width == 320 && tile.Height == 240);
            if (tile != null) tile.Dispose();
            c.Ok("the bridge's participant state arrived", cl.State.IndexOf("Echo") >= 0);
            double secs = (DateTime.UtcNow - t0).TotalSeconds;
            Console.WriteLine("  traffic: up " + (cl.BytesSent / 1024) + " KiB, down " + (cl.BytesReceived / 1024) + " KiB in " + secs.ToString("0.0") + " s (about " + (int)(cl.BytesSent * 8 / secs / 1000) + " kbit/s up)");
            cl.Leave();
        }
    }
}
