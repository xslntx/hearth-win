using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Hearth.Calls;
using Hearth.Model;
using Hearth.UI;

namespace Hearth.App
{
    /// <summary>
    /// hearth.exe --bench-video SERVER USER PASS [--tiles N] [--src WxH] [--fps F] [--win WxH] [--secs S]
    /// Measures the call window's receive-and-render path. It makes N peer processes (--bench-peer, each a real native call
    /// client publishing a generated camera at the given size and rate) join a LiveKit room with this process, which shows the real
    /// tile painter (CallParticipantList) in a window of the given size, driven the way the app drives it. Per tile it reports
    /// frames received by the engine and frames painted per second, and the CPU use of this process. Needs a LiveKit
    /// server on 127.0.0.1:7880 and a scratch Hearth server (never production).
    /// </summary>
    public static class VideoBench
    {
        private static string Arg(string[] a, string name, string fallback)
        {
            int i = Array.IndexOf(a, name);
            return i >= 0 && i + 1 < a.Length ? a[i + 1] : fallback;
        }

        private static Size Dim(string s)
        {
            string[] p = s.Split('x');
            return new Size(int.Parse(p[0]), int.Parse(p[1]));
        }

        public static int Peer(string[] args)
        {
            // --bench-peer SERVER USER PASS ROOM W H FPS
            Session s = new Session(args[1]);
            s.SignIn(args[2], args[3]);
            CallToken t = s.Api.GetCallToken(args[4]);
            CallEngine e = new CallEngine();
            CallOptions o = new CallOptions();
            o.UseDevices = false;
            o.ReceiveVideo = false;
            e.Join(t.Url, t.Token, o);
            e.StartTestCamera(int.Parse(args[5]), int.Parse(args[6]), int.Parse(args[7]));
            Console.In.ReadLine();
            e.Leave();
            return 0;
        }

        private static Session User(string server, string admin, string pass, string name)
        {
            Session probe = new Session(server);
            try { probe.SignIn(name, "bench-pass-1"); return probe; }
            catch (ApiException) { }
            Session a = new Session(server);
            a.SignIn(admin, pass);
            string code = a.Api.CreateInvite();
            Session fresh = new Session(server);
            fresh.Api.Register(code, name, name, "bench-pass-1");
            fresh.SignIn(name, "bench-pass-1");
            return fresh;
        }

