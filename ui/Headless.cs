using System;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// Test mode (HEARTH_HEADLESS=1 or --headless): nothing the program opens is ever seen. Windows are fully transparent tool windows (no taskbar
    /// button, not in Alt+Tab), popups likewise, and there is no tray icon. They still exist and paint, so screenshots (PrintWindow) and the tests
    /// work. Every test launcher also puts the processes it starts in a Windows job object that kills them when the runner ends
    /// (tools\run-in-job.ps1), and the program removes its tray icon and closes its windows on any normal exit (AppController).
    /// </summary>
    public static class Headless
    {
        public static readonly bool On = Environment.GetEnvironmentVariable("HEARTH_HEADLESS") == "1" || Array.IndexOf(Environment.GetCommandLineArgs(), "--headless") >= 0;

        public const int WS_EX_TOOLWINDOW = 0x80;

        /// <summary>For windows that are not LunaForms (test windows, popups): hidden from the user in headless mode.</summary>
        public static void Apply(Form f)
        {
            if (!On) return;
            f.ShowInTaskbar = false;
            f.TopMost = false;
            f.Opacity = 0;
        }
    }
}
