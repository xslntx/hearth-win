using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;
using Hearth.App;
using Hearth.Net;

namespace Hearth.Legacy
{
    /// <summary>
    /// The client half of the legacy call path (Windows XP and 7): one TLS WebSocket to the bridge, 20 ms mu-law audio
    /// both ways, one JPEG per video frame up, small JPEG tiles of the other participants down. Everything is the .NET 2.0
    /// base library, GDI+, winmm and DirectShow, so it runs where the native WebRTC stack cannot. Prototype: see
    /// docs/NATIVE-CLIENT-CALLS.md section 5.
    /// </summary>
    public sealed class LegacyCallClient : Hearth.UI.ITileSource
    {
        private WebSocketClient ws;
        private uint seq;
        private readonly DateTime started = DateTime.UtcNow;
        private readonly Dictionary<string, Bitmap> tiles = new Dictionary<string, Bitmap>();
        private readonly object gate = new object();
        private volatile bool leaving;
        private WavePlayer player;
        private WaveCapture capture;
        public string Room = "";
        public string State = "";
        public bool Muted;
        public long AudioSent, AudioReceived, VideoSent, TilesReceived, BytesSent, BytesReceived;
        public double LastRtt;
        public string Greeting = "";
        public string Device = "";
        private readonly ManualResetEvent greeted = new ManualResetEvent(false);
        /// <summary>The newest STATE from the bridge: {"participants":[{id,name,speaking,mic,cam}]} or {"ended":"why"}.</summary>
        public volatile bool Open;
        public string Closed = "";
        public event EventHandler Changed;
        /// <summary>A new picture for a tile; the argument is the participant's identity (plus "|screen" for a screen share). Raised on the receive thread.</summary>
        public event WsClosedHandler TileArrived;

