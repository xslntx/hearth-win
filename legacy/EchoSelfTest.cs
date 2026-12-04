using System;
using System.Diagnostics;
using Hearth.App;
using Hearth.E2ee;

namespace Hearth.Legacy
{
    /// <summary>
    /// The echo canceller against a simulated room: far-end speech played through speakers, an echo path of 100 ms delay and a decaying tail of
    /// reflections, near-end speech, and a headset (no echo at all). Deterministic (seeded noise), no devices.
    /// </summary>
    public static class EchoSelfTest
    {
        private static double[] Speech(int samples, int seed, double rms)
        {
            Random r = new Random(seed);
            double[] x = new double[samples];
            double lp = 0, lp2 = 0;
            for (int i = 0; i < samples; i++)
            {
                double white = r.NextDouble() * 2 - 1;
                lp += 0.35 * (white - lp);     // low-passed noise: speech-like spectrum (mostly below 3 kHz)
                lp2 += 0.15 * (lp - lp2);
                double t = i / 16000.0;
                double env = Math.Abs(Math.Sin(2 * Math.PI * (2.7 + 0.3 * (seed % 3)) * t)) * (0.6 + 0.4 * Math.Sin(2 * Math.PI * 0.7 * t + seed));
                x[i] = (lp * 0.7 + lp2 * 0.5) * env;
            }
            double e = 0;
            for (int i = 0; i < samples; i++) e += x[i] * x[i];
            double gain = rms / Math.Sqrt(e / samples);
            for (int i = 0; i < samples; i++) x[i] *= gain;
            return x;
        }

        private static double[] RoomPath(int delay, int tail, int seed)
        {
            Random r = new Random(seed);
            double[] h = new double[delay + tail];
            h[delay] = 0.34;
            for (int k = 1; k < tail; k++) h[delay + k] = (r.NextDouble() * 2 - 1) * 0.12 * Math.Exp(-k / 90.0);
            return h;
        }

        private static short S(double v) { return (short)Math.Max(-32768, Math.Min(32767, v)); }

