using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Hearth.Calls;
using Hearth.Model;
using Hearth.UI;

namespace Hearth.App
{
    /// <summary>
    /// hearth.exe --nudgespam SERVER USER PASS [--clicks 200] [--tiles 2]: 200 rapid nudges (real button clicks, 20 a second) while a call
    /// runs with camera video both ways (two peer processes send 640 x 360 at 30 fps, this process receives them in the real tile painter and
    /// sends its own camera at 30 fps). Compares idle with spamming: pictures received per second per tile, pictures sent per second,
    /// the UI thread's worst delay (a 20 ms timer), GDI and USER objects, handles, private memory, garbage collections.
    /// </summary>
    public static class NudgeSpam
    {
        [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr proc, uint flags);

        private sealed class Snap
        {
            public long Stored, Pushed, Paints, Tick;
            public int Gdi, User, Handles;
            public long Private;
            public int Gc;
        }

        private static string Arg(string[] a, string name, string fallback)
        {
            int i = Array.IndexOf(a, name);
            return i >= 0 && i + 1 < a.Length ? a[i + 1] : fallback;
        }

        private static Snap Take(CallEngine eng, CallParticipantList list, Stopwatch sw)
        {
            Process p = Process.GetCurrentProcess();
            Snap s = new Snap();
            Dictionary<string, long> st = new Dictionary<string, long>(), dr = new Dictionary<string, long>();
            eng.VideoCounters(st, dr);
            foreach (long v in st.Values) s.Stored += v;
            s.Pushed = eng.CameraPushed;
            s.Paints = list.Paints;
            s.Tick = sw.ElapsedMilliseconds;
            s.Gdi = (int)GetGuiResources(p.Handle, 0);
            s.User = (int)GetGuiResources(p.Handle, 1);
            p.Refresh();
            s.Handles = p.HandleCount;
            s.Private = p.PrivateMemorySize64;
            s.Gc = GC.CollectionCount(0);
            return s;
        }

        private static int HandlesNow()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            System.Threading.Thread.Sleep(200);
            Process p = Process.GetCurrentProcess();
            return p.HandleCount;
        }

