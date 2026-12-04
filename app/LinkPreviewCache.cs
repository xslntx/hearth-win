using System;
using System.Collections.Generic;
using Hearth.Model;

namespace Hearth.App
{
    public delegate DateTime PreviewClock();

    /// <summary>A failed request is temporary: do not keep a missing preview until the application exits.</summary>
    public sealed class LinkPreviewCache
    {
        private sealed class Entry { public LinkPreview Value; public DateTime Expires; }
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
        private readonly PreviewClock clock;
        private readonly object gate = new object();
        public LinkPreviewCache() : this(new PreviewClock(delegate { return DateTime.UtcNow; })) { }
        public LinkPreviewCache(PreviewClock clock) { this.clock = clock; }
        public int Count { get { lock (gate) return entries.Count; } }
        public bool TryGet(string key, out LinkPreview preview)
        {
            lock (gate)
            {
                Entry entry;
                if (entries.TryGetValue(key, out entry) && entry.Expires > clock()) { preview = entry.Value; return true; }
                entries.Remove(key); preview = null; return false;
            }
        }
        public void Set(string key, LinkPreview preview)
        {
            if (preview == null) preview = new LinkPreview();
            lock (gate)
            {
                bool useful = preview.Title.Length > 0 || preview.Description.Length > 0 || preview.Image.Length > 0;
                entries[key] = new Entry(); entries[key].Value = preview;
                entries[key].Expires = clock().AddSeconds(useful ? 15 * 60 : 30);
                while (entries.Count > 256)
                {
                    string oldest = null;
                    foreach (string k in entries.Keys) { oldest = k; break; }
                    if (oldest != null) entries.Remove(oldest);
                }
            }
        }
        public void Clear() { lock (gate) entries.Clear(); }
    }
}
