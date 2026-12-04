using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Calls;
using Hearth.Model;

namespace Hearth.UI
{
    public delegate void NotifyHandler(string title, string text, string roomId);

    /// <summary>
    /// Runs voice calls for the signed-in session: starting, answering and leaving, the call window, the
    /// ringing window, and Hearth's call signalling (call.* frames) around the LiveKit media. One call at a
    /// time. Everything that needs the call component goes through CallSupport first, so on Windows
    /// before 10 the person gets a plain explanation instead of a feature that cannot work.
    /// </summary>
    public sealed class CallController
    {
        /// <summary>The room this process is in a call in, or "" (read by the chat windows to label their Call button).</summary>
        public static string InCallRoomId = "";

        /// <summary>The call this process is in (there is at most one), so a window that gains focus can ask for its microphone to be refreshed.</summary>
        private static CallController current;
        private long lastMicRefresh;

        /// <summary>
        /// Some PCs (seen on a Windows machine after a remote-control session) stop sending the microphone when a window of the app changes focus, until
        /// the person mutes and unmutes. Reapply the chosen recording device when a window gains focus, at most every ten seconds.
        /// Recovery never changes the person's mute choice.
        /// </summary>
        public static void RefreshMicrophone()
        {
            CallController c = current;
            if (c != null) c.RefreshMic();
        }

        private void RefreshMic()
        {
            CallEngine eng = engine;
            if (eng == null || !joined || eng.Muted || leaving) return;
            // Never close a device that is delivering audio: the re-apply stops the capture before it sets it again,
            // so running it while the microphone works is worse than not running it at all.
            MicMeter m = meter;
            if (m != null && m.Level > 0.02) return;
            long now = Environment.TickCount;
            if (now - lastMicRefresh < 10000 && now >= lastMicRefresh) return;
            lastMicRefresh = now;
            System.Threading.ThreadPool.QueueUserWorkItem(new System.Threading.WaitCallback(delegate(object o)
            {
                try
                {
                    if (eng != engine || !joined || leaving || eng.Muted) return;
                    string id = ResolveMicId();
                    if (id.Length == 0)
                    {
                        // Nothing to re-apply: the component lists no recording device. Asking it to select "" is what
                        // it answered "Device not found" to (b's client.log, 2026-12-01, four times in three minutes).
                        Paths.Log("microphone refresh skipped: the call component lists no recording device");
                        return;
                    }
                    string error = eng.SelectMic(id);
                    if (error.Length > 0) throw new InvalidOperationException(error);
                    Paths.Log("microphone device refreshed after a window gained focus");
                }
                catch (Exception ex)
                {
                    Paths.Log("microphone refresh failed: " + ex.Message);
                }
            }));
        }

        /// <summary>
        /// The recording device id to hand the call component. The saved one when the component still lists it;
        /// otherwise the component's first recording device, which is the system default. An empty answer means the
        /// component lists nothing and the caller must not re-apply anything.
        /// </summary>
        private string ResolveMicId()
        {
            string saved = settings.Get("call.mic", "");
            CallEngine.DeviceList d = CallEngine.ListDevices();
            if (d.Error.Length > 0) return saved;
            for (int i = 0; i < d.RecordingIds.Count; i++)
                if (d.RecordingIds[i] == saved) return saved;
            if (d.RecordingIds.Count == 0) return saved;
            string name = d.Recording.Count > 0 ? d.Recording[0] : d.RecordingIds[0];
            if (saved.Length > 0) Paths.Log("microphone refresh: the saved device is gone, using " + name);
            return d.RecordingIds[0];
        }

