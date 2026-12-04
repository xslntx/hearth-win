using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Calls;
using Hearth.Model;
using Hearth.Net;
using Hearth.UI;

namespace Hearth.Legacy
{
    /// <summary>
    /// One call on the compatibility path (Windows XP and 7, or any PC without the native call component): the call window, the bridge
    /// connection (LegacyCallClient: 20 ms mu-law audio both ways) and Hearth's own call signalling (call.join, call.state, call.leave), the
    /// same frames the native call path sends. The bridge on the server joins the call's media room for this PC, so everyone else sees and
    /// hears one more person. No video on this path yet; use a headset (there is no echo cancellation).
    /// </summary>
    public sealed class LegacyCallRunner
    {
        private readonly Session session;
        private readonly Control sync;
        private readonly string roomId;
        private readonly string title;
        private LegacyCallClient client;
        private CallForm form;
        private readonly Timer pump = new Timer();
        private readonly SpeechGate gate = new SpeechGate();
        private bool leaving, joined, muted;
        private long lastSignal;
        private Camera cam;
        private long lastVideoTick;
        private bool camOn;
        private string lastState = "";
        private List<CallParticipant> others = new List<CallParticipant>();

        /// <summary>Raised once, on the UI thread, when the call is over for any reason (Reason says why when it was not the person's choice).</summary>
        public event EventHandler Finished;
        public string Reason = "";
        public CallForm Form { get { return form; } }
        public string RoomId { get { return roomId; } }
        public bool Joined { get { return joined; } }
        public LegacyCallClient Client { get { return client; } }
        /// <summary>Tests: no microphone or speakers, a generated tone goes up and what comes down is only measured.</summary>
        public double TestToneHz;
        /// <summary>An encrypted conversation: the call's media key (as the native path uses it), given to the bridge for the length of the call. Null otherwise.</summary>
        public string MediaKey;
        /// <summary>Tests: switch the echo control off (to measure what it does on real hardware).</summary>
        public bool NoEcho;
        /// <summary>Tests: send a generated red picture instead of a camera, about 8 a second.</summary>
        public bool TestVideo;
        public readonly ToneMeter Heard = new ToneMeter(16000);

        public LegacyCallRunner(Session session, Control sync, string roomId, string title)
        {
            this.session = session;
            this.sync = sync;
            this.roomId = roomId;
            this.title = title;
            pump.Interval = 150;
            pump.Tick += new EventHandler(OnPump);
        }

        /// <summary>Opens the window at once, connects in the background, and starts the audio when the bridge has let us in.</summary>
        public void Begin(bool showWindow)
        {
            form = new CallForm(session, roomId, title, false);
            form.UseLegacyLayout();
            form.CameraClicked += new EventHandler(delegate { ToggleCamera(); });
            form.MuteClicked += new EventHandler(delegate { ToggleMute(); });
            form.LeaveClicked += new EventHandler(delegate { Leave(); });
            if (showWindow) { form.Show(); form.Activate(); }
            Sounds.Play("online");
            Async.Run(sync, delegate
            {
                LegacyCallClient c = new LegacyCallClient();
                string error;
                if (!c.ConnectSession(session.Api.Http, roomId, session.Api.DeviceId, MediaKey, out error)) throw new InvalidOperationException(error);
                return c;
            }, delegate(object o, Exception ex)
            {
                if (leaving) { if (o != null) ((LegacyCallClient)o).Leave(); return; }
                if (ex != null) { Fail(ex.Message); return; }
                client = (LegacyCallClient)o;
                client.Changed += new EventHandler(OnClientChanged);
                if (NoEcho) client.Echo.Enabled = false;
                client.TileArrived += new WsClosedHandler(delegate(string id) { CallForm f = form; if (f != null && !f.IsDisposed) f.TileArrived(id); });
                if (form != null) form.SetTileSource(client);
                Paths.Log("legacy call: connected through the bridge (" + (MediaKey != null ? "encrypted conversation" : "plain") + "), " + (TestToneHz > 0 ? "test tone" : "real audio devices"));
                string micProblem = "";
                if (TestToneHz > 0) StartTestAudio();
                else
                {
                    string error;
                    if (!client.StartAudioDevices(out error)) micProblem = error;
                }
                joined = true;
                session.JoinCall(roomId);
                SignalState();
                if (form != null)
                {
                    form.MarkConnected();
                    form.SetStatus(micProblem.Length > 0 ? "Connected, but " + micProblem.TrimEnd('.').ToLowerInvariant() + "." : "Connected (compatibility call: phone-quality audio and small video)");
                    form.SetMuted(false);
                }
                pump.Start();
            });
        }

