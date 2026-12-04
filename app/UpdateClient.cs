using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Hearth.E2ee;

namespace Hearth.App
{
    public sealed class UpdateInfo
    {
        public string Version = "", File = "", Sha256 = "", Signature = "", Notes = "";
        public long Size;
    }

    /// <summary>Counts what passes through a stream (the download's progress).</summary>
    public sealed class ProgressStream : Stream
    {
        private readonly Stream inner;
        public long Written;
        public long Total;
        public event EventHandler Progress;

        public ProgressStream(Stream inner, long total) { this.inner = inner; Total = total; }
        public override bool CanRead { get { return false; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return true; } }
        public override long Length { get { return Written; } }
        public override long Position { get { return Written; } set { } }
        public override void Flush() { inner.Flush(); }
        public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            Written += count;
            EventHandler h = Progress;
            if (h != null) h(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The client side of the update feed (GET /api/client/win/latest and /download, both only for signed-in people). The zip is accepted only
    /// when its size, SHA-256 and the Ed25519 signature over "version|file|sha256|size" (checked with the public key built into this exe) all match;
    /// anything else is deleted. It is then unpacked into a staging folder and the separate updater.exe swaps the files after this program exits.
    /// </summary>
    public static class UpdateClient
    {
        public static string Log = "";

        private static void Note(string s)
        {
            Log += s + "\n";
            Paths.Log("update: " + s);
        }

        /// <summary>Asks the feed; returns the newer build, or null when this one is current (or nothing is published).</summary>
        public static UpdateInfo Check(Api api)
        {
            string text;
            try { text = Encoding.UTF8.GetString(api.Download("/api/client/win/latest")); }
            catch (ApiException ex)
            {
                if (ex.Status == 404) { Note("no update has been published"); return null; }
                throw;
            }
            Dictionary<string, object> o = Json.Obj(Json.Parse(text));
            if (o == null) throw new InvalidOperationException("the update feed answered with something that is not a manifest");
            UpdateInfo u = new UpdateInfo();
            u.Version = Json.Str(o, "version");
            u.File = Json.Str(o, "file");
            u.Sha256 = Json.Str(o, "sha256").ToLowerInvariant();
            u.Signature = Json.Str(o, "signature");
            u.Notes = Json.Str(o, "notes");
            u.Size = Json.Long(o, "size");
            if (u.Version.Length == 0 || u.File.Length == 0) throw new InvalidOperationException("the update manifest is incomplete");
            Note("feed offers " + u.Version + ", this build is " + AppVersion.Current);
            return AppVersion.Compare(u.Version, AppVersion.Current) > 0 ? u : null;
        }

        /// <summary>True when the manifest's signature is valid for its own fields under the built-in public key.</summary>
        public static bool SignatureOk(UpdateInfo u)
        {
            try
            {
                byte[] sig = Convert.FromBase64String(u.Signature);
                byte[] msg = Encoding.UTF8.GetBytes(u.Version + "|" + u.File + "|" + u.Sha256 + "|" + u.Size);
                return Ed25519.Verify(AppVersion.UpdatePublicKey, msg, sig);
            }
            catch (FormatException) { return false; }
        }

        /// <summary>
        /// Downloads the zip to a temp file and checks it. Returns the path, or throws (the file is deleted) when anything does not match.
        /// The signature is checked first, so an unsigned manifest costs no download.
        /// </summary>
        public static string Download(Api api, UpdateInfo u, EventHandler progress)
        {
            if (!SignatureOk(u)) { Note("refused: the signature on the manifest is not valid"); throw new InvalidOperationException("The update is not signed by the Hearth publisher, so it was not installed."); }
            string dir = Path.Combine(Path.GetTempPath(), "hearth-update");
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, Path.GetFileName(u.File));
            try
            {
                using (FileStream fs = new FileStream(zip, FileMode.Create, FileAccess.Write))
                {
                    ProgressStream ps = new ProgressStream(fs, u.Size);
                    if (progress != null) ps.Progress += progress;
                    api.DownloadTo("/api/client/win/download", ps);
                }
                FileInfo fi = new FileInfo(zip);
                if (fi.Length != u.Size) throw new InvalidOperationException("The downloaded update has the wrong size (" + fi.Length + " instead of " + u.Size + "), so it was not installed.");
                string hash;
                using (FileStream fs = File.OpenRead(zip))
                using (SHA256Managed sha = new SHA256Managed()) hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                if (hash != u.Sha256) throw new InvalidOperationException("The downloaded update does not match its checksum, so it was not installed.");
                Note("downloaded " + fi.Length + " bytes, size, SHA-256 and signature verified");
                return zip;
            }
            catch (Exception ex)
            {
                try { File.Delete(zip); } catch (Exception) { }
                Note("refused: " + ex.Message);
                throw;
            }
        }

        public static string StagingRoot
        {
            get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hearth"), "update"); }
        }

        /// <summary>Unpacks the zip into a fresh staging folder (names that would leave it are refused).</summary>
        public static string Stage(string zipPath, string version)
        {
            string dir = Path.Combine(StagingRoot, version);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            ZipFile.ExtractAll(zipPath, dir);
            if (!File.Exists(Path.Combine(dir, "hearth.exe"))) throw new InvalidOperationException("the update does not contain hearth.exe");
            Note("unpacked to " + dir);
            return dir;
        }

        public static bool IsWritable(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "x");
                File.Delete(probe);
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Where the new files go: this folder when the user can write to it, else a per-user install under %LOCALAPPDATA%\\Hearth\\app.</summary>
        public static string TargetDir(out bool movedToUserFolder)
        {
            string here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            movedToUserFolder = false;
            if (Environment.GetEnvironmentVariable("HEARTH_FORCE_READONLY") != "1" && IsWritable(here)) return here; // the variable is for the test of the read-only fallback
            movedToUserFolder = true;
            return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hearth"), "app");
        }

        /// <summary>
        /// Starts a copy of updater.exe (so the original can be replaced too) that waits for this process to end, swaps the files, checks the new
        /// exe starts, rolls back if not, and starts Hearth again. The caller must exit right after this returns.
        /// </summary>
        public static void LaunchUpdater(string stagingDir, string version, string relaunchArgs)
        {
            string here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string src = Path.Combine(here, "updater.exe");
            if (!File.Exists(src)) src = Path.Combine(stagingDir, "updater.exe");
            if (!File.Exists(src)) throw new FileNotFoundException("updater.exe is missing");
            string tmp = Path.Combine(Path.GetTempPath(), "hearth-updater-" + Process.GetCurrentProcess().Id + ".exe");
            File.Copy(src, tmp, true);
            bool moved;
            string target = TargetDir(out moved);
            string log = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hearth"), "update.log");
            string q = "\"";
            string a = "--pid " + Process.GetCurrentProcess().Id + " --from " + q + stagingDir + q + " --to " + q + target + q + " --exe hearth.exe --version " + version + " --log " + q + log + q;
            if (relaunchArgs != null && relaunchArgs.Length > 0) a += " --relaunch-args " + q + relaunchArgs.Replace(q, "'") + q;
            ProcessStartInfo psi = new ProcessStartInfo(tmp, a);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            Process.Start(psi);
            Note("updater started for " + version + " into " + target + (moved ? " (this folder is read-only: per-user install)" : ""));
        }
    }

