using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Hearth.Legacy
{
    /// <summary>MJPEG: every video frame is one JPEG, written and read with GDI+ (present on XP SP2 and later; the base library only).</summary>
    public static class Jpeg
    {
        private static ImageCodecInfo codec;

        public static byte[] Encode(Image img, long quality)
        {
            if (codec == null)
                foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if (c.MimeType == "image/jpeg") codec = c;
            using (EncoderParameters ep = new EncoderParameters(1))
            {
                ep.Param[0] = new EncoderParameter(Encoder.Quality, quality);
                MemoryStream ms = new MemoryStream();
                img.Save(ms, codec, ep);
                return ms.ToArray();
            }
        }

        /// <summary>BGRA frame to a JPEG scaled down to at most width x height.</summary>
        public static byte[] EncodeBgra(byte[] bgra, int w, int h, int maxW, int maxH, long quality)
        {
            // A big camera picture (720p, 1080p) is first reduced by a whole factor with four samples per block: far cheaper than GDI+'s
            // high-quality filter on millions of pixels, and this runs on the capture thread, where every millisecond is a dropped picture.
            int f = Math.Min(w / Math.Max(1, maxW), h / Math.Max(1, maxH));
            if (f >= 2)
            {
                int dw = w / f, dh = h / f, half = f / 2;
                byte[] small = new byte[dw * dh * 4];
                for (int y = 0; y < dh; y++)
                {
                    int sy = y * f;
                    int r0 = sy * w * 4, r1 = (sy + half) * w * 4;
                    for (int x = 0; x < dw; x++)
                    {
                        int sx = x * f * 4, sx2 = (x * f + half) * 4, o = (y * dw + x) * 4;
                        small[o] = (byte)((bgra[r0 + sx] + bgra[r0 + sx2] + bgra[r1 + sx] + bgra[r1 + sx2]) >> 2);
                        small[o + 1] = (byte)((bgra[r0 + sx + 1] + bgra[r0 + sx2 + 1] + bgra[r1 + sx + 1] + bgra[r1 + sx2 + 1]) >> 2);
                        small[o + 2] = (byte)((bgra[r0 + sx + 2] + bgra[r0 + sx2 + 2] + bgra[r1 + sx + 2] + bgra[r1 + sx2 + 2]) >> 2);
                        small[o + 3] = 255;
                    }
                }
                return EncodeBgra(small, dw, dh, maxW, maxH, quality);
            }
            using (Bitmap full = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                BitmapData bd = full.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try { for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(bgra, y * w * 4, (IntPtr)((long)bd.Scan0 + (long)y * bd.Stride), w * 4); }
                finally { full.UnlockBits(bd); }
                double sc = Math.Min(1.0, Math.Min((double)maxW / w, (double)maxH / h));
                if (sc >= 1.0) return Encode(full, quality);
                using (Bitmap small = new Bitmap(Math.Max(1, (int)(w * sc)), Math.Max(1, (int)(h * sc))))
                {
                    using (Graphics g = Graphics.FromImage(small))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                        g.DrawImage(full, new Rectangle(0, 0, small.Width, small.Height));
                    }
                    return Encode(small, quality);
                }
            }
        }

        public static Bitmap Decode(byte[] jpeg)
        {
            using (MemoryStream ms = new MemoryStream(jpeg))
            using (Image i = Image.FromStream(ms)) return new Bitmap(i);
        }
    }
}
