using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Hearth.App
{
    /// <summary>Where the client keeps its files: %APPDATA%\Hearth (override with HEARTH_DATA).</summary>
    public static class Paths
    {
        /// <summary>Appends a line to %APPDATA%\Hearth\client.log (diagnostics; never contains message text).</summary>
        public static void Log(string line)
        {
            try
            {
                File.AppendAllText(Path.Combine(Dir, "client.log"), DateTime.Now.ToString("s") + "  " + line + Environment.NewLine);
            }
            catch (Exception)
            {
            }
        }

        public static string Dir
        {
            get
            {
                string over = Environment.GetEnvironmentVariable("HEARTH_DATA");
                string d = !string.IsNullOrEmpty(over)
                    ? over
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Hearth");
                Directory.CreateDirectory(d);
                return d;
            }
        }
    }

    /// <summary>
    /// A flat key=value settings file. Plain text on purpose: it can be read by
    /// hand and survives upgrades. Secrets (the session cookie) are stored
    /// DPAPI-protected, never in the clear.
    /// </summary>
    public sealed class Settings
    {
        private readonly Dictionary<string, string> values = new Dictionary<string, string>();
        private readonly string path;

        public Settings(string path)
        {
            this.path = path;
            Load();
        }

        public static Settings Open()
        {
            return new Settings(Path.Combine(Paths.Dir, "settings.ini"));
        }

        private void Load()
        {
            if (!File.Exists(path))
            {
                return;
            }
            try
            {
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0 && !line.StartsWith("#"))
                    {
                        values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1);
                    }
                }
            }
            catch (IOException)
            {
            }
        }

        public void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Hearth for Windows settings");
                List<string> keys = new List<string>(values.Keys);
                keys.Sort();
                foreach (string k in keys)
                {
                    sb.Append(k).Append('=').AppendLine(values[k]);
                }
                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        public string Get(string key, string fallback)
        {
            string v;
            return values.TryGetValue(key, out v) ? v : fallback;
        }

        public void Set(string key, string value)
        {
            values[key] = value;
        }

        public bool GetBool(string key, bool fallback)
        {
            string v;
            if (!values.TryGetValue(key, out v))
            {
                return fallback;
            }
            return v == "1";
        }

        public void SetBool(string key, bool value)
        {
            values[key] = value ? "1" : "0";
        }

        public int GetInt(string key, int fallback)
        {
            string v;
            int n;
            return values.TryGetValue(key, out v) && int.TryParse(v, out n) ? n : fallback;
        }

        public List<string> Keys()
        {
            return new List<string>(values.Keys);
        }

        public void Remove(string key)
        {
            values.Remove(key);
        }

        // ---- options the Options dialog edits

        public bool CloseToTray { get { return GetBool("opt.closeToTray", true); } set { SetBool("opt.closeToTray", value); } }
        public bool BalloonNotify { get { return GetBool("opt.balloon", true); } set { SetBool("opt.balloon", value); } }
        public bool SoundMessage { get { return GetBool("opt.soundMessage", true); } set { SetBool("opt.soundMessage", value); } }
        public bool SoundNudge { get { return GetBool("opt.soundNudge", true); } set { SetBool("opt.soundNudge", value); } }
        public bool SoundOnline { get { return GetBool("opt.soundOnline", true); } set { SetBool("opt.soundOnline", value); } }
        public bool FlashTaskbar { get { return GetBool("opt.flash", true); } set { SetBool("opt.flash", value); } }
        public bool StartWithWindows { get { return GetBool("opt.startup", false); } set { SetBool("opt.startup", value); } }
        public bool AutoUpdate { get { return GetBool("opt.autoUpdate", true); } set { SetBool("opt.autoUpdate", value); } }
        public bool StartMinimized { get { return GetBool("opt.startMinimized", false); } set { SetBool("opt.startMinimized", value); } }
        public bool BalloonPreview { get { return GetBool("opt.balloonPreview", true); } set { SetBool("opt.balloonPreview", value); } }
        public bool QuietWhenBusy { get { return GetBool("opt.quietBusy", true); } set { SetBool("opt.quietBusy", value); } }
        public int SoundStyle { get { return GetInt("opt.soundStyle", 0); } set { Set("opt.soundStyle", value.ToString()); } }
        public int SoundVolume { get { return GetInt("opt.soundVolume", 70); } set { Set("opt.soundVolume", value.ToString()); } }
        public bool ShowTimestamps { get { return GetBool("opt.timestamps", true); } set { SetBool("opt.timestamps", value); } }
        /// <summary>Which camera mode to ask for (Hearth.Calls.CamQuality): 0 auto, 1 high, 2 standard, 3 data saver.</summary>
        public int CamQuality { get { return GetInt("call.camQuality", 0); } set { Set("call.camQuality", value.ToString()); } }

        // ---- remembered window geometry: "x,y,w,h"

        public void SaveBounds(string name, System.Drawing.Rectangle r, bool maximized)
        {
            Set("win." + name, r.X + "," + r.Y + "," + r.Width + "," + r.Height + (maximized ? ",max" : ""));
        }

        /// <summary>The saved rectangle, or Empty. It is checked against the screens so a window can never be restored off screen.</summary>
        public System.Drawing.Rectangle LoadBounds(string name, out bool maximized)
        {
            maximized = false;
            string v = Get("win." + name, "");
            if (v.Length == 0)
            {
                return System.Drawing.Rectangle.Empty;
            }
            string[] p = v.Split(',');
            int x, y, w, h;
            if (p.Length < 4 || !int.TryParse(p[0], out x) || !int.TryParse(p[1], out y) ||
                !int.TryParse(p[2], out w) || !int.TryParse(p[3], out h))
            {
                return System.Drawing.Rectangle.Empty;
            }
            maximized = p.Length > 4 && p[4] == "max";
            System.Drawing.Rectangle r = new System.Drawing.Rectangle(x, y, w, h);
            foreach (System.Windows.Forms.Screen s in System.Windows.Forms.Screen.AllScreens)
            {
                System.Drawing.Rectangle inter = System.Drawing.Rectangle.Intersect(s.WorkingArea, r);
                if (inter.Width >= 100 && inter.Height >= 60)
                {
                    return r;
                }
            }
            return System.Drawing.Rectangle.Empty;
        }
    }
}

namespace Hearth.App
{
    /// <summary>The certificates the user has pinned, kept in settings as tls.pin.HOST=fingerprint.</summary>
    public static class PinStore
    {
        public static void Reload(Settings settings)
        {
            System.Collections.Generic.Dictionary<string, string> pins = new System.Collections.Generic.Dictionary<string, string>();
            foreach (string k in settings.Keys())
            {
                if (k.StartsWith("tls.pin.")) pins[k.Substring(8)] = settings.Get(k, "");
            }
            Hearth.Net.Transport.Pins = pins;
        }
    }
}
