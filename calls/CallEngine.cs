using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Hearth.App;

namespace Hearth.Calls
{
    public sealed class CallParticipant
    {
        public string Identity = "";
        public string Name = "";
        public bool Local;
        public bool HasMic;
        public bool HasCamera;
        public bool HasScreen;
        public bool MicMuted;
        public bool Speaking;
        public double Level; // 0..1, smoothed, from the audio frames we receive
        public long Frames;
        public double Peak;
        /// <summary>For tests: how much of the received signal is the probe tone (about 0.9 for a clean tone, near 0 for noise).</summary>
        public double ToneRatio;

        /// <summary>The Hearth user id: the part of the identity before the device (identity is userId:device).</summary>
        public string UserId
        {
            get
            {
                int i = Identity.IndexOf(':');
                return i < 0 ? Identity : Identity.Substring(0, i);
            }
        }

        public CallParticipant Copy()
        {
            return (CallParticipant)MemberwiseClone();
        }
    }

    public delegate void VideoFrameHandler(string key);

    public sealed class CallOptions
    {
        /// <summary>Capture the default microphone and play remote audio through the default speakers (the platform audio device layer).</summary>
        public bool UseDevices = true;
        /// <summary>For tests: publish a generated tone instead of a microphone (no device is opened).</summary>
        public double TestToneHz = 0;
        public double TestToneAmplitude = 0.25;
        /// <summary>The key for an end-to-end encrypted room (the same bytes the web client gives LiveKit), or null.</summary>
        public byte[] E2eeKey;
        public bool MeterRemoteAudio = true;
        /// <summary>Show what the others send as video (camera and screen share).</summary>
        public bool ReceiveVideo = true;
        /// <summary>For tests: measure how pure a tone of this frequency the received audio is (0 = off).</summary>
        public double ProbeHz = 0;
        public string RecordingDeviceId = "";
        public string PlayoutDeviceId = "";
        public bool EchoCancellation = true;
        public bool NoiseSuppression = true;
        public bool AutoGain = false;
    }

    /// <summary>
    /// One call: connect to a LiveKit room with a token, publish the microphone, play and meter what
    /// the others say. A thin, typed layer over LiveKitLib (the native SDK's protobuf interface).
    /// Events are raised on native threads; the UI marshals them itself.
    /// </summary>
    public sealed class CallEngine
    {
        private readonly object gate = new object();
        private readonly Dictionary<string, CallParticipant> people = new Dictionary<string, CallParticipant>();
        private readonly Dictionary<string, bool> micPubMuted = new Dictionary<string, bool>(); // publication sid -> muted
        private readonly Dictionary<string, string> micPubOwner = new Dictionary<string, string>(); // publication sid -> identity
        private readonly Dictionary<ulong, string> streamOwner = new Dictionary<ulong, string>(); // audio stream handle -> identity
        private readonly List<ulong> handles = new List<ulong>();
        private ulong roomHandle, localParticipantHandle, localTrackHandle, platformHandle, sourceHandle;
        private ulong ignoredEventHandle; // the last foreign room handle whose events came in, so the log names it once
        private ulong videoSource, videoTrack;
        private ulong screenSource, screenTrack;
        private string screenPubSid = "";
        private string videoPubSid = "";
        private volatile bool stopVideoTest;
        private Thread videoTestThread;
        private readonly Dictionary<string, string[]> videoPubs = new Dictionary<string, string[]>(); // sid -> identity, source("cam"/"scr"), muted("0"/"1")
        private readonly Dictionary<ulong, string> videoStreamKey = new Dictionary<ulong, string>();
        private readonly Dictionary<string, VideoSlot> slots = new Dictionary<string, VideoSlot>();
        private static readonly System.Diagnostics.Stopwatch videoClock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>Raised on the receiving thread when a tile has a new picture (the key is "identity|cam" or "identity|scr"). Handlers must be quick and not touch controls directly.</summary>
        public event VideoFrameHandler VideoFrame;

        /// <summary>
        /// The latest picture of one tile, double buffered: the receive thread scales each incoming frame straight from the SDK memory
        /// into the back bitmap at the size the tile is drawn at (no managed copy, no per-frame allocation), then swaps; the painter
        /// only blits the front bitmap. A frame that arrives before the painter is done with the last one replaces it (late frames are
        /// dropped, never queued).
        /// </summary>
        private sealed class VideoSlot
        {
            public readonly IntPtr[] Mem = new IntPtr[2];     // unmanaged pixel memory, written without touching GDI+
            public readonly Bitmap[] Buf = new Bitmap[2];     // bitmaps over that memory, only used to blit
            public int Front = -1;
            public int W, H;              // source size of the front picture
            public int TargetW, TargetH;  // the box the tile wants the picture fitted into (0 = unknown: keep the source size)
            public long LastMs = -1000;
            public readonly object Sync = new object();
            public readonly object Write = new object(); // held while the receive thread writes the back buffer: DropFrame must not free it underneath
            public bool Dead;

            public void Free(int i)
            {
                if (Buf[i] != null) { Buf[i].Dispose(); Buf[i] = null; }
                if (Mem[i] != IntPtr.Zero) { Marshal.FreeHGlobal(Mem[i]); Mem[i] = IntPtr.Zero; }
            }
        }

        public long VideoFramesReceived;
        /// <summary>Every picture the SDK handed over (before the 35 per second cap) and the time spent converting and scaling them.</summary>
        public long VideoArrived, VideoStoreTicks, VideoDrawTicks, VideoDraws;
        private readonly Dictionary<string, long> videoStored = new Dictionary<string, long>();
        private readonly Dictionary<string, long> videoDrawn = new Dictionary<string, long>();

        /// <summary>Per tile key ("identity|cam"): frames stored by the receive path and frames the tile painted (for the video bench).</summary>
        public void VideoCounters(Dictionary<string, long> stored, Dictionary<string, long> drawn)
        {
            lock (gate)
            {
                foreach (KeyValuePair<string, long> kv in videoStored) stored[kv.Key] = kv.Value;
                foreach (KeyValuePair<string, long> kv in videoDrawn) drawn[kv.Key] = kv.Value;
            }
        }
        private string localIdentity = "";
        private bool connected;
        private volatile bool leaving;
        private bool muted;
        private volatile bool stopTone;
        private Thread toneThread;
        private CallOptions options = new CallOptions();

        public string MicProblem = ""; // why there is no microphone, when there is none
        public string E2eeState = "";  // last encryption state reported by the library
        public string RoomName = "";

        public event EventHandler Changed;
        public event EventHandler Ended;
        public string EndReason = "";

        public bool Connected { get { return connected; } }
        public bool Muted { get { return muted; } }
        public string LocalIdentity { get { return localIdentity; } }

        public List<CallParticipant> Participants()
        {
            lock (gate)
            {
                List<CallParticipant> list = new List<CallParticipant>();
                foreach (CallParticipant p in people.Values) list.Add(p.Copy());
                list.Sort(delegate(CallParticipant a, CallParticipant b)
                {
                    if (a.Local != b.Local) return a.Local ? -1 : 1;
                    return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                });
                return list;
            }
        }