        public static void Run(Checks c)
        {
            c.Section("Echo canceller (simulated room: 100 ms delay, reflections, near-end speech)");
            int frames = 1200; // 24 seconds
            int N = frames * EchoCanceller.Frame;
            double[] far = Speech(N, 11, 3000);
            double[] near = Speech(N, 23, 2500);
            double[] h = RoomPath(1600, 400, 5);
            double[] echo = new double[N];
            for (int p = 0; p < N; p++)
            {
                double acc = 0;
                int kmax = Math.Min(h.Length - 1, p);
                for (int k = 1600; k <= kmax; k++) acc += h[k] * far[p - k];
                echo[p] = acc;
            }
            // phases (in frames): 0-500 echo only, 500-700 near only (far silent), 700-1000 both, 1000-1200 echo only
            EchoCanceller ec = new EchoCanceller();
            double[] outS = new double[N];
            double[] micS = new double[N];
            Stopwatch sw = Stopwatch.StartNew();
            long procTicks = 0;
            Random noise = new Random(99);
            for (int f = 0; f < frames; f++)
            {
                int p0 = f * EchoCanceller.Frame;
                bool farOn = !(f >= 500 && f < 700);
                bool nearOn = f >= 500 && f < 1000;
                short[] farF = new short[EchoCanceller.Frame];
                short[] mic = new short[EchoCanceller.Frame];
                for (int i = 0; i < EchoCanceller.Frame; i++)
                {
                    int p = p0 + i;
                    farF[i] = farOn ? S(far[p]) : (short)0;
                    double e = 0;
                    // the echo of what was actually played: far is silent in the far-off phase, so rebuild the echo from the played signal
                    int kmax = Math.Min(h.Length - 1, p);
                    for (int k = 1600; k <= kmax; k += 1)
                    {
                        int q = p - k;
                        int qf = q / EchoCanceller.Frame;
                        bool on = !(qf >= 500 && qf < 700);
                        if (on) e += h[k] * far[q];
                    }
                    double m = e + (nearOn ? near[p] : 0) + (noise.NextDouble() - 0.5) * 20;
                    mic[i] = S(m);
                    micS[p] = mic[i];
                }
                ec.ManualClock = p0;
                ec.Far(farF);
                ec.ManualClock = p0 + EchoCanceller.Frame;
                long t0 = Stopwatch.GetTimestamp();
                short[] o = ec.Process(mic);
                procTicks += Stopwatch.GetTimestamp() - t0;
                for (int i = 0; i < EchoCanceller.Frame; i++) outS[p0 + i] = o[i];
            }
            double perFrameMs = procTicks * 1000.0 / Stopwatch.Frequency / frames;

            // echo only, after it has had time to converge (last 4 seconds of the first phase)
            double eIn = Energy(micS, 350 * 320, 500 * 320), eOut = Energy(outS, 350 * 320, 500 * 320);
            double erle = 10 * Math.Log10(eIn / Math.Max(eOut, 1.0));
            c.Ok("echo only: " + erle.ToString("0.0") + " dB of echo removed (at least 20)", erle >= 20);
            c.Ok("the delay was found: " + ec.DelayMs + " ms (the room has 100)", Math.Abs(ec.DelayMs - 98) <= 12);

            // near-end speech alone (far silent): untouched
            double nIn = Energy(micS, 540 * 320, 700 * 320), nOut = Energy(outS, 540 * 320, 700 * 320);
            double nDb = 10 * Math.Log10(nOut / nIn);
            c.Ok("near-end speech alone passes untouched (" + nDb.ToString("0.0") + " dB)", Math.Abs(nDb) < 1.0);

            // double talk: the near-end speech must survive (correlation with the true near speech, and its level)
            int a = 760 * 320, b = 1000 * 320;
            double cor = Correlation(outS, near, a, b), corIn = Correlation(micS, near, a, b);
            double lvl = 10 * Math.Log10(Energy(outS, a, b) / Energy(near, a, b));
            c.Ok("double talk: the near-end speech is kept (correlation " + cor.ToString("0.00") + " against " + corIn.ToString("0.00") + " before, level " + lvl.ToString("0.0") + " dB)", cor >= 0.55 && lvl > -6);

            // echo only again, after the double talk
            double e2In = Energy(micS, 1100 * 320, 1200 * 320), e2Out = Energy(outS, 1100 * 320, 1200 * 320);
            double erle2 = 10 * Math.Log10(e2In / Math.Max(e2Out, 1.0));
            c.Ok("echo only again after the double talk: " + erle2.ToString("0.0") + " dB removed (at least 15)", erle2 >= 15);
            c.Ok("a frame takes " + perFrameMs.ToString("0.00") + " ms to process (20 ms of audio)", perFrameMs < 8.0);

            // a headset: the far end plays but never reaches the microphone: nothing may be removed or suppressed
            EchoCanceller hs = new EchoCanceller();
            double[] far2 = Speech(10 * 16000, 31, 3000), near2 = Speech(10 * 16000, 41, 2500);
            double hin = 0, hout = 0;
            for (int f = 0; f < 500; f++)
            {
                int p0 = f * EchoCanceller.Frame;
                short[] farF = new short[EchoCanceller.Frame], mic = new short[EchoCanceller.Frame];
                for (int i = 0; i < EchoCanceller.Frame; i++) { farF[i] = S(far2[p0 + i]); mic[i] = S(near2[p0 + i]); }
                hs.ManualClock = p0; hs.Far(farF);
                hs.ManualClock = p0 + EchoCanceller.Frame;
                short[] o = hs.Process(mic);
                if (f >= 100) for (int i = 0; i < EchoCanceller.Frame; i++) { hin += (double)mic[i] * mic[i]; hout += (double)o[i] * o[i]; }
            }
            double hdb = 10 * Math.Log10(hout / hin);
            c.Ok("headset: the microphone passes untouched while the far end talks (" + hdb.ToString("0.0") + " dB)", Math.Abs(hdb) < 1.5);
            Hard(c);
            Faint(c);
            CameraSpeed(c);
        }

