using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Hearth.Legacy
{
    public delegate void PcmHandler(short[] pcm);

    /// <summary>
    /// 16 kHz mono 16-bit audio capture and playback with winmm (waveIn/waveOut: Windows 95 to 11, so the same on XP).
    /// Capture hands 20 ms frames to a callback on its own thread; playback queues frames through a small jitter buffer.
    /// There is no echo cancellation here: use a headset.
    /// </summary>
    public sealed class WaveCapture
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX { public short wFormatTag, nChannels; public int nSamplesPerSec, nAvgBytesPerSec; public short nBlockAlign, wBitsPerSample, cbSize; }
        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR { public IntPtr lpData; public int dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public int dwFlags, dwLoops; public IntPtr lpNext, reserved; }
        [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr h, int dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr h);

        public const int FrameSamples = 320; // 20 ms at 16 kHz
        private const int Buffers = 6;
        private IntPtr wave;
        private readonly IntPtr[] hdrs = new IntPtr[Buffers], bufs = new IntPtr[Buffers];
        private Thread thread;
        private volatile bool stop;
        public event PcmHandler Frame;
        public string Error = "";

        public bool Start()
        {
            WAVEFORMATEX f = new WAVEFORMATEX();
            f.wFormatTag = 1; f.nChannels = 1; f.nSamplesPerSec = 16000; f.wBitsPerSample = 16; f.nBlockAlign = 2; f.nAvgBytesPerSec = 32000;
            int r = waveInOpen(out wave, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0);
            if (r != 0) { Error = "The microphone could not be opened (code " + r + ")."; return false; }
            for (int i = 0; i < Buffers; i++)
            {
                bufs[i] = Marshal.AllocHGlobal(FrameSamples * 2);
                hdrs[i] = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WAVEHDR)));
                WAVEHDR h = new WAVEHDR(); h.lpData = bufs[i]; h.dwBufferLength = FrameSamples * 2;
                Marshal.StructureToPtr(h, hdrs[i], false);
                waveInPrepareHeader(wave, hdrs[i], Marshal.SizeOf(typeof(WAVEHDR)));
                waveInAddBuffer(wave, hdrs[i], Marshal.SizeOf(typeof(WAVEHDR)));
            }
            waveInStart(wave);
            thread = new Thread(new ThreadStart(Loop));
            thread.IsBackground = true;
            thread.Start();
            return true;
        }

        private void Loop()
        {
            int next = 0;
            while (!stop)
            {
                WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(hdrs[next], typeof(WAVEHDR));
                if ((h.dwFlags & 1) == 0) { Thread.Sleep(4); continue; }
                short[] pcm = new short[FrameSamples];
                Marshal.Copy(bufs[next], pcm, 0, FrameSamples);
                h.dwFlags &= ~1;
                Marshal.StructureToPtr(h, hdrs[next], false);
                waveInAddBuffer(wave, hdrs[next], Marshal.SizeOf(typeof(WAVEHDR)));
                next = (next + 1) % Buffers;
                PcmHandler f = Frame;
                if (f != null) f(pcm);
            }
        }

        public void Stop()
        {
            stop = true;
            if (thread != null) thread.Join(500);
            if (wave == IntPtr.Zero) return;
            waveInReset(wave);
            for (int i = 0; i < Buffers; i++) { waveInUnprepareHeader(wave, hdrs[i], Marshal.SizeOf(typeof(WAVEHDR))); Marshal.FreeHGlobal(hdrs[i]); Marshal.FreeHGlobal(bufs[i]); }
            waveInClose(wave);
            wave = IntPtr.Zero;
        }
    }

    public sealed class WavePlayer
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX { public short wFormatTag, nChannels; public int nSamplesPerSec, nAvgBytesPerSec; public short nBlockAlign, wBitsPerSample, cbSize; }
        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR { public IntPtr lpData; public int dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public int dwFlags, dwLoops; public IntPtr lpNext, reserved; }
        [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr h, int dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr h);

        private const int Slots = 16;
        private readonly object gate = new object();
        private IntPtr wave;
        private readonly IntPtr[] hdrs = new IntPtr[Slots], bufs = new IntPtr[Slots];
        private int next;
        public long FramesPlayed;
        public long FramesDropped;
        public string Error = "";

        public bool Start()
        {
            WAVEFORMATEX f = new WAVEFORMATEX();
            f.wFormatTag = 1; f.nChannels = 1; f.nSamplesPerSec = 16000; f.wBitsPerSample = 16; f.nBlockAlign = 2; f.nAvgBytesPerSec = 32000;
            int r = waveOutOpen(out wave, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0);
            if (r != 0) { Error = "The speakers could not be opened (code " + r + ")."; return false; }
            for (int i = 0; i < Slots; i++)
            {
                bufs[i] = Marshal.AllocHGlobal(WaveCapture.FrameSamples * 2);
                hdrs[i] = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WAVEHDR)));
                WAVEHDR h = new WAVEHDR(); h.lpData = bufs[i]; h.dwBufferLength = WaveCapture.FrameSamples * 2; h.dwFlags = 1; // DONE: free
                Marshal.StructureToPtr(h, hdrs[i], false);
            }
            return true;
        }

        /// <summary>Queues one 20 ms frame; when every slot is still playing the frame is dropped.</summary>
        public void Play(short[] pcm)
        {
            lock (gate)
            {
                if (wave == IntPtr.Zero) return;
                IntPtr hp = hdrs[next];
                WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(hp, typeof(WAVEHDR));
                if ((h.dwFlags & 1) == 0) { FramesDropped++; return; }
                if ((h.dwFlags & 2) != 0) waveOutUnprepareHeader(wave, hp, Marshal.SizeOf(typeof(WAVEHDR)));
                Marshal.Copy(pcm, 0, bufs[next], Math.Min(pcm.Length, WaveCapture.FrameSamples));
                h.dwFlags = 0;
                Marshal.StructureToPtr(h, hp, false);
                waveOutPrepareHeader(wave, hp, Marshal.SizeOf(typeof(WAVEHDR)));
                waveOutWrite(wave, hp, Marshal.SizeOf(typeof(WAVEHDR)));
                next = (next + 1) % Slots;
                FramesPlayed++;
            }
        }

        public void Stop()
        {
            // The receive thread can still be delivering its last frame while the UI leaves the call.
            lock (gate)
            {
                if (wave == IntPtr.Zero) return;
                waveOutReset(wave);
                for (int i = 0; i < Slots; i++) { try { waveOutUnprepareHeader(wave, hdrs[i], Marshal.SizeOf(typeof(WAVEHDR))); } catch (Exception) { } Marshal.FreeHGlobal(hdrs[i]); Marshal.FreeHGlobal(bufs[i]); hdrs[i] = IntPtr.Zero; bufs[i] = IntPtr.Zero; }
                waveOutClose(wave);
                wave = IntPtr.Zero;
            }
        }
    }
}