    /// <summary>A small zip reader (stored and deflated entries) for .NET 2.0, which has no zip support of its own.</summary>
    public static class ZipFile
    {
        private static uint[] crcTable;

        private static uint Crc32(byte[] data)
        {
            if (crcTable == null)
            {
                crcTable = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    crcTable[n] = c;
                }
            }
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++) crc = crcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        private static int U16(byte[] b, int o) { return b[o] | (b[o + 1] << 8); }
        private static int I32(byte[] b, int o) { return b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24); }

        public static void ExtractAll(string zipPath, string destDir)
        {
            byte[] z = File.ReadAllBytes(zipPath);
            int eocd = -1;
            for (int i = z.Length - 22; i >= Math.Max(0, z.Length - 65557); i--)
                if (z[i] == 0x50 && z[i + 1] == 0x4b && z[i + 2] == 5 && z[i + 3] == 6) { eocd = i; break; }
            if (eocd < 0) throw new InvalidDataException("not a zip file");
            int count = U16(z, eocd + 10), cd = I32(z, eocd + 16);
            string root = Path.GetFullPath(destDir).TrimEnd('\\') + "\\";
            for (int n = 0; n < count; n++)
            {
                if (I32(z, cd) != 0x02014b50) throw new InvalidDataException("bad zip directory");
                int method = U16(z, cd + 10), crc = I32(z, cd + 16), csize = I32(z, cd + 20), usize = I32(z, cd + 24);
                int nameLen = U16(z, cd + 28), extraLen = U16(z, cd + 30), commentLen = U16(z, cd + 32), local = I32(z, cd + 42);
                string name = Encoding.UTF8.GetString(z, cd + 46, nameLen).Replace('/', '\\');
                cd += 46 + nameLen + extraLen + commentLen;
                while (name.StartsWith(".\\")) name = name.Substring(2);
                if (name.Length == 0 || name.EndsWith("\\")) continue; // folders appear through their files
                if (name.StartsWith("\\") || name.IndexOf(':') >= 0 || Array.IndexOf(name.Split('\\'), "..") >= 0) throw new InvalidDataException("the zip holds a path that leaves its folder: " + name);
                string full = Path.GetFullPath(Path.Combine(destDir, name));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("the zip holds a path that leaves its folder: " + name);
                if (I32(z, local) != 0x04034b50) throw new InvalidDataException("bad zip entry");
                int dataStart = local + 30 + U16(z, local + 26) + U16(z, local + 28);
                byte[] data = new byte[usize];
                if (method == 0) Buffer.BlockCopy(z, dataStart, data, 0, usize);
                else if (method == 8)
                {
                    using (DeflateStream ds = new DeflateStream(new MemoryStream(z, dataStart, csize), CompressionMode.Decompress))
                    {
                        int got = 0, r;
                        while (got < usize && (r = ds.Read(data, got, usize - got)) > 0) got += r;
                        if (got != usize) throw new InvalidDataException("short zip entry " + name);
                    }
                }
                else throw new InvalidDataException("unsupported zip method " + method);
                if (Crc32(data) != (uint)crc) throw new InvalidDataException("checksum error in " + name);
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllBytes(full, data);
            }
        }
    }
}