        /// <summary>
        /// A harder room: a reflection tail longer than the filter (1500 taps, slow decay), a speaker that distorts (soft clipping), background
        /// noise, and the playback delay jumping from 100 ms to 135 ms half way (the sound card queue grew). Echo only, 14 seconds.
        /// </summary>
        private static void Hard(Checks c)
        {
            int frames = 700, N = frames * EchoCanceller.Frame;
            double[] farRaw = Speech(N, 77, 5000);
            double[] playedAt = new double[N];
            for (int i = 0; i < N; i++) playedAt[i] = Math.Tanh(farRaw[i] / 9000.0) * 9000.0; // the speaker clips the loud parts
            double[] h = RoomPath(0, 1500, 8);
            for (int k = 1; k < h.Length; k++) h[k] = (new Random(k * 7 + 1).NextDouble() * 2 - 1) * 0.10 * Math.Exp(-k / 300.0);
            h[0] = 0.30;
            EchoCanceller ec = new EchoCanceller();
            Random noise = new Random(5);
            double[] micS = new double[N], outS = new double[N];
            for (int f = 0; f < frames; f++)
            {
                int p0 = f * EchoCanceller.Frame;
                int delay = f < 350 ? 1600 : 2160;
                short[] farF = new short[EchoCanceller.Frame], mic = new short[EchoCanceller.Frame];
                for (int i = 0; i < EchoCanceller.Frame; i++)
                {
                    int p = p0 + i;
                    farF[i] = S(farRaw[p]);
                    double e = 0;
                    int kmax = Math.Min(h.Length - 1, p - delay);
                    for (int k = 0; k <= kmax; k++) e += h[k] * playedAt[p - delay - k];
                    mic[i] = S(e + (noise.NextDouble() - 0.5) * 120);
                    micS[p] = mic[i];
                }
                ec.ManualClock = p0; ec.Far(farF);
                ec.ManualClock = p0 + EchoCanceller.Frame;
                short[] o = ec.Process(mic);
                for (int i = 0; i < EchoCanceller.Frame; i++) outS[p0 + i] = o[i];
            }
            double e1In = Energy(micS, 250 * 320, 350 * 320), e1Out = Energy(outS, 250 * 320, 350 * 320);
            double e2In = Energy(micS, 600 * 320, 700 * 320), e2Out = Energy(outS, 600 * 320, 700 * 320);
            double r1 = 10 * Math.Log10(e1In / Math.Max(e1Out, 1.0)), r2 = 10 * Math.Log10(e2In / Math.Max(e2Out, 1.0));
            c.Ok("hard room (long tail, distortion, noise): " + r1.ToString("0.0") + " dB of echo removed (at least 12)", r1 >= 12);
            c.Ok("the playback delay jumped from 100 to 135 ms: found again (" + ec.DelayMs + " ms) and " + r2.ToString("0.0") + " dB removed (at least 12)", Math.Abs(ec.DelayMs - 133) <= 12 && r2 >= 12);
        }