        private readonly Session session;
        private readonly Control sync;
        private readonly Settings settings;
        private MicMeter meter;
        private ScreenShare share;
        private long lastSignal;
        // A WinForms Timer is a WM_TIMER, and Windows only synthesizes WM_TIMER when the message queue is empty.
        // A call with video flowing posts a message per frame burst, so the queue is never empty and those timers
        // stop firing: the participant list then never updates and the person who joined after us stays invisible
        // until something forces a repaint. A threading timer posts its work like any other message, so it is served.
        private System.Threading.Timer pump;
        private int pumpBusy;
        private long lastPump;
        private CallEngine engine;
        private CallForm form;
        private IncomingCallForm incoming;
        private string roomId = "";
        private bool leaving;
        private bool joined;
        private Camera cam;
        private Hearth.Legacy.LegacyCallRunner legacy;

        public event NotifyHandler Notify;

        public CallController(Session session, Control sync, Settings settings)
        {
            this.settings = settings;
            this.session = session;
            this.sync = sync;
            session.Changed += new SessionHandler(OnSession);
        }

        public bool InCall { get { return engine != null || legacy != null; } }
        public string CurrentRoom { get { return roomId; } }

        public void Dispose()
        {
            session.Changed -= new SessionHandler(OnSession);
            StopPump();
            CloseIncoming();
            if (engine != null) LeaveNow(false);
            if (legacy != null) { Hearth.Legacy.LegacyCallRunner l = legacy; legacy = null; l.Leave(); }
        }

        // ------------------------------------------------------------ starting and answering