        public CallParticipant Find(string identity)
        {
            lock (gate)
            {
                CallParticipant p;
                return people.TryGetValue(identity, out p) ? p.Copy() : null;
            }
        }

        private void Raise()
        {
            EventHandler h = Changed;
            if (h != null) { try { h(this, EventArgs.Empty); } catch (Exception) { } }
        }

        // ------------------------------------------------------------ connect

        /// <summary>Joins the room (blocking, run it off the UI thread). Throws with a readable message on failure.</summary>
        public void Join(string url, string token, CallOptions opts)
        {
            // A first connect on a PC can fail for reasons that are gone a few seconds later (the Windows Firewall question for a new program,
            // a slow first TLS handshake, the signalling socket answering late). Try up to three times before telling the person.
            Exception last = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try { JoinOnce(url, token, opts); return; }
                catch (Exception ex)
                {
                    last = ex;
                    LiveKitLib.Event -= new FfiEventHandler(OnEvent);
                    lock (gate) { people.Clear(); }
                    connected = false;
                    string l = ex.Message.ToLowerInvariant();
                    bool hopeless = l.IndexOf("did not accept") >= 0 || l.IndexOf("unauthorized") >= 0 || l.IndexOf("401") >= 0 || l.IndexOf("not supported") >= 0 || l.IndexOf("could not be loaded") >= 0;
                    Paths.Log("call: connect attempt " + attempt + " failed: " + ex.Message + (hopeless || attempt == 3 ? "" : " (trying again)"));
                    if (hopeless || attempt == 3) break;
                    Thread.Sleep(2000);
                }
            }
            throw last;
        }

        private void JoinOnce(string url, string token, CallOptions opts)
        {
            leaving = false;
            if (opts != null) options = opts;
            if (!LiveKitLib.Load()) throw new InvalidOperationException(LiveKitLib.LoadError);
            LiveKitLib.Event += new FfiEventHandler(OnEvent);

            PbWriter ro = new PbWriter().Bool(1, true).Bool(2, false).Bool(3, false);
            if (options.E2eeKey != null)
            {
                PbWriter kp = new PbWriter()
                    .Bytes(1, options.E2eeKey)
                    .Int32(2, 8)
                    .Bytes(3, Encoding.ASCII.GetBytes("LKFrameEncryptionKey"))
                    .Int32(4, -1)
                    .Int32(5, 16)
                    .Enum(6, 0);
                ro.Msg(7, new PbWriter().Enum(1, 1).Msg(2, kp));
            }
            ulong aid = LiveKitLib.BeginAsync();
            PbWriter cr = new PbWriter().Str(1, url).Str(2, token).Msg(3, ro).UInt(4, aid);
            LiveKitLib.Request(LiveKitLib.ReqConnect, cr);
            byte[] cb = LiveKitLib.WaitAsync(aid, 25000);
            ParseConnect(cb);
            // the library holds room events back until we say we are listening
            LiveKitLib.Request(LiveKitLib.ReqReadyForRoomEvent, new PbWriter().UInt(1, roomHandle));
            connected = true;
            int joinedWith;
            lock (gate) joinedWith = people.Count;
            Paths.Log("call: joined with " + joinedWith + " participant(s)");
            Raise();
            try
            {
                PublishMicrophone();
            }
            catch (Exception ex)
            {
                MicProblem = ex.Message;
                Paths.Log("call: no microphone published: " + ex.Message);
            }
            Raise();
        }

        private void ParseConnect(byte[] payload)
        {
            PbReader r = new PbReader(payload);
            while (r.Next())
            {
                if (r.Field == 2) throw new InvalidOperationException(FriendlyConnectError(r.Str()));
                if (r.Field != 3) { r.Skip(); continue; }
                PbReader res = r.Sub();
                while (res.Next())
                {
                    if (res.Field == 1)
                    {
                        PbReader room = res.Sub();
                        while (room.Next())
                        {
                            if (room.Field == 1) roomHandle = ReadHandle(room.Sub());
                            else if (room.Field == 2)
                            {
                                PbReader info = room.Sub();
                                while (info.Next()) { if (info.Field == 2) RoomName = info.Str(); else info.Skip(); }
                            }
                            else room.Skip();
                        }
                    }
                    else if (res.Field == 2)
                    {
                        CallParticipant me = ReadParticipant(res.Sub(), true);
                        lock (gate) { people[me.Identity] = me; }
                        localIdentity = me.Identity;
                    }
                    else if (res.Field == 3)
                    {
                        PbReader pw = res.Sub();
                        CallParticipant p = null;
                        List<byte[]> pubs = new List<byte[]>();
                        while (pw.Next())
                        {
                            if (pw.Field == 1) p = ReadParticipant(pw.Sub(), false);
                            else if (pw.Field == 2) pubs.Add(pw.Bytes());
                            else pw.Skip();
                        }
                        if (p != null)
                        {
                            lock (gate) { people[p.Identity] = p; }
                            foreach (byte[] pub in pubs) NotePublication(p.Identity, pub);
                        }
                    }
                    else res.Skip();
                }
            }
        }

        private static string FriendlyConnectError(string raw)
        {
            string l = raw.ToLowerInvariant();
            if (l.IndexOf("401") >= 0 || l.IndexOf("unauthorized") >= 0 || l.IndexOf("token") >= 0)
                return "The call server did not accept this device's call token (" + raw + ").";
            if (l.IndexOf("timeout") >= 0 || l.IndexOf("timed out") >= 0) return "The call server did not answer in time (" + raw + ").";
            return "Could not join the call: " + raw;
        }

        private static ulong ReadHandle(PbReader h)
        {
            ulong id = 0;
            while (h.Next()) { if (h.Field == 1) id = h.UInt(); else h.Skip(); }
            return id;
        }

        private CallParticipant ReadParticipant(PbReader owned, bool local)
        {
            CallParticipant p = new CallParticipant();
            p.Local = local;
            while (owned.Next())
            {
                if (owned.Field == 1)
                {
                    ulong hid = ReadHandle(owned.Sub());
                    if (local) localParticipantHandle = hid;
                }
                else if (owned.Field == 2)
                {
                    PbReader info = owned.Sub();
                    while (info.Next())
                    {
                        if (info.Field == 2) p.Name = info.Str();
                        else if (info.Field == 3) p.Identity = info.Str();
                        else info.Skip();
                    }
                }
                else owned.Skip();
            }
            if (p.Name.Length == 0) p.Name = p.Identity;
            return p;
        }

