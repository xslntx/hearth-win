using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Hearth.Model;
using Hearth.UI;

namespace Hearth.App
{
    /// <summary>
    /// hearth.exe --nudgetest SERVER USER PASS: 20 rapid clicks on the real Nudge button of a chat window. Every click must shake the
    /// window and queue a send (no cool-down, no dialog, no waiting on the UI thread), the server must deliver all 20 to the other
    /// account, and that account's chat must fold them into one "sent a nudge x20" line.
    /// </summary>
    public static class NudgeTest
    {
        private static int fails;

        private static void Ok(string what, bool ok)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) fails++;
        }

        public static int Run(string[] args)
        {
            string server = args[1], user = args[2], pass = args[3];
            Application.EnableVisualStyles();
            Dpi.Init();
            Scheme.Apply("msn", false);
            Luna.Recolor();
            Session a = new Session(server);
            a.SignIn(user, pass);
            a.Load();
            Session b = ProtocolSelfTest.SecondSession(server, user, pass);
            b.Load();
            RoomInfo dm = a.OpenDm(b.Me.Id);
            b.Load();
            a.StartRealtime();
            b.StartRealtime();
            ProtocolSelfTest.WaitFor(delegate { return a.Connected && b.Connected; }, 8000);
            int received = 0, receivedMine = 0;
            b.Changed += new SessionHandler(delegate(SessionEvent e) { if (e.Kind == SessionEventKind.Nudge && e.RoomId == dm.Id) { if (e.Mine) receivedMine++; else received++; } });
            Settings settings = new Settings(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nudgetest-settings.ini"));
            Console.WriteLine("  sessions ready");
            Pictures.Owner = new Control(); Pictures.Owner.CreateControl(); IntPtr hh = Pictures.Owner.Handle;
            ChatForm form = new ChatForm(a, settings, dm.Id);
            Console.WriteLine("  form created");
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new System.Drawing.Point(50, 50);
            form.Show();
            Console.WriteLine("  shown");
            for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(50); }
            Console.WriteLine("  settled");
            GlossButton nudge = (GlossButton)typeof(ChatForm).GetField("nudge", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
            long shakes0 = form.Shakes, plays0 = Sounds.Plays;
            Stopwatch sw = Stopwatch.StartNew();
            long worst = 0;
            for (int i = 0; i < 20; i++)
            {
                long t0 = sw.ElapsedMilliseconds;
                nudge.PerformClick();
                long took = sw.ElapsedMilliseconds - t0;
                if (took > worst) worst = took;
                Application.DoEvents();
                Thread.Sleep(100); // 20 clicks in about 2 seconds
            }
            long clicksMs = sw.ElapsedMilliseconds;
            Console.WriteLine("  20 clicks in " + clicksMs + " ms in total, the slowest click handler " + worst + " ms (UI thread)");
            Ok("the slowest click returned in under 25 ms (nothing waits on the network)", worst < 25);
            Ok("every click shook the window (" + (form.Shakes - shakes0) + " of 20)", form.Shakes - shakes0 == 20);
            Ok("every click started the nudge sound (" + (Sounds.Plays - plays0) + " of 20)", Sounds.Plays - plays0 == 20);
            bool all = ProtocolSelfTest.WaitFor(delegate { return a.NudgesSent >= 20 && received >= 20; }, 15000);
            Console.WriteLine("  sent by the worker: " + a.NudgesSent + " (failed " + a.NudgesFailed + "), delivered to the other account: " + received + ", echoed to the sender's own account: " + receivedMine);
            Ok("all 20 nudges were sent and all 20 arrived", all && a.NudgesFailed == 0);
            List<Session.SystemLine> lines = b.Lines(dm.Id);
            string last = lines.Count > 0 ? lines[lines.Count - 1].Text : "";
            int nudgeLines = 0;
            foreach (Session.SystemLine l in lines) if (l.Text.IndexOf("sent a nudge") >= 0) nudgeLines++;
            Console.WriteLine("  the receiver's chat has " + nudgeLines + " nudge line(s), the last reads: " + last);
            Ok("one line for the burst, with the count", nudgeLines == 1 && last.EndsWith("×20"));
            form.Close();
            a.Stop();
            b.Stop();
            Console.WriteLine(fails == 0 ? "nudgetest: all passed" : "nudgetest: " + fails + " FAILED");
            return fails == 0 ? 0 : 1;
        }
    }
}
