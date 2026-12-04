using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Hearth.App;
using Hearth.Crypto;
using Hearth.E2ee;
using Hearth.Calls;
using Hearth.Net;

namespace Hearth
{
    /// <summary>The command-line self-tests (hearth.exe --selftest-...).</summary>
    internal static class SelfTests
    {
        public static int Dispatch(string[] args)
        {
            string cmd = args[0];
            if (cmd == "--selftest-crypto")
            {
                return CryptoSelfTest.Run();
            }
            if (cmd == "--selftest-tls")
            {
                return TlsLiveTest.Run(args.Length > 1 ? args[1] : "call.cdsrv.com");
            }
            if (cmd == "--selftest-e2ee")
            {
                return E2eeSelfTest.Run(args.Length > 1 && args[1] == "--slow");
            }
            if (cmd == "--selftest-net")
            {
                return NetSelfTest.RunAlone(args.Length > 1 ? args[1] : "call.cdsrv.com");
            }
            if (cmd == "--selftest-protocol")
            {
                return ProtocolSelfTest.Run(args.Length > 1 ? args[1] : "http://localhost:8097",
                    args.Length > 2 ? args[2] : "me", args.Length > 3 ? args[3] : "password123", false);
            }
            if (cmd == "--selftest-fetch")
            {
                Hearth.Api api = new Hearth.Api(args[1]);
                api.Login(args[2], args[3]);
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                byte[] b = api.DownloadAttachment(args[4]);
                Console.WriteLine("fetched " + b.Length + " bytes in " + sw.ElapsedMilliseconds + " ms");
                try { using (System.Drawing.Image i = System.Drawing.Image.FromStream(new System.IO.MemoryStream(b))) Console.WriteLine("decoded " + i.Width + "x" + i.Height); }
                catch (Exception ex) { Console.WriteLine("decode failed: " + ex.GetType().Name); }
                return 0;
            }
            if (cmd == "--selftest-poke")
            {
                // args: server text  -- the second test account writes to "me" and nudges
                Session b = ProtocolSelfTest.SecondSession(args[1], "me", "password123");
                b.Load();
                Hearth.Model.RoomInfo dm = null;
                foreach (Hearth.Model.RoomInfo r in b.Rooms()) if (r.Kind == "dm") dm = r;
                b.StartRealtime();
                ProtocolSelfTest.WaitFor(delegate { return b.Connected; }, 5000);
                b.SendText(dm.Id, args[2], null);
                System.Threading.Thread.Sleep(1500);
                b.Nudge(dm.Id);
                System.Threading.Thread.Sleep(1500);
                b.Stop();
                return 0;
            }
            if (cmd == "--selftest-send")
            {
                // args: server user pass roomId text -- sends once through Session.SendText (retry path included),
                // then counts how many messages with that text the room holds. Used with a proxy that drops a reply.
                Session s = new Session(args[1]);
                s.SignIn(args[2], args[3]);
                s.Load();
                try
                {
                    Hearth.Model.Msg m = s.SendText(args[4], args[5], null);
                    Console.WriteLine("send returned " + (m == null ? "null" : m.Id));
                }
                catch (Exception ex)
                {
                    Console.WriteLine("send threw " + ex.Message);
                }
                Hearth.Api check = new Hearth.Api(args[1]);
                check.Login(args[2], args[3]);
                int n = 0;
                foreach (Hearth.Model.Msg m in check.Messages(args[4], 0, 20)) if (m != null && m.Body == args[5]) n++;
                Console.WriteLine("copies on server: " + n);
                return n == 1 ? 0 : 1;
            }
            if (cmd == "--selftest-call")
            {
                return CallSelfTest.Run(args.Length > 1 ? args[1] : "http://localhost:18200",
                    args.Length > 2 ? args[2] : "me", args.Length > 3 ? args[3] : "password123");
            }
            if (cmd == "--selftest-legacy")
            {
                return Hearth.Legacy.LegacySelfTest.Run();
            }
            if (cmd == "--camera-test" || cmd == "--selftest-camera-frames")
            {
                return CameraSelfTest.Frames(args.Length > 1 ? int.Parse(args[1]) : 0, args.Length > 2 ? args[2] : "camera.png");
            }
            if (cmd == "--selftest-camera")
            {
                return CameraSelfTest.Run();
            }
            if (cmd == "--selftest-app")
            {
                return AppSelfTest.RunAlone();
            }
            if (cmd == "--selftest-all")
            {
                return All(args);
            }
            Console.Error.WriteLine("unknown self-test " + cmd);
            return 64;
        }