        public bool Connect(string baseUrl, string path, string cookie, string room, out string error)
        {
            error = "";
            Room = room;
            try
            {
                HttpConnection http = new HttpConnection(baseUrl);
                http.Cookie = cookie ?? "";
                ws = new WebSocketClient();
                ws.Text += new WsTextHandler(delegate(string t) { OnText(t); });
                ws.Binary += new WsBinaryHandler(OnBinary);
                ws.Closed += new WsClosedHandler(delegate(string r) { Open = false; Closed = r; Raise(); });
                ws.Connect(http, path, 60000);
                Open = true;
                Send(LegacyProtocol.Hello, LegacyProtocol.Json("{\"room\":" + Json.Quote(room) + ",\"codecs\":[\"pcm-mulaw16\",\"mjpeg\"],\"maxTile\":[320,240]}"));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Joins through the signed-in session (the same cookie and device id as the realtime connection): opens the socket, says HELLO and waits
        /// for the bridge to answer. The answer is {"ok":true,...} once the bridge is in the call's room, or {"ok":false,"error":"..."} with a reason
        /// to show (an encrypted room, a full bridge, a bridge that is switched off).
        /// </summary>
        public bool ConnectSession(HttpConnection http, string room, string device, string mediaKey, out string error)
        {
            error = "";
            Room = room;
            Device = device;
            try
            {
                ws = new WebSocketClient();
                ws.Text += new WsTextHandler(delegate(string t) { OnText(t); });
                ws.Binary += new WsBinaryHandler(OnBinary);
                ws.Closed += new WsClosedHandler(delegate(string r) { Open = false; Closed = r; greeted.Set(); Raise(); });
                ws.Connect(http, "/legacycall", 60000);
                Open = true;
                Send(LegacyProtocol.Hello, LegacyProtocol.Json("{\"room\":" + Json.Quote(room) + ",\"device\":" + Json.Quote(device) + (mediaKey != null && mediaKey.Length > 0 ? ",\"mediaKey\":" + Json.Quote(mediaKey) : "") + ",\"codecs\":[\"pcm-mulaw16\"]}"));
                if (!greeted.WaitOne(30000, false)) { error = "The call bridge did not answer."; Leave(); return false; }
                if (Greeting.Length == 0)
                {
                    error = Closed.Length > 0 ? "The call bridge closed the connection (" + Closed + ")." : "The call bridge closed the connection.";
                    Leave();
                    return false;
                }
                Dictionary<string, object> o = Json.Obj(Json.Parse(Greeting));
                if (o == null || !Json.Bool(o, "ok"))
                {
                    error = o != null && Json.Str(o, "error").Length > 0 ? Json.Str(o, "error") : "The call bridge refused the call.";
                    Leave();
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                try { Leave(); } catch (Exception) { }
                return false;
            }
        }

        /// <summary>Muting also tells the bridge, so the call shows the microphone as off to everyone.</summary>
        public void SetMuted(bool muted)
        {
            Muted = muted;
            SendControl("{\"cmd\":\"mute\",\"muted\":" + (muted ? "true" : "false") + "}");
        }

        private void Raise() { EventHandler h = Changed; if (h != null) { try { h(this, EventArgs.Empty); } catch (Exception) { } } }

        private void Send(byte type, byte[] payload)
        {
            WebSocketClient w = ws;
            if (w == null || !Open) return;
            uint ms = (uint)(DateTime.UtcNow - started).TotalMilliseconds;
            byte[] f = LegacyProtocol.Pack(type, seq++, ms, payload);
            lock (gate) { BytesSent += f.Length; }
            try { w.SendBinary(f); } catch (Exception) { Open = false; }
        }

        private void OnText(string t) { }

        private void OnBinary(byte[] frame)
        {
            byte type; uint s, ms; byte[] p;
            if (!LegacyProtocol.Unpack(frame, out type, out s, out ms, out p)) return;
            lock (gate) { BytesReceived += frame.Length; }
            switch (type)
            {
                case LegacyProtocol.Hello: Greeting = Encoding.UTF8.GetString(p); greeted.Set(); Raise(); break;
                case LegacyProtocol.State: State = Encoding.UTF8.GetString(p); Raise(); break;
                case LegacyProtocol.Audio:
                    lock (gate) { AudioReceived++; }
                    LastPcm = MuLaw.Decode(p);
                    WavePlayer playing = player;
                    if (playing != null) { playing.Play(LastPcm); Echo.Far(LastPcm); } // the speakers' signal is the echo canceller's reference
                    if (OnPcm != null) OnPcm(LastPcm);
                    break;
                case LegacyProtocol.TileDown:
                    {
                        if (p.Length < 2) break;
                        int n = p[0];
                        if (p.Length < 1 + n) break;
                        string id = Encoding.UTF8.GetString(p, 1, n);
                        byte[] jpg = new byte[p.Length - 1 - n];
                        Buffer.BlockCopy(p, 1 + n, jpg, 0, jpg.Length);
                        try
                        {
                            Bitmap b = Jpeg.Decode(jpg);
                            lock (gate)
                            {
                                if (leaving) { b.Dispose(); break; }
                                Bitmap old;
                                if (tiles.TryGetValue(id, out old)) old.Dispose();
                                tiles[id] = b;
                                TilesReceived++;
                            }
                            WsClosedHandler th = TileArrived;
                            if (th != null) { try { th(id); } catch (Exception) { } } else Raise();
                        }
                        catch (Exception) { }
                        break;
                    }
            }
        }

        public short[] LastPcm;
        /// <summary>Tests: called with every frame of audio that comes down (instead of, or as well as, playing it).</summary>
        public PcmHandler OnPcm;
        /// <summary>Takes the echo of the speakers out of the microphone (see EchoCanceller); switch off with Echo.Enabled = false.</summary>
        public readonly EchoCanceller Echo = new EchoCanceller();
        public LegacyCallClient() { string d = Environment.GetEnvironmentVariable("HEARTH_LEGACY_ECHODUMP"); if (!string.IsNullOrEmpty(d)) Echo.Dump = new System.IO.BinaryWriter(System.IO.File.Create(d)); }
        /// <summary>0..1, smoothed loudness of what this PC sends (the call window's own level).</summary>
        public double LocalLevel;

        public void SendAudio(short[] pcm)
        {
            if (Muted) { LocalLevel = 0; return; }
            double sum = 0;
            for (int i = 0; i < pcm.Length; i++) sum += (double)pcm[i] * pcm[i];
            double level = Math.Min(1.0, Math.Sqrt(sum / Math.Max(1, pcm.Length)) / 4000.0);
            LocalLevel = LocalLevel * 0.6 + level * 0.4;
            Send(LegacyProtocol.Audio, MuLaw.Encode(pcm));
            lock (gate) { AudioSent++; }
        }

        /// <summary>One camera picture, scaled to at most 320x240 and sent as a JPEG; returns that JPEG (for the local preview).</summary>
        public byte[] SendVideo(byte[] bgra, int w, int h)
        {
            byte[] jpg = Jpeg.EncodeBgra(bgra, w, h, 320, 240, 60);
            Send(LegacyProtocol.VideoUp, jpg);
            lock (gate) { VideoSent++; }
            return jpg;
        }

        public void SendControl(string json) { Send(LegacyProtocol.Control, LegacyProtocol.Json(json)); }

        /// <summary>Opens the real microphone and speakers (winmm) and runs the audio both ways.</summary>
        public bool StartAudioDevices(out string error)
        {
            error = "";
            WavePlayer opened = new WavePlayer();
            if (!opened.Start()) { error = opened.Error; return false; }
            player = opened; // only expose fully prepared buffers to the receive thread
            capture = new WaveCapture();
            capture.Frame += new PcmHandler(delegate(short[] mic) { SendAudio(Echo.Enabled && player != null ? Echo.Process(mic) : mic); });
            if (!capture.Start()) { error = capture.Error; capture = null; return false; }
            return true;
        }

        public void StartPlayerOnly() { WavePlayer opened = new WavePlayer(); if (opened.Start()) player = opened; }

        /// <summary>Puts a picture into a tile by hand (the preview of this PC's own camera).</summary>
        public void PutTile(string id, Bitmap b)
        {
            lock (gate)
            {
                if (leaving) { b.Dispose(); return; }
                Bitmap old;
                if (tiles.TryGetValue(id, out old)) old.Dispose();
                tiles[id] = b;
            }
            WsClosedHandler th = TileArrived;
            if (th != null) { try { th(id); } catch (Exception) { } }
        }

        public void RemoveTile(string id)
        {
            lock (gate)
            {
                Bitmap old;
                if (tiles.TryGetValue(id, out old)) { old.Dispose(); tiles.Remove(id); }
            }
            WsClosedHandler th = TileArrived;
            if (th != null) { try { th(id); } catch (Exception) { } }
        }

        public bool Has(string identity, bool screen)
        {
            lock (gate) { return tiles.ContainsKey(screen ? identity + "|screen" : identity); }
        }

        /// <summary>Draws the tile's latest picture, as large as fits in the rectangle with its proportions kept.</summary>
        public bool Draw(Graphics g, string identity, bool screen, Rectangle r)
        {
            lock (gate)
            {
                Bitmap b;
                if (!tiles.TryGetValue(screen ? identity + "|screen" : identity, out b)) return false;
                float sc = Math.Min((float)r.Width / b.Width, (float)r.Height / b.Height);
                int w = Math.Max(1, (int)(b.Width * sc)), h = Math.Max(1, (int)(b.Height * sc));
                g.DrawImage(b, new Rectangle(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h));
                return true;
            }
        }

        public Bitmap Tile(string id)
        {
            lock (gate) { Bitmap b; return tiles.TryGetValue(id, out b) ? (Bitmap)b.Clone() : null; }
        }

        public List<string> TileIds()
        {
            lock (gate) return new List<string>(tiles.Keys);
        }

        public void Leave()
        {
            leaving = true;
            Open = false;
            if (Echo.Dump != null) { try { Echo.Dump.Flush(); Echo.Dump.Close(); } catch (Exception) { } Echo.Dump = null; }
            if (capture != null) { capture.Stop(); capture = null; }
            if (player != null) { player.Stop(); player = null; }
            if (ws != null) { try { ws.Close(); } catch (Exception) { } ws = null; }
            lock (gate)
            {
                foreach (Bitmap b in tiles.Values) b.Dispose();
                tiles.Clear();
            }
        }
    }
}
