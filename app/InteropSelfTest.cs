using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Hearth.E2ee;
using Hearth.Model;

namespace Hearth.App
{
    /// <summary>
    /// Native <-> web interoperability for encrypted rooms. The native client
    /// writes and wraps; tests/web-interop.mjs runs the web client's own crypto
    /// module (web/src/lib/crypto.ts) to read it, answer, and rotate the key; the
    /// native client then reads those. Needs Node and a server that has no group
    /// keys yet (a scratch server), because founding the group is part of it.
    /// </summary>
    public static class InteropSelfTest
    {
        private static string FindScript()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 6 && dir != null; i++)
            {
                string cand = Path.Combine(Path.Combine(dir, "tests"), "web-interop.mjs");
                if (File.Exists(cand)) return cand;
                DirectoryInfo p = Directory.GetParent(dir);
                dir = p == null ? null : p.FullName;
            }
            return null;
        }

        private static string RunNode(string script, string args, out int exit)
        {
            ProcessStartInfo psi = new ProcessStartInfo("node", "\"" + script + "\" " + args);
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            Process p = Process.Start(psi);
            string err = "";
            string o = p.StandardOutput.ReadToEnd();
            err = p.StandardError.ReadToEnd();
            p.WaitForExit(60000);
            exit = p.ExitCode;
            return o + (err.Length > 0 ? "\n" + err : "");
        }

        public static void Run(Checks c, string server, string user, string pass)
        {
            c.Section("Native <-> web client interoperability (E2EE v2)");
            string script = FindScript();
            if (script == null)
            {
                Console.WriteLine("  SKIPPED  tests/web-interop.mjs not found next to the build");
                return;
            }
            string stamp = DateTime.Now.ToString("HHmmss");
            Session a = new Session(server);
            a.SignIn(user, pass);
            a.Load();
            a.Keys.Ensure(a.Api, true);
            if (!a.Keys.Ready)
            {
                Console.WriteLine("  SKIPPED  the server already has group keys held by other devices; use a scratch server");
                return;
            }
            RoomInfo room = a.CreateGroup("interop " + stamp, new List<string>(), true);
            a.OpenRoom(room.Id, 20);
            string plain = "native says hello äöü ☺ " + stamp;
            a.SendText(room.Id, plain, null);
            byte[] fileBytes = new byte[777];
            new Random(5).NextBytes(fileBytes);
            string fp = Path.Combine(Path.GetTempPath(), "interop-" + stamp + ".bin");
            File.WriteAllBytes(fp, fileBytes);
            a.SendFile(room.Id, fp, null);
            File.Delete(fp);

            string state = Path.Combine(Path.GetTempPath(), "web-device-" + stamp + ".json");
            int exit;
            string o1 = RunNode(script, "register " + server + " " + user + " " + pass + " \"" + state + "\"", out exit);
            c.Ok("web code registers its own device (" + o1.Trim() + ")", exit == 0);
            if (exit != 0) return;

            a.Keys.Ensure(a.Api, false); // native approves the web device: wraps theta to its X25519 key
            string o2 = RunNode(script, "exchange " + server + " " + user + " " + pass + " \"" + state + "\" " + room.Id + " \"" + plain + "\"", out exit);
            Console.WriteLine("  --- web client output ---");
            foreach (string line in o2.Split('\n')) if (line.Trim().Length > 0) Console.WriteLine("  | " + line.TrimEnd());
            Console.WriteLine("  -------------------------");
            c.Ok("web code unwraps the key native wrapped, and decrypts native's message and file", exit == 0);
            File.Delete(state);
            if (exit != 0) return;

            a.Keys.Ensure(a.Api, false); // learns the key the web client rotated to
            a.OpenRoom(room.Id, 50);
            bool gotWebText = false, gotRotated = false, gotFile = false, anyFailed = false;
            foreach (Msg m in a.Messages(room.Id))
            {
                if (m.Failed || m.Locked) anyFailed = true;
                if (m.Text == "hello from the web client code ☃") gotWebText = true;
                if (m.Text == "sealed with the web-rotated key ❤") gotRotated = true;
                if (m.Attachments.Count == 1 && m.Attachments[0].Filename == "from-web.bin")
                {
                    string mime;
                    byte[] data = a.FetchAttachment(m, m.Attachments[0], out mime);
                    bool same = data.Length == 500 && mime == "application/x-hearth-test";
                    for (int i = 0; same && i < 500; i++) if (data[i] != (byte)((i * 7) & 255)) same = false;
                    gotFile = same;
                }
            }
            c.Ok("native decrypts the web client's message", gotWebText);
            c.Ok("native decrypts the web client's encrypted file (bytes and mime)", gotFile);
            c.Ok("native unwraps the key the web client rotated and reads under it", gotRotated);
            c.Ok("no message in the room is locked or failed", !anyFailed);
            try { a.Api.LeaveRoom(room.Id); } catch (ApiException) { }
        }
    }
}