        public static int Run(string[] args)
        {
            string server = args[1], user = args[2], pass = args[3];
            int tiles = int.Parse(Arg(args, "--tiles", "1"));
            Size src = Dim(Arg(args, "--src", "1280x720"));
            int fps = int.Parse(Arg(args, "--fps", "30"));
            Size win = Dim(Arg(args, "--win", "1100x640"));
            int secs = int.Parse(Arg(args, "--secs", "12"));
            string label = Arg(args, "--label", "run");

            Session me = new Session(server);
            me.SignIn(user, pass);
            me.Load();
            List<string> ids = new List<string>();
            string[] names = new string[tiles];
            for (int i = 0; i < tiles; i++)
            {
                names[i] = "bench" + (i + 1);
                ids.Add(User(server, user, pass, names[i]).Me.Id);
            }
            RoomInfo room = me.CreateGroup("bench " + DateTime.Now.Ticks, ids, false);
            List<Process> peers = new List<Process>();
            for (int i = 0; i < tiles; i++)
            {
                ProcessStartInfo psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
                    "--bench-peer " + server + " " + names[i] + " bench-pass-1 " + room.Id + " " + src.Width + " " + src.Height + " " + fps);
                psi.UseShellExecute = false;
                psi.RedirectStandardInput = true;
                psi.CreateNoWindow = true;
                peers.Add(Process.Start(psi));
            }
            try
            {
                Dpi.Init();
                Application.EnableVisualStyles();
                Scheme.Apply("msn", false);
                Luna.Recolor();
                CallToken t = me.Api.GetCallToken(room.Id);
                CallEngine eng = new CallEngine();
                CallOptions o = new CallOptions();
                o.UseDevices = false;
                eng.Join(t.Url, t.Token, o);
                Form f = new Form();
                Hearth.UI.Headless.Apply(f);
                f.ClientSize = win;
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(0, 0);
                CallParticipantList list = new CallParticipantList();
                list.Session = me;
                list.Engine = eng;
                list.Dock = DockStyle.Fill;
                f.Controls.Add(list);
                // the app's own pump: every 150 ms the participants are handed to the list
                System.Windows.Forms.Timer pump = new System.Windows.Forms.Timer();
                pump.Interval = 150;
                pump.Tick += new EventHandler(delegate { list.SetPeople(eng.Participants()); });
                pump.Start();
                Dictionary<string, long> st0 = new Dictionary<string, long>(), dr0 = new Dictionary<string, long>();
                Stopwatch wall = new Stopwatch();
                TimeSpan cpu0 = TimeSpan.Zero;
                int stage = 0;
                long arr0 = 0, ticks0 = 0, paints0 = 0, ptk0 = 0, dt0 = 0, dn0 = 0;
                System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();
                clock.Interval = 500;
                clock.Tick += new EventHandler(delegate
                {
                    int ready = 0;
                    foreach (CallParticipant p in eng.Participants()) if (!p.Local && p.HasCamera) ready++;
                    if (stage == 0 && ready >= tiles && eng.VideoFramesReceived > tiles * 5)
                    {
                        // warm up a few seconds, then start counting
                        stage = 1;
                        clock.Interval = 4000;
                        return;
                    }
                    if (stage == 1)
                    {
                        eng.VideoCounters(st0, dr0);
                        arr0 = eng.VideoArrived; paints0 = list.Paints; dt0 = eng.VideoDrawTicks; dn0 = eng.VideoDraws; ptk0 = list.PaintTicks; ticks0 = eng.VideoStoreTicks;
                        cpu0 = Process.GetCurrentProcess().TotalProcessorTime;
                        wall.Start();
                        stage = 2;
                        clock.Interval = secs * 1000;
                        return;
                    }
                    if (stage == 2)
                    {
                        clock.Stop();
                        double sec = wall.Elapsed.TotalSeconds;
                        TimeSpan cpu1 = Process.GetCurrentProcess().TotalProcessorTime;
                        Dictionary<string, long> st1 = new Dictionary<string, long>(), dr1 = new Dictionary<string, long>();
                        eng.VideoCounters(st1, dr1);
                        StringBuilder sb = new StringBuilder();
                        double sumR = 0, sumD = 0;
                        int n = 0;
                        foreach (KeyValuePair<string, long> kv in st1)
                        {
                            if (!kv.Key.EndsWith("|cam")) continue;
                            long a0, d0, d1 = 0;
                            st0.TryGetValue(kv.Key, out a0);
                            dr0.TryGetValue(kv.Key, out d0);
                            dr1.TryGetValue(kv.Key, out d1);
                            double r = (kv.Value - a0) / sec, d = (d1 - d0) / sec;
                            sb.Append(string.Format(" {0}: received {1:0.0}/s drawn {2:0.0}/s;", kv.Key.Substring(0, Math.Min(8, kv.Key.Length)), r, d));
                            sumR += r; sumD += d; n++;
                        }
                        double arrPerSec = (eng.VideoArrived - arr0) / sec;
                        double storeMs = (eng.VideoStoreTicks - ticks0) * 1000.0 / Stopwatch.Frequency / Math.Max(1, sumR * sec);
                        double paintsPerSec = (list.Paints - paints0) / sec;
                        double paintMs = (list.PaintTicks - ptk0) * 1000.0 / Stopwatch.Frequency / Math.Max(1, list.Paints - paints0);
                        double blitMs = (eng.VideoDrawTicks - dt0) * 1000.0 / Stopwatch.Frequency / Math.Max(1, eng.VideoDraws - dn0);
                        string seg = ""; for (int q = 0; q < 7; q++) seg += (list.Seg[q] * 1000.0 / Stopwatch.Frequency / Math.Max(1, list.Paints - paints0)).ToString("0.0") + " ";
                        double cpuPct = (cpu1 - cpu0).TotalSeconds / sec / Environment.ProcessorCount * 100.0;
                        Console.WriteLine("BENCH " + label + " tiles=" + tiles + " src=" + src.Width + "x" + src.Height + "@" + fps + " window=" + win.Width + "x" + win.Height +
                            " | per tile: received " + (n > 0 ? (sumR / n).ToString("0.0") : "0") + "/s, drawn " + (n > 0 ? (sumD / n).ToString("0.0") : "0") + "/s, SDK delivered " + (n > 0 ? (arrPerSec / n).ToString("0.0") : "0") + "/s, convert+scale " + storeMs.ToString("0.00") + " ms/frame, window paints " + paintsPerSec.ToString("0.0") + "/s at " + paintMs.ToString("0.0") + " ms (picture blit " + blitMs.ToString("0.0") + " ms) segments[clear+build, fill, picture, bar(all), alpha fill, user lookup, text] " + seg + "ms | CPU " + cpuPct.ToString("0.0") + "% of " + Environment.ProcessorCount + " cores (receiver process only)");
                        if (Arg(args, "--detail", "") == "1") Console.WriteLine(sb.ToString());
                        f.Close();
                    }
                });
                clock.Start();
                // give up when nobody shows up
                System.Windows.Forms.Timer watchdog = new System.Windows.Forms.Timer();
                watchdog.Interval = 60000 + secs * 1000;
                watchdog.Tick += new EventHandler(delegate { Console.WriteLine("BENCH " + label + " timed out waiting for video"); f.Close(); });
                watchdog.Start();
                Application.Run(f);
                eng.Leave();
            }
            finally
            {
                foreach (Process p in peers)
                {
                    try { p.StandardInput.WriteLine(); p.StandardInput.Close(); if (!p.WaitForExit(4000)) p.Kill(); } catch (Exception) { }
                }
            }
            return 0;
        }
    }
}