        /// <summary>Call this conversation (or join the call that is already going in it).</summary>
        public void Start(IWin32Window owner, string room)
        {
            bool compat = !NativeCalls();
            if (legacy != null)
            {
                if (roomId == room && legacy.Form != null) { legacy.Form.Show(); legacy.Form.Activate(); return; }
                LunaMessageBox.Show(owner, "You are already in a call. Leave it before starting another.", "Voice calls", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (engine != null)
            {
                if (roomId == room && form != null) { form.Show(); form.Activate(); return; }
                LunaMessageBox.Show(owner, "You are already in a call. Leave it before starting another.", "Voice calls", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            RoomInfo r = session.Room(room);
            if (r == null) return;
            string legacyKey = null;
            if (compat && r.Encrypted)
            {
                legacyKey = AskLegacyKey(owner, room);
                if (legacyKey == null) return;
            }
            byte[] key = null;
            if (r.Encrypted)
            {
                key = session.Keys.MediaKeyText(room);
                if (key == null)
                {
                    LunaMessageBox.Show(owner, "This conversation is end-to-end encrypted and this device does not have its key yet, so it cannot join the call. " +
                        "Open Hearth on a device that has the key and approve this device first.", "Voice calls", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }
            ActiveCall live = session.CallIn(room);
            if (live == null || (live.Participants.Count == 0 && !live.Ringing)) session.StartCall(room);
            if (compat) BeginLegacy(room, r, legacyKey); else Begin(room, r, key);
        }

        public void AnswerIncoming(string room) { Answer(room); }

        public void ToggleMuteNow() { ToggleMute(); }

        public void ToggleCameraNow() { ToggleCamera(); }

        private void Answer(string room)
        {
            CloseIncoming();
            bool compat = !NativeCalls();
            if (engine != null || legacy != null) { session.DeclineCall(room); return; }
            RoomInfo r = session.Room(room);
            if (r == null) return;
            string legacyKey = null;
            if (compat && r.Encrypted)
            {
                legacyKey = AskLegacyKey(null, room);
                if (legacyKey == null) { session.DeclineCall(room); return; }
            }
            byte[] key = null;
            if (r.Encrypted)
            {
                key = session.Keys.MediaKeyText(room);
                if (key == null)
                {
                    LunaMessageBox.Show("This conversation is end-to-end encrypted and this device does not have its key yet, so it cannot join the call.", "Voice calls", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    session.DeclineCall(room);
                    return;
                }
            }
            session.AcceptCall(room);
            if (compat) BeginLegacy(room, r, legacyKey); else Begin(room, r, key);
        }

        /// <summary>True when this PC can run the native call component; otherwise (XP, 7, 32-bit, no component) calls use the compatibility path through the server's bridge.</summary>
        public static bool NativeCalls()
        {
            return !CallSupport.ForceLegacy && CallSupport.WhyNot() == null;
        }

        /// <summary>
        /// An encrypted conversation on a PC that calls through the server's bridge: the bridge has to hold the call's key to take part, so it
        /// could listen in for the length of the call. Ask first, every time. Returns the key as text, or null when there is no key or no consent.
        /// </summary>
        private string AskLegacyKey(IWin32Window owner, string room)
        {
            byte[] key = session.Keys.MediaKeyText(room);
            if (key == null)
            {
                string no = "This conversation is end-to-end encrypted and this device does not have its key yet, so it cannot join the call. Open Hearth on a device that has the key and approve this device first.";
                if (owner != null) LunaMessageBox.Show(owner, no, "Voice calls", MessageBoxButtons.OK, MessageBoxIcon.Information); else LunaMessageBox.Show(no, "Voice calls", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            string ask = "This conversation is end-to-end encrypted.\r\n\r\nThis PC joins calls through your Hearth server. To take part, the server has to be given the call's key for as long as you are in the call, which means it could listen in. Nobody else can.\r\n\r\nJoin the call anyway?";
            DialogResult dr = owner != null ? LunaMessageBox.Show(owner, ask, "Encrypted call", MessageBoxButtons.YesNo, MessageBoxIcon.Question) : LunaMessageBox.Show(ask, "Encrypted call", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (dr != DialogResult.Yes) return null;
            return System.Text.Encoding.ASCII.GetString(key);
        }

        private void BeginLegacy(string room, RoomInfo r, string mediaKey)
        {
            roomId = room;
            InCallRoomId = room;
            string title = session.Me != null ? r.Title(session.Me.Id) : r.Name;
            Hearth.Legacy.LegacyCallRunner run = new Hearth.Legacy.LegacyCallRunner(session, sync, room, title);
            legacy = run;
            run.MediaKey = mediaKey;
            string tone = Environment.GetEnvironmentVariable("HEARTH_LEGACY_TONE"); // test aid: no microphone or speakers, a generated tone
            if (!string.IsNullOrEmpty(tone)) run.TestToneHz = double.Parse(tone, System.Globalization.CultureInfo.InvariantCulture);
            run.Finished += new EventHandler(delegate
            {
                if (legacy == run) { legacy = null; InCallRoomId = ""; roomId = ""; }
                if (run.Reason.Length > 0) LunaMessageBox.Show(run.Reason, "Voice calls", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
            run.Begin(true);
        }

        public Hearth.Legacy.LegacyCallRunner LegacyRun { get { return legacy; } }

        private void Begin(string room, RoomInfo r, byte[] key)
        {
            roomId = room;
            leaving = false;
            joined = false;
            InCallRoomId = room;
            current = this;
            engine = new CallEngine();
            CallEngine eng = engine;
            string title = session.Me != null ? r.Title(session.Me.Id) : r.Name;
            form = new CallForm(session, room, title, r.Encrypted);
            form.MuteClicked += new EventHandler(delegate { ToggleMute(); });
            form.LeaveClicked += new EventHandler(delegate { Leave(); });
            form.CameraClicked += new EventHandler(delegate { ToggleCamera(); });
            form.ScreenClicked += new EventHandler(delegate { ToggleScreen(); });
            form.SettingsClicked += new EventHandler(delegate { ShowDevices(); });
            form.SetEngine(eng);
            form.EndForEveryoneClicked += new EventHandler(delegate { Leave(true); });
            form.Show();
            form.Activate();
            StartPump();
            Sounds.Play("online");
            CallOptions opts = new CallOptions();
            opts.UseDevices = true;
            opts.RecordingDeviceId = settings.Get("call.mic", "");
            opts.PlayoutDeviceId = settings.Get("call.speaker", "");
            opts.E2eeKey = key;
            string tone = Environment.GetEnvironmentVariable("HEARTH_CALL_TONE"); // test aid: no sound device, a quiet generated tone
            if (!string.IsNullOrEmpty(tone))
            {
                opts.UseDevices = false;
                opts.TestToneHz = double.Parse(tone, System.Globalization.CultureInfo.InvariantCulture);
                opts.TestToneAmplitude = 0.02;
            }
            eng.Ended += new EventHandler(delegate
            {
                sync.BeginInvoke(new MethodInvoker(delegate { if (eng == engine && !leaving) OnDropped(eng.EndReason); }));
            });
            Async.Run(sync, delegate
            {
                CallToken t = session.Api.GetCallToken(room);
                eng.Join(t.Url, t.Token, opts);
                return null;
            }, delegate(object o, Exception ex)
            {
                if (eng != engine) { try { eng.Leave(); } catch (Exception) { } return; }
                if (ex != null)
                {
                    string msg = ex.Message;
                    Paths.Log("call join failed: " + msg);
                    LeaveNow(true);
                    // Let the server decide whether the call is empty: this device's participant snapshot can lag.
                    session.LeaveCall(room);
                    LunaMessageBox.Show(msg, "Voice calls", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                joined = true;
                meter = new MicMeter();
                if (!meter.Start(settings.Get("call.micname", ""))) { Paths.Log("mic meter: " + meter.Error); meter = null; }
                session.JoinCall(room);
                SignalState();
                if (form != null)
                {
                    form.MarkConnected();
                    form.SetMuted(false);
                    if (eng.MicProblem.Length > 0) form.SetStatus("Connected, but your microphone could not be used: " + eng.MicProblem);
                }
            });
        }

        // ------------------------------------------------------------ in the call

        private void ToggleMute()
        {
            CallEngine eng = engine;
            if (eng == null || !joined) return;
            bool next = !eng.Muted;
            string room = roomId;
            Async.Run(sync, delegate { eng.SetMuted(next); return null; }, delegate(object o, Exception ex)
            {
                if (ex != null) return;
                if (form != null) form.SetMuted(next);
                SignalState();
            });
        }

        private void ToggleCamera()
        {
            CallEngine eng = engine;
            if (eng == null || !joined || form == null) return;
            if (cam != null) { StopCamera(); return; }
            string tone = Environment.GetEnvironmentVariable("HEARTH_CALL_TESTCAM");
            if (!string.IsNullOrEmpty(tone))
            {
                Async.Run(sync, delegate { eng.StartTestCamera(320, 240); return null; }, delegate(object o, Exception ex) { if (form != null) form.SetCameraOn(ex == null); });
                return;
            }
            Camera c = new Camera();
            if (!c.Start(sync, 0, settings.CamQuality))
            {
                LunaMessageBox.Show(form, c.Error + "\r\n\r\nCameras are read through Video for Windows. Some modern cameras only offer a Media Foundation driver; those cannot be used by this client yet.", "Camera", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            cam = c;
            bool started = false;
            c.Frame += new CameraFrameHandler(delegate(byte[] bgra, int w, int h)
            {
                if (!started)
                {
                    started = true;
                    eng.StartCamera(w, h);
                    sync.BeginInvoke(new MethodInvoker(delegate { if (form != null) form.SetCameraOn(true); SignalState(); })); // this runs on the capture thread
                }
                if (eng.CameraOn) eng.PushCameraFrame(bgra, w, h);
            });
        }

        private void ShowDevices()
        {
            using (DeviceForm d = new DeviceForm(settings, engine))
            {
                d.ShowDialog(form);
            }
            if (meter != null) { meter.Stop(); meter = new MicMeter(); if (!meter.Start(settings.Get("call.micname", ""))) meter = null; }
        }

        /// <summary>Tells the others what this device is sending (the web client shows "sharing screen" from it).</summary>
        private void SignalState()
        {
            CallEngine eng = engine;
            if (eng == null || !joined || roomId.Length == 0) return;
            lastSignal = Environment.TickCount;
            session.SignalCallState(roomId, !eng.Muted && eng.MicProblem.Length == 0, eng.CameraOn, eng.ScreenOn);
        }

        private void ToggleScreen()
        {
            CallEngine eng = engine;
            if (eng == null || !joined || form == null) return;
            if (share != null) { StopScreen(); return; }
            List<ScreenSource> screens = ScreenSource.List(IntPtr.Zero);
            List<ScreenSource> windows = ScreenSource.Windows(form.Handle);
            form.ShowSharePicker(screens, windows, new CallForm.SourcePicked(StartShare), ShareQuality.From(settings.Get("call.sharequality", "everyday")), new CallForm.QualityPicked(delegate(string id) { settings.Set("call.sharequality", id); settings.Save(); }));
        }

        /// <summary>Starts sharing a screen or window (also the entry point for the tests).</summary>
        public void StartShare(ScreenSource src)
        {
            CallEngine eng = engine;
            if (eng == null || !joined || form == null || share != null) return;
            ScreenShare sh = new ScreenShare(eng, src, ShareQuality.From(settings.Get("call.sharequality", "everyday")));
            share = sh;
            sh.Ended += new EventHandler(delegate { sync.BeginInvoke(new MethodInvoker(delegate { if (share == sh) StopScreen(); })); });
            Async.Run(sync, delegate { sh.Start(); return null; }, delegate(object o, Exception ex)
            {
                if (ex != null)
                {
                    if (share == sh) share = null;
                    LunaMessageBox.Show(form, ex.Message, "Share screen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (engine != eng || form == null || share != sh) { sh.Stop(); return; }
                form.SetSharing(true);
                SignalState();
            });
        }

        public bool Sharing { get { return share != null; } }

        private void StopScreen()
        {
            ScreenShare sh = share;
            share = null;
            CallEngine eng = engine;
            if (form != null) form.SetSharing(false);
            if (sh != null || eng != null)
                Async.Run(sync, delegate { if (sh != null) sh.Stop(); if (eng != null) eng.StopScreen(); return null; }, delegate(object o, Exception ex) { SignalState(); });
        }

        private void StopCamera()
        {
            Camera c = cam;
            cam = null;
            if (c != null) c.Stop();
            CallEngine eng = engine;
            if (eng != null) Async.Run(sync, delegate { eng.StopCamera(); return null; }, delegate(object o, Exception ex) { SignalState(); });
            if (form != null) form.SetCameraOn(false);
        }

        public void Leave() { Leave(false); }

        /// <summary>Leave this device; only the explicit End for everyone action ends the whole call.</summary>
        public void Leave(bool endForEveryone)
        {
            if (legacy != null) { legacy.Leave(); return; }
            if (engine == null || leaving) return;
            string room = roomId;
            LeaveNow(true);
            if (endForEveryone) session.EndCall(room); else session.LeaveCall(room);
        }

        private void OnDropped(string reason)
        {
            string room = roomId;
            LeaveNow(true);
            session.LeaveCall(room);
            LunaMessageBox.Show(reason.Length > 0 ? reason : "The call ended.", "Voice calls", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void LeaveNow(bool closeWindow)
        {
            leaving = true;
            StopPump();
            if (cam != null) { cam.Stop(); cam = null; }
            if (share != null) { ScreenShare sh0 = share; share = null; sh0.Stop(); }
            if (meter != null) { meter.Stop(); meter = null; }
            CallEngine eng = engine;
            CallForm f = form;
            engine = null;
            form = null;
            InCallRoomId = "";
            if (current == this) current = null;
            if (f != null && closeWindow) f.CloseAfterLeave();
            if (eng != null)
            {
                System.Threading.ThreadPool.QueueUserWorkItem(new System.Threading.WaitCallback(delegate(object o)
                {
                    try { eng.Leave(); } catch (Exception ex) { Paths.Log("call leave failed: " + ex.Message); }
                }));
            }
            Sounds.Play("online");
        }

        private void StartPump()
        {
            StopPump();
            System.Threading.Interlocked.Exchange(ref pumpBusy, 0);
            lastPump = 0;
            pump = new System.Threading.Timer(new System.Threading.TimerCallback(OnPumpTimer), null, 0, 150);
        }

        private void StopPump()
        {
            System.Threading.Timer t = pump;
            pump = null;
            if (t != null) { try { t.Dispose(); } catch (Exception) { } }
        }

        private void OnPumpTimer(object state)
        {
            // One pump at a time: while the window is busy the next tick is skipped, never queued behind it.
            if (System.Threading.Interlocked.CompareExchange(ref pumpBusy, 1, 0) != 0) return;
            Control c = sync;
            if (c == null || !c.IsHandleCreated || c.IsDisposed || leaving || engine == null)
            {
                System.Threading.Interlocked.Exchange(ref pumpBusy, 0);
                return;
            }
            try { c.BeginInvoke(new MethodInvoker(PumpOnce)); }
            catch (Exception) { System.Threading.Interlocked.Exchange(ref pumpBusy, 0); }
        }

        private void PumpOnce()
        {
            try
            {
                long late = lastPump == 0 ? 0 : Environment.TickCount - lastPump;
                if (late > 2000) Paths.Log("call: the window was busy for " + late + " ms; the participant list kept updating anyway");
                lastPump = Environment.TickCount;
                OnPump(null, EventArgs.Empty);
            }
            finally { System.Threading.Interlocked.Exchange(ref pumpBusy, 0); }
        }

        private void OnPump(object sender, EventArgs e)
        {
            CallEngine eng = engine;
            CallForm f = form;
            if (eng == null || f == null || f.IsDisposed) return;
            if (joined) f.SetPeople(eng.Participants());
            if (meter != null) f.SetLocalLevel(eng.Muted ? 0 : meter.Level);
            if (joined && Environment.TickCount - lastSignal > 10000) SignalState(); // the heartbeat the web client also sends
        }

        // ------------------------------------------------------------ ringing

        private void OnSession(SessionEvent e)
        {
            switch (e.Kind)
            {
                case SessionEventKind.CallRing:
                    OnRing(e);
                    break;
                case SessionEventKind.CallRingStop:
                    if (incoming != null && incoming.RoomId == e.RoomId) CloseIncoming();
                    break;
                case SessionEventKind.CallEnd:
                    if (incoming != null && incoming.RoomId == e.RoomId) CloseIncoming();
                    if (engine != null && roomId == e.RoomId && !leaving)
                    {
                        LeaveNow(true);
                    }
                    if (legacy != null && roomId == e.RoomId) legacy.EndedByOthers();
                    break;
            }
        }

        private void OnRing(SessionEvent e)
        {
            Paths.Log("call: ringing from " + e.Text + " in room " + e.RoomId + " (busy=" + (engine != null || legacy != null) + ")");
            if (engine != null || legacy != null) return; // busy: the caller keeps ringing until it times out
            if (incoming != null) return;
            string name = e.User != null ? e.User.Name : (e.Text.Length > 0 ? e.Text : "Someone");
            string room = e.RoomId;
            RoomInfo ringing = session.Room(room);
            // a PC that cannot run the native call component answers through the compatibility path, except in an encrypted conversation
            string why = NativeCalls() ? null : (ringing != null && ringing.Encrypted ? "This conversation is end-to-end encrypted. Calls on this PC cannot join it; answer from a browser or a PC with Windows 10 or later." : null);
            incoming = new IncomingCallForm(session, room, e.User, name, why);
            incoming.Answered += new EventHandler(delegate { Answer(room); });
            incoming.Declined += new EventHandler(delegate
            {
                if (why == null) session.DeclineCall(room);
                CloseIncoming();
            });
            incoming.FormClosed += new FormClosedEventHandler(delegate { incoming = null; });
            incoming.Show();
            if (Notify != null) Notify(name + " is calling", why == null ? "Click to open Hearth and answer." : "You can answer from a browser.", room);
        }

        private void CloseIncoming()
        {
            IncomingCallForm f = incoming;
            incoming = null;
            if (f != null && !f.IsDisposed) f.Close();
        }
    }
}