        private System.Threading.Thread toneThread;

        /// <summary>Test mode: 20 ms of the tone every 20 ms against the clock, and the audio that comes down goes to the meter.</summary>
        private void StartTestAudio()
        {
            client.OnPcm = new PcmHandler(delegate(short[] pcm) { Heard.Add(pcm); });
            toneThread = new System.Threading.Thread(new System.Threading.ThreadStart(delegate
            {
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                long sent = 0, phase = 0;
                while (client != null && client.Open && !leaving)
                {
                    while (sent * 20 <= sw.ElapsedMilliseconds)
                    {
                        short[] pcm = new short[320];
                        for (int i = 0; i < 320; i++) pcm[i] = (short)Math.Round(9000 * Math.Sin(2 * Math.PI * TestToneHz * (phase + i) / 16000.0));
                        phase += 320;
                        client.SendAudio(pcm);
                        sent++;
                    }
                    System.Threading.Thread.Sleep(2);
                }
            }));
            toneThread.IsBackground = true;
            toneThread.Start();
            if (TestVideo)
            {
                camOn = true;
                string mine = session.Me != null ? session.Me.Id + ":" + session.Api.DeviceId : "me";
                System.Threading.Thread vt = new System.Threading.Thread(new System.Threading.ThreadStart(delegate
                {
                    byte[] bgra = new byte[320 * 240 * 4];
                    for (int i = 0; i < bgra.Length; i += 4) { bgra[i] = 0; bgra[i + 1] = 0; bgra[i + 2] = 255; bgra[i + 3] = 255; } // red
                    while (client != null && client.Open && !leaving)
                    {
                        client.SendVideo(bgra, 320, 240);
                        System.Threading.Thread.Sleep(125);
                    }
                }));
                vt.IsBackground = true;
                vt.Start();
            }
        }

        private void OnClientChanged(object o, EventArgs e)
        {
            LegacyCallClient c = client;
            if (c == null || leaving) return;
            if (!c.Open)
            {
                string why = c.Closed.Length > 0 ? c.Closed : "";
                sync.BeginInvoke(new MethodInvoker(delegate { if (!leaving) Drop(why.Length > 0 ? "The call connection closed (" + why + ")." : "The call connection was lost."); }));
            }
        }

        private void OnPump(object sender, EventArgs e)
        {
            LegacyCallClient c = client;
            CallForm f = form;
            if (c == null || f == null || f.IsDisposed || leaving) return;
            string st = c.State;
            if (st != lastState)
            {
                lastState = st;
                ParseState(st);
            }
            List<CallParticipant> all = new List<CallParticipant>();
            CallParticipant me = new CallParticipant();
            me.Local = true;
            me.Identity = session.Me != null ? session.Me.Id + ":" + session.Api.DeviceId : "me";
            me.Name = session.Me != null ? session.Me.DisplayName : "You";
            me.HasCamera = camOn;
            me.HasMic = !muted;
            me.MicMuted = muted;
            me.Speaking = !muted && gate.Speaking(c.LocalLevel);
            me.Level = muted ? 0 : c.LocalLevel;
            all.Add(me);
            all.AddRange(others);
            f.SetPeople(all);
            f.SetLocalLevel(muted ? 0 : c.LocalLevel);
            if (Environment.TickCount - lastSignal > 10000) SignalState(); // the heartbeat the web and native clients also send
        }