        private void NotePublication(string identity, byte[] ownedPublication)
        {
            PbReader r = new PbReader(ownedPublication);
            while (r.Next())
            {
                if (r.Field == 1) { r.Skip(); continue; }
                if (r.Field != 2) { r.Skip(); continue; }
                PbReader info = r.Sub();
                string sid = "";
                int kind = 0, source = 0;
                bool mutedPub = false;
                while (info.Next())
                {
                    if (info.Field == 1) sid = info.Str();
                    else if (info.Field == 3) kind = info.Int32();
                    else if (info.Field == 4) source = info.Int32();
                    else if (info.Field == 9) mutedPub = info.Bool();
                    else info.Skip();
                }
                if (kind == 2)
                {
                    lock (gate)
                    {
                        videoPubs[sid] = new string[] { identity, source == 3 ? "scr" : "cam", mutedPub ? "1" : "0" };
                        RefreshVideoFlags(identity);
                    }
                    Paths.Log("call: " + identity + " published " + (source == 3 ? "a screen share" : "a camera"));
                }
                if (kind == 1 && source == 2)
                {
                    lock (gate)
                    {
                        micPubMuted[sid] = mutedPub;
                        micPubOwner[sid] = identity;
                        CallParticipant p;
                        if (people.TryGetValue(identity, out p)) { p.HasMic = true; p.MicMuted = mutedPub; }
                    }
                    Paths.Log("call: " + identity + " published a microphone");
                }
            }
        }

        // ------------------------------------------------------------ choosing devices during the call

