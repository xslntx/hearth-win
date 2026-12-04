using System;
using System.Collections.Generic;
using System.Windows.Forms;
using Hearth.Calls;

namespace Hearth
{
    /// <summary>
    /// hearth.exe --selftest-camera: opens the first camera for about three seconds (its light will come on),
    /// counts the frames and prints their size and average brightness. Nothing is saved or sent.
    /// </summary>
    internal static class CameraSelfTest
    {
        public static int Run()
        {
            Application.EnableVisualStyles();
            try { Console.WriteLine("DirectShow cameras: " + string.Join(" | ", DsCamera.DevicesOrThrow().ToArray())); }
            catch (Exception ex) { Console.WriteLine("DirectShow enumeration failed: " + ex); }
            List<string> devs = Camera.Devices();
            Console.WriteLine("camera drivers: " + (devs.Count == 0 ? "none" : string.Join(" | ", devs.ToArray())));
            if (devs.Count == 0) return 1;
            Form host = new Form();
            host.ShowInTaskbar = false;
            host.Opacity = 0;
            host.Show();
            int frames = 0, w = 0, h = 0;
            double luma = 0;
            Camera cam = new Camera();
            if (!cam.Start(host, 0))
            {
                Console.WriteLine("VfW capture failed: " + cam.Error);
                return MediaFoundationFallback(host);
            }
            Console.WriteLine("camera opened: " + cam.Name);
            cam.Frame += new CameraFrameHandler(delegate(byte[] bgra, int fw, int fh)
            {
                frames++; w = fw; h = fh;
                long sum = 0;
                for (int i = 0; i < bgra.Length; i += 64) sum += (bgra[i] + bgra[i + 1] + bgra[i + 2]) / 3;
                luma = sum / (double)(bgra.Length / 64);
            });
            DateTime end = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < end) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
            cam.Stop();
            host.Close();
            Console.WriteLine("VfW camera \"" + cam.Name + "\": " + frames + " frames, " + w + "x" + h + ", mean brightness " + luma.ToString("0") + "/255");
            return frames > 5 ? 0 : 1;
        }

        /// <summary>hearth.exe --camera-test [index] [file.png]: device, pins and formats, a few seconds of real frames, statistics, one frame as PNG.</summary>
        public static int Frames(int index, string png)
        {
            Application.EnableVisualStyles();
            Console.WriteLine("DirectShow video devices: " + string.Join(" | ", DsCamera.Devices().ToArray()));
            try { Console.WriteLine("device " + index + " pins and formats:" + Environment.NewLine + DsCamera.Describe(index)); }
            catch (Exception ex) { Console.WriteLine("could not describe the device: " + ex.Message); }
            DsCamera cam = new DsCamera();
            int frames = 0, w = 0, h = 0;
            byte[] last = null;
            DateTime first = DateTime.MinValue, lastT = DateTime.MinValue;
            object gate = new object();
            cam.Frame += new CameraFrameHandler(delegate(byte[] bgra, int fw, int fh)
            {
                lock (gate)
                {
                    frames++; w = fw; h = fh; last = bgra;
                    lastT = DateTime.UtcNow;
                    if (first == DateTime.MinValue) first = lastT;
                }
            });
            if (!cam.Start(index)) { Console.WriteLine("START FAILED: " + cam.Error); return 1; }
            Console.WriteLine("graph running on \"" + cam.Name + "\", grabber size " + cam.GrabbedWidth + "x" + cam.GrabbedHeight);
            DateTime end = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < end) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            Console.WriteLine("graph timestamps say " + cam.StreamFps.ToString("0.0") + " fps; our callback takes " + cam.CallbackMsAverage.ToString("0.0") + " ms per frame (" + cam.Callbacks + " callbacks)");
            cam.Stop();
            byte[] f; int n; double secs;
            lock (gate) { f = last; n = frames; secs = first == DateTime.MinValue ? 0 : (lastT - first).TotalSeconds; }
            Console.WriteLine("frames: " + n + (secs > 0 ? ", about " + ((n - 1) / secs).ToString("0.0") + " fps" : ""));
            if (f == null) { Console.WriteLine("NO FRAMES ARRIVED (the graph ran but the grabber callback never fired)"); return 2; }
            long[] sum = new long[3]; int min = 255, max = 0;
            for (int i = 0; i < f.Length; i += 4) for (int c = 0; c < 3; c++) { sum[c] += f[i + c]; int v = f[i + c]; if (v < min) min = v; if (v > max) max = v; }
            int px = f.Length / 4;
            Console.WriteLine("frame " + w + "x" + h + ": mean B/G/R = " + (sum[0] / px) + "/" + (sum[1] / px) + "/" + (sum[2] / px) + ", min " + min + ", max " + max + (max - min < 8 ? "  <- CONSTANT, BLANK" : ""));
            using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                System.Drawing.Imaging.BitmapData bd = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(f, y * w * 4, (IntPtr)((long)bd.Scan0 + (long)y * bd.Stride), w * 4);
                bmp.UnlockBits(bd);
                bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            }
            Console.WriteLine("saved " + png);
            return max - min < 8 ? 3 : 0;
        }

        private static int MediaFoundationFallback(Form host)
        {
            Console.WriteLine("(no Media Foundation fallback in this build)");
            return 1;
        }
    }
}
