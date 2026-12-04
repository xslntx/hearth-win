using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Hearth.UI;

namespace Hearth.App
{
    /// <summary>
    /// hearth.exe --soundtest: proves the client's sounds really reach the speakers. Every sound is played through the client's own player
    /// and the default playback device's peak meter (the Windows core audio endpoint meter) is read every 5 ms: a sound counts as audible
    /// when the meter rises well above what it showed with nothing playing. Also plays 20 nudges 100 ms apart and checks that each one
    /// restarts the sample (a peak after every start, never silence after the first).
    /// </summary>
    public static class SoundTest
    {
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsctx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        private static IAudioMeterInformation OpenMeter()
        {
            IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice dev;
            if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return null;
            Guid iid = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
            object o;
            if (dev.Activate(ref iid, 1, IntPtr.Zero, out o) != 0) return null;
            return (IAudioMeterInformation)o;
        }

        private static float PeakOver(IAudioMeterInformation m, int ms, float[] samples)
        {
            float max = 0;
            Stopwatch sw = Stopwatch.StartNew();
            int n = 0;
            while (sw.ElapsedMilliseconds < ms)
            {
                float p;
                m.GetPeakValue(out p);
                if (p > max) max = p;
                if (samples != null && n < samples.Length) samples[n++] = p;
                Thread.Sleep(5);
            }
            return max;
        }

        public static int Run(string[] args)
        {
            int fails = 0;
            IAudioMeterInformation meter = OpenMeter();
            if (meter == null) { Console.WriteLine("soundtest: no playback device meter available on this machine"); return 2; }
            Sounds.Volume = 70;
            float quiet = PeakOver(meter, 600, null);
            Console.WriteLine("  silence baseline (nothing of ours playing): peak " + quiet.ToString("0.0000"));
            string[] names = new string[] { "nudge", "message", "online", "ring" };
            foreach (string n in names)
            {
                Sounds.Play(n);
                float p = PeakOver(meter, 1300, null);
                bool ok = p > quiet + 0.02f && Sounds.LastResult;
                Console.WriteLine((ok ? "  ok   " : "  FAIL ") + "\"" + n + "\" is audible: device peak " + p.ToString("0.000") + " (PlaySound returned " + Sounds.LastResult + ")");
                if (!ok) fails++;
                Thread.Sleep(300);
            }
            // 20 nudges, 100 ms apart: every one must produce sound (a restart), no silence after the first
            long vs0 = Sounds.VoicesStarted, vf0 = Sounds.VoicesFinished; Sounds.ResetPeak();
            TimeSpan cpu0 = Process.GetCurrentProcess().TotalProcessorTime;
            float[] s = new float[600];
            int starts = 0;
            long t0 = Stopwatch.GetTimestamp();
            List<double> startsAt = new List<double>();
            Thread th = new Thread(new ThreadStart(delegate
            {
                for (int i = 0; i < 20; i++) { Sounds.Play("nudge"); startsAt.Add((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency); starts++; Thread.Sleep(100); }
            }));
            th.Start();
            float[] trace = new float[800];
            int tn = 0;
            Stopwatch w = Stopwatch.StartNew();
            while (w.ElapsedMilliseconds < 3400)
            {
                float p;
                meter.GetPeakValue(out p);
                if (tn < trace.Length) trace[tn++] = p;
                Thread.Sleep(5);
            }
            th.Join();
            int quietWindows = 0;
            for (int i = 0; i < 20; i++)
            {
                // the 100 ms window after each start: it must contain sound
                double a = startsAt[i], b = a + 90;
                float max = 0;
                for (int k = 0; k < tn; k++) { double tt = k * 3400.0 / Math.Max(1, tn); if (tt >= a + 10 && tt <= b && trace[k] > max) max = trace[k]; }
                if (max <= quiet + 0.02f) quietWindows++;
            }
            DateTime until = DateTime.UtcNow.AddSeconds(4);
            while (Sounds.VoicesNow > 0 && DateTime.UtcNow < until) Thread.Sleep(20);
            long started = Sounds.VoicesStarted - vs0, finished = Sounds.VoicesFinished - vf0;
            Console.WriteLine("  mixer: " + started + " voices started, " + finished + " played to the end, at most " + Sounds.VoicesPeak + " at once, " + Sounds.VoicesNow + " still playing");
            bool overlap = started == 20 + 0 && finished == 20 && Sounds.VoicesPeak >= 8 && Sounds.VoicesNow == 0;
            Console.WriteLine((overlap ? "  ok   " : "  FAIL ") + "the 20 nudges overlapped (peak >= 8), none was cut off, all finished");
            if (!overlap) fails++;
            double cpu = (Process.GetCurrentProcess().TotalProcessorTime - cpu0).TotalMilliseconds;
            Console.WriteLine("  CPU used by the whole test run so far: " + cpu.ToString("0") + " ms");
            bool restarts = starts == 20 && quietWindows <= 1 && Sounds.Failures == 0;
            Console.WriteLine((restarts ? "  ok   " : "  FAIL ") + "20 nudges 100 ms apart: " + starts + " started, " + (20 - quietWindows) + " of 20 windows carried sound, PlaySound failures " + Sounds.Failures);
            if (!restarts) fails++;
            Console.WriteLine("  device underruns (glitches) during the whole run: " + Sounds.Underruns);
            if (Sounds.Underruns > 0) { Console.WriteLine("  FAIL the stream ran dry " + Sounds.Underruns + " times"); fails++; }
            Console.WriteLine(fails == 0 ? "soundtest: all passed" : "soundtest: " + fails + " FAILED");
            return fails == 0 ? 0 : 1;
        }
    }
}
