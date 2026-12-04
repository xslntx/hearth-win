using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Hearth.App;

namespace Hearth.Calls
{
    /// <summary>Something that can be shared: a whole monitor or one window.</summary>
    public sealed class ScreenSource
    {
        public string Label = "";
        public Rectangle Bounds;           // a monitor (virtual screen coordinates); for a window the rectangle is read again for every picture
        public IntPtr Window = IntPtr.Zero; // IntPtr.Zero for a monitor

        public static List<ScreenSource> List(IntPtr skip)
        {
            List<ScreenSource> l = new List<ScreenSource>();
            int n = 1;
            foreach (Screen s in Screen.AllScreens)
            {
                ScreenSource o = new ScreenSource();
                o.Bounds = s.Bounds;
                o.Label = "Screen " + n + " (" + s.Bounds.Width + " x " + s.Bounds.Height + (s.Primary ? ", main" : "") + ")";
                l.Add(o);
                n++;
            }
            if (Screen.AllScreens.Length > 1)
            {
                ScreenSource all = new ScreenSource();
                all.Bounds = SystemInformation.VirtualScreen;
                all.Label = "All screens (" + all.Bounds.Width + " x " + all.Bounds.Height + ")";
                l.Add(all);
            }
            return l;
        }

        public static List<ScreenSource> Windows(IntPtr skip)
        {
            List<ScreenSource> l = new List<ScreenSource>();
            ScreenShare.EnumWindows(delegate(IntPtr h, IntPtr p)
            {
                if (h == skip || !ScreenShare.IsWindowVisible(h) || ScreenShare.IsIconic(h)) return true;
                int len = ScreenShare.GetWindowTextLength(h);
                if (len == 0) return true;
                StringBuilder sb = new StringBuilder(len + 1);
                ScreenShare.GetWindowText(h, sb, sb.Capacity);
                ScreenShare.RECT r;
                if (!ScreenShare.GetWindowRect(h, out r)) return true;
                if (r.Right - r.Left < 120 || r.Bottom - r.Top < 80) return true;
                if ((ScreenShare.GetWindowLong(h, -20) & 0x80) != 0) return true; // tool windows
                ScreenSource o = new ScreenSource();
                o.Window = h;
                o.Bounds = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                string t = sb.ToString();
                o.Label = t.Length > 60 ? t.Substring(0, 57) + "..." : t;
                l.Add(o);
                return true;
            }, IntPtr.Zero);
            return l;
        }
    }

    /// <summary>How a shared screen is sent: Gaming keeps the frame rate up (and lets sharpness give way), Sharp text keeps the picture sharp.</summary>
    public sealed class ShareQuality
    {
        public readonly string Id, Label;
        public readonly int Fps, Bitrate;
        public readonly bool Fast;
        private ShareQuality(string id, string label, int fps, int bitrate, bool fast) { Id = id; Label = label; Fps = fps; Bitrate = bitrate; Fast = fast; }

        public static readonly ShareQuality Gaming = new ShareQuality("gaming", "Gaming (60 frames a second)", 60, 9000000, true);
        public static readonly ShareQuality Everyday = new ShareQuality("everyday", "Everyday (30 frames a second)", 30, 4500000, true);
        public static readonly ShareQuality Sharp = new ShareQuality("sharp", "Sharp text (15 frames a second)", 15, 3500000, false);
        public static readonly ShareQuality[] All = new ShareQuality[] { Gaming, Everyday, Sharp };

        public static ShareQuality From(string id)
        {
            foreach (ShareQuality q in All) if (q.Id == id) return q;
            return Everyday;
        }
    }

