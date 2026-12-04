using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// Display scaling. The process is made DPI aware at start-up (SetProcessDPIAware,
    /// Windows Vista and later; on XP the call does not exist and is skipped, XP users
    /// who set a larger font size get the usual unaware behaviour). Everything drawn by
    /// hand or laid out in code multiplies its pixel constants by Dpi.Factor; fonts are
    /// declared in points, so Windows scales them itself when the process is aware.
    ///
    /// HEARTH_DPI (a percentage such as 150) overrides the factor, to check the layout at
    /// 125, 150 or 200 percent on a machine that is set to something else. In that case
    /// fonts are scaled by hand too, so the result matches a real display at that scale.
    /// </summary>
    public static class Dpi
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        /// <summary>Layout scale: 1.0 at 96 dpi, 1.5 at 144 dpi.</summary>
        public static double Factor = 1.0;
        /// <summary>Extra scale applied to point sizes (only differs from 1 when HEARTH_DPI overrides the system).</summary>
        public static double FontFactor = 1.0;
        public static bool Aware;

        private static bool done;

        public static void Init()
        {
            if (done) return;
            done = true;
            try
            {
                Aware = SetProcessDPIAware();
            }
            catch (EntryPointNotFoundException)
            {
                Aware = false; // Windows XP: no such function
            }
            catch (DllNotFoundException)
            {
                Aware = false;
            }
            double system = 1.0;
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    system = g.DpiX / 96.0;
                }
            }
            catch (Exception)
            {
            }
            Factor = system;
            string over = Environment.GetEnvironmentVariable("HEARTH_DPI");
            int pct;
            if (!string.IsNullOrEmpty(over) && int.TryParse(over, out pct) && pct >= 75 && pct <= 400)
            {
                Factor = pct / 100.0;
                FontFactor = Factor / system;
            }
        }

        public static int S(int v)
        {
            return (int)Math.Round(v * Factor);
        }

        public static float S(float v)
        {
            return (float)(v * Factor);
        }

        public static Size S(Size s)
        {
            return new Size(S(s.Width), S(s.Height));
        }

        public static Point S(Point p)
        {
            return new Point(S(p.X), S(p.Y));
        }

        public static Rectangle S(Rectangle r)
        {
            return new Rectangle(S(r.X), S(r.Y), S(r.Width), S(r.Height));
        }

        public static Rectangle S(int x, int y, int w, int h)
        {
            return new Rectangle(S(x), S(y), S(w), S(h));
        }

        /// <summary>Scale a control tree built with 96-dpi coordinates (position, size and minimum size).</summary>
        public static void Apply(Form f)
        {
            if (Math.Abs(Factor - 1.0) < 0.01) return;
            Size min = f.MinimumSize;
            f.Scale(new SizeF((float)Factor, (float)Factor));
            if (!min.IsEmpty) f.MinimumSize = S(min);
        }
    }
}
