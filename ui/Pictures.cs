using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Model;
using Hearth.Net;

namespace Hearth.UI
{
    /// <summary>
    /// Profile pictures and inline attachment images, fetched in the background and
    /// cached. GDI+ decodes PNG, JPEG, GIF and BMP; formats it cannot decode (WebP)
    /// stay a file chip.
    /// </summary>
    public static class Pictures
    {
        public static Control Owner;
        public static event EventHandler Loaded;

        private static readonly Dictionary<string, Image> images = new Dictionary<string, Image>();
        private static readonly Dictionary<string, bool> state = new Dictionary<string, bool>(); // true = loading, false = failed
        private static readonly object gate = new object();

        public static void Clear()
        {
            lock (gate)
            {
                images.Clear();
                state.Clear();
                previewCache.Clear();
                previewLoading.Clear();
                previewGeneration++;
            }
        }

        public static void NotifyLoaded()
        {
            Raise();
        }

        private static void Raise()
        {
            Control o = Owner;
            if (o == null || o.IsDisposed || !o.IsHandleCreated) return;
            try
            {
                o.BeginInvoke(new MethodInvoker(delegate
                {
                    EventHandler h = Loaded;
                    if (h != null) h(null, EventArgs.Empty);
                }));
            }
            catch (InvalidOperationException)
            {
            }
        }

        public static Image Avatar(Session s, UserInfo u)
        {
            if (u == null || u.Avatar.Length == 0) return null;
            return Get(u.Avatar, 160, delegate
            {
                return s.AvatarBytes(u.Avatar);
            });
        }

        /// <summary>The decoded picture, null while loading or when it cannot be shown. failed is set for the latter.</summary>
        public static Image Attachment(Session s, Msg m, Attachment a, out bool failed)
        {
            string key = "att:" + a.Id;
            lock (gate)
            {
                bool loading;
                if (!images.ContainsKey(key) && state.TryGetValue(key, out loading) && !loading)
                {
                    failed = true;
                    return null;
                }
            }
            failed = false;
            return Get(key, 520, delegate
            {
                string mime;
                return s.FetchAttachment(m, a, out mime);
            });
        }

        private static readonly LinkPreviewCache previewCache = new LinkPreviewCache();
        private static readonly Dictionary<string, bool> previewLoading = new Dictionary<string, bool>();
        private static int previewGeneration;

        /// <summary>The preview for a URL once the server has answered (empty title/description/image when it has none).</summary>
        public static LinkPreview Preview(Session s, string url, out bool known)
        {
            string key = s.Api.BaseUrl + "\n" + url;
            int generation;
            lock (gate)
            {
                LinkPreview p;
                if (previewCache.TryGet(key, out p)) { known = true; return p; }
                known = false;
                if (previewLoading.ContainsKey(key)) return null;
                previewLoading[key] = true;
                generation = previewGeneration;
            }
            ThreadPool.QueueUserWorkItem(new WaitCallback(delegate(object o)
            {
                LinkPreview p;
                try { p = s.PreviewFor(url); }
                catch (Exception) { p = new LinkPreview(); }
                lock (gate)
                {
                    if (generation != previewGeneration) return;
                    previewCache.Set(key, p); previewLoading.Remove(key);
                }
                Raise();
            }));
            return null;
        }

        public static Image External(Session s, string url, out bool failed)
        {
            string key = "ext:" + url;
            lock (gate)
            {
                bool loading;
                if (!images.ContainsKey(key) && state.TryGetValue(key, out loading) && !loading) { failed = true; return null; }
            }
            failed = false;
            return Get(key, 320, delegate { return s.FetchExternal(url); });
        }

        /// <summary>
        /// Rotates and mirrors a decoded picture to match EXIF orientation tag 0x0112. Phones write the camera's
        /// rotation there instead of turning the pixels, and GDI+ honours neither, so portrait photos arrived sideways.
        /// </summary>
        private static void ApplyOrientation(Bitmap bmp, Image source)
        {
            int orientation = 1;
            try
            {
                System.Drawing.Imaging.PropertyItem tag = null;
                foreach (int id in source.PropertyIdList)
                {
                    if (id == 0x0112) { tag = source.GetPropertyItem(0x0112); break; }
                }
                if (tag != null && tag.Value != null && tag.Value.Length >= 2) orientation = tag.Value[0];
            }
            catch (Exception) { return; } // no metadata, or a decoder that refuses it: leave the picture alone
            switch (orientation)
            {
                case 2: bmp.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
                case 3: bmp.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 4: bmp.RotateFlip(RotateFlipType.Rotate180FlipX); break;
                case 5: bmp.RotateFlip(RotateFlipType.Rotate90FlipX); break;
                case 6: bmp.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 7: bmp.RotateFlip(RotateFlipType.Rotate270FlipX); break;
                case 8: bmp.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
        }

        private delegate byte[] Fetcher();

        private static Image Get(string key, int maxSide, Fetcher fetch)
        {
            lock (gate)
            {
                Image img;
                if (images.TryGetValue(key, out img)) return img;
                bool loading;
                if (state.TryGetValue(key, out loading)) return null;
                state[key] = true;
            }
            ThreadPool.QueueUserWorkItem(new WaitCallback(delegate(object o)
            {
                Image result = null;
                try
                {
                    byte[] data = fetch();
                    using (MemoryStream ms = new MemoryStream(data))
                    using (Image raw = Image.FromStream(ms))
                    {
                        int w = raw.Width, h = raw.Height;
                        double scale = Math.Min(1.0, (double)maxSide / Math.Max(w, h));
                        int nw = Math.Max(1, (int)(w * scale)), nh = Math.Max(1, (int)(h * scale));
                        Bitmap bmp = new Bitmap(nw, nh);
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(raw, 0, 0, nw, nh);
                        }
                        // Phones store the picture upright in the pixels and put the camera's rotation in EXIF tag
                        // 0x0112. GDI+ ignores it, so a photo taken in portrait came out lying on its side.
                        ApplyOrientation(bmp, raw);
                        result = bmp;
                    }
                }
                catch (Exception ex)
                {
                    result = null;
                    Hearth.App.Paths.Log("picture " + key + " failed: " + ex.GetType().Name + " " + ex.Message);
                }
                lock (gate)
                {
                    if (result != null)
                    {
                        images[key] = result;
                        state.Remove(key);
                    }
                    else
                    {
                        state[key] = false;
                    }
                }
                Raise();
            }));
            return null;
        }
    }
}

