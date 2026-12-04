using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Hearth.Legacy
{
    /// <summary>
    /// Acoustic echo control for the compatibility call path (16 kHz mono, 20 ms frames), in plain C# 2.0 so it runs on Windows XP: without it
    /// the other people hear themselves back whenever this PC plays the call through speakers.
    ///
    /// Far(): every frame of the call audio that is handed to the speakers (the reference). Process(): every frame from the microphone; the
    /// returned frame has the echo of the reference taken out.
    ///
    /// One sample clock (a Stopwatch, 16 kHz) is shared by both sides. The reference history is laid out the way the speaker plays it: a frame
    /// starts when the previous one ends, or right now if the speaker had run dry, with silence in between (the bridge only sends audio while
    /// somebody is talking, so the history cannot simply be "the frames in the order they came").
    ///
    /// Three parts. (1) A delay estimator: the echo comes back after the sound card's playback queue, the room and the capture queue (50 to
    /// 250 ms), far longer than a short filter can cover, so every 200 ms the normalised cross-correlation of the microphone against the reference
    /// history finds that delay (lags 0 to 300 ms). (2) An NLMS adaptive filter of 1024 taps (64 ms) placed at that delay, adapting only while the
    /// far end is talking and the near end is not (a Geigel double-talk test). (3) A residual suppressor: when the filter is clearly removing echo
    /// (error energy well below the microphone energy) and the far end is active and nobody near is talking, the output is attenuated a further
    /// 12 dB, smoothly. With a headset the filter removes nothing, so nothing is suppressed.
    /// </summary>
    public sealed class EchoCanceller
    {
        public const int Frame = 320;
        private const int Taps = 1024;
        private const int Hist = 32768;               // 2 s of history, a power of two
        private const int MaxLag = 12800;             // 800 ms: a sound card queue plus a driver's own buffering can be several hundred milliseconds
        private const int LagStep = 4;
        private readonly double[] accDot = new double[MaxLag / LagStep];
        private readonly double[] accFar = new double[MaxLag / LagStep];
        private double accNear;
        private const int Win = 3200;                 // correlation window: 200 ms

        private readonly float[] far = new float[Hist];
        private readonly float[] near = new float[Hist];
        private long farEnd;                          // first clock position with no reference written yet
        private long micPos = -1;                     // clock position of the next microphone sample
        private readonly float[] w = new float[Taps];     // the background filter: adapts all the time, its output is never used directly
        private readonly float[] wFg = new float[Taps];   // the foreground filter: what the output uses; it takes the background's weights only when they are proven better
        private bool fgZero = true;
        private double eFgAvg, eBgAvg, eNearAvg;
        private int delay = 1600;
        private bool delayKnown;
        private int pendingDelay = -1, pendingCount;
        private int sinceEstimate;
        private int holdDoubleTalk;
        private double gain = 1.0, coupling, farRecent;
        private readonly Queue<long> inPos = new Queue<long>();
        private readonly Queue<short[]> inFrames = new Queue<short[]>();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private float[] seg = new float[Frame + Taps];

        public bool Enabled = true;
        /// <summary>Tuning (tests): the NLMS step size, a fixed delay in samples (-1 = estimate it), whether the residual suppressor may engage.</summary>
        public float Mu = 0.25f;
        public int FixedDelay = -1;
        public bool Suppress = true;
        /// <summary>The filter's size: sum of squared taps (for diagnosis).</summary>
        public double WeightEnergy { get { double e = 0; for (int k = 0; k < Taps; k++) e += (double)wFg[k] * wFg[k]; return e; } }
        /// <summary>Tests: when set, every far frame and every microphone frame is recorded here with its clock position, so a real call can be replayed offline (--echoreplay).</summary>
        public System.IO.BinaryWriter Dump;
        /// <summary>For tests and the log: the delay in use (ms), the smoothed share of the microphone the filter removes, the output gain.</summary>
        public int DelayMs { get { return delay / 16; } }
        public double Coupling { get { return coupling; } }
        public double Gain { get { return gain; } }
        public bool DelayKnown { get { return delayKnown; } }
        /// <summary>Tests: drive the clock by hand (in samples) instead of the wall clock.</summary>
        public long ManualClock = -1;

        public void UseFixedDelay(int samples) { FixedDelay = samples; delay = samples; delayKnown = true; }

        private long Now() { return ManualClock >= 0 ? ManualClock : (long)(clock.ElapsedTicks * 16000.0 / Stopwatch.Frequency); }

        /// <summary>One frame of what is being played to the speakers (any thread). It is placed where the speaker will play it.</summary>
        public void Far(short[] pcm)
        {
            short[] copy = new short[pcm.Length];
            Array.Copy(pcm, copy, pcm.Length);
            long now = Now();
            System.IO.BinaryWriter dw = Dump;
            if (dw != null) lock (dw) { dw.Write((byte)1); dw.Write(now); dw.Write(copy.Length); for (int i = 0; i < copy.Length; i++) dw.Write(copy[i]); }
            lock (inFrames) { inFrames.Enqueue(copy); inPos.Enqueue(now); while (inFrames.Count > 400) { inFrames.Dequeue(); inPos.Dequeue(); } }
        }

        private void DrainFar()
        {
            for (;;)
            {
                short[] f; long at;
                lock (inFrames) { if (inFrames.Count == 0) return; f = inFrames.Dequeue(); at = inPos.Dequeue(); }
                long start = Math.Max(at, farEnd);
                if (farEnd < start) { long from = Math.Max(farEnd, start - Hist); for (long p = from; p < start; p++) far[(int)(p & (Hist - 1))] = 0; }
                for (int i = 0; i < f.Length; i++) far[(int)((start + i) & (Hist - 1))] = f[i];
                farEnd = start + f.Length;
            }
        }

        private float FarAt(long p) { return p < 0 || p >= farEnd || farEnd - p > Hist ? 0f : far[(int)(p & (Hist - 1))]; }

        /// <summary>One frame from the microphone; returns the same frame with the echo taken out. Call from one thread (the capture thread).</summary>
        public short[] Process(short[] nearFrame)
        {
            if (!Enabled || nearFrame.Length != Frame) return nearFrame;
            DrainFar();
            int n = Frame;
            System.IO.BinaryWriter dw = Dump;
            if (dw != null) lock (dw) { dw.Write((byte)2); dw.Write(Now()); dw.Write(nearFrame.Length); for (int i = 0; i < nearFrame.Length; i++) dw.Write(nearFrame[i]); }
            if (micPos < 0) micPos = Now() - n; // the first frame has just been recorded
            long micStart = micPos;
            for (int i = 0; i < n; i++) near[(int)((micStart + i) & (Hist - 1))] = nearFrame[i];
            micPos += n;

            // the reference that is echoing during this frame: positions micStart - delay - (Taps - 1) .. micStart + n - 1 - delay
            long first = micStart - delay - (Taps - 1);
            int segLen = n + Taps - 1;
            float maxFar = 0;
            for (int j = 0; j < segLen; j++)
            {
                float v = FarAt(first + j);
                seg[j] = v;
                float a = v < 0 ? -v : v;
                if (a > maxFar) maxFar = a;
            }
            double pw = 0;
            for (int j = 0; j < Taps; j++) pw += (double)seg[j] * seg[j]; // power of the window ending at the first output sample's newest tap
            double eNear = 0, eErr = 0, eFar = 0, eBg = 0;
            float[] outF = new float[n];
            for (int i = 0; i < n; i++)
            {
                int newest = i + Taps - 1; // seg index of the most recent reference sample for output sample i
                if (i > 0) { double nv = seg[newest], ov = seg[newest - Taps]; pw += nv * nv - ov * ov; }
                float y = 0;
                for (int k = 0; k < Taps; k++) y += w[k] * seg[newest - k];
                float d = nearFrame[i];
                float e = d - y;                 // the background filter's error: drives adaptation
                float ef = d;                    // the foreground filter's error: the output
                if (!fgZero)
                {
                    float yf = 0;
                    for (int k = 0; k < Taps; k++) yf += wFg[k] * seg[newest - k];
                    ef = d - yf;
                }
                if (Math.Abs(d) > 0.7f * Math.Max(maxFar, 1f) && maxFar > 300f) holdDoubleTalk = 800;
                bool adapt = holdDoubleTalk == 0 && pw > 1e5 && delayKnown;
                if (holdDoubleTalk > 0) holdDoubleTalk--;
                if (adapt)
                {
                    float mu = (float)(Mu * e / (pw + 1e3 * 16));
                    for (int k = 0; k < Taps; k++) w[k] += mu * seg[newest - k];
                }
                outF[i] = ef;
                eNear += (double)d * d; eErr += (double)ef * ef; eBg += (double)e * e;
                eFar += (double)seg[newest] * seg[newest];
            }
            // Shadow filter: promote the background weights only when they clearly beat what the output does now, and drop the foreground at once
            // if it is ever worse than not filtering at all (on real hardware an adapting filter can chase noise and make the output louder).
            // never louder than what the microphone gave: a frame the filter made worse is replaced by the microphone's own frame
            if (eErr > eNear) { for (int i = 0; i < n; i++) outF[i] = nearFrame[i]; eErr = eNear; }
            bool active = holdDoubleTalk == 0 && delayKnown && eFar > 1e5 * n * 0.01;
            eFgAvg = 0.8 * eFgAvg + 0.2 * eErr;
            eBgAvg = 0.8 * eBgAvg + 0.2 * eBg;
            eNearAvg = 0.8 * eNearAvg + 0.2 * eNear;
            if (active && eBgAvg < 0.5 * eFgAvg && eNearAvg > 1e4 * n) { Array.Copy(w, wFg, Taps); fgZero = false; eFgAvg = eBgAvg; }
            else if (!fgZero && eFgAvg > 1.1 * eNearAvg) { Array.Clear(wFg, 0, Taps); fgZero = true; eFgAvg = eNearAvg; }
            sinceEstimate += n;
            if (sinceEstimate >= 3200) { sinceEstimate = 0; EstimateDelay(micStart + n); }

            double rmsFar = Math.Sqrt(eFar / n);
            farRecent = 0.7 * farRecent + 0.3 * rmsFar;
            bool farActive = farRecent > 150;
            bool talking = holdDoubleTalk > 0;
            if (farActive && !talking && eNear > 1e4 * n)
            {
                double removed = 1.0 - Math.Min(1.0, eErr / Math.Max(1.0, eNear));
                coupling = 0.8 * coupling + 0.2 * removed;
            }
            else if (!farActive) coupling *= 0.98;
            double target = (Suppress && farActive && !talking && coupling > 0.5) ? 0.25 : 1.0;
            short[] o = new short[n];
            for (int i = 0; i < n; i++)
            {
                gain += (target - gain) * (target < gain ? 0.01 : 0.002); // quick to engage, slow to let go
                double v = outF[i] * gain;
                o[i] = (short)Math.Max(-32768, Math.Min(32767, v));
            }
            return o;
        }

        /// <summary>
        /// The echo delay: normalised cross-correlation of the microphone against the reference at lags of 0 to 800 ms (every 4th sample, every 4th
        /// lag), ACCUMULATED over the last few seconds (each estimate keeps 92 percent of the last), because a real echo can be far fainter than the
        /// microphone's own noise and one 200 ms window shows nothing; the evidence only adds up at the true lag. A lag is accepted when its
        /// correlation stands well above the others.
        /// </summary>
        private void EstimateDelay(long micEnd)
        {
            long nStart = micEnd - Win;
            if (nStart < 0) return;
            double eNear = 0;
            for (int j = 0; j < Win; j += 4) { float v = near[(int)((nStart + j) & (Hist - 1))]; eNear += v * v; }
            if (eNear < 1e5) return;
            int lags = MaxLag / LagStep;
            double[] dots = new double[lags], fars = new double[lags];
            double maxFarEnergy = 0;
            for (int li = 0; li < lags; li++)
            {
                long fStart = nStart - li * LagStep;
                if (fStart < 0 || fStart + Win > farEnd || farEnd - fStart > Hist) continue;
                double dot = 0, eF = 0;
                for (int j = 0; j < Win; j += 4)
                {
                    float a = near[(int)((nStart + j) & (Hist - 1))];
                    float b = far[(int)((fStart + j) & (Hist - 1))];
                    dot += a * b; eF += b * b;
                }
                dots[li] = dot; fars[li] = eF;
                if (eF > maxFarEnergy) maxFarEnergy = eF;
            }
            if (maxFarEnergy < 1e6) return; // the far end said nothing in this window: no evidence either way
            for (int li = 0; li < lags; li++) { accDot[li] = accDot[li] * 0.92 + dots[li]; accFar[li] = accFar[li] * 0.92 + fars[li]; }
            accNear = accNear * 0.92 + eNear;
            double best = 0, sum = 0, sum2 = 0; int bestLi = -1, cnt = 0;
            for (int li = 0; li < lags; li++)
            {
                if (accFar[li] < 1e6) continue;
                double r = Math.Abs(accDot[li]) / Math.Sqrt(accFar[li] * accNear);
                sum += r; sum2 += r * r; cnt++;
                if (r > best) { best = r; bestLi = li; }
            }
            if (bestLi < 0 || cnt < 50) return;
            double mean = sum / cnt, sd = Math.Sqrt(Math.Max(0, sum2 / cnt - mean * mean));
            if (best < 0.06 || best < mean + 7 * sd) return; // not clearly above the rest: keep collecting
            int d = Math.Max(0, bestLi * LagStep - 24); // start the filter a little early so it also covers the front of the response
            if (!delayKnown) { delay = d; delayKnown = true; Array.Clear(w, 0, w.Length); Array.Clear(wFg, 0, wFg.Length); fgZero = true; return; }
            if (Math.Abs(d - delay) > 40)
            {
                if (pendingDelay >= 0 && Math.Abs(pendingDelay - d) <= 40) pendingCount++; else { pendingDelay = d; pendingCount = 1; }
                if (pendingCount >= 3) { delay = d; Array.Clear(w, 0, w.Length); Array.Clear(wFg, 0, wFg.Length); fgZero = true; pendingDelay = -1; pendingCount = 0; Array.Clear(accDot, 0, accDot.Length); Array.Clear(accFar, 0, accFar.Length); accNear = 0; }
            }
            else { pendingDelay = -1; pendingCount = 0; }
        }
    }
}
