using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Hearth.Calls
{
    /// <summary>Grabs the primary screen with GDI (works from XP to 11) as top-down BGRA, scaled down to at most maxWidth.</summary>
    public static class ScreenGrabber
    {
        public static byte[] Grab(int maxWidth, out int width, out int height)
        {
            Rectangle b = Screen.PrimaryScreen.Bounds;
            double sc = Math.Min(1.0, (double)maxWidth / b.Width);
            width = Math.Max(2, ((int)(b.Width * sc)) & ~1);
            height = Math.Max(2, ((int)(b.Height * sc)) & ~1);
            using (Bitmap full = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(full)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                using (Bitmap small = new Bitmap(width, height, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(small))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                        g.DrawImage(full, new Rectangle(0, 0, width, height));
                    }
                    BitmapData bd = small.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        byte[] outb = new byte[width * height * 4];
                        for (int y = 0; y < height; y++) Marshal.Copy((IntPtr)((long)bd.Scan0 + (long)y * bd.Stride), outb, y * width * 4, width * 4);
                        return outb;
                    }
                    finally { small.UnlockBits(bd); }
                }
            }
        }
    }
}
