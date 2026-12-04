using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Hearth.Calls
{
    /// <summary>
    /// Grabs a monitor with the Windows desktop duplication interface (DXGI, Windows 8 and later), which hands over the finished picture from the
    /// graphics card in a few milliseconds where GDI takes thirty or more for a 1080p picture. That is what lets a game be shared at 30 and 60
    /// pictures a second. The interfaces are called by hand (their method tables) because the build is plain C# 2.0 with no wrappers. Anything
    /// unexpected (an older Windows, a remote session, a monitor on another graphics card, a rotated screen) makes <see cref="TryCreate"/> return
    /// null and the caller keeps using GDI.
    /// </summary>
    public sealed unsafe class DxgiGrabber : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int QueryInterfaceFn(IntPtr self, ref Guid iid, out IntPtr obj);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetAdapterFn(IntPtr self, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumOutputsFn(IntPtr self, uint index, out IntPtr output);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDescFn(IntPtr self, byte* desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DuplicateOutputFn(IntPtr self, IntPtr device, out IntPtr duplication);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTexture2DFn(IntPtr self, byte* desc, IntPtr initial, out IntPtr texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AcquireNextFrameFn(IntPtr self, uint timeoutMs, byte* info, out IntPtr resource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ReleaseFrameFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CopyResourceFn(IntPtr self, IntPtr dst, IntPtr src);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int MapFn(IntPtr self, IntPtr resource, uint subresource, uint mapType, uint flags, byte* mapped);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void UnmapFn(IntPtr self, IntPtr resource, uint subresource);

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels, uint levels, uint sdk, out IntPtr device, out int level, out IntPtr context);

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void MoveMemory(IntPtr dest, IntPtr src, UIntPtr length);

        private static Guid IidDxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        private static Guid IidOutput1 = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
        private static Guid IidTexture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        private const int WaitTimeout = unchecked((int)0x887A0027);

        private IntPtr device, context, duplication, staging;
        private int srcW, srcH;

        /// <summary>The method at a place in an interface's table of methods.</summary>
        private static T Method<T>(IntPtr obj, int index) where T : class
        {
            IntPtr table = Marshal.ReadIntPtr(obj);
            IntPtr fn = Marshal.ReadIntPtr(table, index * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
        }

        private static void Release(IntPtr obj)
        {
            if (obj == IntPtr.Zero) return;
            try { Method<ReleaseFn>(obj, 2)(obj); } catch (Exception) { }
        }

        /// <summary>A grabber for the monitor with these desktop coordinates, or null when this system cannot do it.</summary>
        public static DxgiGrabber TryCreate(Rectangle monitor)
        {
            if (Environment.OSVersion.Version.Major < 6 || (Environment.OSVersion.Version.Major == 6 && Environment.OSVersion.Version.Minor < 2)) return null;
            if (SystemInformation.TerminalServerSession) return null;
            DxgiGrabber g = new DxgiGrabber();
            try
            {
                if (g.Init(monitor)) return g;
            }
            catch (Exception) { }
            g.Dispose();
            return null;
        }

        private bool Init(Rectangle monitor)
        {
            int level;
            if (D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out device, out level, out context) < 0 || device == IntPtr.Zero) return false;
            IntPtr dxgiDevice, adapter;
            if (Method<QueryInterfaceFn>(device, 0)(device, ref IidDxgiDevice, out dxgiDevice) < 0) return false;
            int hr = Method<GetAdapterFn>(dxgiDevice, 7)(dxgiDevice, out adapter);
            Release(dxgiDevice);
            if (hr < 0) return false;
            IntPtr found = IntPtr.Zero;
            try
            {
                for (uint i = 0; ; i++)
                {
                    IntPtr output;
                    if (Method<EnumOutputsFn>(adapter, 7)(adapter, i, out output) < 0) break;
                    byte* desc = stackalloc byte[96];
                    int d = Method<GetDescFn>(output, 7)(output, desc);
                    if (d >= 0)
                    {
                        int* rc = (int*)(desc + 64); // DesktopCoordinates: left, top, right, bottom
                        if (rc[0] == monitor.Left && rc[1] == monitor.Top && rc[2] == monitor.Right && rc[3] == monitor.Bottom) { found = output; break; }
                    }
                    Release(output);
                }
            }
            finally { Release(adapter); }
            if (found == IntPtr.Zero) return false;
            IntPtr output1;
            hr = Method<QueryInterfaceFn>(found, 0)(found, ref IidOutput1, out output1);
            Release(found);
            if (hr < 0) return false;
            hr = Method<DuplicateOutputFn>(output1, 22)(output1, device, out duplication);
            Release(output1);
            if (hr < 0 || duplication == IntPtr.Zero) return false;
            byte* dd = stackalloc byte[64];
            Method<GetDescFn>(duplication, 7)(duplication, dd);
            srcW = *(int*)dd; srcH = *(int*)(dd + 4);
            int rotation = *(int*)(dd + 28);
            if (srcW <= 0 || srcH <= 0 || rotation > 1) return false;
            // a staging texture the program may read: width, height, 1 level, 1 slice, BGRA, no multisampling, STAGING, no bind, CPU read
            byte* td = stackalloc byte[44];
            for (int i = 0; i < 44; i++) td[i] = 0;
            *(uint*)(td + 0) = (uint)srcW; *(uint*)(td + 4) = (uint)srcH; *(uint*)(td + 8) = 1; *(uint*)(td + 12) = 1;
            *(uint*)(td + 16) = 87; *(uint*)(td + 20) = 1; *(uint*)(td + 24) = 0; *(uint*)(td + 28) = 3; *(uint*)(td + 32) = 0; *(uint*)(td + 36) = 0x20000; *(uint*)(td + 40) = 0;
            hr = Method<CreateTexture2DFn>(device, 5)(device, td, IntPtr.Zero, out staging);
            return hr >= 0 && staging != IntPtr.Zero;
        }

        public int SourceWidth { get { return srcW; } }
        public int SourceHeight { get { return srcH; } }

        /// <summary>
        /// Waits up to timeoutMs for a new picture of the screen and writes it into the buffer (top-down BGRA, dstW x dstH, scaled to fit with
        /// nearest-neighbour sampling when the monitor is bigger). Returns 1 for a new picture, 0 for none yet, -1 when the interface must be made again.
        /// </summary>
        public int Grab(IntPtr dst, int dstW, int dstH, uint timeoutMs)
        {
            byte* info = stackalloc byte[64];
            IntPtr resource;
            int hr = Method<AcquireNextFrameFn>(duplication, 8)(duplication, timeoutMs, info, out resource);
            if (hr == WaitTimeout) return 0;
            if (hr < 0) return -1;
            try
            {
                IntPtr tex;
                if (Method<QueryInterfaceFn>(resource, 0)(resource, ref IidTexture2D, out tex) < 0) return -1;
                Method<CopyResourceFn>(context, 47)(context, staging, tex);
                Release(tex);
            }
            finally
            {
                Release(resource);
                Method<ReleaseFrameFn>(duplication, 14)(duplication);
            }
            byte* mapped = stackalloc byte[16];
            if (Method<MapFn>(context, 14)(context, staging, 0, 1, 0, mapped) < 0) return -1;
            try
            {
                IntPtr data = *(IntPtr*)mapped;
                int pitch = *(int*)(mapped + IntPtr.Size);
                if (srcW == dstW && srcH == dstH)
                {
                    for (int y = 0; y < dstH; y++) MoveMemory((IntPtr)((byte*)dst + (long)y * dstW * 4), (IntPtr)((byte*)data + (long)y * pitch), (UIntPtr)(uint)(dstW * 4));
                }
                else
                {
                    double sc = Math.Min((double)dstW / srcW, (double)dstH / srcH);
                    int dw = Math.Max(2, (int)(srcW * sc)), dh = Math.Max(2, (int)(srcH * sc));
                    int dx = (dstW - dw) / 2, dy = (dstH - dh) / 2;
                    int* xs = stackalloc int[dw];
                    for (int x = 0; x < dw; x++) xs[x] = Math.Min(srcW - 1, (int)((x + 0.5) * srcW / dw));
                    for (int y = 0; y < dh; y++)
                    {
                        int sy = Math.Min(srcH - 1, (int)((y + 0.5) * srcH / dh));
                        int* s = (int*)((byte*)data + (long)sy * pitch);
                        int* d = (int*)((byte*)dst + ((long)(dy + y) * dstW + dx) * 4);
                        for (int x = 0; x < dw; x++) d[x] = s[xs[x]];
                    }
                }
            }
            finally { Method<UnmapFn>(context, 15)(context, staging, 0); }
            return 1;
        }

        public void Dispose()
        {
            Release(staging); staging = IntPtr.Zero;
            Release(duplication); duplication = IntPtr.Zero;
            Release(context); context = IntPtr.Zero;
            Release(device); device = IntPtr.Zero;
        }
    }
}