    /// <summary>
    /// Captures a monitor or a window with GDI (BitBlt/StretchBlt from the screen device context, XP to 11), scaled to at most 1920 x 1080,
    /// the mouse pointer included, on its own thread, straight into a top-down DIB section that is handed to the call engine without a
    /// copy. 15 pictures a second to start with; if grabbing and encoding cannot keep up it slows down to as little as 5 and speeds up
    /// again when there is room. Everything runs off the UI thread.
    /// </summary>
    public sealed class ScreenShare
    {
        public delegate bool EnumProc(IntPtr h, IntPtr p);
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT pt; }
        [StructLayout(LayoutKind.Sequential)] private struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr p);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongA")] public static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO ci);
        [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out ICONINFO ii);
        [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dst, int dx, int dy, int dw, int dh, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
        [DllImport("gdi32.dll")] private static extern bool PatBlt(IntPtr dc, int x, int y, int w, int h, uint rop);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);

        private const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000, BLACKNESS = 0x00000042;

        private readonly CallEngine engine;
        private readonly ScreenSource source;
        private Thread thread;
        private volatile bool stop;
        public int Width, Height;
        public double Fps = 15;
        private readonly ShareQuality quality;
        public long Frames;
        /// <summary>Smoothed milliseconds a picture takes to grab from the screen and to hand to the call engine (for finding out what limits the frame rate).</summary>
        public double GrabMs, PushMs;
        /// <summary>True while the screen is grabbed through the graphics card rather than GDI.</summary>
        public bool UsesDxgi;
        /// <summary>Set when the shared window disappeared or the engine stopped: the owner should end the share.</summary>
        public event EventHandler Ended;
        public string Error = "";

        public ScreenShare(CallEngine engine, ScreenSource source) : this(engine, source, ShareQuality.Sharp) { }

        public ScreenShare(CallEngine engine, ScreenSource source, ShareQuality quality)
        {
            this.engine = engine;
            this.source = source;
            this.quality = quality;
            Fps = quality.Fps;
        }

        /// <summary>The picture size for a source: at most 1920 x 1080, multiples of 4, the source's aspect.</summary>
        public static void OutputSize(int sw, int sh, out int w, out int h)
        {
            double sc = Math.Min(1.0, Math.Min(1920.0 / sw, 1080.0 / sh));
            w = Math.Max(4, ((int)Math.Round(sw * sc)) & ~3); // the encoder works in blocks: multiples of 4 arrive unchanged
            h = Math.Max(4, ((int)Math.Round(sh * sc)) & ~3);
        }

        private Rectangle Current()
        {
            if (source.Window == IntPtr.Zero) return source.Bounds;
            RECT r;
            if (!GetWindowRect(source.Window, out r) || IsIconic(source.Window)) return Rectangle.Empty;
            return new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }

        /// <summary>Publishes the screen track (blocking, call it off the UI thread) and starts grabbing.</summary>
        public void Start()
        {
            Rectangle b = Current();
            if (b.IsEmpty) throw new InvalidOperationException("That window cannot be shared right now.");
            int w, h;
            OutputSize(b.Width, b.Height, out w, out h);
            Width = w; Height = h;
            engine.StartScreen(w, h, quality.Fps, quality.Bitrate);
            thread = new Thread(new ThreadStart(Loop));
            thread.IsBackground = true;
            thread.Name = "screen-share";
            thread.Start();
        }

        public void Stop()
        {
            stop = true;
            Thread t = thread;
            if (t != null && t != Thread.CurrentThread) t.Join(2000);
            thread = null;
        }

        private void Loop()
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screenDc);
            BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
            bi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bi.biWidth = Width; bi.biHeight = -Height; // negative: top-down, the orientation the call engine wants
            bi.biPlanes = 1; bi.biBitCount = 32; bi.biCompression = 0;
            IntPtr bits;
            IntPtr dib = CreateDIBSection(screenDc, ref bi, 0, out bits, IntPtr.Zero, 0);
            IntPtr old = SelectObject(mem, dib);
            SetStretchBltMode(mem, quality.Fast ? 3 : 4); // COLORONCOLOR is several times quicker than HALFTONE (an averaged downscale), which only the sharp text mode is worth it for
            SetBrushOrgEx(mem, 0, 0, IntPtr.Zero);
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            long next = 0;
            double ema = 0;
            IntPtr lastCursor = IntPtr.Zero;
            int lastW = -1, lastH = -1;
            // A whole monitor is grabbed through the graphics card (DXGI) when this system can, which is several times quicker than GDI; a window, or
            // anything DXGI refuses, uses GDI. The sharp text mode keeps GDI's averaged downscale when the monitor is bigger than the picture.
            DxgiGrabber dxgi = null;
            if (source.Window == IntPtr.Zero && (quality.Fast || (source.Bounds.Width <= Width && source.Bounds.Height <= Height)) && Environment.GetEnvironmentVariable("HEARTH_NO_DXGI") == null) dxgi = DxgiGrabber.TryCreate(source.Bounds);
            UsesDxgi = dxgi != null;
            // CAPTUREBLT also copies layered (translucent) windows but costs a good part of the time of every picture, so the fast qualities leave it out.
            uint rop = quality.Fast ? SRCCOPY : (SRCCOPY | CAPTUREBLT);
            int hotX = 0, hotY = 0;
            try
            {
                while (!stop && engine.ScreenOn)
                {
                    long t0 = clock.ElapsedMilliseconds;
                    Rectangle r = Current();
                    if (r.IsEmpty)
                    {
                        if (source.Window != IntPtr.Zero && !IsWindowAlive(source.Window)) { RaiseEnded(); return; }
                        Thread.Sleep(100);
                        continue;
                    }
                    long g0 = clock.ElapsedMilliseconds;
                    // The bars around a picture only need clearing when the shape of the source changes, not for every picture.
                    if (r.Width != lastW || r.Height != lastH) { PatBlt(mem, 0, 0, Width, Height, BLACKNESS); lastW = r.Width; lastH = r.Height; }
                    double sc = Math.Min((double)Width / r.Width, (double)Height / r.Height);
                    int dw = Math.Max(2, (int)(r.Width * sc)), dh = Math.Max(2, (int)(r.Height * sc));
                    int dx = (Width - dw) / 2, dy = (Height - dh) / 2;
                    if (dxgi != null)
                    {
                        int got = dxgi.Grab(bits, Width, Height, 100);
                        if (got == 0) continue; // nothing on the screen changed: no new picture to send
                        if (got < 0)
                        {
                            // the screen changed under it (resolution, a secure desktop): make it again, or carry on with GDI
                            dxgi.Dispose();
                            dxgi = DxgiGrabber.TryCreate(source.Bounds);
                            UsesDxgi = dxgi != null;
                            continue;
                        }
                    }
                    else
                    {
                        StretchBlt(mem, dx, dy, dw, dh, screenDc, r.X, r.Y, r.Width, r.Height, rop);
                    }
                    CURSORINFO ci = new CURSORINFO();
                    ci.cbSize = Marshal.SizeOf(typeof(CURSORINFO));
                    if (GetCursorInfo(ref ci) && (ci.flags & 1) != 0 && ci.hCursor != IntPtr.Zero)
                    {
                        if (ci.hCursor != lastCursor)
                        {
                            ICONINFO ii;
                            hotX = 0; hotY = 0;
                            if (GetIconInfo(ci.hCursor, out ii)) { hotX = ii.xHotspot; hotY = ii.yHotspot; if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask); if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor); }
                            lastCursor = ci.hCursor;
                        }
                        int cx = dx + (int)((ci.pt.X - r.X) * sc) - (int)(hotX * sc), cy = dy + (int)((ci.pt.Y - r.Y) * sc) - (int)(hotY * sc);
                        if (ci.pt.X >= r.X && ci.pt.X < r.Right && ci.pt.Y >= r.Y && ci.pt.Y < r.Bottom)
                            DrawIconEx(mem, cx, cy, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3); // DI_NORMAL
                    }
                    long g1 = clock.ElapsedMilliseconds;
                    GrabMs = GrabMs == 0 ? g1 - g0 : GrabMs * 0.8 + (g1 - g0) * 0.2;
                    try { engine.PushScreenFrame(bits, Width, Height, Width * 4); Frames++; PushMs = PushMs == 0 ? clock.ElapsedMilliseconds - g1 : PushMs * 0.8 + (clock.ElapsedMilliseconds - g1) * 0.2; }
                    catch (Exception ex) { Error = ex.Message; break; }
                    long took = clock.ElapsedMilliseconds - t0;
                    ema = ema == 0 ? took : ema * 0.8 + took * 0.2;
                    // adapt: if grabbing and sending take most of the interval, slow down; with plenty of room, speed up
                    // the rate follows what a picture costs, with a quarter of the time spare, up to what the chosen quality asks for
                    double target = Math.Max(5.0, Math.Min((double)quality.Fps, 1000.0 / (Math.Max(1.0, ema) * 1.25)));
                    Fps = Fps * 0.6 + target * 0.4;
                    next += (long)(1000.0 / Fps);
                    long wait = next - clock.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep((int)wait); else if (wait < -400) next = clock.ElapsedMilliseconds;
                }
            }
            finally
            {
                if (dxgi != null) dxgi.Dispose();
                SelectObject(mem, old);
                DeleteObject(dib);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        private static bool IsWindowAlive(IntPtr h) { return IsWindow(h); }

        private void RaiseEnded()
        {
            EventHandler e = Ended;
            if (e != null) { try { e(this, EventArgs.Empty); } catch (Exception) { } }
        }
    }
}