        /// <summary>
        /// What the real hardware looked like: the echo comes back after 350 ms (a sound card queue and a driver) and is FAINTER than the microphone's
        /// own noise (about 37 dB below the speakers). The delay has to be found anyway, and an output that is not worse than the microphone.
        /// </summary>
        private static void Faint(Checks c)
        {
            int frames = 900, N = frames * EchoCanceller.Frame;
            double[] far = Speech(N, 55, 4500);
            double[] h = new double[5600 + 300];
            h[5600] = 0.0138;
            for (int k = 1; k < 300; k++) h[5600 + k] = (new Random(k).NextDouble() * 2 - 1) * 0.004 * Math.Exp(-k / 60.0);
            EchoCanceller ec = new EchoCanceller();
            Random noise = new Random(3);
            double[] micS = new double[N], outS = new double[N];
            for (int f = 0; f < frames; f++)
            {
                int p0 = f * EchoCanceller.Frame;
                short[] farF = new short[EchoCanceller.Frame], mic = new short[EchoCanceller.Frame];
                bool on = (f / 150) % 2 == 0 || f % 150 < 100; // phrases with pauses
                for (int i = 0; i < EchoCanceller.Frame; i++)
                {
                    int p = p0 + i;
                    farF[i] = on ? S(far[p]) : (short)0;
                    double e = 0;
                    int kmax = Math.Min(h.Length - 1, p);
                    for (int k = 5600; k <= kmax; k++) { int q = p - k; int qf = q / EchoCanceller.Frame; bool qon = (qf / 150) % 2 == 0 || qf % 150 < 100; if (qon) e += h[k] * far[q]; }
                    mic[i] = S(e + (noise.NextDouble() - 0.5) * 600); // the microphone's own noise: about -45 dBFS
                    micS[p] = mic[i];
                }
                ec.ManualClock = p0; ec.Far(farF);
                ec.ManualClock = p0 + EchoCanceller.Frame;
                short[] o = ec.Process(mic);
                for (int i = 0; i < EchoCanceller.Frame; i++) outS[p0 + i] = o[i];
            }
            c.Ok("350 ms delay, echo 37 dB down and below the noise floor: the delay is found (" + ec.DelayMs + " ms, true 348)", ec.DelayKnown && Math.Abs(ec.DelayMs - 348) <= 14);
            double a = Energy(micS, 450 * 320, 900 * 320), b = Energy(outS, 450 * 320, 900 * 320);
            double ch = 10 * Math.Log10(b / a);
            c.Ok("and the output is never louder than the microphone (" + ch.ToString("0.0") + " dB)", ch < 0.5);
        }

        /// <summary>How long it takes to turn one big camera picture into the small JPEG that is sent (this runs on the capture thread: too slow and pictures are dropped).</summary>
        public static void CameraSpeed(Checks c)
        {
            c.Section("Camera picture preparation (speed)");
            int[][] sizes = new int[][] { new int[] { 1280, 720 }, new int[] { 1920, 1080 } };
            foreach (int[] sz in sizes)
            {
                byte[] bgra = new byte[sz[0] * sz[1] * 4];
                Random r = new Random(1);
                for (int i = 0; i < bgra.Length; i += 4) { byte v = (byte)(i / 4 % 251); bgra[i] = v; bgra[i + 1] = (byte)(255 - v); bgra[i + 2] = (byte)(v / 2); bgra[i + 3] = 255; }
                Jpeg.EncodeBgra(bgra, sz[0], sz[1], 320, 240, 60); // warm up
                Stopwatch sw = Stopwatch.StartNew();
                int n = 10;
                for (int i = 0; i < n; i++) Jpeg.EncodeBgra(bgra, sz[0], sz[1], 320, 240, 60);
                double ms = sw.ElapsedMilliseconds / (double)n;
                c.Ok(sz[0] + "x" + sz[1] + " camera picture becomes the small JPEG in " + ms.ToString("0.0") + " ms (under 25)", ms < 25);
            }
        }

        private static double Energy(double[] x, int a, int b) { double e = 0; for (int i = a; i < b; i++) e += x[i] * x[i]; return e; }

        private static double Correlation(double[] x, double[] y, int a, int b)
        {
            double sxy = 0, sxx = 0, syy = 0;
            for (int i = a; i < b; i++) { sxy += x[i] * y[i]; sxx += x[i] * x[i]; syy += y[i] * y[i]; }
            return sxy / Math.Sqrt(sxx * syy + 1e-9);
        }
    }
}