        private static string FindRepoRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 8 && dir != null; i++)
            {
                if (File.Exists(Path.Combine(Path.Combine(Path.Combine(dir, "server"), "dist"), "index.js")))
                {
                    return dir;
                }
                DirectoryInfo p = Directory.GetParent(dir);
                dir = p == null ? null : p.FullName;
            }
            return null;
        }

        /// <summary>
        /// --selftest-all [server user pass]: crypto vectors, E2EE vectors against the web
        /// client's libraries, certificate and TLS checks, the protocol against the given
        /// server (never production), and, on a private scratch server started from the
        /// repository's own build, encrypted rooms between two native devices plus
        /// native-web interoperability.
        /// </summary>
        private static int All(string[] args)
        {
            string server = args.Length > 1 ? args[1] : "http://localhost:8097";
            string user = args.Length > 2 ? args[2] : "me";
            string pass = args.Length > 3 ? args[3] : "password123";
            int failed = 0;

            string tmpData = Path.Combine(Path.GetTempPath(), "hearth-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Environment.SetEnvironmentVariable("HEARTH_DATA", tmpData);

            Console.WriteLine("== TLS primitives ==");
            failed += CryptoSelfTest.Run() == 0 ? 0 : 1;
            Console.WriteLine("== E2EE primitives (incl. Argon2id at the real cost) ==");
            failed += E2eeSelfTest.Run(true) == 0 ? 0 : 1;
            Console.WriteLine("== Certificate chain and TLS ==");
            failed += NetSelfTest.RunAlone("call.cdsrv.com") == 0 ? 0 : 1;
            Console.WriteLine("== Client rules: addresses, settings, start with Windows ==");
            failed += AppSelfTest.RunAlone() == 0 ? 0 : 1;
            Console.WriteLine("== Protocol against " + server + " ==");
            failed += ProtocolSelfTest.Run(server, user, pass, false) == 0 ? 0 : 1;

            string root = FindRepoRoot();
            if (root == null)
            {
                Console.WriteLine("== Encrypted rooms and web interoperability: SKIPPED (repository server build not found) ==");
            }
            else
            {
                string dataDir = Path.Combine(tmpData, "server");
                Directory.CreateDirectory(dataDir);
                int port = 18099;
                ProcessStartInfo psi = new ProcessStartInfo("node", "-e \"import('./server/dist/index.js')\"");
                psi.WorkingDirectory = root;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.EnvironmentVariables["PORT"] = port.ToString();
                psi.EnvironmentVariables["DATA_DIR"] = dataDir;
                psi.EnvironmentVariables["FIRST_USER_USERNAME"] = "me";
                psi.EnvironmentVariables["FIRST_USER_PASSWORD"] = "password123";
                psi.EnvironmentVariables["FIRST_USER_DISPLAY_NAME"] = "Me";
                psi.EnvironmentVariables["LIVEKIT_URL"] = "ws://127.0.0.1:7880";
                psi.EnvironmentVariables["LIVEKIT_INTERNAL_URL"] = "http://127.0.0.1:7880";
                psi.EnvironmentVariables["LIVEKIT_API_KEY"] = "devkey";
                psi.EnvironmentVariables["LIVEKIT_API_SECRET"] = "secret";
                Process node = null;
                try
                {
                    string scratch = "http://localhost:" + port;
                    bool up = false;
                    for (int attempt = 0; attempt < 3 && !up; attempt++)
                    {
                        node = Process.Start(psi);
                        node.OutputDataReceived += new DataReceivedEventHandler(delegate(object o, DataReceivedEventArgs e) { });
                        node.ErrorDataReceived += new DataReceivedEventHandler(delegate(object o, DataReceivedEventArgs e) { });
                        node.BeginOutputReadLine();
                        node.BeginErrorReadLine();
                        up = ProtocolSelfTest.WaitFor(delegate
                        {
                            try { return new Api(scratch).Health().IndexOf("ok") >= 0; } catch (Exception) { return false; }
                        }, 15000);
                        if (!up && !node.HasExited)
                        {
                            node.Kill();
                        }
                    }
                    if (!up)
                    {
                        Console.WriteLine("scratch server did not start");
                        failed++;
                    }
                    else
                    {
                        Console.WriteLine("== Scratch server " + scratch + ": protocol with encrypted rooms ==");
                        failed += ProtocolSelfTest.Run(scratch, "me", "password123", false) == 0 ? 0 : 1;
                        Console.WriteLine("== Scratch server: native <-> web client interoperability ==");
                        Checks c = new Checks();
                        try { InteropSelfTest.Run(c, scratch, "me", "password123"); }
                        catch (Exception ex) { c.Ok("interop threw " + ex.Message + "\n" + ex.StackTrace, false); }
                        Console.WriteLine("interop: " + c.Passed + " passed, " + c.Failed + " failed");
                        failed += c.Failed == 0 ? 0 : 1;
                        Console.WriteLine("== Scratch server: voice calls (LiveKit dev server, native and web) ==");
                        failed += CallSelfTest.Run(scratch, "me", "password123") == 0 ? 0 : 1;
                    }
                }
                finally
                {
                    if (node != null && !node.HasExited)
                    {
                        node.Kill();
                    }
                }
            }
            Console.WriteLine("== Legacy (XP/7) call client against the stub bridge ==");
            failed += Hearth.Legacy.LegacySelfTest.Run() == 0 ? 0 : 1;
            try { Directory.Delete(tmpData, true); } catch (Exception) { }
            Console.WriteLine(failed == 0 ? "ALL SELF-TESTS PASSED" : "SELF-TESTS FAILED: " + failed + " suite(s)");
            return failed == 0 ? 0 : 1;
        }
    }
}
