using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Hearth.App;

namespace Hearth.Calls
{
    public delegate void CameraFrameHandler(byte[] bgra, int width, int height);

    /// <summary>
    /// Webcam capture through Video for Windows (avicap32, present from Windows 95 to 11, so the same code path
    /// works on every Windows the client supports; the .NET 2.0 base library has no camera API). Frames are
    /// converted to top-down BGRA and handed to the call engine. Must be created and driven on the UI thread.
    /// </summary>
    public sealed class Camera
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct VIDEOHDR
        {
            public IntPtr lpData;
            public int dwBufferLength;
            public int dwBytesUsed;
            public int dwTimeCaptured;
            public IntPtr dwUser;
            public int dwFlags;
            public IntPtr dwReserved0, dwReserved1, dwReserved2, dwReserved3;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        private delegate IntPtr FrameProc(IntPtr hwnd, ref VIDEOHDR hdr);

        [DllImport("avicap32.dll", CharSet = CharSet.Ansi)]
        private static extern IntPtr capCreateCaptureWindowA(string name, int style, int x, int y, int w, int h, IntPtr parent, int id);
        [DllImport("avicap32.dll", CharSet = CharSet.Ansi)]
        private static extern bool capGetDriverDescriptionA(int index, System.Text.StringBuilder name, int nameLen, System.Text.StringBuilder desc, int descLen);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, FrameProc lParam);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, int wParam, ref BITMAPINFOHEADER lParam);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, int wParam, byte[] lParam);
        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hwnd);

        private const int WM_USER = 0x400;
        private const int CAP_SET_CALLBACK_FRAME = WM_USER + 5;
        private const int CAP_DRIVER_CONNECT = WM_USER + 10;
        private const int CAP_DRIVER_DISCONNECT = WM_USER + 11;
        private const int CAP_GET_VIDEOFORMAT = WM_USER + 44;
        private const int CAP_SET_VIDEOFORMAT = WM_USER + 45;
        private const int CAP_GRAB_FRAME_NOSTOP = WM_USER + 61;
        private const int CAP_SET_PREVIEW = WM_USER + 50;
        private const int CAP_SET_PREVIEWRATE = WM_USER + 52;
        private const int CAP_SET_SCALE = WM_USER + 53;
        private const int CAP_SET_CALLBACK_VIDEOSTREAM = WM_USER + 6;
        private const int CAP_SEQUENCE_NOFILE = WM_USER + 63;
        private const int CAP_SET_SEQUENCE_SETUP = WM_USER + 64;
        private const int CAP_GET_SEQUENCE_SETUP = WM_USER + 65;
        private const int CAP_ABORT = WM_USER + 69;

        private IntPtr hwnd;
        private FrameProc proc;
        private Timer timer;
        private int width, height, bits;
        private bool mjpeg;
        public event CameraFrameHandler Frame;
        public string Error = "";
        public string Name = "";

        private DsCamera ds;

        public static List<string> Devices()
        {
            List<string> dsNames = DsCamera.Devices();
            if (dsNames.Count > 0) return dsNames;
            List<string> l = new List<string>();
            try
            {
                for (int i = 0; i < 10; i++)
                {
                    System.Text.StringBuilder n = new System.Text.StringBuilder(100), d = new System.Text.StringBuilder(100);
                    if (!capGetDriverDescriptionA(i, n, 100, d, 100)) break;
                    l.Add(n.ToString());
                }
            }
            catch (Exception) { }
            return l;
        }

        /// <summary>Opens driver number index. False (with Error) when there is no usable camera.</summary>
        public string Stats() { return ds != null ? ds.StatsText() : ""; }

        public bool Start(Control uiParent, int index)
        {
            return Start(uiParent, index, CamQuality.Auto);
        }

        /// <summary>Opens camera number index, asking for the mode the chosen quality wants.</summary>
        public bool Start(Control uiParent, int index, int quality)
        {
            // DirectShow first (sees UVC cameras on every Windows), Video for Windows as the old-driver fallback
            List<string> dsNames = DsCamera.Devices();
            if (index < dsNames.Count)
            {
                ds = new DsCamera();
                ds.Frame += new CameraFrameHandler(delegate(byte[] b, int w, int h) { CameraFrameHandler f = Frame; if (f != null) f(b, w, h); });
                if (ds.Start(index, quality)) { Name = ds.Name; return true; }
                Error = ds.Error;
                ds.Stop();
                ds = null;
                return false;
            }
            try
            {
                List<string> names = Devices();
                if (index >= names.Count) { Error = "No camera was found."; return false; }
                Name = names[index];
                if (Name.IndexOf("Image Capture", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // the Windows 10 stand-in driver for still-image devices: it never delivers video
                    Error = "No video camera was found (Windows only lists a still-image capture driver).";
                    return false;
                }
                hwnd = capCreateCaptureWindowA("hearth-cam", 0x40000000, 0, 0, 160, 120, uiParent.Handle, 9001);
                if (hwnd == IntPtr.Zero) { Error = "Windows could not create a capture window."; return false; }
                if (SendMessage(hwnd, CAP_DRIVER_CONNECT, (IntPtr)index, IntPtr.Zero) == IntPtr.Zero)
                {
                    Error = "The camera \"" + Name + "\" could not be opened (another program may be using it).";
                    DestroyWindow(hwnd); hwnd = IntPtr.Zero;
                    return false;
                }
                BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
                SendMessage(hwnd, CAP_GET_VIDEOFORMAT, Marshal.SizeOf(typeof(BITMAPINFOHEADER)), ref bi);
                // ask for 24-bit RGB at 640x480 when the driver accepts it, otherwise keep what it offers
                BITMAPINFOHEADER want = bi;
                want.biWidth = 640; want.biHeight = 480; want.biBitCount = 24; want.biCompression = 0; want.biSizeImage = 640 * 480 * 3; want.biPlanes = 1;
                SendMessage(hwnd, CAP_SET_VIDEOFORMAT, Marshal.SizeOf(typeof(BITMAPINFOHEADER)), ref want);
                SendMessage(hwnd, CAP_GET_VIDEOFORMAT, Marshal.SizeOf(typeof(BITMAPINFOHEADER)), ref bi);
                width = bi.biWidth; height = Math.Abs(bi.biHeight); bits = bi.biBitCount;
                mjpeg = bi.biCompression == 0x47504A4D; // 'MJPG': many UVC cameras only offer this through the WDM wrapper
                if (!mjpeg && (bi.biCompression != 0 || (bits != 24 && bits != 32)))
                {
                    Error = "The camera \"" + Name + "\" delivers a format this client cannot read (compression " + bi.biCompression + ", " + bits + " bit).";
                    Stop();
                    return false;
                }
                proc = new FrameProc(OnFrame);
                SendMessage(hwnd, CAP_SET_CALLBACK_FRAME, IntPtr.Zero, proc);
                // streaming capture without a file: every frame goes to the video-stream callback
                byte[] cp = new byte[128];
                SendMessage(hwnd, CAP_GET_SEQUENCE_SETUP, 108, cp);
                BitConverter.GetBytes(66667).CopyTo(cp, 0); // microseconds per frame
                BitConverter.GetBytes(0).CopyTo(cp, 4);     // no "press OK to capture"
                BitConverter.GetBytes(1).CopyTo(cp, 12);    // yield to other threads
                BitConverter.GetBytes(0).CopyTo(cp, 32);    // no audio
                BitConverter.GetBytes(0).CopyTo(cp, 44);    // no abort keys
                BitConverter.GetBytes(0).CopyTo(cp, 48);
                BitConverter.GetBytes(0).CopyTo(cp, 52);    // no time limit
                SendMessage(hwnd, CAP_SET_SEQUENCE_SETUP, 108, cp);
                SendMessage(hwnd, CAP_SET_CALLBACK_FRAME, IntPtr.Zero, (FrameProc)null);
                SendMessage(hwnd, CAP_SET_CALLBACK_VIDEOSTREAM, IntPtr.Zero, proc);
                if (SendMessage(hwnd, CAP_SEQUENCE_NOFILE, IntPtr.Zero, IntPtr.Zero) == IntPtr.Zero)
                {
                    Error = "The camera \"" + Name + "\" would not start streaming.";
                    Stop();
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                Error = "The camera could not be started: " + ex.Message;
                Paths.Log(Error);
                return false;
            }
        }

        private IntPtr OnFrame(IntPtr h, ref VIDEOHDR hdr)
        {
            try
            {
                CameraFrameHandler f = Frame;
                if (f == null || hdr.lpData == IntPtr.Zero) return IntPtr.Zero;
                if (mjpeg)
                {
                    byte[] jpg = new byte[hdr.dwBytesUsed];
                    Marshal.Copy(hdr.lpData, jpg, 0, jpg.Length);
                    using (System.IO.MemoryStream ms = new System.IO.MemoryStream(jpg))
                    using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(ms))
                    {
                        int jw = bmp.Width, jh = bmp.Height;
                        System.Drawing.Imaging.BitmapData bd = bmp.LockBits(new System.Drawing.Rectangle(0, 0, jw, jh), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                        try
                        {
                            byte[] outb = new byte[jw * jh * 4];
                            for (int y = 0; y < jh; y++) Marshal.Copy((IntPtr)((long)bd.Scan0 + (long)y * bd.Stride), outb, y * jw * 4, jw * 4);
                            for (int i = 3; i < outb.Length; i += 4) outb[i] = 255;
                            f(outb, jw, jh);
                        }
                        finally { bmp.UnlockBits(bd); }
                    }
                    return IntPtr.Zero;
                }
                int srcStride = ((width * bits / 8) + 3) & ~3;
                if (hdr.dwBytesUsed < srcStride * height) return IntPtr.Zero;
                byte[] src = new byte[srcStride * height];
                Marshal.Copy(hdr.lpData, src, 0, src.Length);
                byte[] dst = new byte[width * height * 4];
                int bpp = bits / 8;
                for (int y = 0; y < height; y++)
                {
                    int s = (height - 1 - y) * srcStride; // DIBs are bottom-up
                    int d = y * width * 4;
                    for (int x = 0; x < width; x++)
                    {
                        dst[d] = src[s]; dst[d + 1] = src[s + 1]; dst[d + 2] = src[s + 2]; dst[d + 3] = 255;
                        s += bpp; d += 4;
                    }
                }
                f(dst, width, height);
            }
            catch (Exception) { }
            return IntPtr.Zero;
        }

        public void Stop()
        {
            if (ds != null) { ds.Stop(); ds = null; }
            if (timer != null) { timer.Stop(); timer.Dispose(); timer = null; }
            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    SendMessage(hwnd, CAP_SET_CALLBACK_VIDEOSTREAM, IntPtr.Zero, (FrameProc)null);
                    SendMessage(hwnd, CAP_DRIVER_DISCONNECT, IntPtr.Zero, IntPtr.Zero);
                    DestroyWindow(hwnd);
                }
                catch (Exception) { }
                hwnd = IntPtr.Zero;
            }
        }
    }
}
