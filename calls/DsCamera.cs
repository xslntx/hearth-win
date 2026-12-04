using System;
using System.Collections.Generic;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Hearth.App;

namespace Hearth.Calls
{
    /// <summary>
    /// Webcam capture through DirectShow (a capture graph ending in a sample grabber that hands over RGB24 frames).
    /// DirectShow exists on every Windows from 98 to 11 and sees UVC cameras that Video for Windows does not, so
    /// this is the camera path for the whole client, XP included; the colour conversion and the MJPEG decompression
    /// are done by Windows. Written against the COM interfaces directly (no wrapper library): only the handful
    /// of methods that are called are declared, in vtable order.
    /// </summary>
    public sealed class DsCamera
    {
        // ------------------------------------------------------------ COM

        private static readonly Guid CLSID_SystemDeviceEnum = new Guid("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
        private static readonly Guid CLSID_VideoInputDeviceCategory = new Guid("860BB310-5D01-11d0-B5B9-00A0C911CE86");
        private static readonly Guid CLSID_FilterGraph = new Guid("E436EBB3-524F-11CE-9F53-0020AF0BA770");
        private static readonly Guid CLSID_CaptureGraphBuilder2 = new Guid("BF87B6E1-8C27-11D0-B3F0-00AA003789E1");
        private static readonly Guid CLSID_SampleGrabber = new Guid("C1F400A0-3F08-11D3-9F0B-006008039E37");
        private static readonly Guid CLSID_NullRenderer = new Guid("C1F400A4-3F08-11D3-9F0B-006008039E37");
        private static readonly Guid MEDIATYPE_Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid MEDIASUBTYPE_RGB32 = new Guid("E436EB7E-524F-11CE-9F53-0020AF0BA770");
        private static readonly Guid PIN_CATEGORY_CAPTURE = new Guid("FB6C4281-0353-11D1-905F-0000C0CC16BA");
        private static readonly Guid FORMAT_VideoInfo = new Guid("05589F80-C356-11CE-BF01-00AA0055595A");
        private static readonly Guid FORMAT_VideoInfo2 = new Guid("F72A76A0-EB0A-11D0-ACE4-0000C0CC16BA");
        private static readonly Guid IID_IBaseFilter = new Guid("56a86895-0ad4-11ce-b03a-0020af0ba770");

        [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDevEnum
        {
            [PreserveSig] int CreateClassEnumerator(ref Guid category, out IEnumMoniker enumMoniker, int flags);
        }

        [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyBag
        {
            [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string name, out object value, IntPtr errorLog);
        }

        [ComImport, Guid("56a86895-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IBaseFilter
        {
            [PreserveSig] int GetClassID(out Guid id);
            [PreserveSig] int Stop();
            [PreserveSig] int Pause();
            [PreserveSig] int Run(long start);
            [PreserveSig] int GetState(int ms, out int state);
            [PreserveSig] int SetSyncSource(IntPtr clock);
            [PreserveSig] int GetSyncSource(out IntPtr clock);
            [PreserveSig] int EnumPins(out IEnumPins pins);
        }

        [ComImport, Guid("56a86892-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEnumPins
        {
            [PreserveSig] int Next(int count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0), Out] IPin[] pins, IntPtr fetched);
        }

        [ComImport, Guid("56a86891-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPin
        {
            [PreserveSig] int Connect(IPin receive, IntPtr mediaType);
            [PreserveSig] int ReceiveConnection(IPin connector, IntPtr mediaType);
            [PreserveSig] int Disconnect();
            [PreserveSig] int ConnectedTo(out IPin pin);
            [PreserveSig] int ConnectionMediaType(IntPtr mediaType);
            [PreserveSig] int QueryPinInfo(IntPtr info);
            [PreserveSig] int QueryDirection(out int dir);
            [PreserveSig] int QueryId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int QueryAccept(IntPtr mediaType);
            [PreserveSig] int EnumMediaTypes(out IEnumMediaTypes types);
        }

        [ComImport, Guid("89c31040-846b-11ce-97d3-00aa0055595a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEnumMediaTypes
        {
            [PreserveSig] int Next(int count, out IntPtr mediaType, IntPtr fetched);
        }

        [ComImport, Guid("56a8689f-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFilterGraph
        {
            [PreserveSig] int AddFilter(IBaseFilter filter, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int RemoveFilter(IBaseFilter filter);
            [PreserveSig] int EnumFilters(IntPtr e);
            [PreserveSig] int FindFilterByName([MarshalAs(UnmanagedType.LPWStr)] string name, out IBaseFilter filter);
            [PreserveSig] int ConnectDirect(IPin a, IPin b, IntPtr mt);
            [PreserveSig] int Reconnect(IPin pin);
            [PreserveSig] int Disconnect(IPin pin);
            [PreserveSig] int SetDefaultSyncSource();
        }

        [ComImport, Guid("56a868a9-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphBuilder
        {
            [PreserveSig] int AddFilter(IBaseFilter filter, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int RemoveFilter(IBaseFilter filter);
            [PreserveSig] int EnumFilters(IntPtr e);
            [PreserveSig] int FindFilterByName([MarshalAs(UnmanagedType.LPWStr)] string name, out IBaseFilter filter);
            [PreserveSig] int ConnectDirect(IPin a, IPin b, IntPtr mt);
            [PreserveSig] int Reconnect(IPin pin);
            [PreserveSig] int Disconnect(IPin pin);
            [PreserveSig] int SetDefaultSyncSource();
            [PreserveSig] int Connect(IPin output, IPin input);
        }

        [ComImport, Guid("93E5A4E0-2D50-11d2-ABFA-00A0C9C6E38D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICaptureGraphBuilder2
        {
            [PreserveSig] int SetFiltergraph(IFilterGraph graph);
            [PreserveSig] int GetFiltergraph(out IFilterGraph graph);
            [PreserveSig] int SetOutputFileName(ref Guid type, [MarshalAs(UnmanagedType.LPWStr)] string file, out IBaseFilter mux, out object sink);
            [PreserveSig] int FindInterface(ref Guid category, ref Guid type, IBaseFilter filter, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
            [PreserveSig] int RenderStream(ref Guid category, ref Guid type, [MarshalAs(UnmanagedType.IUnknown)] object source, IBaseFilter compressor, IBaseFilter renderer);
        }

        [ComImport, Guid("56a868b1-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IMediaControl
        {
            [PreserveSig] int Run();
            [PreserveSig] int Pause();
            [PreserveSig] int Stop();
        }

        [StructLayout(LayoutKind.Sequential)]
        private class AmMediaType
        {
            public Guid majorType;
            public Guid subType;
            [MarshalAs(UnmanagedType.Bool)] public bool fixedSizeSamples;
            [MarshalAs(UnmanagedType.Bool)] public bool temporalCompression;
            public int sampleSize;
            public Guid formatType;
            public IntPtr unk;
            public int formatSize;
            public IntPtr format;
        }

        [ComImport, Guid("C6E13370-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAMCameraControl
        {
            [PreserveSig] int GetRange(int property, out int min, out int max, out int step, out int def, out int flags);
            [PreserveSig] int Set(int property, int value, int flags);
            [PreserveSig] int Get(int property, out int value, out int flags);
        }

        /// <summary>Reads (and logs) the camera's exposure: UVC exposure is 2^value seconds, so a value of -3 is 1/8 s, which caps the camera at 8 pictures a second whatever mode it was asked for.</summary>
        private void LogExposure(IBaseFilter cam)
        {
            try
            {
                IAMCameraControl cc = cam as IAMCameraControl;
                if (cc == null) { Paths.Log("camera: no exposure control"); return; }
                int min, max, step, def, flags, value, vflags;
                if (cc.GetRange(4, out min, out max, out step, out def, out flags) != 0) { Paths.Log("camera: exposure not adjustable"); return; }
                cc.Get(4, out value, out vflags);
                Paths.Log("camera: exposure " + value + " (" + (value <= 0 ? "1/" + Math.Round(Math.Pow(2, -value)) + " s" : Math.Pow(2, value) + " s") + ", " + ((vflags & 1) != 0 ? "automatic" : "manual") + "), range " + min + " to " + max + ", default " + def + ", capabilities " + flags);
                if (Environment.GetEnvironmentVariable("HEARTH_CAM_EXPOSURE") != null)
                {
                    int want = int.Parse(Environment.GetEnvironmentVariable("HEARTH_CAM_EXPOSURE"));
                    int hr = cc.Set(4, want, 2);
                    Paths.Log("camera: exposure set to " + want + " manual: 0x" + hr.ToString("x"));
                }
            }
            catch (Exception ex) { Paths.Log("camera: exposure not readable: " + ex.Message); }
        }

        [ComImport, Guid("56a86899-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMediaFilter
        {
            [PreserveSig] int GetClassID(out Guid id);
            [PreserveSig] int Stop();
            [PreserveSig] int Pause();
            [PreserveSig] int Run(long start);
            [PreserveSig] int GetState(int ms, out int state);
            [PreserveSig] int SetSyncSource(IntPtr clock);
            [PreserveSig] int GetSyncSource(out IntPtr clock);
        }

        [ComImport, Guid("C6E13340-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAMStreamConfig
        {
            [PreserveSig] int SetFormat(IntPtr mediaType);
            [PreserveSig] int GetFormat(out IntPtr mediaType);
            [PreserveSig] int GetNumberOfCapabilities(out int count, out int size);
            [PreserveSig] int GetStreamCaps(int index, out IntPtr mediaType, IntPtr caps);
        }

        /// <summary>
        /// Asks the camera for its fastest mode before the graph is connected. Without this Windows hands over whatever default mode the driver lists
        /// first, which on many cameras is a 720p mode at 10 fps although the camera does 1080p at 30. Frame rate matters more than size here (the
        /// picture is sent as a small JPEG), so the mode with the highest rate wins (capped at 30), and among equal rates the size closest to 640x360.
        /// </summary>
        private void ChooseFastestMode(IPin pin)
        {
            IntPtr caps = IntPtr.Zero, best = IntPtr.Zero;
            string prefer = Environment.GetEnvironmentVariable("HEARTH_CAM_MODE"); // test aid: "WxH" or "WxH:FOURCC" to force one mode
            try
            {
                IAMStreamConfig cfg = pin as IAMStreamConfig;
                if (cfg == null) return;
                int count, size;
                if (cfg.GetNumberOfCapabilities(out count, out size) != 0 || size < 128 || count <= 0) return;
                caps = Marshal.AllocHGlobal(size);
                double bestScore = -1; string bestText = ""; long bestMinInterval = 0;
                for (int i = 0; i < count; i++)
                {
                    IntPtr pmt;
                    if (cfg.GetStreamCaps(i, out pmt, caps) != 0 || pmt == IntPtr.Zero) continue;
                    bool keep = false;
                    AmMediaType t = (AmMediaType)Marshal.PtrToStructure(pmt, typeof(AmMediaType));
                    bool vi2 = t.formatType == FORMAT_VideoInfo2;
                    if ((t.formatType == FORMAT_VideoInfo && t.formatSize >= 88 || vi2 && t.formatSize >= 112) && t.format != IntPtr.Zero)
                    {
                        int bo = vi2 ? 72 : 48; // where the BITMAPINFOHEADER starts in VIDEOINFOHEADER2 / VIDEOINFOHEADER (AvgTimePerFrame is at 40 in both)
                        int w = Marshal.ReadInt32(t.format, bo + 4), h = Math.Abs(Marshal.ReadInt32(t.format, bo + 8));
                        long minInterval = Marshal.ReadInt64(caps, 104); // VIDEO_STREAM_CONFIG_CAPS.MinFrameInterval: the fastest this size goes (100 ns units)
                        double fps = minInterval > 0 ? 1e7 / minInterval : 0;
                        if (fps > 0 && w >= 320 && h >= 180)
                        {
                            double score = CamQuality.Score(w, h, fps, quality);
                            string fcc = Encoding.ASCII.GetString(BitConverter.GetBytes(t.subType.ToByteArray()[0] | (t.subType.ToByteArray()[1] << 8) | (t.subType.ToByteArray()[2] << 16) | (t.subType.ToByteArray()[3] << 24)));
                            if (!string.IsNullOrEmpty(prefer) && prefer == (w + "x" + h) || prefer == (w + "x" + h + ":" + fcc)) score = 1e12;
                            if (Environment.GetEnvironmentVariable("HEARTH_CAM_VI2") == "1" && vi2) score += 1;
                            if (Environment.GetEnvironmentVariable("HEARTH_CAM_VI2") == "0" && !vi2) score += 1;
                            if (score > bestScore)
                            {
                                if (best != IntPtr.Zero) { FreeType(best); }
                                best = pmt; keep = true; bestScore = score; bestMinInterval = minInterval;
                                string fourcc = Encoding.ASCII.GetString(BitConverter.GetBytes(t.subType.ToByteArray()[0] | (t.subType.ToByteArray()[1] << 8) | (t.subType.ToByteArray()[2] << 16) | (t.subType.ToByteArray()[3] << 24)));
                                bestText = w + "x" + h + " " + fourcc + " at up to " + fps.ToString("0.#") + " pictures a second";
                            }
                        }
                    }
                    if (!keep) FreeType(pmt);
                }
                if (best == IntPtr.Zero) return;
                AmMediaType bt = (AmMediaType)Marshal.PtrToStructure(best, typeof(AmMediaType));
                Marshal.WriteInt64(bt.format, 40, Math.Max(bestMinInterval, CamQuality.MaxFrameInterval(quality))); // AvgTimePerFrame: the camera's fastest, but no faster than the chosen quality asks for
                int hr = cfg.SetFormat(best);
                Paths.Log("camera: " + (hr == 0 ? "asked for " : "could not ask for (0x" + hr.ToString("x") + ") ") + bestText);
            }
            catch (Exception ex) { Paths.Log("camera: could not choose a mode: " + ex.Message); }
            finally
            {
                if (best != IntPtr.Zero) FreeType(best);
                if (caps != IntPtr.Zero) Marshal.FreeHGlobal(caps);
            }
        }

        private static void FreeType(IntPtr pmt)
        {
            try
            {
                AmMediaType t = (AmMediaType)Marshal.PtrToStructure(pmt, typeof(AmMediaType));
                if (t.format != IntPtr.Zero) Marshal.FreeCoTaskMem(t.format);
                Marshal.FreeCoTaskMem(pmt);
            }
            catch (Exception) { }
        }

        [ComImport, Guid("6B652FFF-11FE-4fce-92AD-0266B5D7C78F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISampleGrabber
        {
            [PreserveSig] int SetOneShot([MarshalAs(UnmanagedType.Bool)] bool oneShot);
            [PreserveSig] int SetMediaType([MarshalAs(UnmanagedType.LPStruct)] AmMediaType type);
            [PreserveSig] int GetConnectedMediaType([Out, MarshalAs(UnmanagedType.LPStruct)] AmMediaType type);
            [PreserveSig] int SetBufferSamples([MarshalAs(UnmanagedType.Bool)] bool buffer);
            [PreserveSig] int GetCurrentBuffer(ref int size, IntPtr buffer);
            [PreserveSig] int GetCurrentSample(IntPtr sample);
            [PreserveSig] int SetCallback(ISampleGrabberCB callback, int whichMethodToCallback);
        }

        [ComImport, Guid("0579154A-2B53-4994-B0D0-E773148EFF85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISampleGrabberCB
        {
            [PreserveSig] int SampleCB(double sampleTime, IntPtr sample);
            [PreserveSig] int BufferCB(double sampleTime, IntPtr buffer, int bufferLen);
        }

        [DllImport("ole32.dll")]
        private static extern int CreateBindCtx(int reserved, out IBindCtx ctx);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        // ------------------------------------------------------------ enumeration

        // KSCATEGORY_VIDEO_CAMERA: cameras that only register with the Windows 10 camera stack (no DirectShow video-input entry)
        private static readonly Guid KSCATEGORY_VIDEO_CAMERA = new Guid("E5323777-F976-4f5b-9B55-B94699C46E44");

        private static List<IMoniker> Monikers()
        {
            List<IMoniker> list = new List<IMoniker>();
            Type t = Type.GetTypeFromCLSID(CLSID_SystemDeviceEnum);
            ICreateDevEnum de = (ICreateDevEnum)Activator.CreateInstance(t);
            Guid[] cats = new Guid[] { CLSID_VideoInputDeviceCategory, KSCATEGORY_VIDEO_CAMERA };
            List<string> seen = new List<string>();
            foreach (Guid c in cats)
            {
                Guid cat = c;
                IEnumMoniker em;
                if (de.CreateClassEnumerator(ref cat, out em, 0) != 0 || em == null) continue;
                IMoniker[] one = new IMoniker[1];
                while (em.Next(1, one, IntPtr.Zero) == 0)
                {
                    string n = FriendlyName(one[0]);
                    if (seen.Contains(n)) continue;
                    seen.Add(n);
                    list.Add(one[0]);
                }
            }
            return list;
        }

        private static string FriendlyName(IMoniker m)
        {
            IBindCtx ctx;
            CreateBindCtx(0, out ctx);
            Guid bagId = typeof(IPropertyBag).GUID;
            object bag;
            m.BindToStorage(ctx, null, ref bagId, out bag);
            object v;
            if (bag != null && ((IPropertyBag)bag).Read("FriendlyName", out v, IntPtr.Zero) == 0) return (string)v;
            return "Camera";
        }

        public static List<string> DevicesOrThrow()
        {
            List<string> names = new List<string>();
            foreach (IMoniker m in Monikers()) names.Add(FriendlyName(m));
            return names;
        }

        public static List<string> Devices()
        {
            List<string> names = new List<string>();
            try { foreach (IMoniker m in Monikers()) names.Add(FriendlyName(m)); }
            catch (Exception ex) { Paths.Log("DirectShow camera list failed: " + ex.Message); }
            return names;
        }

        // ------------------------------------------------------------ capture

        private object graph;
        private IMediaControl control;
        private Grabber grabber;
        public string Name = "";
        public string Error = "";
        public bool Connected;
        /// <summary>Which mode to ask for (CamQuality). Auto keeps the old "fastest near 640x360" behaviour.</summary>
        private int quality = CamQuality.Auto;
        /// <summary>Diagnostics: ask the grabber for the camera's raw MJPG (no decoding in the graph) and only count frames.</summary>
        public static bool RawMjpegProbe = Environment.GetEnvironmentVariable("HEARTH_DS_MJPG") == "1";
        public long Callbacks, CallbackTicks, RawBytes;
        /// <summary>What the camera itself stamped on its pictures: how many, over how many seconds of ITS clock (so the real capture rate, whatever we did with them).</summary>
        public string StatsText() { lock (this) { double span = lastSample - firstSample; return Callbacks + " pictures from the camera over " + span.ToString("0.0") + " s of its own clock = " + (span > 0 ? ((Callbacks - 1) / span).ToString("0.0") : "0") + " a second; " + RawBytes + " raw bytes"; } }
        private double firstSample = -1, lastSample;
        /// <summary>Frame rate by the sample timestamps the camera graph stamps on frames (source rate, not our processing rate).</summary>
        public double StreamFps { get { lock (this) { return Callbacks > 1 && lastSample > firstSample ? (Callbacks - 1) / (lastSample - firstSample) : 0; } } }
        public double CallbackMsAverage { get { lock (this) { return Callbacks == 0 ? 0 : CallbackTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Callbacks; } } }
        public int GrabbedWidth { get { return grabber != null ? grabber.Width : 0; } }
        public int GrabbedHeight { get { return grabber != null ? grabber.Height : 0; } }
        public event CameraFrameHandler Frame;

        private sealed class Grabber : ISampleGrabberCB
        {
            public DsCamera Owner;
            public int Width, Height;
            private byte[] reuse;

            private static unsafe void FillAlpha(byte[] b)
            {
                // RGB32 leaves alpha undefined: make the picture opaque (32 bits at a time)
                fixed (byte* p = b)
                {
                    uint* q = (uint*)p;
                    int n = b.Length / 4;
                    for (int i = 0; i < n; i++) q[i] |= 0xFF000000u;
                }
            }
            public int SampleCB(double t, IntPtr sample) { return 0; }
            public int BufferCB(double t, IntPtr buffer, int len)
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                lock (Owner) { Owner.Callbacks++; if (Owner.firstSample < 0) Owner.firstSample = t; Owner.lastSample = t; }
                try
                {
                    CameraFrameHandler f = Owner.Frame;
                    if (RawMjpegProbe) { Owner.RawBytes += len; return 0; }
                    if (f == null || Width <= 0) return 0;
                    int stride = Width * 4;
                    if (len < stride * Height) return 0;
                    // one buffer reused for every frame (the handler consumes it before returning), no allocation per picture
                    if (reuse == null || reuse.Length != stride * Height) reuse = new byte[stride * Height];
                    byte[] dst = reuse;
                    for (int y = 0; y < Height; y++) // DIBs are bottom-up
                        Marshal.Copy((IntPtr)((long)buffer + (long)(Height - 1 - y) * stride), dst, y * stride, stride);
                    FillAlpha(dst);
                    f(dst, Width, Height);
                }
                catch (Exception) { }
                lock (Owner) { Owner.CallbackTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0; }
                return 0;
            }
        }

        public bool Start(int index)
        {
            return Start(index, CamQuality.Auto);
        }

        /// <summary>Opens camera number index, asking for the mode the chosen quality wants.</summary>
        public bool Start(int index, int camQuality)
        {
            quality = CamQuality.Clamp(camQuality);
            try
            {
                List<IMoniker> mons = Monikers();
                if (index >= mons.Count) { Error = "No camera was found."; return false; }
                Name = FriendlyName(mons[index]);
                IBindCtx ctx;
                CreateBindCtx(0, out ctx);
                Guid bf = IID_IBaseFilter;
                object src;
                mons[index].BindToObject(ctx, null, ref bf, out src);
                IBaseFilter camFilter = (IBaseFilter)src;

                LogExposure(camFilter);
                IGraphBuilder fg = (IGraphBuilder)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_FilterGraph));
                graph = fg;
                if (fg.AddFilter(camFilter, "camera") != 0) { Error = "The camera \"" + Name + "\" could not be added to the capture graph."; return false; }

                object sgObj = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_SampleGrabber));
                ISampleGrabber sg = (ISampleGrabber)sgObj;
                AmMediaType mt = new AmMediaType();
                mt.majorType = MEDIATYPE_Video;
                mt.subType = RawMjpegProbe ? new Guid("47504A4D-0000-0010-8000-00AA00389B71") : MEDIASUBTYPE_RGB32; // 4 bytes per pixel: the rows can be flipped with block copies, no per-pixel work
                mt.formatType = FORMAT_VideoInfo;
                sg.SetMediaType(mt);
                fg.AddFilter((IBaseFilter)sgObj, "grabber");
                object nr = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_NullRenderer));
                fg.AddFilter((IBaseFilter)nr, "null");

                IPin camOut = FindPin(camFilter, 1, true);   // the camera's capture output (not the still or preview pins when there is a choice)
                IPin sgIn = FindPin((IBaseFilter)sgObj, 0, false);
                IPin sgOut = FindPin((IBaseFilter)sgObj, 1, false);
                IPin nrIn = FindPin((IBaseFilter)nr, 0, false);
                if (camOut == null) { Error = "The camera \"" + Name + "\" has no video output pin."; return false; }
                ChooseFastestMode(camOut);
                int hr = fg.Connect(camOut, sgIn);
                if (hr < 0)
                {
                    Error = "The camera \"" + Name + "\" could not be connected to the grabber (error 0x" + hr.ToString("x") + "); another program may be using it, or it offers only formats Windows cannot convert.";
                    return false;
                }
                fg.Connect(sgOut, nrIn);
                AmMediaType got = new AmMediaType();
                sg.GetConnectedMediaType(got);
                grabber = new Grabber();
                grabber.Owner = this;
                if (got.format != IntPtr.Zero && got.formatSize >= 88)
                {
                    // VIDEOINFOHEADER: rcSource, rcTarget (32 bytes), bit rate, error rate, time per frame (16), then the BITMAPINFOHEADER
                    BITMAPINFOHEADER bi = (BITMAPINFOHEADER)Marshal.PtrToStructure((IntPtr)((long)got.format + 48), typeof(BITMAPINFOHEADER));
                    grabber.Width = bi.biWidth;
                    grabber.Height = Math.Abs(bi.biHeight);
                }
                sg.SetBufferSamples(false);
                sg.SetCallback(grabber, 1);
                control = (IMediaControl)fg;
                Connected = true;
                hr = control.Run();
                if (hr < 0) { Error = "The camera \"" + Name + "\" would not start (error 0x" + hr.ToString("x") + ")."; return false; }
                return true;
            }
            catch (Exception ex)
            {
                Error = "The camera could not be started: " + ex.Message;
                Paths.Log("DirectShow camera: " + ex);
                return false;
            }
        }

        private static IPin FindPin(IBaseFilter f, int wantDir, bool preferCapture)
        {
            IEnumPins ep;
            if (f.EnumPins(out ep) != 0 || ep == null) return null;
            IPin[] one = new IPin[1];
            IPin first = null;
            while (ep.Next(1, one, IntPtr.Zero) == 0)
            {
                int dir;
                one[0].QueryDirection(out dir);
                if (dir == wantDir && first == null) first = one[0];
                if (dir == wantDir && preferCapture)
                {
                    string id;
                    one[0].QueryId(out id);
                    if (id != null && id.IndexOf("Capture", StringComparison.OrdinalIgnoreCase) >= 0) return one[0];
                }
                one[0] = null;
            }
            return first;
        }

        /// <summary>Text description of a device's output pins and the formats they offer (for --camera-test).</summary>
        public static string Describe(int index)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            List<IMoniker> mons = Monikers();
            if (index >= mons.Count) return "no such device";
            IBindCtx ctx;
            CreateBindCtx(0, out ctx);
            Guid bf = IID_IBaseFilter;
            object src;
            mons[index].BindToObject(ctx, null, ref bf, out src);
            IBaseFilter f = (IBaseFilter)src;
            IEnumPins ep;
            f.EnumPins(out ep);
            IPin[] one = new IPin[1];
            while (ep.Next(1, one, IntPtr.Zero) == 0)
            {
                int dir; string id;
                one[0].QueryDirection(out dir);
                one[0].QueryId(out id);
                sb.AppendLine("  pin \"" + id + "\" " + (dir == 1 ? "output" : "input"));
                IEnumMediaTypes em;
                if (one[0].EnumMediaTypes(out em) != 0 || em == null) continue;
                IntPtr pmt;
                int n = 0;
                while (em.Next(1, out pmt, IntPtr.Zero) == 0 && n++ < 60)
                {
                    AmMediaType t = (AmMediaType)Marshal.PtrToStructure(pmt, typeof(AmMediaType));
                    string fourcc = Encoding.ASCII.GetString(BitConverter.GetBytes(t.subType.ToByteArray()[0] | (t.subType.ToByteArray()[1] << 8) | (t.subType.ToByteArray()[2] << 16) | (t.subType.ToByteArray()[3] << 24)));
                    string extra = "";
                    if (t.format != IntPtr.Zero && (t.formatSize >= 88 && t.formatType == FORMAT_VideoInfo || t.formatSize >= 112 && t.formatType == FORMAT_VideoInfo2))
                    {
                        BITMAPINFOHEADER bi = (BITMAPINFOHEADER)Marshal.PtrToStructure((IntPtr)((long)t.format + (t.formatType == FORMAT_VideoInfo2 ? 72 : 48)), typeof(BITMAPINFOHEADER));
                        long avg = Marshal.ReadInt64(t.format, 40);
                        extra = bi.biWidth + "x" + Math.Abs(bi.biHeight) + (avg > 0 ? " @ " + (10000000.0 / avg).ToString("0.#") + " fps" : "");
                    }
                    sb.AppendLine("      " + fourcc + " " + extra);
                }
            }
            return sb.ToString();
        }

        public void Stop()
        {
            try { if (control != null) control.Stop(); } catch (Exception) { }
            control = null;
            grabber = null;
            if (graph != null)
            {
                try { Marshal.ReleaseComObject(graph); } catch (Exception) { }
                graph = null;
            }
        }
    }
}
