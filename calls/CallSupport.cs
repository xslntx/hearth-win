using System;
using System.Runtime.InteropServices;

namespace Hearth.Calls
{
    /// <summary>
    /// Whether this machine can place calls, and if not, a plain sentence saying why. Calls need
    /// Windows 10 or later (the LiveKit native library is built on a libwebrtc that targets Windows 10),
    /// a 64-bit process and the call component (livekit_ffi.dll) next to the exe. Older Windows keeps
    /// every other feature of the client.
    /// </summary>
    public static class CallSupport
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OSVERSIONINFOEX
        {
            public int dwOSVersionInfoSize;
            public int dwMajorVersion;
            public int dwMinorVersion;
            public int dwBuildNumber;
            public int dwPlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szCSDVersion;
            public ushort wServicePackMajor;
            public ushort wServicePackMinor;
            public ushort wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        [DllImport("ntdll.dll")]
        private static extern int RtlGetVersion(ref OSVERSIONINFOEX info);

        /// <summary>
        /// The real Windows version. Environment.OSVersion reports 6.2 to an exe without a manifest
        /// (and the .NET 2.0 compiler cannot embed one), so ask ntdll, which does not lie.
        /// </summary>
        public static Version WindowsVersion()
        {
            try
            {
                OSVERSIONINFOEX v = new OSVERSIONINFOEX();
                v.dwOSVersionInfoSize = Marshal.SizeOf(typeof(OSVERSIONINFOEX));
                if (RtlGetVersion(ref v) == 0) return new Version(v.dwMajorVersion, v.dwMinorVersion, v.dwBuildNumber);
            }
            catch (Exception)
            {
            }
            return Environment.OSVersion.Version;
        }

        public static string WindowsName()
        {
            Version v = WindowsVersion();
            if (v.Major >= 10) return v.Build >= 22000 ? "Windows 11" : "Windows 10";
            if (v.Major == 6 && v.Minor == 3) return "Windows 8.1";
            if (v.Major == 6 && v.Minor == 2) return "Windows 8";
            if (v.Major == 6 && v.Minor == 1) return "Windows 7";
            if (v.Major == 6) return "Windows Vista";
            if (v.Major == 5) return "Windows XP";
            return "Windows " + v;
        }

        /// <summary>Null when calls can be placed; otherwise the reason, ready to show to a person.</summary>
        public static string WhyNot()
        {
            Version v = WindowsVersion();
            if (v.Major < 10)
            {
                return "Calls need Windows 10 or later (64-bit). Messaging and files work on this PC. (This computer runs " + WindowsName() + "; you can still join a call from a web browser.)";
            }
            if (IntPtr.Size != 8)
            {
                return "Calls need Windows 10 or later (64-bit). Messaging and files work on this PC.";
            }
            if (LiveKitLib.FindLibrary() == null)
            {
                return "The call component is not installed. Put the \"call\" folder that comes with Hearth next to hearth.exe to turn voice calls on.";
            }
            if (!LiveKitLib.Load())
            {
                return LiveKitLib.LoadError;
            }
            return null;
        }

        public static bool Available { get { return WhyNot() == null; } }

        /// <summary>Test aid: take the compatibility call path (through the server's bridge) even on a PC that could run the native one.</summary>
        public static bool ForceLegacy { get { return Environment.GetEnvironmentVariable("HEARTH_FORCE_LEGACY") == "1"; } }
    }
}