        /// <summary>Which part of a nudge costs handles: the sound, the send, the shake, the chat reload.</summary>
        private static int Leak(string server, string user, string pass)
        {
            Dpi.Init();
            Application.EnableVisualStyles();
            Scheme.Apply("msn", false);
            Luna.Recolor();
            Session me = new Session(server);
            me.SignIn(user, pass);
            me.Load();
            RoomInfo dm = null;
            foreach (RoomInfo r in me.Rooms()) { dm = r; break; }
            Settings settings = new Settings(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nudgespam-settings.ini"));
            ChatForm chat = new ChatForm(me, settings, dm.Id);
            chat.Show();
            for (int i = 0; i < 20; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
            int h0 = HandlesNow();
            for (int i = 0; i < 200; i++) { Sounds.Play("nudge"); System.Threading.Thread.Sleep(5); }
            int h1 = HandlesNow();
            for (int i = 0; i < 200; i++) { chat.Shake(); Application.DoEvents(); System.Threading.Thread.Sleep(5); }
            int h2 = HandlesNow();
            for (int i = 0; i < 200; i++) me.QueueNudge(dm.Id);
            System.Threading.Thread.Sleep(3000);
            int h3 = HandlesNow();
            Console.WriteLine("  handles: start " + h0 + ", after 200 sounds " + h1 + ", after 200 shakes " + h2 + ", after 200 sends (3 s) " + h3 + " (sent " + me.NudgesSent + ")");
            chat.Close();
            return 0;
        }

        public static int Run(string[] args)
        {
            string server = args[1], user = args[2], pass = args[3];
            if (Array.IndexOf(args, "--leak") >= 0) return Leak(server, user, pass);
            int clicks = int.Parse(Arg(args, "--clicks", "200"));
            int tiles = int.Parse(Arg(args, "--tiles", "2"));
            Dpi.Init();
            Application.EnableVisualStyles();
            Scheme.Apply("msn", false);
            Luna.Recolor();

            Session me = new Session(server);
            me.SignIn(user, pass);
            me.Load();
            List<string> ids = new List<string>();
            string[] names = new string[tiles];
            for (int i = 0; i < tiles; i++)
            {
                names[i] = "bench" + (i + 1);
                Session probe = new Session(server);
                try { probe.SignIn(names[i], "bench-pass-1"); }
                catch (ApiException)
                {
                    Session adm = new Session(server);
                    adm.SignIn(user, pass);
                    probe = new Session(server);
                    probe.Api.Register(adm.Api.CreateInvite(), names[i], names[i], "bench-pass-1");
                    probe.SignIn(names[i], "bench-pass-1");
                }
                ids.Add(probe.Me.Id);
            }
            RoomInfo room = me.CreateGroup("spam " + DateTime.Now.Ticks, ids, false);
            me.StartRealtime();
            ProtocolSelfTest.WaitFor(delegate { return me.Connected; }, 8000);
            List<Process> peers = new List<Process>();
            for (int i = 0; i < tiles; i++)
            {
                ProcessStartInfo psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
                    "--bench-peer " + server + " " + names[i] + " bench-pass-1 " + room.Id + " 640 360 30");
                psi.UseShellExecute = false;
                psi.RedirectStandardInput = true;
                psi.CreateNoWindow = true;
                peers.Add(Process.Start(psi));
            }
            int rc = 0;
            try
            {
                CallToken t = me.Api.GetCallToken(room.Id);
                CallEngine eng = new CallEngine();
                CallOptions o = new CallOptions();
                o.UseDevices = false;
                eng.Join(t.Url, t.Token, o);
                eng.StartTestCamera(640, 360, 30); // this client sends camera video too

                Form callWin = new Form();
                Hearth.UI.Headless.Apply(callWin);
                callWin.ClientSize = new Size(900, 380);
                callWin.StartPosition = FormStartPosition.Manual;
                callWin.Location = new Point(0, 0);
                CallParticipantList list = new CallParticipantList();
                list.Session = me;
                list.Engine = eng;
                list.Dock = DockStyle.Fill;
                callWin.Controls.Add(list);
                System.Windows.Forms.Timer pump = new System.Windows.Forms.Timer();
                pump.Interval = 150;
                pump.Tick += new EventHandler(delegate { list.SetPeople(eng.Participants()); });
                pump.Start();
                callWin.Show();

                Settings settings = new Settings(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nudgespam-settings.ini"));
                ChatForm chat = new ChatForm(me, settings, room.Id);
                chat.StartPosition = FormStartPosition.Manual;
                chat.Location = new Point(40, 400);
                chat.Show();
                GlossButton nudge = (GlossButton)typeof(ChatForm).GetField("nudge", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(chat);

                // the UI thread's worst delay: a 20 ms timer, and how late it fires
                Stopwatch sw = Stopwatch.StartNew();
                long lastTick = 0, worst = 0, sumLate = 0, ticks = 0;
                System.Windows.Forms.Timer jitter = new System.Windows.Forms.Timer();
                jitter.Interval = 20;
                jitter.Tick += new EventHandler(delegate
                {
                    long now = sw.ElapsedMilliseconds;
                    if (lastTick != 0) { long late = Math.Max(0, now - lastTick - 20); if (late > worst) worst = late; sumLate += late; ticks++; }
                    lastTick = now;
                });
                jitter.Start();

                int idleHandles = 0; long idlePrivate = 0;
                int phase = 0; // 0 warm-up, 1 idle, 2 spam
                Snap s0 = null;
                int sent = 0;
                long plays0 = 0, shakes0 = 0;
                Stopwatch phaseWatch = new Stopwatch();
                System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();
                clock.Interval = 6000;
                System.Windows.Forms.Timer clicker = new System.Windows.Forms.Timer();
                clicker.Interval = 50; // 20 nudges a second
                clicker.Tick += new EventHandler(delegate
                {
                    if (sent >= clicks) { clicker.Stop(); return; }
                    nudge.PerformClick();
                    sent++;
                });
                Action<string> report = delegate(string label)
                {
                    Snap s1 = Take(eng, list, sw);
                    double sec = (s1.Tick - s0.Tick) / 1000.0;
                    Console.WriteLine("  " + label + ": per remote tile " + ((s1.Stored - s0.Stored) / sec / tiles).ToString("0.0") + " pictures/s received, " +
                        ((s1.Pushed - s0.Pushed) / sec).ToString("0.0") + "/s sent, window paints " + ((s1.Paints - s0.Paints) / sec).ToString("0") + "/s");
                    Console.WriteLine("      UI worst delay " + worst + " ms, mean " + (ticks > 0 ? (sumLate / (double)ticks).ToString("0.0") : "0") + " ms | GDI objects " + s0.Gdi + " -> " + s1.Gdi + ", USER " + s0.User + " -> " + s1.User +
                        ", handles " + s0.Handles + " -> " + s1.Handles + ", private " + (s0.Private / 1048576) + " -> " + (s1.Private / 1048576) + " MB, gen0 GCs " + (s1.Gc - s0.Gc));
                };
                clock.Tick += new EventHandler(delegate
                {
                    if (phase == 0)
                    {
                        phase = 1;
                        s0 = Take(eng, list, sw);
                        worst = 0; sumLate = 0; ticks = 0;
                        clock.Interval = 10000;
                    }
                    else if (phase == 1)
                    {
                        report("IDLE  10 s");
                        { Snap sx = Take(eng, list, sw); idleHandles = sx.Handles; idlePrivate = sx.Private / 1048576; }
                        phase = 2;
                        s0 = Take(eng, list, sw);
                        worst = 0; sumLate = 0; ticks = 0;
                        plays0 = Sounds.Plays; shakes0 = chat.Shakes;
                        sent = 0;
                        clicker.Start();
                        clock.Interval = clicks * 50 + 1500;
                    }
                    else
                    {
                        report("SPAM " + sent + " nudges in " + (clicks / 20.0).ToString("0") + " s");
                        Console.WriteLine("      shakes " + (chat.Shakes - shakes0) + ", sounds started " + (Sounds.Plays - plays0) + ", sent by the worker " + me.NudgesSent + " (failed " + me.NudgesFailed + ")");
                        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                        Snap s2 = Take(eng, list, sw);
                        Console.WriteLine("      after a full collection: GDI " + s2.Gdi + ", USER " + s2.User + ", handles " + s2.Handles + ", private " + (s2.Private / 1048576) + " MB (idle start: handles " + idleHandles + ", private " + idlePrivate + " MB)");
                        clock.Stop();
                        callWin.Close();
                        chat.Close();
                    }
                });
                clock.Start();
                Application.Run(callWin);
                eng.Leave();
            }
            catch (Exception ex)
            {
                Console.WriteLine("nudgespam failed: " + ex);
                rc = 1;
            }
            finally
            {
                foreach (Process p in peers)
                {
                    try { p.StandardInput.WriteLine(); p.StandardInput.Close(); if (!p.WaitForExit(4000)) p.Kill(); } catch (Exception) { }
                }
                me.Stop();
            }
            return rc;
        }
    }
}
