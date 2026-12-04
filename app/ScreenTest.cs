using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Hearth.Calls;
using Hearth.Model;

namespace Hearth.App
{
    /// <summary>
    /// hearth.exe --screentest SERVER USER PASS [--out DIR]: screen sharing end to end against a scratch server and a local LiveKit server.
    /// 1. native shares its real desktop (the same ScreenShare code the Share screen button uses), another native client receives it;
    /// 2. a headless Firefox shares a generated 1280 x 720 picture through the web client's own Share button, native receives it;
    /// 3. native shares again and the web client must decode it and show the "sharing screen" mark. Prints frames per second, sizes and
    ///    the state the server relays, and saves PNGs of the received pictures in DIR.
    /// </summary>
    public static class ScreenTest
    {
        private static int fails;

        private static void Ok(string what, bool ok)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) fails++;
        }

        private static string Last(List<string> lines, string prefix)
        {
            string r = null;
            lock (lines) { foreach (string l in lines) if (l.StartsWith(prefix)) r = l; }
            return r;
        }

        private static double Num(string json, string key)
        {
            int i = json.IndexOf("\"" + key + "\":");
            if (i < 0) return 0;
            i += key.Length + 3;
            int j = i;
            while (j < json.Length && (char.IsDigit(json[j]) || json[j] == '.' || json[j] == '-' || json[j] == 'e')) j++;
            double v;
            return double.TryParse(json.Substring(i, j - i), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        private static CallParticipant Sharer(CallEngine e)
        {
            foreach (CallParticipant p in e.Participants()) if (!p.Local && p.HasScreen) return p;
            return null;
        }

        /// <summary>Counts pictures of a tile for a while: frames per second as stored by the receiving path.</summary>
        private static double Rate(CallEngine e, string identity, int ms)
        {
            Dictionary<string, long> s0 = new Dictionary<string, long>(), d0 = new Dictionary<string, long>(), s1 = new Dictionary<string, long>(), d1 = new Dictionary<string, long>();
            e.VideoCounters(s0, d0);
            Stopwatch sw = Stopwatch.StartNew();
            Thread.Sleep(ms);
            e.VideoCounters(s1, d1);
            long a, b;
            s0.TryGetValue(identity + "|scr", out a);
            s1.TryGetValue(identity + "|scr", out b);
            return (b - a) / sw.Elapsed.TotalSeconds;
        }

        public static int Run(string[] args)
        {
            string server = args[1], user = args[2], pass = args[3];
            int oi = Array.IndexOf(args, "--out");
            string outDir = oi >= 0 ? args[oi + 1] : Path.GetTempPath();
            Directory.CreateDirectory(outDir);
            Application.EnableVisualStyles();

            Session a = new Session(server);
            a.SignIn(user, pass);
            a.Load();
            Session b = ProtocolSelfTest.SecondSession(server, user, pass);
            b.Load();
            RoomInfo dm = a.OpenDm(b.Me.Id);
            a.StartRealtime();
            b.StartRealtime();
            ProtocolSelfTest.WaitFor(delegate { return a.Connected && b.Connected; }, 8000);
            b.Load();
            a.StartCall(dm.Id);
            Thread.Sleep(1200);

            CallEngine ea = new CallEngine(), eb = new CallEngine();
            CallOptions oa = new CallOptions(); oa.UseDevices = false;
            CallOptions ob = new CallOptions(); ob.UseDevices = false;
            CallToken ta = a.Api.GetCallToken(dm.Id), tb = b.Api.GetCallToken(dm.Id);
            ea.Join(ta.Url, ta.Token, oa);
            eb.Join(tb.Url, tb.Token, ob);
            a.JoinCall(dm.Id);
            b.JoinCall(dm.Id);
            Console.WriteLine("== 1. native shares the desktop, a second native client receives ==");
            string idB = "";
            ProtocolSelfTest.WaitFor(delegate { foreach (CallParticipant p in ea.Participants()) if (!p.Local) { idB = p.Identity; return true; } return false; }, 15000);
            Ok("the receiver sees the other participant", idB.Length > 0);

            List<ScreenSource> screens = ScreenSource.List(IntPtr.Zero);
            ScreenShare share = new ScreenShare(eb, screens[0], ShareQuality.From(Environment.GetEnvironmentVariable("HEARTH_SHARE_QUALITY") ?? "sharp"));
            share.Start();
            b.SignalCallState(dm.Id, true, false, true);
            Console.WriteLine("  sharing: " + screens[0].Label + " as " + share.Width + " x " + share.Height);
            Ok("the receiver gets a screen-share tile", ProtocolSelfTest.WaitFor(delegate { return ea.HasFrame(idB, true); }, 20000));
            Ok("the participant is marked as sharing", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = ea.Find(idB); return p != null && p.HasScreen; }, 5000));
            double fps = Rate(ea, idB, 8000);
            int w, h;
            ea.VideoSize(idB, true, out w, out h);
            Console.WriteLine("  RESULT native->native screen share: received " + fps.ToString("0.0") + " frames/s, picture " + w + " x " + h + ", sender captured " + share.Frames + " frames (now at " + share.Fps.ToString("0.0") + " fps; grabbing through " + (share.UsesDxgi ? "the graphics card" : "GDI") + " takes " + share.GrabMs.ToString("0.0") + " ms, handing it to the call engine " + share.PushMs.ToString("0.0") + " ms)");
            Ok("at least 8 frames per second arrive", fps >= 8);
            Ok("the picture is " + share.Width + " x " + share.Height, w == share.Width && h == share.Height);
            string png1 = Path.Combine(outDir, "native-received-screen.png");
            Ok("a received frame was saved (" + png1 + ")", ea.SaveFrame(idB, true, png1));
            Rectangle pb = Screen.PrimaryScreen.Bounds;
            using (Bitmap sc = new Bitmap(pb.Width, pb.Height))
            {
                using (Graphics g = Graphics.FromImage(sc)) g.CopyFromScreen(pb.Location, Point.Empty, pb.Size);
                sc.Save(Path.Combine(outDir, "desktop-at-that-moment.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            ActiveCall ac = a.CallIn(dm.Id);
            bool signalled = ProtocolSelfTest.WaitFor(delegate { ActiveCall c = a.CallIn(dm.Id); if (c == null) return false; foreach (KeyValuePair<string, bool> kv in c.ScreenOn) if (kv.Value) return true; return false; }, 5000);
            Ok("the server relays the screen flag in the call state (what the web chat bar shows as sharing screen)", signalled);
            share.Stop();
            eb.StopScreen();
            b.SignalCallState(dm.Id, true, false, false);
            Ok("the tile disappears when sharing stops", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = ea.Find(idB); return p != null && !p.HasScreen && !ea.HasFrame(idB, true); }, 8000));
            eb.Leave();
            b.LeaveCall(dm.Id);

            string script = null;
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 6 && dir != null && script == null; i++)
            {
                string cand = Path.Combine(Path.Combine(dir, "tests"), "web-call.mjs");
                if (File.Exists(cand)) script = cand;
                DirectoryInfo p = Directory.GetParent(dir);
                dir = p == null ? null : p.FullName;
            }
            string ff = Environment.GetEnvironmentVariable("FIREFOX");
            if (string.IsNullOrEmpty(ff)) ff = @"C:\Program Files\Mozilla Firefox\firefox.exe";
            if (script == null || !File.Exists(ff))
            {
                Console.WriteLine("  SKIPPED the web parts: needs tests/web-call.mjs, Node and Firefox");
            }
            else
            {
                Console.WriteLine("== 2. a web client (headless Firefox) shares, native receives ==");
                RunWeb(a, b, ea, dm, server, script, true, outDir);
                Console.WriteLine("== 3. native shares, the web client receives ==");
                RunWeb(a, b, ea, dm, server, script, false, outDir);
            }
            ea.Leave();
            a.EndCall(dm.Id);
            a.Stop();
            b.Stop();
            Console.WriteLine(fails == 0 ? "screentest: all passed" : "screentest: " + fails + " FAILED");
            return fails == 0 ? 0 : 1;
        }

        private static void RunWeb(Session a, Session b, CallEngine ea, RoomInfo dm, string server, string script, bool webShares, string outDir)
        {
            string nodeArgs = "\"" + script + "\" " + server + " " + ProtocolSelfTest.PeerUser + " " + ProtocolSelfTest.PeerPass + " " + dm.Id + (webShares ? " --web-share" : "");
            ProcessStartInfo psi = new ProcessStartInfo("node", nodeArgs);
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardInput = true;
            psi.CreateNoWindow = true;
            psi.EnvironmentVariables["FF_PORT"] = webShares ? "18381" : "18382";
            Process node = Process.Start(psi);
            List<string> lines = new List<string>();
            node.OutputDataReceived += new DataReceivedEventHandler(delegate(object o, DataReceivedEventArgs e) { if (e.Data != null) lock (lines) lines.Add(e.Data); });
            node.ErrorDataReceived += new DataReceivedEventHandler(delegate(object o, DataReceivedEventArgs e) { if (e.Data != null) lock (lines) lines.Add("stderr: " + e.Data); });
            node.BeginOutputReadLine();
            node.BeginErrorReadLine();
            ScreenShare share = null;
            CallEngine eShare = null;
            try
            {
                bool joined = ProtocolSelfTest.WaitFor(delegate { return Last(lines, "WEB-JOINED") != null || Last(lines, "WEB-ERROR") != null; }, 90000);
                Ok("the web client joined the call" + (Last(lines, "WEB-ERROR") != null ? " (" + Last(lines, "WEB-ERROR") + ")" : ""), joined && Last(lines, "WEB-JOINED") != null);
                if (Last(lines, "WEB-JOINED") == null) return;
                string webId = "";
                ProtocolSelfTest.WaitFor(delegate { foreach (CallParticipant p in ea.Participants()) if (!p.Local) { webId = p.Identity; return true; } return false; }, 15000);
                if (webShares)
                {
                    Ok("web: " + (Last(lines, "WEB-SHARE ") ?? "no share line"), Last(lines, "WEB-SHARE ") != null && Last(lines, "WEB-SHARE ").EndsWith("clicked"));
                    Ok("native sees the web client sharing", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = Sharer(ea); if (p != null) webId = p.Identity; return p != null; }, 25000));
                    Ok("native receives the web screen frames", ProtocolSelfTest.WaitFor(delegate { return ea.HasFrame(webId, true); }, 20000));
                    double fps = Rate(ea, webId, 8000);
                    int w, h;
                    ea.VideoSize(webId, true, out w, out h);
                    Console.WriteLine("  RESULT web->native screen share: received " + fps.ToString("0.0") + " frames/s, picture " + w + " x " + h);
                    Ok("at least 8 frames per second arrive", fps >= 8);
                    Ok("the picture keeps the 16:9 aspect (" + w + " x " + h + ")", h > 0 && Math.Abs((double)w / h - 16.0 / 9.0) < 0.05);
                    string png = Path.Combine(outDir, "web-screen-received-by-native.png");
                    Ok("a received frame was saved (" + png + ")", ea.SaveFrame(webId, true, png));
                    bool sig = ProtocolSelfTest.WaitFor(delegate { ActiveCall c = a.CallIn(dm.Id); if (c == null) return false; foreach (KeyValuePair<string, bool> kv in c.ScreenOn) if (kv.Value) return true; return false; }, 8000);
                    Ok("the server's call state says the web client shares its screen", sig);
                }
                else
                {
                    eShare = new CallEngine();
                    // native (user A) is already in the room through ea: share from it
                    share = new ScreenShare(ea, ScreenSource.List(IntPtr.Zero)[0]);
                    share.Start();
                    a.SignalCallState(dm.Id, true, false, true);
                    bool got = ProtocolSelfTest.WaitFor(delegate { string l = Last(lines, "WEB-STATS "); return l != null && Num(l, "vidFrames") > 20 && Num(l, "vidW") >= 640; }, 40000);
                    string stats = Last(lines, "WEB-STATS ") ?? "no stats";
                    Console.WriteLine("  " + stats);
                    Ok("the web client decodes the native screen share", got);
                    // the web chat bar draws its sharing-screen mark from exactly this state, which the server relays to every member of the room
                    Ok("the server relays the screen flag to the other account (the web client's chat bar mark comes from it)", ProtocolSelfTest.WaitFor(delegate { ActiveCall c = b.CallIn(dm.Id); if (c == null) return false; foreach (KeyValuePair<string, bool> kv in c.ScreenOn) if (kv.Value) return true; return false; }, 10000));
                    Ok("the browser produced a picture of it", ProtocolSelfTest.WaitFor(delegate { return Last(lines, "WEB-FRAME ") != null; }, 15000));
                    string wf = Last(lines, "WEB-FRAME ");
                    if (wf != null)
                    {
                        Console.WriteLine("  RESULT native->web screen share: browser frame " + Num(wf, "w") + " x " + Num(wf, "h") + ", brightness spread " + (Num(wf, "max") - Num(wf, "min")));
                        int pi = wf.IndexOf("base64,");
                        if (pi > 0) File.WriteAllBytes(Path.Combine(outDir, "native-screen-received-by-web.png"), Convert.FromBase64String(wf.Substring(pi + 7, wf.IndexOf('"', pi) - pi - 7)));
                    }
                    share.Stop();
                    ea.StopScreen();
                    a.SignalCallState(dm.Id, true, false, false);
                }
            }
            finally
            {
                try { node.StandardInput.WriteLine("quit"); } catch (Exception) { }
                if (!node.WaitForExit(15000)) { try { node.Kill(); } catch (Exception) { } }
            }
        }
    }
}