        private void ParseState(string json)
        {
            try
            {
                Dictionary<string, object> o = Json.Obj(Json.Parse(json));
                if (o == null) return;
                string ended = Json.Str(o, "ended");
                if (ended.Length > 0) { Drop(ended); return; }
                List<object> arr = Json.Arr(Json.Get(o, "participants"));
                if (arr == null) return;
                List<CallParticipant> list = new List<CallParticipant>();
                foreach (object item in arr)
                {
                    Dictionary<string, object> p = Json.Obj(item);
                    if (p == null) continue;
                    CallParticipant cp = new CallParticipant();
                    cp.Identity = Json.Str(p, "id");
                    cp.Name = Json.Str(p, "name");
                    cp.HasMic = Json.Bool(p, "mic");
                    cp.MicMuted = !cp.HasMic;
                    cp.Speaking = Json.Bool(p, "speaking");
                    cp.HasCamera = Json.Bool(p, "cam");
                    cp.Level = cp.Speaking ? 0.6 : 0;
                    list.Add(cp);
                }
                list.Sort(delegate(CallParticipant a, CallParticipant b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
                others = list;
            }
            catch (Exception ex) { Paths.Log("legacy call: bad STATE: " + ex.Message); }
        }

        public List<CallParticipant> Others { get { return others; } }

        public void ToggleMute()
        {
            if (client == null || !joined) return;
            muted = !muted;
            client.SetMuted(muted);
            if (form != null) form.SetMuted(muted);
            SignalState();
        }

        /// <summary>The camera button: start the camera (Video for Windows, as the native path does) and send small JPEG pictures, about 8 a second.</summary>
        private void ToggleCamera()
        {
            if (client == null || !joined || form == null) return;
            if (cam != null) { StopCamera(); return; }
            Camera c = new Camera();
            if (!c.Start(sync, 0, Hearth.App.Settings.Open().CamQuality))
            {
                LunaMessageBox.Show(form, c.Error + "\r\n\r\nCameras are read through Video for Windows. Some modern cameras only offer a Media Foundation driver; those cannot be used by this client yet.", "Camera", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            cam = c;
            camOn = true;
            string mine = session.Me != null ? session.Me.Id + ":" + session.Api.DeviceId : "me";
            c.Frame += new CameraFrameHandler(delegate(byte[] bgra, int w, int h)
            {
                LegacyCallClient lc = client;
                if (lc == null || !camOn) return;
                long now = Environment.TickCount;
                if (now - lastVideoTick < 45) return; // never drop a picture a camera of about 10 a second gives; this only caps a fast camera at about 20 a second
                lastVideoTick = now;
                byte[] jpg = lc.SendVideo(bgra, w, h);
                try { lc.PutTile(mine, Jpeg.Decode(jpg)); } catch (Exception) { }
            });
            if (form != null) form.SetCameraOn(true);
            SignalState();
        }

        private void StopCamera()
        {
            Camera c = cam;
            cam = null;
            camOn = false;
            if (c != null) c.Stop();
            LegacyCallClient lc = client;
            if (lc != null)
            {
                lc.SendControl("{\"cmd\":\"camera\",\"on\":false}");
                lc.RemoveTile(session.Me != null ? session.Me.Id + ":" + session.Api.DeviceId : "me");
            }
            if (form != null) form.SetCameraOn(false);
            SignalState();
        }

        private void SignalState()
        {
            if (!joined || leaving) return;
            lastSignal = Environment.TickCount;
            session.SignalCallState(roomId, !muted, camOn, false);
        }

        /// <summary>The person leaves this device. The server checks whether anyone else remains.</summary>
        public void Leave()
        {
            if (leaving) return;
            Close();
            session.LeaveCall(roomId);
            Done("");
        }

        /// <summary>The call ended on the other side (everyone left, or the server ended it).</summary>
        public void EndedByOthers()
        {
            if (leaving) return;
            Close();
            Done("");
        }

        private void Drop(string why)
        {
            if (leaving) return;
            Close();
            session.LeaveCall(roomId);
            Done(why.Length > 0 ? why : "The call ended.");
        }

        private void Fail(string why)
        {
            Paths.Log("legacy call could not start: " + why);
            Close();
            session.LeaveCall(roomId);
            Done(why);
        }

        private void Close()
        {
            leaving = true;
            pump.Stop();
            if (cam != null) { cam.Stop(); cam = null; }
            camOn = false;
            LegacyCallClient c = client;
            client = null;
            if (c != null)
            {
                Paths.Log("legacy call ended: audio sent " + c.AudioSent + ", received " + c.AudioReceived + "; video sent " + c.VideoSent + ", tiles received " + c.TilesReceived + "; echo control: delay " + (c.Echo.DelayKnown ? c.Echo.DelayMs + " ms" : "not found") + ", coupling " + c.Echo.Coupling.ToString("0.00") + ", gain " + c.Echo.Gain.ToString("0.00"));
                try { c.SendControl("{\"cmd\":\"leave\"}"); } catch (Exception) { }
                c.Leave();
            }
            CallForm f = form;
            form = null;
            if (f != null && !f.IsDisposed) f.CloseAfterLeave();
            Sounds.Play("online");
        }

        private void Done(string why)
        {
            Reason = why;
            EventHandler h = Finished;
            if (h != null) h(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// "Is this person speaking" for the call window's own indicator. A fixed threshold fails on a quiet microphone: its own idle noise (and a little
    /// of the call leaking in from the speakers) sits right at the threshold and the light flickers. So the gate follows the noise floor (it falls
    /// at once to any quieter level and rises only slowly) and calls it speech only when the level is well above that floor, with hysteresis.
    /// </summary>
    public sealed class SpeechGate
    {
        private double floor = -1;
        private bool on;

        public bool Speaking(double level)
        {
            if (floor < 0) floor = level;
            if (level < floor) floor = level; else floor += (level - floor) * 0.004; // rises slowly: sustained speech is not mistaken for the floor
            double onAt = floor * 3.0 + 0.06, offAt = floor * 2.0 + 0.035;
            if (on) { if (level < offAt) on = false; }
            else if (level > onAt) on = true;
            return on;
        }
    }

    /// <summary>Measures how much of the received audio is one tone (Goertzel), for the tests: about 1 for a clean tone, near 0 for noise or silence.</summary>
    public sealed class ToneMeter
    {
        private readonly int rate;
        private readonly List<short> samples = new List<short>();
        private readonly object gate = new object();
        public ToneMeter(int rate) { this.rate = rate; }
        public void Add(short[] pcm) { lock (gate) { samples.AddRange(pcm); } }
        public int Count { get { lock (gate) { return samples.Count; } } }

        /// <summary>The share of the energy (after skipping the first part, which is start-up) that is at the given frequency.</summary>
        public double Ratio(double hz)
        {
            short[] s;
            lock (gate) { int from = samples.Count * 3 / 10; s = new short[samples.Count - from]; samples.CopyTo(from, s, 0, s.Length); }
            if (s.Length < 1600) return 0;
            double w = 2 * Math.PI * hz / rate, c = 2 * Math.Cos(w), s1 = 0, s2 = 0, energy = 0;
            for (int i = 0; i < s.Length; i++)
            {
                double x = s[i] + c * s1 - s2;
                s2 = s1; s1 = x; energy += (double)s[i] * s[i];
            }
            double p = s1 * s1 + s2 * s2 - c * s1 * s2;
            return energy > 0 ? 2 * p / (s.Length * energy) : 0;
        }
    }
}
