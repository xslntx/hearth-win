using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Hearth.App;

namespace Hearth.Calls
{
    public delegate void FfiEventHandler(int kind, byte[] payload);

    /// <summary>
    /// The C interface of LiveKit's native SDK (livekit_ffi.dll, built from livekit/rust-sdks, which
    /// contains libwebrtc). Four exported functions: initialize with an event callback, send a protobuf
    /// request and get a protobuf response, drop a handle, dispose. Everything else is protobuf, see
    /// Pb.cs and CallEngine.cs. The library is optional: the rest of the client never touches it, and
    /// <see cref="CallSupport"/> says whether it can be used here.
    /// </summary>
    public static class LiveKitLib
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void FfiCallbackFn(IntPtr data, UIntPtr len);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string path);

        [DllImport("livekit_ffi.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void livekit_ffi_initialize(FfiCallbackFn cb, [MarshalAs(UnmanagedType.I1)] bool captureLogs,
            [MarshalAs(UnmanagedType.LPStr)] string sdk, [MarshalAs(UnmanagedType.LPStr)] string sdkVersion);

        [DllImport("livekit_ffi.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong livekit_ffi_request(IntPtr data, UIntPtr len, out IntPtr resPtr, out UIntPtr resLen);

        [DllImport("livekit_ffi.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool livekit_ffi_drop_handle(ulong handle);

        [DllImport("livekit_ffi.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void livekit_ffi_dispose();

        // FfiEvent field numbers (livekit-ffi/protocol/ffi.proto)
        public const int EvRoom = 1;
        public const int EvVideoStream = 3;
        public const int EvAudioStream = 4;
        public const int EvConnect = 5;
        public const int EvDisconnect = 7;
        public const int EvPublishTrack = 9;
        public const int EvUnpublishTrack = 10;
        public const int EvCaptureAudio = 13;
        public const int EvLogs = 18;
        public const int EvPanic = 20;

        // FfiRequest field numbers
        public const int ReqDispose = 2;
        public const int ReqConnect = 3;
        public const int ReqDisconnect = 4;
        public const int ReqPublishTrack = 5;
        public const int ReqUnpublishTrack = 6;
        public const int ReqCreateVideoTrack = 15;
        public const int ReqCreateAudioTrack = 16;
        public const int ReqLocalTrackMute = 17;
        public const int ReqNewVideoStream = 20;
        public const int ReqNewVideoSource = 21;
        public const int ReqCaptureVideoFrame = 22;
        public const int ReqNewAudioStream = 25;
        public const int ReqNewAudioSource = 26;
        public const int ReqCaptureAudioFrame = 27;
        public const int ReqE2ee = 31;
        public const int ReqNewPlatformAudio = 77;
        public const int ReqGetAudioDevices = 78;
        public const int ReqSetRecordingDevice = 79;
        public const int ReqSetPlayoutDevice = 80;
        public const int ReqReadyForRoomEvent = 83;
        // FfiResponse field numbers differ from the request ones
        public const int ResConnect = 3;
        public const int ResCreateVideoTrack = 15;
        public const int ResCreateAudioTrack = 16;
        public const int ResLocalTrackMute = 17;
        public const int ResNewVideoStream = 20;
        public const int ResNewVideoSource = 21;
        public const int ResNewAudioStream = 25;
        public const int ResNewAudioSource = 26;
        public const int ResNewPlatformAudio = 76;
        public const int ResGetAudioDevices = 77;
        public const int ResSetRecordingDevice = 78;
        public const int ResSetPlayoutDevice = 79;

        private static readonly object gate = new object();
        private static bool loaded;
        private static bool initialized;
        private static FfiCallbackFn callback; // kept alive for the native side
        private static string loadError = "";
        private static string loadedFrom = "";
        private static long nextAsync = 1000;

        private static readonly Dictionary<ulong, AsyncSlot> slots = new Dictionary<ulong, AsyncSlot>();
        private static readonly List<string> logTail = new List<string>();

        public static event FfiEventHandler Event;

        private sealed class AsyncSlot
        {
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public byte[] Payload;
        }

        public static string LoadedFrom { get { return loadedFrom; } }
        public static string LoadError { get { return loadError; } }

        /// <summary>Places searched for the library, in order.</summary>
        public static List<string> SearchPaths()
        {
            List<string> p = new List<string>();
            string env = Environment.GetEnvironmentVariable("HEARTH_FFI");
            if (!string.IsNullOrEmpty(env)) p.Add(env);
            string b = AppDomain.CurrentDomain.BaseDirectory;
            p.Add(Path.Combine(Path.Combine(b, "call"), "livekit_ffi.dll"));
            p.Add(Path.Combine(b, "livekit_ffi.dll"));
            return p;
        }

        public static string FindLibrary()
        {
            foreach (string p in SearchPaths()) if (File.Exists(p)) return p;
            return null;
        }

        /// <summary>Loads and initialises the native library once. False (with LoadError) when it cannot.</summary>
        public static bool Load()
        {
            lock (gate)
            {
                if (loaded) return true;
                if (initialized) return false;
                string path = FindLibrary();
                if (path == null) { loadError = "The call component (livekit_ffi.dll) was not found next to Hearth."; return false; }
                if (IntPtr.Size != 8) { loadError = "The call component is 64-bit and this copy of Hearth runs as 32-bit."; return false; }
                try
                {
                    IntPtr h = LoadLibraryW(path);
                    if (h == IntPtr.Zero) { loadError = "Windows could not load " + path + " (error " + Marshal.GetLastWin32Error() + ")."; return false; }
                    callback = new FfiCallbackFn(OnNativeEvent);
                    livekit_ffi_initialize(callback, true, "hearth-win", "1");
                    loaded = true;
                    initialized = true;
                    loadedFrom = path;
                    Paths.Log("call component loaded from " + path);
                    return true;
                }
                catch (Exception ex)
                {
                    loadError = "The call component could not start: " + ex.Message;
                    Paths.Log(loadError);
                    initialized = true;
                    return false;
                }
            }
        }

        public static string[] LogTail()
        {
            lock (logTail) return logTail.ToArray();
        }

        public static ulong NewAsyncId()
        {
            return (ulong)Interlocked.Increment(ref nextAsync);
        }

        /// <summary>Sends one FfiRequest, returns the FfiResponse bytes (the library's response buffer is released).</summary>
        public static byte[] Request(int field, PbWriter inner)
        {
            byte[] req = new PbWriter().Msg(field, inner).ToArray();
            GCHandle pin = GCHandle.Alloc(req, GCHandleType.Pinned);
            try
            {
                IntPtr resPtr;
                UIntPtr resLen;
                ulong handle = livekit_ffi_request(pin.AddrOfPinnedObject(), (UIntPtr)(uint)req.Length, out resPtr, out resLen);
                if (handle == 0) throw new InvalidOperationException("the call component refused request " + field);
                byte[] res = new byte[(int)(uint)resLen];
                Marshal.Copy(resPtr, res, 0, res.Length);
                livekit_ffi_drop_handle(handle);
                return res;
            }
            finally
            {
                pin.Free();
            }
        }

        /// <summary>The inner message of the response's single oneof field.</summary>
        public static byte[] ResponseField(byte[] response, int field)
        {
            PbReader r = new PbReader(response);
            while (r.Next())
            {
                if (r.Field == field) return r.Bytes();
                r.Skip();
            }
            throw new InvalidOperationException("unexpected response from the call component");
        }

        /// <summary>Registers an asynchronous request id before sending, so its callback cannot be missed.</summary>
        public static ulong BeginAsync()
        {
            ulong id = NewAsyncId();
            lock (slots) slots[id] = new AsyncSlot();
            return id;
        }

        public static byte[] WaitAsync(ulong id, int timeoutMs)
        {
            AsyncSlot s;
            lock (slots) { if (!slots.TryGetValue(id, out s)) throw new InvalidOperationException("unknown request"); }
            try
            {
                if (!s.Done.WaitOne(timeoutMs, false)) throw new TimeoutException("the call component did not answer in time");
                return s.Payload;
            }
            finally
            {
                // Serialise disposal with the native callback's Set, including a callback racing a timeout.
                lock (slots) { slots.Remove(id); s.Done.Close(); }
            }
        }

        public static void Drop(ulong handle)
        {
            if (handle == 0) return;
            try { livekit_ffi_drop_handle(handle); } catch (Exception) { }
        }

        public static void Dispose()
        {
            if (!loaded) return;
            try { livekit_ffi_dispose(); } catch (Exception) { }
        }

        // runs on a native thread: never block, never throw
        private static void OnNativeEvent(IntPtr data, UIntPtr len)
        {
            try
            {
                byte[] buf = new byte[(int)(uint)len];
                Marshal.Copy(data, buf, 0, buf.Length);
                PbReader r = new PbReader(buf);
                while (r.Next())
                {
                    int kind = r.Field;
                    byte[] payload = r.Bytes();
                    if (kind == EvLogs) { RecordLogs(payload); continue; }
                    if (kind == EvPanic)
                    {
                        PbReader p = new PbReader(payload);
                        while (p.Next()) { if (p.Field == 1) Paths.Log("call component panic: " + p.Str()); else p.Skip(); }
                        continue;
                    }
                    if (kind == EvConnect || kind == EvDisconnect || kind == EvPublishTrack || kind == EvUnpublishTrack || kind == EvCaptureAudio)
                    {
                        PbReader a = new PbReader(payload);
                        ulong id = 0;
                        while (a.Next()) { if (a.Field == 1) { id = a.UInt(); break; } a.Skip(); }
                        lock (slots)
                        {
                            AsyncSlot slot;
                            if (slots.TryGetValue(id, out slot)) { slot.Payload = payload; slot.Done.Set(); }
                        }
                        continue;
                    }
                    FfiEventHandler h = Event;
                    if (h != null) h(kind, payload);
                }
            }
            catch (Exception ex)
            {
                try { Paths.Log("call component event failed: " + ex.Message); } catch (Exception) { }
            }
        }

        private static void RecordLogs(byte[] payload)
        {
            PbReader r = new PbReader(payload);
            while (r.Next())
            {
                if (r.Field != 1) { r.Skip(); continue; }
                PbReader rec = r.Sub();
                int level = 2;
                string target = "", msg = "";
                while (rec.Next())
                {
                    if (rec.Field == 1) level = rec.Int32();
                    else if (rec.Field == 2) target = rec.Str();
                    else if (rec.Field == 6) msg = rec.Str();
                    else rec.Skip();
                }
                string line = "[" + (level == 0 ? "E" : level == 1 ? "W" : level == 2 ? "I" : "D") + " " + target + "] " + msg;
                lock (logTail)
                {
                    logTail.Add(line);
                    if (logTail.Count > 300) logTail.RemoveAt(0);
                }
                if (level <= 1) Paths.Log("livekit " + line);
            }
        }
    }
}
