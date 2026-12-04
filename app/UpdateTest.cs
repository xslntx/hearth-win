using System;
using System.IO;

namespace Hearth.App
{
    /// <summary>
    /// hearth.exe --update-now SERVER USER PASS [--launch] [--relaunch-args "..."]: the update flow without the windows, for the scripted end-to-end
    /// test. Signs in, asks the feed, downloads and verifies (size, SHA-256, Ed25519 signature), unpacks, and with --launch starts the updater and
    /// exits. Exit code: 0 installed/launched, 10 nothing newer, 11 refused (not signed / does not match), 12 failed otherwise.
    /// </summary>
    public static class UpdateTest
    {
        private static string Arg(string[] a, string name)
        {
            int i = Array.IndexOf(a, name);
            return i >= 0 && i + 1 < a.Length ? a[i + 1] : "";
        }

        public static int Run(string[] args)
        {
            Console.WriteLine("this build is " + AppVersion.Current);
            try
            {
                Session s = new Session(args[1]);
                s.SignIn(args[2], args[3]);
                UpdateInfo u = UpdateClient.Check(s.Api);
                if (u == null) { Console.WriteLine("RESULT up to date (nothing newer than " + AppVersion.Current + ")"); return 10; }
                Console.WriteLine("RESULT detected " + u.Version + " (" + u.File + ", " + u.Size + " bytes)");
                string zip = UpdateClient.Download(s.Api, u, null);
                Console.WriteLine("RESULT downloaded and verified: size, SHA-256 " + u.Sha256.Substring(0, 12) + "..., Ed25519 signature");
                string dir = UpdateClient.Stage(zip, u.Version);
                Console.WriteLine("RESULT unpacked to " + dir);
                if (Array.IndexOf(args, "--launch") >= 0)
                {
                    UpdateClient.LaunchUpdater(dir, u.Version, Arg(args, "--relaunch-args"));
                    Console.WriteLine("RESULT updater started; this process exits now");
                }
                return 0;
            }
            catch (InvalidOperationException ex)
            {
                Console.WriteLine("RESULT refused: " + ex.Message);
                return 11;
            }
            catch (Exception ex)
            {
                Console.WriteLine("RESULT failed: " + ex.Message);
                return 12;
            }
        }
    }
}
