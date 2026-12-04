using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Hearth.Calls
{
    /// <summary>
    /// A microphone level meter built on winmm waveIn (Windows 95 to 11): it listens to the chosen input for the
    /// level display only, nothing is recorded or sent. LiveKit's own device layer carries the call audio; this
    /// gives the meter that layer does not expose. Driven by a UI timer, no callbacks.
    /// </summary>
    public sealed class MicMeter
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX { public short wFormatTag, nChannels; public int nSamplesPerSec, nAvgBytesPerSec; public short nBlockAlign, wBitsPerSample, cbSize; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR { public IntPtr lpData; public int dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public int dwFlags, dwLoops; public IntPtr lpNext, reserved; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WAVEINCAPS { public short wMid, wPid; public int vDriverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname; public int dwFormats; public short wChannels, wReserved1; }

        [DllImport("winmm.dll")] private static extern int waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern int waveInGetDevCapsW(IntPtr id, ref WAVEINCAPS caps, int size);
        [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr h, int dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr h);

        private const int WAVE_MAPPER = -1, WHDR_DONE = 1;
        private const int Samples = 1600; // 100 ms at 16 kHz
        private IntPtr wave;
        private readonly IntPtr[] hdrs = new IntPtr[2];
        private readonly IntPtr[] bufs = new IntPtr[2];
        private Timer timer;
        /// <summary>0..1, smoothed.</summary>
        public double Level;
        public string Error = "";

        public static string[] InputNames()
        {
            int n = 0;
            try { n = waveInGetNumDevs(); } catch (Exception) { }
            string[] names = new string[n];
            for (int i = 0; i < n; i++)
            {
                WAVEINCAPS c = new WAVEINCAPS();
                waveInGetDevCapsW((IntPtr)i, ref c, Marshal.SizeOf(typeof(WAVEINCAPS)));
                names[i] = c.szPname;
            }
            return names;
        }

        /// <summary>Starts listening. deviceName is matched against the (31 character) winmm names; null or no match uses the default input.</summary>
        public bool Start(string deviceName)
        {
            try
            {
                int dev = WAVE_MAPPER;
                if (!string.IsNullOrEmpty(deviceName))
                {
                    string[] names = InputNames();
                    for (int i = 0; i < names.Length; i++)
                        if (names[i].Length > 8 && deviceName.StartsWith(names[i].TrimEnd(), StringComparison.OrdinalIgnoreCase)) { dev = i; break; }
                }
                WAVEFORMATEX f = new WAVEFORMATEX();
                f.wFormatTag = 1; f.nChannels = 1; f.nSamplesPerSec = 16000; f.wBitsPerSample = 16;
                f.nBlockAlign = 2; f.nAvgBytesPerSec = 32000;
                int r = waveInOpen(out wave, dev, ref f, IntPtr.Zero, IntPtr.Zero, 0);
                if (r != 0) { Error = "The microphone could not be opened for the level meter (code " + r + ")."; return false; }
                for (int i = 0; i < 2; i++)
                {
                    bufs[i] = Marshal.AllocHGlobal(Samples * 2);
                    hdrs[i] = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WAVEHDR)));
                    WAVEHDR h = new WAVEHDR();
                    h.lpData = bufs[i];
                    h.dwBufferLength = Samples * 2;
                    Marshal.StructureToPtr(h, hdrs[i], false);
                    waveInPrepareHeader(wave, hdrs[i], Marshal.SizeOf(typeof(WAVEHDR)));
                    waveInAddBuffer(wave, hdrs[i], Marshal.SizeOf(typeof(WAVEHDR)));
                }
                waveInStart(wave);
                timer = new Timer();
                timer.Interval = 60;
                timer.Tick += new EventHandler(delegate { Poll(); });
                timer.Start();
                return true;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                return false;
            }
        }

        private void Poll()
        {
            if (wave == IntPtr.Zero) return;
            for (int i = 0; i < 2; i++)
            {
                WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(hdrs[i], typeof(WAVEHDR));
                if ((h.dwFlags & WHDR_DONE) == 0) continue;
                short[] pcm = new short[Samples];
                Marshal.Copy(bufs[i], pcm, 0, Samples);
                double sum = 0;
                for (int k = 0; k < Samples; k++) { double v = pcm[k] / 32768.0; sum += v * v; }
                double rms = Math.Sqrt(sum / Samples);
                double lvl = Math.Min(1.0, Math.Sqrt(rms) * 1.8); // perceptual-ish curve so quiet speech still moves the bar
                Level = Math.Max(lvl, Level * 0.7);
                h.dwFlags &= ~WHDR_DONE;
                Marshal.StructureToPtr(h, hdrs[i], false);
                waveInAddBuffer(wave, hdrs[i], Marshal.SizeOf(typeof(WAVEHDR)));
            }
        }

        public void Stop()
        {
            if (timer != null) { timer.Stop(); timer.Dispose(); timer = null; }
            if (wave == IntPtr.Zero) return;
            try
            {
                waveInReset(wave);
                for (int i = 0; i < 2; i++)
                {
                    waveInUnprepareHeader(wave, hdrs[i], Marshal.SizeOf(typeof(WAVEHDR)));
                    Marshal.FreeHGlobal(hdrs[i]);
                    Marshal.FreeHGlobal(bufs[i]);
                }
                waveInClose(wave);
            }
            catch (Exception) { }
            wave = IntPtr.Zero;
            Level = 0;
        }
    }
}
