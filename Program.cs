using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Hearth.UI;

namespace Hearth
{
    internal static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int processId);

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length >= 1 && args[0] == "--selftest-version")
            {
                // the updater's smoke test: the new build starts, and is the version that was promised
                if (args.Length >= 2) return Hearth.App.AppVersion.Current == args[1] ? 0 : 3;
                try { AttachConsole(-1); } catch (Exception) { }
                Console.WriteLine(Hearth.App.AppVersion.Current);
                return 0;
            }
            if (args.Length >= 1 && args[0].StartsWith("--selftest"))
            {
                // A windowed exe has no console of its own; borrow the parent's so
                // the self-tests print when run from cmd or PowerShell.
                try { AttachConsole(-1); } catch (Exception) { }
                return SelfTests.Dispatch(args);
            }
            if (args.Length >= 2 && args[0] == "--seed-demo")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.DemoSeed.Run(args[1]);
            }
            if (args.Length >= 2 && args[0] == "--skin-sheet")
            {
                return Hearth.UI.SkinSheet.Run(args[1], args);
            }
            if (args.Length >= 2 && args[0] == "--write-version")
            {
                // for the update test: the relaunched build says which version it is
                File.WriteAllText(args[1], Hearth.App.AppVersion.Current);
                return 0;
            }
            if (args.Length >= 4 && args[0] == "--update-now")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.UpdateTest.Run(args);
            }
            if (args.Length >= 2 && args[0] == "--soundrender")
            {
                // writes every sound as the client hands it to the audio device (same conversion, mixing and limiter), for tools\sound-analyze.py
                Directory.CreateDirectory(args[1]);
                foreach (string nm in new string[] { "nudge", "message", "online", "ring" })
                {
                    File.WriteAllBytes(Path.Combine(args[1], nm + ".source.wav"), Hearth.UI.Sounds.SourceWav(nm));
                    File.WriteAllBytes(Path.Combine(args[1], nm + ".device.wav"), Hearth.UI.Sounds.DeviceWav(nm, 1, 0));
                }
                File.WriteAllBytes(Path.Combine(args[1], "nudge.x3.device.wav"), Hearth.UI.Sounds.DeviceWav("nudge", 3, 4410));
                File.WriteAllBytes(Path.Combine(args[1], "nudge.x16.device.wav"), Hearth.UI.Sounds.DeviceWav("nudge", 16, 2205));
                return 0;
            }
            if (args.Length >= 1 && args[0] == "--soundtest")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.SoundTest.Run(args);
            }
            if (args.Length >= 4 && args[0] == "--nudgespam")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.NudgeSpam.Run(args);
            }
            if (args.Length >= 2 && args[0] == "--echoreplay")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.LegacyCallTest.EchoReplay(args);
            }
            if (args.Length >= 1 && args[0] == "--cammeter")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.LegacyCallTest.CamMeter(args);
            }
            if (args.Length >= 1 && args[0] == "--micmeter")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.LegacyCallTest.MicMeter(args);
            }
            if (args.Length >= 2 && args[0] == "--legacyshot")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.LegacyCallTest.Shot(args);
            }
            if (args.Length >= 4 && args[0] == "--legacycall")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.LegacyCallTest.Run(args);
            }
            if (args.Length >= 4 && args[0] == "--nudgetest")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.NudgeTest.Run(args);
            }
            if (args.Length >= 4 && args[0] == "--screentest")
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return Hearth.App.ScreenTest.Run(args);
            }
            if (args.Length >= 4 && (args[0] == "--bench-video" || args[0] == "--bench-peer"))
            {
                try { AttachConsole(-1); } catch (Exception) { }
                return args[0] == "--bench-peer" ? Hearth.App.VideoBench.Peer(args) : Hearth.App.VideoBench.Run(args);
            }
            if (args.Length >= 2 && args[0] == "--make-icon")
            {
                IconWriter.Write(args[1]);
                return 0;
            }

            // one copy per Windows user: a second launch just brings the first one up
            bool created;
            Mutex single = new Mutex(true, "Hearth.Windows.Client." + Environment.UserName, out created);
            if (!created && Array.IndexOf(args, "--shot") < 0)
            {
                return 0;
            }

            Hearth.UI.Dpi.Init();
            Hearth.App.Paths.Log("start: CLR " + Environment.Version + ", " + Environment.OSVersion.VersionString + ", DPI aware=" + Hearth.UI.Dpi.Aware + " scale=" + Hearth.UI.Dpi.Factor);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            AppDomain.CurrentDomain.UnhandledException += new UnhandledExceptionEventHandler(delegate(object s, UnhandledExceptionEventArgs e)
            {
                // the last chance: a crash on any thread leaves its full stack trace in client.log and errors.log
                try { Hearth.App.Paths.Log("UNHANDLED " + (e.IsTerminating ? "(terminating) " : "") + e.ExceptionObject); } catch (Exception) { }
                try { File.AppendAllText(Path.Combine(Hearth.App.Paths.Dir, "errors.log"), DateTime.Now + "  UNHANDLED " + e.ExceptionObject + "\r\n"); } catch (Exception) { }
            });
            Application.ThreadException += new ThreadExceptionEventHandler(delegate(object s, ThreadExceptionEventArgs e)
            {
                try { Hearth.App.Paths.Log("UI THREAD EXCEPTION " + e.Exception); } catch (Exception) { }
                try
                {
                    File.AppendAllText(Path.Combine(Hearth.App.Paths.Dir, "errors.log"), DateTime.Now + "  " + e.Exception + "\r\n");
                }
                catch (Exception) { }
                MessageBox.Show("Something went wrong: " + e.Exception.Message, "Hearth", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            });
            Application.Run(new AppController(args));
            GC.KeepAlive(single);
            return 0;
        }
    }

    /// <summary>Writes the butterfly as a Windows .ico (BMP frames, so Windows XP reads it too).</summary>
    internal static class IconWriter
    {
        public static void Write(string path)
        {
            int[] sizes = new int[] { 16, 24, 32, 48, 64 };
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            byte[][] frames = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++) frames[i] = Frame(sizes[i]);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)sizes[i]); w.Write((byte)sizes[i]); w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(frames[i].Length); w.Write(offset);
                offset += frames[i].Length;
            }
            for (int i = 0; i < sizes.Length; i++) w.Write(frames[i]);
            w.Flush();
            File.WriteAllBytes(path, ms.ToArray());
        }

        private static byte[] Frame(int size)
        {
            using (Bitmap b = Luna.ButterflyBitmap(size))
            {
                MemoryStream ms = new MemoryStream();
                BinaryWriter w = new BinaryWriter(ms);
                w.Write(40); w.Write(size); w.Write(size * 2); w.Write((short)1); w.Write((short)32);
                w.Write(0); w.Write(size * size * 4); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                for (int y = size - 1; y >= 0; y--)
                {
                    for (int x = 0; x < size; x++)
                    {
                        Color c = b.GetPixel(x, y);
                        w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
                    }
                }
                int maskRow = ((size + 31) / 32) * 4;
                w.Write(new byte[maskRow * size]);
                w.Flush();
                return ms.ToArray();
            }
        }
    }
}