        /// <summary>Switches the microphone to the device with this id (from ListDevices). Empty string error text on success.</summary>
        public string SelectMic(string deviceId)
        {
            if (platformHandle == 0) return "No audio device is open.";
            byte[] r = LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqSetRecordingDevice, new PbWriter().UInt(1, platformHandle).Str(2, deviceId)), LiveKitLib.ResSetRecordingDevice);
            return FirstString(r, 1);
        }

        public string SelectSpeaker(string deviceId)
        {
            if (platformHandle == 0) return "No audio device is open.";
            byte[] r = LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqSetPlayoutDevice, new PbWriter().UInt(1, platformHandle).Str(2, deviceId)), LiveKitLib.ResSetPlayoutDevice);
            return FirstString(r, 1);
        }

        private static string FirstString(byte[] msg, int field)
        {
            PbReader r = new PbReader(msg);
            while (r.Next()) { if (r.Field == field) return r.Str(); r.Skip(); }
            return "";
        }

        // ------------------------------------------------------------ screen sharing

        public bool ScreenOn { get { return screenTrack != 0; } }

        /// <summary>Starts sharing the screen: frames are then pushed with PushScreenFrame (it appears as a screen-share tile everywhere).</summary>
        public void StartScreen(int w, int h) { StartScreen(w, h, 15, 3000000); }

        public void StartScreen(int w, int h, int fps, int bitrate)
        {
            if (screenTrack != 0) return;
            PbWriter ns = new PbWriter().Enum(1, 0).Msg(2, new PbWriter().UInt(1, (ulong)w).UInt(2, (ulong)h)).Bool(3, true);
            screenSource = ResponseHandle(LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqNewVideoSource, ns), LiveKitLib.ResNewVideoSource));
            PbWriter ct = new PbWriter().Str(1, "screen").UInt(2, screenSource);
            ulong track = ResponseHandle(LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqCreateVideoTrack, ct), LiveKitLib.ResCreateVideoTrack));
            lock (gate) handles.Remove(track);
            ulong aid = LiveKitLib.BeginAsync();
            // screen share: source ScreenShare, one layer, at the frame rate and bitrate of the chosen quality (Gaming, Everyday, Sharp text)
            PbWriter po = new PbWriter().Msg(1, new PbWriter().UInt(1, (ulong)bitrate).Double(2, (double)fps)).Enum(3, 0).Bool(6, false).Enum(7, 3);
            LiveKitLib.Request(LiveKitLib.ReqPublishTrack, new PbWriter().UInt(1, localParticipantHandle).UInt(2, track).Msg(3, po).UInt(4, aid));
            byte[] cb = LiveKitLib.WaitAsync(aid, 15000);
            PbReader cr = new PbReader(cb);
            while (cr.Next())
            {
                if (cr.Field == 2) throw new InvalidOperationException("Could not publish the screen: " + cr.Str());
                if (cr.Field == 3)
                {
                    NotePublication(localIdentity, cr.Bytes());
                    lock (gate) { foreach (KeyValuePair<string, string[]> kv in videoPubs) if (kv.Value[0] == localIdentity && kv.Value[1] == "scr") screenPubSid = kv.Key; }
                }
                else cr.Skip();
            }
            screenTrack = track;
            Raise();
        }

        /// <summary>Sends a picture that is already in memory (a DIB section from the capture thread): no copy, nothing kept.</summary>
        public void PushScreenFrame(IntPtr bgra, int w, int h, int stride)
        {
            if (screenSource == 0) return;
            PbWriter buf = new PbWriter().Enum(1, 3).UInt(2, (ulong)w).UInt(3, (ulong)h).UInt(4, (ulong)(long)bgra).UInt(6, (ulong)stride);
            long us = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds * 1000;
            LiveKitLib.Request(LiveKitLib.ReqCaptureVideoFrame, new PbWriter().UInt(1, screenSource).Msg(2, buf).UInt(3, (ulong)us).Enum(4, 0));
        }

        public void PushScreenFrame(byte[] bgra, int w, int h)
        {
            if (screenSource == 0) return;
            GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
            try
            {
                IntPtr p = pin.AddrOfPinnedObject();
                StoreFrame(localIdentity + "|scr", p, w, h, w * 4);
                PbWriter buf = new PbWriter().Enum(1, 3).UInt(2, (ulong)w).UInt(3, (ulong)h).UInt(4, (ulong)(long)p).UInt(6, (ulong)(w * 4));
                long us = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds * 1000;
                LiveKitLib.Request(LiveKitLib.ReqCaptureVideoFrame, new PbWriter().UInt(1, screenSource).Msg(2, buf).UInt(3, (ulong)us).Enum(4, 0));
            }
            finally { pin.Free(); }
        }

        public void StopScreen()
        {
            if (screenTrack == 0) return;
            try
            {
                ulong aid = LiveKitLib.BeginAsync();
                LiveKitLib.Request(6, new PbWriter().UInt(1, localParticipantHandle).Str(2, screenPubSid).Bool(3, true).UInt(4, aid));
                LiveKitLib.WaitAsync(aid, 5000);
            }
            catch (Exception ex) { Paths.Log("call: stop screen: " + ex.Message); }
            screenTrack = 0;
            screenSource = 0;
            lock (gate)
            {
                videoPubs.Remove(screenPubSid);
                RefreshVideoFlags(localIdentity);
                DropFrame(localIdentity + "|scr");
            }
            Raise();
        }

        // ------------------------------------------------------------ video

        // call with gate held
        private void RefreshVideoFlags(string identity)
        {
            CallParticipant p;
            if (!people.TryGetValue(identity, out p)) return;
            bool cam = false, scr = false;
            foreach (string[] v in videoPubs.Values)
            {
                if (v[0] != identity || v[2] == "1") continue;
                if (v[1] == "scr") scr = true; else cam = true;
            }
            p.HasCamera = cam;
            p.HasScreen = scr;
            if (!cam) DropFrame(identity + "|cam");
            if (!scr) DropFrame(identity + "|scr");
        }

        private void DropFrame(string key)
        {
            VideoSlot v;
            lock (gate) { if (!slots.TryGetValue(key, out v)) return; slots.Remove(key); }
            lock (v.Write)   // waits for a picture being written right now; after this no writer touches the memory again
            lock (v.Sync)
            {
                v.Dead = true;
                v.Free(0);
                v.Free(1);
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void RtlMoveMemory(IntPtr dest, IntPtr src, UIntPtr len);

        /// <summary>Bilinear scale of top-down 32-bit pictures in plain memory: no GDI+ (its one global lock would stall the window), runs on the receiving thread.</summary>
        private static unsafe void Scale(byte* src, int sw, int sh, int sstride, byte* dst, int dw, int dh, int dstride)
        {
            int[] xo = new int[dw], xf = new int[dw];
            int xr = dw > 1 ? (int)(((long)(sw - 1) << 16) / (dw - 1)) : 0;
            int yr = dh > 1 ? (int)(((long)(sh - 1) << 16) / (dh - 1)) : 0;
            for (int x = 0; x < dw; x++)
            {
                int sx = x * xr;
                int x0 = sx >> 16;
                if (x0 >= sw - 1) { x0 = sw - 2 < 0 ? 0 : sw - 2; xf[x] = 256; } else xf[x] = (sx >> 8) & 255;
                xo[x] = x0 * 4;
            }
            for (int y = 0; y < dh; y++)
            {
                int sy = y * yr;
                int y0 = sy >> 16, fy;
                if (y0 >= sh - 1) { y0 = sh - 2 < 0 ? 0 : sh - 2; fy = 256; } else fy = (sy >> 8) & 255;
                byte* r0 = src + (long)y0 * sstride;
                byte* r1 = sh > 1 ? r0 + sstride : r0;
                byte* d = dst + (long)y * dstride;
                int ify = 256 - fy;
                for (int x = 0; x < dw; x++)
                {
                    int o = xo[x], fx = xf[x], ifx = 256 - fx;
                    byte* a = r0 + o; byte* b = a + (sw > 1 ? 4 : 0); byte* c = r1 + o; byte* e = c + (sw > 1 ? 4 : 0);
                    int w00 = ifx * ify, w10 = fx * ify, w01 = ifx * fy, w11 = fx * fy; // weights sum to 65536
                    d[0] = (byte)((a[0] * w00 + b[0] * w10 + c[0] * w01 + e[0] * w11) >> 16);
                    d[1] = (byte)((a[1] * w00 + b[1] * w10 + c[1] * w01 + e[1] * w11) >> 16);
                    d[2] = (byte)((a[2] * w00 + b[2] * w10 + c[2] * w01 + e[2] * w11) >> 16);
                    d[3] = 255;
                    d += 4;
                }
            }
        }

        private unsafe void StoreFrame(string key, IntPtr src, int w, int h, int stride)
        {
            long now = videoClock.ElapsedMilliseconds;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            VideoSlot v;
            lock (gate)
            {
                if (leaving) return;
                VideoArrived++;
                if (!slots.TryGetValue(key, out v)) { v = new VideoSlot(); slots[key] = v; }
            }
            if (now - v.LastMs < 22) return; // more than about 45 pictures a second is never shown
            v.LastMs = now;
            int tw = v.TargetW, th = v.TargetH, dw = w, dh = h;
            if (tw > 0 && th > 0)
            {
                double sc = Math.Min((double)tw / w, (double)th / h);
                if (sc < 1.0) { dw = Math.Max(2, (int)(w * sc)); dh = Math.Max(2, (int)(h * sc)); }
            }
            lock (v.Write)
            {
            if (v.Dead) return;
            int back = v.Front == 0 ? 1 : 0;
            if (v.Buf[back] == null || v.Buf[back].Width != dw || v.Buf[back].Height != dh)
            {
                lock (v.Sync)
                {
                    if (v.Dead) return;
                    v.Free(back);
                    v.Mem[back] = Marshal.AllocHGlobal(dw * dh * 4);
                    v.Buf[back] = new Bitmap(dw, dh, dw * 4, PixelFormat.Format32bppRgb, v.Mem[back]);
                }
            }
            if (dw == w && dh == h)
            {
                if (stride == w * 4) RtlMoveMemory(v.Mem[back], src, (UIntPtr)(uint)(stride * h));
                else for (int y = 0; y < h; y++) RtlMoveMemory((IntPtr)((long)v.Mem[back] + (long)y * w * 4), (IntPtr)((long)src + (long)y * stride), (UIntPtr)(uint)(w * 4));
            }
            else Scale((byte*)src, w, h, stride, (byte*)v.Mem[back], dw, dh, dw * 4);
            lock (v.Sync)
            {
                if (v.Dead) return;
                v.Front = back;
                v.W = w; v.H = h;
            }
            }
            lock (gate)
            {
                VideoFramesReceived++;
                long n0; videoStored.TryGetValue(key, out n0); videoStored[key] = n0 + 1;
            }
            VideoStoreTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            VideoFrameHandler hnd = VideoFrame;
            if (hnd != null) { try { hnd(key); } catch (Exception) { } }
        }

        /// <summary>Draws the latest picture of someone camera or screen share, fitted into dest. False when there is none yet.</summary>
        public bool DrawVideo(Graphics g, string identity, bool screen, Rectangle dest)
        {
            long dt0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { return DrawVideoInner(g, identity, screen, dest); }
            finally { VideoDrawTicks += System.Diagnostics.Stopwatch.GetTimestamp() - dt0; VideoDraws++; }
        }

        private bool DrawVideoInner(Graphics g, string identity, bool screen, Rectangle dest)
        {
            string key = identity + (screen ? "|scr" : "|cam");
            VideoSlot v;
            lock (gate) { if (!slots.TryGetValue(key, out v)) return false; }
            lock (v.Sync)
            {
                if (v.Dead || v.Front < 0) return false;
                Bitmap b = v.Buf[v.Front];
                v.TargetW = dest.Width; v.TargetH = dest.Height; // tells the receive thread what size to scale to
                double sc = Math.Min((double)dest.Width / v.W, (double)dest.Height / v.H);
                int w = (int)(v.W * sc), h = (int)(v.H * sc);
                int x = dest.X + (dest.Width - w) / 2, y = dest.Y + (dest.Height - h) / 2;
                System.Drawing.Drawing2D.CompositingMode cm = g.CompositingMode;
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                if (Math.Abs(b.Width - w) <= 1 && Math.Abs(b.Height - h) <= 1) g.DrawImageUnscaled(b, x + (w - b.Width) / 2, y + (h - b.Height) / 2);
                else
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    g.DrawImage(b, new Rectangle(x, y, w, h));
                }
                g.CompositingMode = cm;
            }
            // DropFrame may run with gate held and wait for v.Sync; never take gate while holding v.Sync.
            lock (gate) { long d0; videoDrawn.TryGetValue(key, out d0); videoDrawn[key] = d0 + 1; }
            return true;
        }

        /// <summary>For tests: the source size of the latest picture of a tile (0 x 0 when there is none).</summary>
        public void VideoSize(string identity, bool screen, out int w, out int h)
        {
            w = 0; h = 0;
            VideoSlot v;
            lock (gate) { if (!slots.TryGetValue(identity + (screen ? "|scr" : "|cam"), out v)) return; }
            lock (v.Sync) { if (!v.Dead && v.Front >= 0) { w = v.W; h = v.H; } }
        }

        /// <summary>For tests: saves the latest picture of a tile (as scaled for its tile) as a PNG.</summary>
        public bool SaveFrame(string identity, bool screen, string path)
        {
            VideoSlot v;
            lock (gate) { if (!slots.TryGetValue(identity + (screen ? "|scr" : "|cam"), out v)) return false; }
            lock (v.Sync)
            {
                if (v.Dead || v.Front < 0) return false;
                using (Bitmap copy = new Bitmap(v.Buf[v.Front])) copy.Save(path, ImageFormat.Png);
                return true;
            }
        }

        public bool HasFrame(string identity, bool screen)
        {
            VideoSlot v;
            lock (gate) { if (!slots.TryGetValue(identity + (screen ? "|scr" : "|cam"), out v)) return false; }
            lock (v.Sync) { return !v.Dead && v.Front >= 0; }
        }

        public bool CameraOn { get { return videoTrack != 0; } }

        /// <summary>Starts sending the camera (w x h BGRA frames are then pushed with PushCameraFrame).</summary>
        public void StartCamera(int w, int h)
        {
            if (videoTrack != 0) return;
            PbWriter ns = new PbWriter().Enum(1, 0).Msg(2, new PbWriter().UInt(1, (ulong)w).UInt(2, (ulong)h));
            videoSource = ResponseHandle(LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqNewVideoSource, ns), LiveKitLib.ResNewVideoSource));
            PbWriter ct = new PbWriter().Str(1, "camera").UInt(2, videoSource);
            byte[] t = LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqCreateVideoTrack, ct), LiveKitLib.ResCreateVideoTrack);
            ulong track = ResponseHandle(t);
            lock (gate) handles.Remove(track);
            ulong aid = LiveKitLib.BeginAsync();
            PbWriter po = new PbWriter().Enum(3, 0).Bool(6, false).Enum(7, 1);
            LiveKitLib.Request(LiveKitLib.ReqPublishTrack, new PbWriter().UInt(1, localParticipantHandle).UInt(2, track).Msg(3, po).UInt(4, aid));
            byte[] cb = LiveKitLib.WaitAsync(aid, 15000);
            PbReader cr = new PbReader(cb);
            while (cr.Next())
            {
                if (cr.Field == 2) throw new InvalidOperationException("Could not publish the camera: " + cr.Str());
                if (cr.Field == 3)
                {
                    NotePublication(localIdentity, cr.Bytes());
                    lock (gate)
                    {
                        foreach (KeyValuePair<string, string[]> kv in videoPubs) if (kv.Value[0] == localIdentity && kv.Value[1] == "cam") videoPubSid = kv.Key;
                    }
                }
                else cr.Skip();
            }
            videoTrack = track;
            Raise();
        }

        /// <summary>Camera pictures handed to the encoder (for the nudge spam test).</summary>
        public long CameraPushed;

        public void PushCameraFrame(byte[] bgra, int w, int h)
        {
            if (videoSource == 0) return;
            CameraPushed++;
            GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
            try
            {
                IntPtr p = pin.AddrOfPinnedObject();
                StoreFrame(localIdentity + "|cam", p, w, h, w * 4);
                PbWriter buf = new PbWriter().Enum(1, 3).UInt(2, (ulong)w).UInt(3, (ulong)h).UInt(4, (ulong)(long)p).UInt(6, (ulong)(w * 4));
                long us = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds * 1000;
                LiveKitLib.Request(LiveKitLib.ReqCaptureVideoFrame, new PbWriter().UInt(1, videoSource).Msg(2, buf).UInt(3, (ulong)us).Enum(4, 0));
            }
            finally { pin.Free(); }
        }

        public void StopCamera()
        {
            stopVideoTest = true;
            if (videoTrack == 0) return;
            try
            {
                ulong aid = LiveKitLib.BeginAsync();
                LiveKitLib.Request(6, new PbWriter().UInt(1, localParticipantHandle).Str(2, videoPubSid).Bool(3, true).UInt(4, aid));
                LiveKitLib.WaitAsync(aid, 5000);
            }
            catch (Exception ex) { Paths.Log("call: stop camera: " + ex.Message); }
            videoTrack = 0;
            videoSource = 0;
            lock (gate)
            {
                videoPubs.Remove(videoPubSid);
                RefreshVideoFlags(localIdentity);
                DropFrame(localIdentity + "|cam");
            }
            Raise();
        }

        /// <summary>For tests: sends a moving generated picture as the camera (no camera device), 15 frames per second.</summary>
        public void StartTestCamera(int w, int h) { StartTestCamera(w, h, 15); }

        /// <summary>For tests and the video bench: a few generated pictures sent in turn at the given rate.</summary>
        public void StartTestCamera(int w, int h, int fps)
        {
            StartCamera(w, h);
            stopVideoTest = false;
            videoTestThread = new Thread(new ThreadStart(delegate
            {
                byte[][] frames8 = new byte[8][];
                for (int n = 0; n < frames8.Length; n++)
                {
                    byte[] f = new byte[w * h * 4];
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            int i = (y * w + x) * 4;
                            f[i] = (byte)(x * 255 / w); f[i + 1] = (byte)(y * 255 / h); f[i + 2] = (byte)((n * 30 + (x + y) / 4) & 255); f[i + 3] = 255;
                        }
                    frames8[n] = f;
                }
                System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                long next = 0;
                int idx = 0;
                long step = 1000L / Math.Max(1, fps);
                while (!stopVideoTest && videoSource != 0)
                {
                    try { PushCameraFrame(frames8[idx++ & 7], w, h); } catch (Exception) { return; }
                    next += step;
                    long wait = next - clock.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep((int)wait); else if (wait < -500) next = clock.ElapsedMilliseconds;
                }
            }));
            videoTestThread.IsBackground = true;
            videoTestThread.Start();
        }

        private void WatchVideo(string identity, ulong trackHandle, string trackSid)
        {
            string src = "cam";
            lock (gate) { string[] v; if (videoPubs.TryGetValue(trackSid, out v)) src = v[1]; }
            PbWriter ns = new PbWriter().UInt(1, trackHandle).Enum(2, 0).Enum(3, 3).Bool(4, true);
            byte[] stream = LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqNewVideoStream, ns), LiveKitLib.ResNewVideoStream);
            ulong h = ResponseHandle(stream);
            lock (gate) { handles.Remove(h); videoStreamKey[h] = identity + "|" + src; }
        }

        private void OnVideo(byte[] payload)
        {
            PbReader r = new PbReader(payload);
            ulong stream = 0;
            while (r.Next())
            {
                if (r.Field == 1) stream = r.UInt();
                else if (r.Field == 2)
                {
                    PbReader fr = r.Sub();
                    while (fr.Next())
                    {
                        if (fr.Field != 1) { fr.Skip(); continue; }
                        PbReader owned = fr.Sub();
                        ulong handle = 0, ptr = 0;
                        int w = 0, h = 0, stride = 0;
                        while (owned.Next())
                        {
                            if (owned.Field == 1) handle = ReadHandleNoTrack(owned.Sub());
                            else if (owned.Field == 2)
                            {
                                PbReader info = owned.Sub();
                                while (info.Next())
                                {
                                    if (info.Field == 2) w = (int)info.UInt();
                                    else if (info.Field == 3) h = (int)info.UInt();
                                    else if (info.Field == 4) ptr = info.UInt();
                                    else if (info.Field == 6) stride = (int)info.UInt();
                                    else info.Skip();
                                }
                            }
                            else owned.Skip();
                        }
                        string key;
                        bool known;
                        lock (gate) known = videoStreamKey.TryGetValue(stream, out key);
                        if (known && ptr != 0 && w > 0 && h > 0)
                        {
                            lock (gate) { key = videoStreamKey[stream]; }
                            StoreFrame(key, (IntPtr)(long)ptr, w, h, stride > 0 ? stride : w * 4);
                        }
                        LiveKitLib.Drop(handle);
                    }
                }
                else r.Skip();
            }
        }

        // ------------------------------------------------------------ devices

        public sealed class DeviceList
        {
            public List<string> Recording = new List<string>();
            public List<string> Playout = new List<string>();
            public List<string> RecordingIds = new List<string>();
            public List<string> PlayoutIds = new List<string>();
            public string Error = "";
        }

        /// <summary>The audio devices the call component sees (names and the ids it accepts for choosing one).</summary>
        public static DeviceList ListDevices()
        {
            DeviceList d = new DeviceList();
            try
            {
                if (!LiveKitLib.Load()) { d.Error = LiveKitLib.LoadError; return d; }
                byte[] resp = LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqNewPlatformAudio, new PbWriter()), LiveKitLib.ResNewPlatformAudio);
                PbReader pr = new PbReader(resp);
                ulong handle = 0;
                while (pr.Next())
                {
                    if (pr.Field == 1)
                    {
                        PbReader owned = new PbReader(pr.Bytes());
                        while (owned.Next()) { if (owned.Field == 1) handle = ReadHandleStatic(owned.Sub()); else owned.Skip(); }
                    }
                    else if (pr.Field == 2) d.Error = pr.Str();
                    else pr.Skip();
                }
                if (handle == 0) return d;
                byte[] gd = LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqGetAudioDevices, new PbWriter().UInt(1, handle)), LiveKitLib.ResGetAudioDevices);
                PbReader r = new PbReader(gd);
                while (r.Next())
                {
                    if (r.Field == 1 || r.Field == 2)
                    {
                        bool play = r.Field == 1;
                        PbReader di = r.Sub();
                        string name = "", guid = "";
                        while (di.Next())
                        {
                            if (di.Field == 2) name = di.Str();
                            else if (di.Field == 3) guid = di.Str();
                            else di.Skip();
                        }
                        if (play) { d.Playout.Add(name); d.PlayoutIds.Add(guid); } else { d.Recording.Add(name); d.RecordingIds.Add(guid); }
                    }
                    else if (r.Field == 3) d.Error = r.Str();
                    else r.Skip();
                }
                LiveKitLib.Drop(handle);
            }
            catch (Exception ex)
            {
                d.Error = ex.Message;
            }
            return d;
        }

        private static ulong ReadHandleStatic(PbReader h)
        {
            ulong id = 0;
            while (h.Next()) { if (h.Field == 1) id = h.UInt(); else h.Skip(); }
            return id;
        }

        // ------------------------------------------------------------ microphone

        private void PublishMicrophone()
        {
            ulong source;
            if (options.TestToneHz > 0)
            {
                PbWriter ns = new PbWriter().Enum(1, 0).UInt(3, 48000).UInt(4, 1).UInt(5, 1000);
                source = ResponseHandle(LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqNewAudioSource, ns), LiveKitLib.ResNewAudioSource));
            }
            else if (options.UseDevices)
            {
                byte[] resp = LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqNewPlatformAudio, new PbWriter()), LiveKitLib.ResNewPlatformAudio);
                PbReader pr = new PbReader(resp);
                string err = null;
                while (pr.Next())
                {
                    if (pr.Field == 1) platformHandle = ReadOwnedHandle(pr.Bytes(), 1);
                    else if (pr.Field == 2) err = pr.Str();
                    else pr.Skip();
                }
                if (platformHandle == 0) throw new InvalidOperationException("No audio device could be opened: " + (err ?? "unknown error"));
                if (!string.IsNullOrEmpty(options.RecordingDeviceId)) SelectMic(options.RecordingDeviceId);
                if (!string.IsNullOrEmpty(options.PlayoutDeviceId)) SelectSpeaker(options.PlayoutDeviceId);
                PbWriter opts = new PbWriter().Bool(1, options.EchoCancellation).Bool(2, options.NoiseSuppression).Bool(3, options.AutoGain);
                PbWriter ns = new PbWriter().Enum(1, 1).Msg(2, opts).UInt(6, platformHandle);
                source = ResponseHandle(LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqNewAudioSource, ns), LiveKitLib.ResNewAudioSource));
            }
            else
            {
                return; // listen only
            }
            sourceHandle = source;
            PbWriter ct = new PbWriter().Str(1, "microphone").UInt(2, source);
            byte[] track = LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqCreateAudioTrack, ct), LiveKitLib.ResCreateAudioTrack);
            localTrackHandle = ResponseHandle(track);
            lock (gate) handles.Remove(localTrackHandle); // released together with the room
            ulong aid = LiveKitLib.BeginAsync();
            PbWriter po = new PbWriter().Msg(2, new PbWriter().UInt(1, 32000)).Bool(4, true).Enum(7, 2);
            PbWriter pt = new PbWriter().UInt(1, localParticipantHandle).UInt(2, localTrackHandle).Msg(3, po).UInt(4, aid);
            LiveKitLib.Request(LiveKitLib.ReqPublishTrack, pt);
            byte[] cb = LiveKitLib.WaitAsync(aid, 15000);
            PbReader cr = new PbReader(cb);
            while (cr.Next())
            {
                if (cr.Field == 2) throw new InvalidOperationException("Could not publish the microphone: " + cr.Str());
                if (cr.Field == 3) NotePublication(localIdentity, cr.Bytes());
                else cr.Skip();
            }
            lock (gate)
            {
                CallParticipant me;
                if (people.TryGetValue(localIdentity, out me)) { me.HasMic = true; me.MicMuted = false; }
            }
            if (options.TestToneHz > 0) StartTone();
        }

        // a response whose field 1 is an OwnedX message (which carries a FfiOwnedHandle at its field 1)
        private ulong ResponseHandle(byte[] response)
        {
            PbReader r = new PbReader(response);
            while (r.Next())
            {
                if (r.Field == 1) return ReadOwnedHandle(r.Bytes(), 1);
                r.Skip();
            }
            return 0;
        }

        // the OwnedX messages begin with a FfiOwnedHandle at field `field`
        private ulong ReadOwnedHandle(byte[] owned, int field)
        {
            PbReader r = new PbReader(owned);
            while (r.Next())
            {
                if (r.Field == field) { ulong h = ReadHandle(r.Sub()); lock (gate) handles.Add(h); return h; }
                r.Skip();
            }
            return 0;
        }

        private void StartTone()
        {
            stopTone = false;
            toneThread = new Thread(new ThreadStart(ToneLoop));
            toneThread.IsBackground = true;
            toneThread.Start();
        }

        private void ToneLoop()
        {
            double hz = options.TestToneHz;
            short[] frame = new short[480];
            GCHandle pin = GCHandle.Alloc(frame, GCHandleType.Pinned);
            try
            {
                long sentFrames = 0;
                DateTime start = DateTime.UtcNow;
                double phase = 0;
                while (!stopTone)
                {
                    double elapsedMs = (DateTime.UtcNow - start).TotalMilliseconds;
                    long due = (long)(elapsedMs / 10.0) + 2;
                    while (sentFrames < due && !stopTone)
                    {
                        for (int i = 0; i < frame.Length; i++)
                        {
                            frame[i] = (short)(Math.Sin(phase) * 32767 * options.TestToneAmplitude);
                            phase += 2 * Math.PI * hz / 48000.0;
                        }
                        if (muted) Array.Clear(frame, 0, frame.Length);
                        PbWriter buf = new PbWriter().UInt(1, (ulong)(long)pin.AddrOfPinnedObject()).UInt(2, 1).UInt(3, 48000).UInt(4, 480);
                        try { LiveKitLib.Request(LiveKitLib.ReqCaptureAudioFrame, new PbWriter().UInt(1, sourceHandle).Msg(2, buf)); }
                        catch (Exception) { return; }
                        sentFrames++;
                    }
                    Thread.Sleep(4);
                }
            }
            finally
            {
                pin.Free();
            }
        }

        public void SetMuted(bool mute)
        {
            if (localTrackHandle == 0) { muted = mute; Raise(); return; }
            byte[] r = LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqLocalTrackMute, new PbWriter().UInt(1, localTrackHandle).Bool(2, mute)), LiveKitLib.ResLocalTrackMute);
            muted = mute;
            lock (gate)
            {
                CallParticipant me;
                if (people.TryGetValue(localIdentity, out me)) me.MicMuted = mute;
            }
            Raise();
        }

        // ------------------------------------------------------------ events

        private void OnEvent(int kind, byte[] payload)
        {
            try
            {
                if (kind == LiveKitLib.EvAudioStream) { OnAudio(payload); return; }
                if (kind == LiveKitLib.EvVideoStream) { OnVideo(payload); return; }
                if (kind != LiveKitLib.EvRoom) return;
                PbReader r = new PbReader(payload);
                ulong room = 0;
                int field = 0;
                byte[] body = null;
                while (r.Next())
                {
                    if (r.Field == 1) room = r.UInt();
                    else { field = r.Field; body = r.Bytes(); }
                }
                if (room != roomHandle || body == null)
                {
                    // A mismatched handle used to vanish silently: if the component ever re-opens a room, everything
                    // about the people in it would stop arriving with nothing in the log to show it.
                    if (room != 0 && roomHandle != 0 && room != roomHandle && room != ignoredEventHandle)
                    {
                        ignoredEventHandle = room;
                        Paths.Log("call: event " + field + " for room handle " + room + " ignored (our handle is " + roomHandle + ")");
                    }
                    return;
                }
                OnRoomEvent(field, body);
            }
            catch (Exception ex)
            {
                Paths.Log("call event failed: " + ex.Message);
            }
        }

        private void OnRoomEvent(int field, byte[] body)
        {
            switch (field)
            {
                case 2: // participant_connected
                    {
                        PbReader r = new PbReader(body);
                        while (r.Next())
                        {
                            if (r.Field == 1)
                            {
                                CallParticipant p = ReadParticipant(r.Sub(), false);
                                lock (gate) { if (!people.ContainsKey(p.Identity)) people[p.Identity] = p; }
                                Paths.Log("call: " + p.Identity + " connected");
                            }
                            else r.Skip();
                        }
                        break;
                    }
                case 3: // participant_disconnected
                    {
                        PbReader r = new PbReader(body);
                        while (r.Next())
                        {
                            if (r.Field == 1)
                            {
                                string id = r.Str();
                                lock (gate) { people.Remove(id); }
                                Paths.Log("call: " + id + " disconnected");
                            }
                            else r.Skip();
                        }
                        break;
                    }
                case 7: // track_published
                    {
                        PbReader r = new PbReader(body);
                        string id = "";
                        byte[] pub = null;
                        while (r.Next())
                        {
                            if (r.Field == 1) id = r.Str();
                            else if (r.Field == 2) pub = r.Bytes();
                            else r.Skip();
                        }
                        if (pub != null) NotePublication(id, pub);
                        break;
                    }
                case 9: // track_subscribed
                    {
                        PbReader r = new PbReader(body);
                        string id = "", tsid = "";
                        ulong th = 0;
                        int kind = 0;
                        while (r.Next())
                        {
                            if (r.Field == 1) id = r.Str();
                            else if (r.Field == 2)
                            {
                                PbReader tr = r.Sub();
                                while (tr.Next())
                                {
                                    if (tr.Field == 1) th = ReadHandle(tr.Sub());
                                    else if (tr.Field == 2)
                                    {
                                        PbReader ti = tr.Sub();
                                        while (ti.Next()) { if (ti.Field == 1) tsid = ti.Str(); else if (ti.Field == 3) kind = ti.Int32(); else ti.Skip(); }
                                    }
                                    else tr.Skip();
                                }
                            }
                            else r.Skip();
                        }
                        if (kind == 1 && th != 0 && options.MeterRemoteAudio) MeterTrack(id, th);
                        if (kind == 2 && th != 0 && options.ReceiveVideo) WatchVideo(id, th, tsid);
                        Paths.Log("call: subscribed to " + (kind == 1 ? "audio" : kind == 2 ? "video" : "kind " + kind) + " from " + id);
                        break;
                    }
                case 8: // track_unpublished
                    {
                        PbReader r = new PbReader(body);
                        string id = "", sid = "";
                        while (r.Next()) { if (r.Field == 1) id = r.Str(); else if (r.Field == 2) sid = r.Str(); else r.Skip(); }
                        lock (gate) { if (videoPubs.Remove(sid)) RefreshVideoFlags(id); }
                        Paths.Log("call: " + id + " stopped a video track");
                        break;
                    }
                case 12:
                case 13: // track_muted / track_unmuted
                    {
                        PbReader r = new PbReader(body);
                        string id = "", sid = "";
                        while (r.Next())
                        {
                            if (r.Field == 1) id = r.Str();
                            else if (r.Field == 2) sid = r.Str();
                            else r.Skip();
                        }
                        lock (gate)
                        {
                            CallParticipant p;
                            string[] vp;
                            if (videoPubs.TryGetValue(sid, out vp)) { vp[2] = field == 12 ? "1" : "0"; RefreshVideoFlags(id); }
                            bool isMic = micPubOwner.ContainsKey(sid);
                            if (isMic && people.TryGetValue(id, out p)) { p.MicMuted = field == 12; micPubMuted[sid] = field == 12; }
                        }
                        break;
                    }
                case 14: // active_speakers_changed
                    {
                        PbReader r = new PbReader(body);
                        List<string> now = new List<string>();
                        while (r.Next()) { if (r.Field == 1) now.Add(r.Str()); else r.Skip(); }
                        lock (gate)
                        {
                            foreach (CallParticipant p in people.Values) p.Speaking = now.Contains(p.Identity) && !p.MicMuted;
                        }
                        break;
                    }
                case 18: // participant_name_changed
                    {
                        PbReader r = new PbReader(body);
                        string id = "", name = "";
                        while (r.Next())
                        {
                            if (r.Field == 1) id = r.Str();
                            else if (r.Field == 2) name = r.Str();
                            else r.Skip();
                        }
                        lock (gate) { CallParticipant p; if (people.TryGetValue(id, out p) && name.Length > 0) p.Name = name; }
                        break;
                    }
                case 25: // e2ee_state_changed
                    {
                        PbReader r = new PbReader(body);
                        string id = "";
                        int st = 0;
                        while (r.Next())
                        {
                            if (r.Field == 1) id = r.Str();
                            else if (r.Field == 2) st = r.Int32();
                            else r.Skip();
                        }
                        string[] names = new string[] { "new", "ok", "encryption failed", "decryption failed", "missing key", "key ratcheted", "internal error" };
                        E2eeState = (id.Length > 0 ? id + ": " : "") + (st >= 0 && st < names.Length ? names[st] : st.ToString());
                        Paths.Log("call e2ee: " + E2eeState);
                        break;
                    }
                case 22: // disconnected
                    {
                        PbReader r = new PbReader(body);
                        int reason = 0;
                        while (r.Next()) { if (r.Field == 1) reason = r.Int32(); else r.Skip(); }
                        connected = false;
                        EndReason = DisconnectText(reason);
                        EventHandler h = Ended;
                        if (h != null) h(this, EventArgs.Empty);
                        break;
                    }
                default:
                    return;
            }
            Raise();
        }

        private static string DisconnectText(int reason)
        {
            switch (reason)
            {
                case 1: return "You left the call.";
                case 2: return "You joined this call from another device.";
                case 3: return "The call server shut down.";
                case 4: return "You were removed from the call.";
                case 5: return "The call ended.";
                case 7: return "Could not join the call.";
                case 9: return "The connection to the call server was lost.";
                case 14: return "The call server did not answer.";
                case 15: return "The call media connection failed.";
                default: return "The call ended.";
            }
        }

        private void MeterTrack(string identity, ulong trackHandle)
        {
            PbWriter ns = new PbWriter().UInt(1, trackHandle).Enum(2, 0).UInt(3, 48000).UInt(4, 1);
            byte[] stream = LiveKitLib.ResponseField(LiveKitLib.Request(LiveKitLib.ReqNewAudioStream, ns), LiveKitLib.ResNewAudioStream);
            ulong h = ResponseHandle(stream);
            lock (gate) handles.Remove(h); // ends with the room
            lock (gate) { streamOwner[h] = identity; }
        }

        private void OnAudio(byte[] payload)
        {
            PbReader r = new PbReader(payload);
            ulong stream = 0;
            while (r.Next())
            {
                if (r.Field == 1) stream = r.UInt();
                else if (r.Field == 2)
                {
                    PbReader fr = r.Sub();
                    while (fr.Next())
                    {
                        if (fr.Field != 1) { fr.Skip(); continue; }
                        PbReader owned = fr.Sub();
                        ulong frameHandle = 0, ptr = 0;
                        uint ch = 1, spc = 0;
                        while (owned.Next())
                        {
                            if (owned.Field == 1) frameHandle = ReadHandleNoTrack(owned.Sub());
                            else if (owned.Field == 2)
                            {
                                PbReader info = owned.Sub();
                                while (info.Next())
                                {
                                    if (info.Field == 1) ptr = info.UInt();
                                    else if (info.Field == 2) ch = (uint)info.UInt();
                                    else if (info.Field == 4) spc = (uint)info.UInt();
                                    else info.Skip();
                                }
                            }
                            else owned.Skip();
                        }
                        if (ptr != 0 && spc > 0)
                        {
                            int n = (int)(spc * ch);
                            short[] pcm = new short[n];
                            Marshal.Copy((IntPtr)(long)ptr, pcm, 0, n);
                            double sum = 0;
                            for (int i = 0; i < n; i++) { double v = pcm[i] / 32768.0; sum += v * v; }
                            double rms = Math.Sqrt(sum / n);
                            double ratio = -1;
                            if (options.ProbeHz > 0 && sum > 1e-6)
                            {
                                double w = 2 * Math.PI * options.ProbeHz / 48000.0, c2 = 2 * Math.Cos(w), s1 = 0, s2 = 0;
                                for (int i = 0; i < n; i++) { double x = pcm[i] / 32768.0, s0 = x + c2 * s1 - s2; s2 = s1; s1 = s0; }
                                double power = s1 * s1 + s2 * s2 - c2 * s1 * s2;
                                ratio = Math.Min(1.0, (2.0 * power / n) / (sum));
                            }
                            string id;
                            lock (gate)
                            {
                                if (streamOwner.TryGetValue(stream, out id))
                                {
                                    CallParticipant p;
                                    if (people.TryGetValue(id, out p))
                                    {
                                        p.Frames++;
                                        p.Level = p.Level * 0.8 + rms * 0.2;
                                        if (rms > p.Peak) p.Peak = rms;
                                        if (ratio >= 0) p.ToneRatio = p.Frames <= 1 ? ratio : p.ToneRatio * 0.9 + ratio * 0.1;
                                    }
                                }
                            }
                        }
                        LiveKitLib.Drop(frameHandle);
                    }
                }
                else r.Skip();
            }
        }

        private static ulong ReadHandleNoTrack(PbReader h)
        {
            ulong id = 0;
            while (h.Next()) { if (h.Field == 1) id = h.UInt(); else h.Skip(); }
            return id;
        }

        // ------------------------------------------------------------ leave

        public void Leave()
        {
            leaving = true;
            stopTone = true;
            stopVideoTest = true;
            LiveKitLib.Event -= new FfiEventHandler(OnEvent);
            if (roomHandle != 0 && connected)
            {
                try
                {
                    ulong aid = LiveKitLib.BeginAsync();
                    LiveKitLib.Request(LiveKitLib.ReqDisconnect, new PbWriter().UInt(1, roomHandle).UInt(2, aid));
                    LiveKitLib.WaitAsync(aid, 5000);
                }
                catch (Exception ex)
                {
                    Paths.Log("call: leave: " + ex.Message);
                }
            }
            connected = false;
            if (toneThread != null) { toneThread.Join(1000); toneThread = null; }
            if (videoTestThread != null) { videoTestThread.Join(1000); videoTestThread = null; }
            lock (gate)
            {
                foreach (ulong h in handles) LiveKitLib.Drop(h);
                handles.Clear();
                people.Clear();
            }
            if (roomHandle != 0) { LiveKitLib.Drop(roomHandle); roomHandle = 0; }
            List<string> frameKeys;
            lock (gate) { frameKeys = new List<string>(slots.Keys); }
            foreach (string key in frameKeys) DropFrame(key);
            Raise();
        }
    }
}
