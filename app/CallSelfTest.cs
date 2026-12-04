using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using Hearth.Calls;
using Hearth.E2ee;
using Hearth.Model;

namespace Hearth.App
{
    /// <summary>
    /// Checks of the call feature against a real LiveKit server and a Hearth server that issues its tokens:
    /// the Windows version and component checks, Hearth's call signalling (ring, accept, end), and
    /// audio flowing in both directions between two native participants (generated tones, so no sound
    /// device is touched), mute and leave. The browser side of the same room is checked by
    /// tests\web-call.mjs.
    /// </summary>
    public static class CallSelfTest
    {
        public static bool LiveKitReachable()
        {
            try
            {
                using (TcpClient c = new TcpClient())
                {
                    IAsyncResult r = c.BeginConnect("127.0.0.1", 7880, null, null);
                    if (!r.AsyncWaitHandle.WaitOne(1500, false)) return false;
                    c.EndConnect(r);
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Starts livekit-server in dev mode (keys devkey/secret) from HEARTH_LIVEKIT_SERVER when nothing listens on 7880.</summary>
        public static Process StartLiveKit()
        {
            if (LiveKitReachable()) return null;
            string exe = Environment.GetEnvironmentVariable("HEARTH_LIVEKIT_SERVER");
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return null;
            ProcessStartInfo psi = new ProcessStartInfo(exe, "--dev --bind 127.0.0.1");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            Process p = Process.Start(psi);
            p.OutputDataReceived += new DataReceivedEventHandler(delegate(object o, DataReceivedEventArgs e) { });
            p.ErrorDataReceived += new DataReceivedEventHandler(delegate(object o, DataReceivedEventArgs e) { });
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            for (int i = 0; i < 60 && !LiveKitReachable(); i++) Thread.Sleep(250);
            return p;
        }

        public static int Run(string server, string user, string pass)
        {
            Checks c = new Checks();
            Process lk = null;
            try
            {
                lk = StartLiveKit();
                RunInner(c, server, user, pass);
            }
            catch (Exception ex)
            {
                c.Ok("call tests threw " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace, false);
            }
            finally
            {
                if (lk != null && !lk.HasExited) lk.Kill();
            }
            Console.WriteLine("calls: " + c.Passed + " passed, " + c.Failed + " failed");
            return c.Failed == 0 ? 0 : 1;
        }

        public static void RunInner(Checks c, string server, string user, string pass)
        {
            c.Section("Call component and Windows version");
            Version v = CallSupport.WindowsVersion();
            Console.WriteLine("  windows: " + CallSupport.WindowsName() + " " + v + "  (Environment.OSVersion says " + Environment.OSVersion.Version + ")");
            string why = CallSupport.WhyNot();
            c.Ok("this machine can place calls" + (why != null ? " (" + why + ")" : ""), why == null);
            if (why != null) return;
            c.Ok("the call component loaded from " + LiveKitLib.LoadedFrom, LiveKitLib.LoadedFrom.Length > 0);

            if (!LiveKitReachable())
            {
                Console.WriteLine("  SKIPPED  no LiveKit server on 127.0.0.1:7880 (set HEARTH_LIVEKIT_SERVER to livekit-server.exe to start one)");
                return;
            }

            Session a = new Session(server);
            a.SignIn(user, pass);
            a.Load();
            Session b = ProtocolSelfTest.SecondSession(server, user, pass);
            b.Load();
            RoomInfo dm = a.OpenDm(b.Me.Id);
            b.Load();

            c.Section("Call signalling over Hearth's WebSocket");
            CallToken probe;
            try { probe = a.Api.GetCallToken(dm.Id); }
            catch (ApiException ex) { Console.WriteLine("  SKIPPED  the server does not issue call tokens: " + ex.Message); return; }
            c.Ok("the server issues a LiveKit token and URL (" + probe.Url + ")", probe.Token.Length > 100 && probe.Url.Length > 0);

            List<SessionEvent> bEvents = new List<SessionEvent>();
            List<SessionEvent> aEvents = new List<SessionEvent>();
            b.Changed += new SessionHandler(delegate(SessionEvent e) { lock (bEvents) bEvents.Add(e); });
            a.Changed += new SessionHandler(delegate(SessionEvent e) { lock (aEvents) aEvents.Add(e); });
            a.StartRealtime();
            b.StartRealtime();
            c.Ok("both connect", ProtocolSelfTest.WaitFor(delegate { return a.Connected && b.Connected; }, 8000));
            a.EndCall(dm.Id); // a call left running by an earlier run would not ring again
            Thread.Sleep(1200); // let the server bind both sockets to their rooms before ringing
            a.StartCall(dm.Id);
            c.Ok("B is told A is calling", ProtocolSelfTest.WaitFor(delegate { return Has(bEvents, SessionEventKind.CallRing); }, 5000));
            b.AcceptCall(dm.Id);
            c.Ok("the call is active for both, with B in it", ProtocolSelfTest.WaitFor(delegate { ActiveCall ac = a.CallIn(dm.Id); ActiveCall bc = b.CallIn(dm.Id); return ac != null && bc != null && bc.Participants.Contains(b.Me.Id); }, 5000));
            c.Ok("A is told B joined", ProtocolSelfTest.WaitFor(delegate { return HasText(aEvents, SessionEventKind.CallNote, "joined"); }, 5000));

            c.Section("Audio between two native participants (generated tones)");
            CallEngine ea = new CallEngine();
            CallEngine eb = new CallEngine();
            CallOptions oa = new CallOptions(); oa.UseDevices = false; oa.TestToneHz = 440;
            CallOptions ob = new CallOptions(); ob.UseDevices = false; ob.TestToneHz = 880;
            CallToken ta = a.Api.GetCallToken(dm.Id);
            CallToken tb = b.Api.GetCallToken(dm.Id);
            Stopwatch sw = Stopwatch.StartNew();
            ea.Join(ta.Url, ta.Token, oa);
            eb.Join(tb.Url, tb.Token, ob);
            c.Ok("both joined the LiveKit room in " + sw.ElapsedMilliseconds + " ms (" + ea.RoomName + ")", ea.Connected && eb.Connected);
            string idA = ea.LocalIdentity, idB = eb.LocalIdentity;
            c.Ok("identities are userId:device", idA == a.Me.Id + ":" + a.Api.DeviceId && idB == b.Me.Id + ":" + b.Api.DeviceId);
            c.Ok("A sees B as a participant", ProtocolSelfTest.WaitFor(delegate { return ea.Find(idB) != null; }, 8000));
            c.Ok("B sees A as a participant", ProtocolSelfTest.WaitFor(delegate { return eb.Find(idA) != null; }, 8000));
            c.Ok("B receives A's audio frames", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = eb.Find(idA); return p != null && p.Frames > 50; }, 10000));
            c.Ok("A receives B's audio frames", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = ea.Find(idB); return p != null && p.Frames > 50; }, 10000));
            CallParticipant pa = eb.Find(idA), pb = ea.Find(idB);
            c.Ok("the audio B hears is not silence (peak " + (pa != null ? pa.Peak.ToString("0.000") : "?") + ")", pa != null && pa.Peak > 0.05);
            c.Ok("the audio A hears is not silence (peak " + (pb != null ? pb.Peak.ToString("0.000") : "?") + ")", pb != null && pb.Peak > 0.05);

