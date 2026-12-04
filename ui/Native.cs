using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Hearth.UI
{
    /// <summary>The few Win32 calls the Framework does not wrap.</summary>
    public static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        /// <summary>Grey hint text inside an empty single-line text box (Windows Vista and later; ignored on XP).</summary>
        public static void SetCue(TextBox box, string text)
        {
            try { SendMessage(box.Handle, 0x1501, IntPtr.Zero, text); }
            catch (Exception) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FLASHWINFO
        {
            public int cbSize;
            public IntPtr hwnd;
            public int dwFlags;
            public int uCount;
            public int dwTimeout;
        }

        [DllImport("user32.dll")]
        private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

        private const int FLASHW_STOP = 0;
        private const int FLASHW_ALL = 3;
        private const int FLASHW_TIMERNOFG = 12;

        /// <summary>Flash the taskbar button until the window is brought to the front.</summary>
        public static void Flash(Form f)
        {
            if (f == null || !f.IsHandleCreated) return;
            try
            {
                FLASHWINFO fi = new FLASHWINFO();
                fi.cbSize = Marshal.SizeOf(typeof(FLASHWINFO));
                fi.hwnd = f.Handle;
                fi.dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG;
                fi.uCount = 0xFFFF;
                fi.dwTimeout = 0;
                FlashWindowEx(ref fi);
            }
            catch (Exception)
            {
                // very old systems: no flashing, nothing to do
            }
        }

        public static void StopFlash(Form f)
        {
            if (f == null || !f.IsHandleCreated) return;
            try
            {
                FLASHWINFO fi = new FLASHWINFO();
                fi.cbSize = Marshal.SizeOf(typeof(FLASHWINFO));
                fi.hwnd = f.Handle;
                fi.dwFlags = FLASHW_STOP;
                FlashWindowEx(ref fi);
            }
            catch (Exception)
            {
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        public static bool IsForeground(Form f)
        {
            return f != null && f.IsHandleCreated && GetForegroundWindow() == f.Handle;
        }

        // ---- start with Windows: HKCU\Software\Microsoft\Windows\CurrentVersion\Run

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool GetStartWithWindows()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    return k != null && k.GetValue("Hearth") != null;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool SetStartWithWindows(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on)
                    {
                        k.SetValue("Hearth", "\"" + Application.ExecutablePath + "\" --minimized");
                    }
                    else if (k.GetValue("Hearth") != null)
                    {
                        k.DeleteValue("Hearth", false);
                    }
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// The sounds, synthesised at start-up as 16-bit WAVs and played with
    /// System.Media.SoundPlayer (in the .NET 2.0 base library, no files shipped).
    /// </summary>
    public static class Sounds
    {
        private static readonly Dictionary<string, byte[]> cache = new Dictionary<string, byte[]>();

        private struct Note
        {
            public double Freq;
            public double Ms;
            public double Gain;
            public bool Square;

            public Note(double f, double ms, double gain, bool square)
            {
                Freq = f; Ms = ms; Gain = gain; Square = square;
            }
        }

        private static byte[] Synth(Note[] notes)
        {
            const int rate = 44100; // CD rate, 16-bit mono: nothing is generated below it
            MemoryStream pcm = new MemoryStream();
            BinaryWriter w = new BinaryWriter(pcm);
            double phase = 0;
            foreach (Note n in notes)
            {
                int count = (int)(rate * n.Ms / 1000.0);
                for (int i = 0; i < count; i++)
                {
                    double t = (double)i / count;
                    double env = Math.Min(1.0, i / 120.0) * Math.Pow(1.0 - t, 1.6);
                    phase += 2 * Math.PI * n.Freq / rate;
                    double s = n.Square ? (Math.Sin(phase) >= 0 ? 0.5 : -0.5) : Math.Sin(phase) + 0.25 * Math.Sin(phase * 2);
                    w.Write((short)(s * env * n.Gain * 12000));
                }
            }
            w.Flush();
            byte[] data = pcm.ToArray();
            MemoryStream wav = new MemoryStream();
            BinaryWriter o = new BinaryWriter(wav);
            o.Write(new char[] { 'R', 'I', 'F', 'F' });
            o.Write(36 + data.Length);
            o.Write(new char[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            o.Write(16);
            o.Write((short)1);
            o.Write((short)1);
            o.Write(rate);
            o.Write(rate * 2);
            o.Write((short)2);
            o.Write((short)16);
            o.Write(new char[] { 'd', 'a', 't', 'a' });
            o.Write(data.Length);
            o.Write(data);
            o.Flush();
            return wav.ToArray();
        }

        /// <summary>0 = Chime, 1 = Bubble, 2 = Soft. Set from the options.</summary>
        public static int Style;
        /// <summary>0 to 100.</summary>
        public static int Volume = 70;

        /// <summary>The embedded nudge sound with the volume applied (null when the resource is missing).</summary>
        public static byte[] NudgeWav(double gain)
        {
            try
            {
                using (Stream st = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Hearth.nudge.wav"))
                {
                    if (st == null) return null;
                    MemoryStream ms = new MemoryStream();
                    byte[] buf = new byte[16384];
                    int r;
                    while ((r = st.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, r);
                    byte[] wav = ms.ToArray();
                    if (gain < 0.999)
                    {
                        // scale the 16-bit samples after the "data" chunk header
                        int d = 12;
                        while (d + 8 < wav.Length && !(wav[d] == 'd' && wav[d + 1] == 'a' && wav[d + 2] == 't' && wav[d + 3] == 'a')) d += 8 + BitConverter.ToInt32(wav, d + 4);
                        for (int i = d + 8; i + 1 < wav.Length; i += 2)
                        {
                            short v = (short)(wav[i] | (wav[i + 1] << 8));
                            v = (short)(v * gain);
                            wav[i] = (byte)(v & 255); wav[i + 1] = (byte)((v >> 8) & 255);
                        }
                    }
                    return wav;
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>The WAV the client holds for a sound before it is mixed (for the sound test).</summary>
        public static byte[] SourceWav(string name) { return Get(name); }

        private static byte[] Get(string name)
        {
            string key = name + Style + "/" + Volume;
            lock (cache)
            {
                byte[] b;
                if (cache.TryGetValue(key, out b)) return b;
                double g = Volume / 100.0;
                if (name == "nudge")
                {
                    // the classic MSN nudge, the very file the web client plays (web/public/assets/sounds/nudge.mp3, converted once to 16-bit PCM)
                    byte[] real = NudgeWav(g);
                    if (real != null) { cache[key] = real; return real; }
                }
                Note[] notes;
                switch (name)
                {
                    case "message":
                        if (Style == 1) notes = new Note[] { new Note(520, 60, g, false), new Note(780, 110, g, false) };
                        else if (Style == 2) notes = new Note[] { new Note(660, 200, g * 0.7, false) };
                        else notes = new Note[] { new Note(988, 90, g, false), new Note(1319, 160, g, false) };
                        break;
                    case "ring":
                        notes = new Note[] { new Note(880, 130, g * 0.7, false), new Note(660, 130, g * 0.7, false), new Note(880, 130, g * 0.7, false), new Note(660, 220, g * 0.7, false) };
                        break;
                    case "nudge":
                        if (Style == 2) notes = new Note[] { new Note(170, 90, g * 0.8, true), new Note(150, 160, g * 0.8, true) };
                        else notes = new Note[] { new Note(150, 70, g, true), new Note(190, 70, g, true), new Note(150, 70, g, true), new Note(190, 70, g, true), new Note(130, 160, g, true) };
                        break;
                    default:
                        if (Style == 2) notes = new Note[] { new Note(880, 140, g * 0.6, false) };
                        else notes = new Note[] { new Note(660, 80, g * 0.8, false), new Note(880, 80, g * 0.8, false), new Note(1175, 150, g * 0.8, false) };
                        break;
                }
                b = Synth(notes);
                cache[key] = b;
                return b;
            }
        }

        // ---- the mixer: every short event sound (nudge, message, sign-in...) is a voice mixed into ONE waveOut stream ----
        // A dedicated thread (above normal priority) keeps four 20 ms buffers queued and is woken by the device itself (callback event) when one
        // has played, so UI hitches (paint, garbage collection) can never starve the device, and there is no Sleep() polling whose 15 ms
        // granularity would underrun a 20 ms buffer. 44.1 kHz, 16-bit, stereo. Voices are summed with headroom and run through a soft limiter.

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }

        [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hwo, uint device, ref WAVEFORMATEX fmt, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hwo, IntPtr hdr, uint size);

        private sealed class Voice { public short[] Data; public int Pos; }

        private const int MaxVoices = 16, Blocks = 4, BlockFrames = 882; // 20 ms blocks at 44.1 kHz, four queued
        private const uint CALLBACK_EVENT = 0x50000;
        private static readonly Voice[] voices = new Voice[MaxVoices];
        private static int voiceCount;
        private static readonly Voice[] freeVoices = new Voice[MaxVoices + 2];
        private static int freeCount;
        private static readonly object mixLock = new object();
        private static readonly AutoResetEvent wake = new AutoResetEvent(false);
        private static readonly AutoResetEvent deviceDone = new AutoResetEvent(false);
        private static Thread mixThread;
        private static IntPtr waveDev = IntPtr.Zero;
        private static readonly IntPtr[] hdrs = new IntPtr[Blocks], bufs = new IntPtr[Blocks];
        private static readonly bool[] written = new bool[Blocks];
        private static readonly int[] acc = new int[BlockFrames * 2];
        private static readonly short[] outBlock = new short[BlockFrames * 2];
        private static bool mixerFailed;
        private static readonly Dictionary<string, short[]> pcm = new Dictionary<string, short[]>();

        /// <summary>Sounds started, sounds that played to their end, the most that played at once (for the tests).</summary>
        public static long VoicesStarted, VoicesFinished;
        public static int VoicesPeak;
        /// <summary>Times the device had played every queued block while sound was still being mixed (an audible glitch); should stay 0.</summary>
        public static long Underruns;
        public static void ResetPeak() { lock (mixLock) { VoicesPeak = voiceCount; } }
        public static int VoicesNow { get { lock (mixLock) { return voiceCount; } } }

        private static int HdrOff(string f)
        {
            int user = IntPtr.Size + 8;
            return f == "len" ? IntPtr.Size : f == "flags" ? user + IntPtr.Size : 0;
        }

        /// <summary>A WAV (16-bit, mono or stereo, any rate that divides 44100 or is 44100) as 44.1 kHz stereo samples.</summary>
        public static short[] Convert441(byte[] wav)
        {
            int d = 12;
            while (d + 8 < wav.Length && !(wav[d] == 'd' && wav[d + 1] == 'a' && wav[d + 2] == 't' && wav[d + 3] == 'a')) d += 8 + BitConverter.ToInt32(wav, d + 4);
            int ch = BitConverter.ToUInt16(wav, 22), rate = BitConverter.ToInt32(wav, 24);
            int frames = BitConverter.ToInt32(wav, d + 4) / (2 * ch);
            int rep = rate >= 44100 ? 1 : 44100 / rate;
            short[] o = new short[frames * rep * 2];
            for (int i = 0; i < frames; i++)
            {
                short l = BitConverter.ToInt16(wav, d + 8 + i * ch * 2), r = ch == 2 ? BitConverter.ToInt16(wav, d + 8 + i * 4 + 2) : l;
                for (int k = 0; k < rep; k++) { o[(i * rep + k) * 2] = l; o[(i * rep + k) * 2 + 1] = r; }
            }
            return o;
        }

        /// <summary>Soft limiter: linear up to 70 percent of full scale, then an exponential knee towards it, so a pile of overlapping voices never wraps or hard-clips.</summary>
        private static short Limit(int s)
        {
            const int knee = 22937; // 0.7 * 32767
            if (s > knee) { double x = (s - knee) / 9830.0; s = knee + (int)(9830.0 * (1.0 - Math.Exp(-x))); }
            else if (s < -knee) { double x = (-s - knee) / 9830.0; s = -(knee + (int)(9830.0 * (1.0 - Math.Exp(-x)))); }
            return (short)(s > 32767 ? 32767 : s < -32768 ? -32768 : s);
        }

        /// <summary>Mixes the next block of every voice in vs into acc, retiring voices that ended. Used by the real stream and by the offline renderer.</summary>
        private static bool MixInto(Voice[] vs, ref int count, int[] a, bool recycle)
        {
            Array.Clear(a, 0, a.Length);
            bool any = false;
            for (int v = 0; v < count; v++)
            {
                Voice vo = vs[v];
                int n = Math.Min(vo.Data.Length - vo.Pos, a.Length);
                for (int i = 0; i < n; i++) a[i] += vo.Data[vo.Pos + i];
                vo.Pos += n;
                any = true;
            }
            for (int v = count - 1; v >= 0; v--)
                if (vs[v].Pos >= vs[v].Data.Length)
                {
                    Voice done = vs[v];
                    for (int k = v; k < count - 1; k++) vs[k] = vs[k + 1];
                    vs[--count] = null;
                    if (recycle) { if (freeCount < freeVoices.Length) freeVoices[freeCount++] = done; VoicesFinished++; }
                }
            return any;
        }

        /// <summary>
        /// For the sound test: renders one sound exactly as the stream would (same conversion, same mixing and limiter), returned as 44.1 kHz
        /// stereo samples including 100 ms of silence at the end.
        /// </summary>
        public static short[] RenderOffline(string name, int voicesAtOnce, int spacingFrames)
        {
            short[] data = Convert441(Get(name));
            Voice[] vs = new Voice[32];
            int count = 0, started = 0, frame = 0;
            List<short> o = new List<short>();
            int[] a = new int[BlockFrames * 2];
            int tail = 0;
            while (true)
            {
                while (started < voicesAtOnce && frame >= started * spacingFrames)
                {
                    Voice v = new Voice(); v.Data = data; vs[count++] = v; started++;
                }
                bool any = MixInto(vs, ref count, a, false);
                for (int i = 0; i < a.Length; i++) o.Add(Limit(a[i]));
                frame += BlockFrames;
                if (!any && started >= voicesAtOnce) { if (++tail >= 5) break; }
            }
            return o.ToArray();
        }

        /// <summary>The 16-bit PCM exactly as it is handed to the device for this sound (what the test writes to a file).</summary>
        public static byte[] DeviceWav(string name, int voicesAtOnce, int spacingFrames)
        {
            short[] s = RenderOffline(name, voicesAtOnce, spacingFrames);
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(new char[] { 'R', 'I', 'F', 'F' }); w.Write(36 + s.Length * 2); w.Write(new char[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(44100); w.Write(44100 * 4); w.Write((short)4); w.Write((short)16);
            w.Write(new char[] { 'd', 'a', 't', 'a' }); w.Write(s.Length * 2);
            for (int i = 0; i < s.Length; i++) w.Write(s[i]);
            w.Flush();
            return ms.ToArray();
        }

        private static bool MixerOpen()
        {
            WAVEFORMATEX f = new WAVEFORMATEX();
            f.wFormatTag = 1; f.nChannels = 2; f.nSamplesPerSec = 44100; f.wBitsPerSample = 16; f.nBlockAlign = 4; f.nAvgBytesPerSec = 44100 * 4;
            if (waveOutOpen(out waveDev, 0xFFFFFFFF, ref f, deviceDone.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT) != 0) { waveDev = IntPtr.Zero; return false; }
            int hs = IntPtr.Size == 8 ? 48 : 32;
            for (int i = 0; i < Blocks; i++)
            {
                bufs[i] = Marshal.AllocHGlobal(BlockFrames * 4);
                hdrs[i] = Marshal.AllocHGlobal(hs);
                for (int k = 0; k < hs; k++) Marshal.WriteByte(hdrs[i], k, 0);
                Marshal.WriteIntPtr(hdrs[i], 0, bufs[i]);
                Marshal.WriteInt32(hdrs[i], HdrOff("len"), BlockFrames * 4);
                if (waveOutPrepareHeader(waveDev, hdrs[i], (uint)hs) != 0) return false;
            }
            mixThread = new Thread(new ThreadStart(MixLoop));
            mixThread.IsBackground = true;
            mixThread.Name = "sound-mixer";
            mixThread.Priority = ThreadPriority.AboveNormal;
            mixThread.Start();
            return true;
        }

        private static void MixLoop()
        {
            int next = 0, idle = 0, hs = IntPtr.Size == 8 ? 48 : 32;
            bool prevAny = false;
            while (true)
            {
                if (idle > Blocks * 3) { wake.WaitOne(); idle = 0; }
                // this block must have been played (or never written) before it is filled again; the device sets the event when one finishes
                int guard = 0;
                while (written[next] && (Marshal.ReadInt32(hdrs[next], HdrOff("flags")) & 1) == 0 && guard++ < 100) deviceDone.WaitOne(20, false);
                bool any;
                if (prevAny)
                {
                    // sound is flowing: if the device has already finished every block we queued, it has run dry
                    bool allDone = true;
                    for (int b = 0; b < Blocks; b++) if (written[b] && (Marshal.ReadInt32(hdrs[b], HdrOff("flags")) & 1) == 0) allDone = false;
                    if (allDone && written[(next + Blocks - 1) % Blocks]) Underruns++;
                }
                lock (mixLock) { any = MixInto(voices, ref voiceCount, acc, true); }
                for (int i = 0; i < acc.Length; i++) outBlock[i] = Limit(acc[i]);
                Marshal.Copy(outBlock, 0, bufs[next], outBlock.Length);
                waveOutWrite(waveDev, hdrs[next], (uint)hs);
                written[next] = true;
                next = (next + 1) % Blocks;
                idle = any ? 0 : idle + 1;
                prevAny = any;
            }
        }

        /// <summary>Starts a new instance of the sound that plays to its end, over any others still playing (at most 16 at once: the oldest goes when it is full).</summary>
        private static bool PlayMixed(string name)
        {
            if (mixerFailed) return false;
            short[] data;
            lock (mixLock)
            {
                string key = name + Style + "/" + Volume;
                if (!pcm.TryGetValue(key, out data)) { data = Convert441(Get(name)); pcm[key] = data; }
                if (waveDev == IntPtr.Zero && !MixerOpen()) { mixerFailed = true; return false; }
                if (voiceCount == MaxVoices)
                {
                    Voice oldest = voices[0];
                    for (int k = 0; k < MaxVoices - 1; k++) voices[k] = voices[k + 1];
                    voiceCount--;
                    if (freeCount < freeVoices.Length) freeVoices[freeCount++] = oldest;
                    VoicesFinished++;
                }
                Voice v = freeCount > 0 ? freeVoices[--freeCount] : new Voice(); // voices are recycled; the sample data is shared
                v.Pos = 0;
                v.Data = data;
                voices[voiceCount++] = v;
                VoicesStarted++;
                if (voiceCount > VoicesPeak) VoicesPeak = voiceCount;
            }
            wake.Set();
            return true;
        }

        private static void Failed(string name)
        {
            Failures++;
            if (Failures < 20) Hearth.App.Paths.Log("sound " + name + ": PlaySound returned FALSE (error " + Marshal.GetLastWin32Error() + ")");
        }

        [DllImport("winmm.dll", EntryPoint = "PlaySoundW", SetLastError = true)]
        private static extern bool PlaySoundMem(IntPtr data, IntPtr module, uint flags);

        /// <summary>How many sounds were started (for the nudge test).</summary>
        public static long Plays;
        /// <summary>What the last PlaySound call returned, and how many returned FALSE (logged to client.log).</summary>
        public static bool LastResult;
        public static long Failures;

        private const uint SND_ASYNC = 0x1, SND_NODEFAULT = 0x2, SND_MEMORY = 0x4;
        private static readonly Dictionary<string, GCHandle> pinned = new Dictionary<string, GCHandle>();
        private static IntPtr nudgePtr = IntPtr.Zero;
        private static int nudgeVol = -1, nudgeStyle = -1;

        /// <summary>
        /// One player: PlaySound from memory, asynchronously, from the start. Starting a sound while one is playing stops that one and starts
        /// this one at once, so rapid nudges restart the sample (never stack, never queue, never block). The sample bytes are pinned once per
        /// sound and volume; a play allocates nothing.
        /// </summary>
        public static void Play(string name)
        {
            if (Volume <= 0) return;
            Plays++;
            try
            {
                LastResult = PlayMixed(name);
                if (LastResult) return;
                // no mixer (no wave device): fall back to PlaySound
                string key = name + Style + "/" + Volume;
                IntPtr p;
                lock (pinned)
                {
                    GCHandle h;
                    if (!pinned.TryGetValue(key, out h))
                    {
                        h = GCHandle.Alloc(Get(name), GCHandleType.Pinned);
                        pinned[key] = h;
                    }
                    p = h.AddrOfPinnedObject();
                }
                if (name == "nudge") { nudgePtr = p; nudgeVol = Volume; nudgeStyle = Style; }
                LastResult = PlaySoundMem(p, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
                if (!LastResult) Failed(name);
            }
            catch (Exception ex)
            {
                Failures++;
                Hearth.App.Paths.Log("sound " + name + " threw " + ex.Message);
            }
        }
    }

    public delegate object WorkHandler();
    public delegate void DoneHandler(object result, Exception error);

    /// <summary>Run blocking work on a pool thread and deliver the result on the UI thread.</summary>
    public static class Async
    {
        public static void Run(Control owner, WorkHandler work, DoneHandler done)
        {
            ThreadPool.QueueUserWorkItem(new WaitCallback(delegate(object o)
            {
                object result = null;
                Exception error = null;
                try
                {
                    result = work();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                if (done == null) return;
                try
                {
                    if (owner.IsDisposed) return;
                    owner.BeginInvoke(new MethodInvoker(delegate { done(result, error); }));
                }
                catch (InvalidOperationException)
                {
                    // window closed meanwhile
                }
            }));
        }
    }
}