            ea.StartTestCamera(320, 240);
            c.Ok("A's camera shows on B as a published camera", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = eb.Find(idA); return p != null && p.HasCamera; }, 8000));
            c.Ok("B receives A's video frames", ProtocolSelfTest.WaitFor(delegate { return eb.HasFrame(idA, false); }, 10000));
            c.Ok("A sees its own camera preview", ea.HasFrame(idA, false));
            ea.StopCamera();
            c.Ok("turning the camera off removes it on B", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = eb.Find(idA); return p != null && !p.HasCamera; }, 8000));

            int scw, sch;
            byte[] shot = Hearth.Calls.ScreenGrabber.Grab(1280, out scw, out sch);
            ea.StartScreen(scw, sch);
            ea.PushScreenFrame(shot, scw, sch);
            for (int i = 0; i < 10; i++) { ea.PushScreenFrame(Hearth.Calls.ScreenGrabber.Grab(1280, out scw, out sch), scw, sch); Thread.Sleep(120); }
            c.Ok("A's screen share shows on B as a screen tile (" + scw + "x" + sch + ")", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = eb.Find(idA); return p != null && p.HasScreen; }, 8000));
            c.Ok("B receives the shared screen frames", ProtocolSelfTest.WaitFor(delegate { ea.PushScreenFrame(Hearth.Calls.ScreenGrabber.Grab(1280, out scw, out sch), scw, sch); return eb.HasFrame(idA, true); }, 10000));
            ea.StopScreen();
            c.Ok("stopping the share removes the tile", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = eb.Find(idA); return p != null && !p.HasScreen; }, 8000));

            ea.SetMuted(true);
            c.Ok("muting A shows on B", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = eb.Find(idA); return p != null && p.MicMuted; }, 5000));
            ea.SetMuted(false);
            c.Ok("unmuting A shows on B", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = eb.Find(idA); return p != null && !p.MicMuted; }, 5000));
            long framesBefore = eb.Find(idA).Frames;
            Thread.Sleep(1500);
            c.Ok("audio flows again after unmuting", eb.Find(idA).Frames > framesBefore + 20);
            a.SignalCallState(dm.Id, true);

            eb.Leave();
            c.Ok("A sees B leave", ProtocolSelfTest.WaitFor(delegate { return ea.Find(idB) == null; }, 8000));
            ea.Leave();
            c.Ok("the engines left cleanly", !ea.Connected && !eb.Connected);
            if (Environment.GetEnvironmentVariable("HEARTH_TEST_DEVICES") == "1") DeviceTest(c, a, b, dm);

            a.EndCall(dm.Id);
            c.Ok("ending the call reaches B", ProtocolSelfTest.WaitFor(delegate { return Has(bEvents, SessionEventKind.CallEnd); }, 5000));
            b.Stop();

            WebInterop(c, server, a, dm, null, null);
            a.EndCall(dm.Id);
            Encrypted(c, server, a);
            Thread.Sleep(300);
            a.Stop();
        }

        /// <summary>
        /// Opens the real microphone and speakers through the call component's platform audio module (HEARTH_TEST_DEVICES=1).
        /// The other participant is a very quiet generated tone, so nothing loud plays.
        /// </summary>
        private static void DeviceTest(Checks c, Session a, Session b, RoomInfo dm)
        {
            c.Section("Real audio devices (platform audio module)");
            CallEngine.DeviceList dl = CallEngine.ListDevices();
            Console.WriteLine("  recording devices: " + string.Join(" | ", dl.Recording.ToArray()));
            Console.WriteLine("  playout devices:   " + string.Join(" | ", dl.Playout.ToArray()));
            c.Ok("the call component lists audio devices", dl.Recording.Count > 0 && dl.Playout.Count > 0);
            CallEngine quiet = new CallEngine();
            CallOptions oq = new CallOptions();
            oq.UseDevices = false; oq.TestToneHz = 600; oq.TestToneAmplitude = 0.004;
            CallToken tq = b.Api.GetCallToken(dm.Id);
            quiet.Join(tq.Url, tq.Token, oq);
            CallEngine dev = new CallEngine();
            CallOptions od = new CallOptions();
            od.UseDevices = true;
            CallToken td = a.Api.GetCallToken(dm.Id);
            dev.Join(td.Url, td.Token, od);
            string me = dev.LocalIdentity, other = quiet.LocalIdentity;
            Console.WriteLine("  device call: mic problem = '" + dev.MicProblem + "'");
            c.Ok("the microphone opened and was published through the platform audio module", dev.MicProblem.Length == 0 && dev.Find(me) != null && dev.Find(me).HasMic);
            c.Ok("the other participant sees the microphone published", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = quiet.Find(me); return p != null && p.HasMic; }, 10000));
            c.Ok("the microphone's audio reaches the other participant", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = quiet.Find(me); return p != null && p.Frames > 50; }, 10000));
            c.Ok("remote audio reaches the playout path (frames metered)", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = dev.Find(other); return p != null && p.Frames > 50; }, 10000));
            CallParticipant mp = quiet.Find(me);
            Console.WriteLine("  microphone as heard by the other participant: peak " + (mp != null ? mp.Peak.ToString("0.0000") : "?") + ", " + (mp != null ? mp.Frames : 0) + " frames");
            if (dl.RecordingIds.Count > 0 && dl.PlayoutIds.Count > 0)
            {
                c.Ok("choosing a microphone during the call works", dev.SelectMic(dl.RecordingIds[0]).Length == 0);
                c.Ok("choosing speakers during the call works", dev.SelectSpeaker(dl.PlayoutIds[0]).Length == 0);
            }
            Hearth.Calls.MicMeter mm = new Hearth.Calls.MicMeter();
            c.Ok("the microphone level meter opens the input", mm.Start(null));
            mm.Stop();
            dev.SetMuted(true);
            c.Ok("muting the real microphone track works", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = quiet.Find(me); return p != null && p.MicMuted; }, 5000));
            dev.Leave();
            quiet.Leave();
        }

        /// <summary>End-to-end encrypted calls: the media key is derived from the room's group key, as the web client does.</summary>
        private static void Encrypted(Checks c, string server, Session a)
        {
            c.Section("End-to-end encrypted calls");
            RoomInfo room = null;
            foreach (RoomInfo r in a.Rooms()) if (r.Encrypted && r.Kind == "group") room = r;
            if (room == null || !a.Keys.Ready)
            {
                Console.WriteLine("  SKIPPED  needs an encrypted group this device can read (the seeded scratch server has one)");
                return;
            }
            Session b = ProtocolSelfTest.SecondSession(server, "me", "password123");
            b.Load();
            byte[] ka = a.Keys.MediaKeyText(room.Id), kb = b.Keys.MediaKeyText(room.Id);
            c.Ok("both devices derive the same media key from the group key", ka != null && kb != null && Convert.ToBase64String(ka) == Convert.ToBase64String(kb));
            if (ka == null || kb == null) return;

            CallEngine ea = new CallEngine(), eb = new CallEngine();
            CallOptions oa = new CallOptions(); oa.UseDevices = false; oa.TestToneHz = 440; oa.E2eeKey = ka; oa.ProbeHz = 880;
            CallOptions ob = new CallOptions(); ob.UseDevices = false; ob.TestToneHz = 880; ob.E2eeKey = kb; ob.ProbeHz = 440;
            CallToken ta = a.Api.GetCallToken(room.Id), tb = b.Api.GetCallToken(room.Id);
            ea.Join(ta.Url, ta.Token, oa);
            eb.Join(tb.Url, tb.Token, ob);
            string idA = ea.LocalIdentity, idB = eb.LocalIdentity;
            c.Ok("with the same key B hears A", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = eb.Find(idA); return p != null && p.Frames > 50 && p.ToneRatio > 0.5; }, 15000));
            c.Ok("with the same key A hears B", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = ea.Find(idB); return p != null && p.Frames > 50 && p.ToneRatio > 0.5; }, 15000));
            eb.Leave();
            ProtocolSelfTest.WaitFor(delegate { return ea.Find(idB) == null; }, 8000);

            // a participant with the wrong key must not get usable audio
            byte[] wrong = (byte[])kb.Clone();
            wrong[0] = (byte)(wrong[0] == (byte)'A' ? 'B' : 'A');
            CallEngine ew = new CallEngine();
            CallOptions ow = new CallOptions(); ow.UseDevices = false; ow.TestToneHz = 880; ow.E2eeKey = wrong; ow.ProbeHz = 440;
            CallToken tw = b.Api.GetCallToken(room.Id);
            ew.Join(tw.Url, tw.Token, ow);
            Thread.Sleep(5000);
            CallParticipant heard = ew.Find(idA);
            double purity = heard != null ? heard.ToneRatio : 0;
            Console.WriteLine("  wrong key: heard peak " + (heard != null ? heard.Peak : 0).ToString("0.0000") + ", tone purity " + purity.ToString("0.000") + ", encryption state: " + ew.E2eeState);
            c.Ok("a participant with the wrong key does not hear the tone (it only gets noise or nothing)", purity < 0.4);
            ew.Leave();
            // and one that has no key at all (not even encryption switched on) must not hear it either
            ProtocolSelfTest.WaitFor(delegate { return ea.Find(idB) == null; }, 8000);
            CallEngine en = new CallEngine();
            CallOptions on = new CallOptions(); on.UseDevices = false; on.TestToneHz = 880; on.ProbeHz = 440;
            CallToken tn = b.Api.GetCallToken(room.Id);
            en.Join(tn.Url, tn.Token, on);
            Thread.Sleep(5000);
            CallParticipant plainHeard = en.Find(idA);
            double plainPurity = plainHeard != null ? plainHeard.ToneRatio : 0;
            Console.WriteLine("  no key at all: heard peak " + (plainHeard != null ? plainHeard.Peak : 0).ToString("0.0000") + " (the ciphertext decoded as audio), tone purity " + plainPurity.ToString("0.000"));
            c.Ok("a participant without encryption does not hear the tone from an encrypted call (ciphertext is noise)", plainPurity < 0.4);
            en.Leave();
            ea.Leave();

            byte[] pk = System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(Hearth.E2ee.E2eeCodec.DeriveFromPassphrase("call-interop passphrase", 3, 64 * 1024).Media));
            WebInterop(c, server, a, room, "call-interop passphrase", pk);
            a.EndCall(room.Id);
            b.Stop();
        }

        private static string FindScript()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 6 && dir != null; i++)
            {
                string cand = Path.Combine(Path.Combine(dir, "tests"), "web-call.mjs");
                if (File.Exists(cand)) return cand;
                DirectoryInfo p = Directory.GetParent(dir);
                dir = p == null ? null : p.FullName;
            }
            return null;
        }

        /// <summary>
        /// The browser side: a real headless Firefox (fake microphone) signs in to the Hearth web client as the
        /// other account and presses Call; the native client joins the same LiveKit room with the room's token.
        /// Audio must flow both ways. passphrase and mediaKey are for an end-to-end encrypted room.
        /// </summary>
        public static void WebInterop(Checks c, string server, Session a, RoomInfo room, string passphrase, byte[] mediaKey)
        {
            c.Section("Native <-> web client call interoperability (headless Firefox)" + (mediaKey != null ? ", end-to-end encrypted" : ""));
            string script = FindScript();
            string ff = Environment.GetEnvironmentVariable("FIREFOX");
            if (string.IsNullOrEmpty(ff)) ff = @"C:\Program Files\Mozilla Firefox\firefox.exe";
            if (script == null || !File.Exists(ff))
            {
                Console.WriteLine("  SKIPPED  needs tests/web-call.mjs, Node and Firefox (set FIREFOX to firefox.exe)");
                return;
            }
            string args = "\"" + script + "\" " + server + " " + ProtocolSelfTest.PeerUser + " " + ProtocolSelfTest.PeerPass + " " + room.Id;
            if (passphrase != null) args += " --e2ee-passphrase \"" + passphrase + "\"";
            ProcessStartInfo psi = new ProcessStartInfo("node", args);
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardInput = true;
            psi.CreateNoWindow = true;
            Process node = Process.Start(psi);
            List<string> lines = new List<string>();
            node.OutputDataReceived += new DataReceivedEventHandler(delegate(object o, DataReceivedEventArgs e) { if (e.Data != null) lock (lines) lines.Add(e.Data); });
            node.ErrorDataReceived += new DataReceivedEventHandler(delegate(object o, DataReceivedEventArgs e) { if (e.Data != null) lock (lines) lines.Add("stderr: " + e.Data); });
            node.BeginOutputReadLine();
            node.BeginErrorReadLine();
            CallEngine native = null;
            try
            {
                bool joined = ProtocolSelfTest.WaitFor(delegate { return Seen(lines, "WEB-JOINED") || Seen(lines, "WEB-ERROR"); }, 90000);
                c.Ok("the web client pressed Call and joined" + (Seen(lines, "WEB-ERROR") ? " (" + Last(lines, "WEB-ERROR") + ")" : ""), joined && Seen(lines, "WEB-JOINED"));
                if (!Seen(lines, "WEB-JOINED")) return;

                CallToken t = a.Api.GetCallToken(room.Id);
                native = new CallEngine();
                CallOptions o = new CallOptions();
                o.UseDevices = false;
                o.TestToneHz = 440;
                o.E2eeKey = mediaKey;
                native.Join(t.Url, t.Token, o);
                c.Ok("native joined the room the browser is in", native.Connected);
                CallParticipant web = null;
                c.Ok("native sees the browser participant", ProtocolSelfTest.WaitFor(delegate
                {
                    foreach (CallParticipant p in native.Participants()) if (!p.Local) { web = p; return true; }
                    return false;
                }, 15000));
                string webId = web != null ? web.Identity : "";
                c.Ok("native receives the browser's microphone audio",
                    ProtocolSelfTest.WaitFor(delegate { CallParticipant p = native.Find(webId); return p != null && p.Frames > 100; }, 15000));
                CallParticipant wp = native.Find(webId);
                c.Ok("the browser's audio is not silence (peak " + (wp != null ? wp.Peak.ToString("0.000") : "?") + ")", wp != null && wp.Peak > 0.01);
                bool got = ProtocolSelfTest.WaitFor(delegate { string l = Last(lines, "WEB-STATS "); return l != null && StatPackets(l) > 100; }, 30000);
                string stats = Last(lines, "WEB-STATS ");
                c.Ok("the browser receives the native audio (" + (stats ?? "no stats") + ")", got);
                c.Ok("the browser's received audio carries energy", stats != null && StatEnergy(stats) > 0.0);
                c.Ok("native sees the browser's camera", ProtocolSelfTest.WaitFor(delegate { CallParticipant p = native.Find(webId); return p != null && p.HasCamera; }, 10000));
                c.Ok("native receives and holds the browser's video frames", ProtocolSelfTest.WaitFor(delegate { return native.HasFrame(webId, false) && native.VideoFramesReceived > 10; }, 15000));
                bool realCam = Environment.GetEnvironmentVariable("HEARTH_TEST_CAMERA") == "1";
                Hearth.Calls.Camera cam = null;
                if (realCam)
                {
                    cam = new Hearth.Calls.Camera();
                    bool started = false;
                    CallEngine ne = native;
                    cam.Frame += new Hearth.Calls.CameraFrameHandler(delegate(byte[] bgra, int cw, int ch)
                    {
                        if (!started) { started = true; ne.StartCamera(cw, ch); }
                        if (ne.CameraOn) ne.PushCameraFrame(bgra, cw, ch);
                    });
                    c.Ok("the real camera opens (" + cam.Error + ")", cam.Start(null, 0));
                    Console.WriteLine("  real camera: " + cam.Name);
                }
                else native.StartTestCamera(320, 240);
                bool vid = ProtocolSelfTest.WaitFor(delegate { string l = Last(lines, "WEB-STATS "); return l != null && Num(l, "vidFrames") > 5; }, 20000);
                c.Ok("the browser decodes the native camera (" + (Last(lines, "WEB-STATS ") ?? "no stats") + ")", vid);
                if (realCam)
                {
                    c.Ok("the browser produced a picture of the camera", ProtocolSelfTest.WaitFor(delegate { return Last(lines, "WEB-FRAME ") != null; }, 15000));
                    string wf = Last(lines, "WEB-FRAME ");
                    if (wf != null)
                    {
                        double mean = Num(wf, "mean"), mn = Num(wf, "min"), mx = Num(wf, "max");
                        Console.WriteLine("  browser frame " + Num(wf, "w") + "x" + Num(wf, "h") + ", mean luma " + mean.ToString("0") + ", min " + mn + ", max " + mx);
                        c.Ok("that picture is not blank", mx - mn > 40);
                        int pi = wf.IndexOf("base64,");
                        string dir = Environment.GetEnvironmentVariable("HEARTH_TEST_FRAME_DIR");
                        if (pi > 0 && !string.IsNullOrEmpty(dir)) File.WriteAllBytes(Path.Combine(dir, "browser-received-frame.png"), Convert.FromBase64String(wf.Substring(pi + 7, wf.IndexOf('"', pi) - pi - 7)));
                    }
                    cam.Stop();
                }
            }
            finally
            {
                try { node.StandardInput.WriteLine("quit"); } catch (Exception) { }
                if (native != null) native.Leave();
                if (!node.WaitForExit(15000)) { try { node.Kill(); } catch (Exception) { } }
            }
        }

        private static bool Seen(List<string> lines, string prefix)
        {
            lock (lines) { foreach (string l in lines) if (l.StartsWith(prefix)) return true; }
            return false;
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
            while (j < json.Length && (char.IsDigit(json[j]) || json[j] == '.' || json[j] == '-' || json[j] == 'e' || json[j] == 'E' || json[j] == '+')) j++;
            double d;
            return double.TryParse(json.Substring(i, j - i), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        private static double StatPackets(string line) { return Num(line, "inPackets"); }
        private static double StatEnergy(string line) { return Num(line, "energy"); }

        private static bool Has(List<SessionEvent> list, SessionEventKind k)
        {
            lock (list) { foreach (SessionEvent e in list) if (e.Kind == k) return true; }
            return false;
        }

        private static bool HasText(List<SessionEvent> list, SessionEventKind k, string text)
        {
            lock (list) { foreach (SessionEvent e in list) if (e.Kind == k && e.Text == text) return true; }
            return false;
        }
    }
}
