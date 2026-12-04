using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Hearth.App
{
    /// <summary>One person who can sign in with a click: the server's single-use secret for this device (never the password) and what is needed to draw the tile.</summary>
    public sealed class RememberedPerson
    {
        public string Server = "";
        public string Id = "";       // the server's public id for this remembered device
        public string Token = "";    // the secret, replaced by a new one on every use
        public string Username = "";
        public string DisplayName = "";
        public string AvatarColor = "#7c6cff";
        public byte[] Avatar;        // a small PNG, or null for the plain tile
        public long LastUsed;        // Unix milliseconds
    }

    /// <summary>
    /// The people remembered on this Windows account, like the tiles of the Windows XP logon screen. They live in the client's settings file as
    /// one value that is encrypted with DPAPI for the current Windows user (ProtectedData, CurrentUser scope; DPAPI is part of Windows 2000 and
    /// later, so XP has it): another Windows user, or a copy of the file on another machine, reads nothing. Before encryption the value is one
    /// line per person with every field in base64.
    /// </summary>
    public static class Remembered
    {
        private static readonly object gate = new object();
        private const string Key = "people.v1";

        /// <summary>The settings the people are kept in (the application's own, so its saves keep them).</summary>
        public static Settings Store;

        private static Settings Open() { return Store != null ? Store : Settings.Open(); }

        private static string Lock(string plain)
        {
            return "D:" + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));
        }

        private static string Unlock(string stored)
        {
            try
            {
                if (stored.StartsWith("D:")) return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored.Substring(2)), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) { Paths.Log("remembered people could not be unlocked: " + ex.GetType().Name + " " + ex.Message); }
            return "";
        }

        private static string B(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
        private static string U(string s) { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }

        /// <summary>Most recently used first.</summary>
        public static List<RememberedPerson> List()
        {
            lock (gate) { return Read(Open()); }
        }

        /// <summary>The raw stored text (for the self-test: it must not show the secrets).</summary>
        public static string StoredText() { lock (gate) { return Open().Get(Key, ""); } }

        private static List<RememberedPerson> Read(Settings st)
        {
            List<RememberedPerson> l = new List<RememberedPerson>();
            try
            {
                string text = Unlock(st.Get(Key, ""));
                foreach (string line in text.Split('\n'))
                {
                    // Not Trim(): a person without a picture ends in an empty field, and Trim() would eat that tab and drop the person.
                    string[] f = line.TrimEnd('\r', '\n').Split('\t');
                    if (f.Length < 8) continue;
                    RememberedPerson p = new RememberedPerson();
                    p.Server = U(f[0]); p.Id = U(f[1]); p.Token = U(f[2]); p.Username = U(f[3]); p.DisplayName = U(f[4]); p.AvatarColor = U(f[5]);
                    long.TryParse(U(f[6]), out p.LastUsed);
                    p.Avatar = f[7].Length > 0 ? Convert.FromBase64String(f[7]) : null;
                    l.Add(p);
                }
            }
            catch (Exception ex) { Paths.Log("remembered people could not be read: " + ex.Message); }
            l.Sort(delegate(RememberedPerson a, RememberedPerson b) { return b.LastUsed.CompareTo(a.LastUsed); });
            return l;
        }

        private static void Write(Settings st, List<RememberedPerson> l)
        {
            StringBuilder sb = new StringBuilder();
            foreach (RememberedPerson p in l)
                sb.Append(B(p.Server)).Append('\t').Append(B(p.Id)).Append('\t').Append(B(p.Token)).Append('\t').Append(B(p.Username)).Append('\t')
                  .Append(B(p.DisplayName)).Append('\t').Append(B(p.AvatarColor)).Append('\t').Append(B(p.LastUsed.ToString())).Append('\t')
                  .Append(p.Avatar != null ? Convert.ToBase64String(p.Avatar) : "").Append('\n');
            if (l.Count == 0) st.Remove(Key); else st.Set(Key, Lock(sb.ToString()));
            st.Save();
        }

        /// <summary>Adds or replaces the person (one tile per account on a server).</summary>
        public static void Save(RememberedPerson p)
        {
            lock (gate)
            {
                Settings st = Open();
                List<RememberedPerson> l = Read(st);
                RememberedPerson old = null;
                foreach (RememberedPerson q in l) if (q.Server == p.Server && q.Username == p.Username) old = q;
                if (old != null) { l.Remove(old); if (p.Avatar == null) p.Avatar = old.Avatar; }
                l.Add(p);
                Write(st, l);
            }
        }

        /// <summary>Stores the new secret a sign-in returned (the old one no longer works).</summary>
        public static void Rotate(string server, string id, string newToken, long usedAt)
        {
            lock (gate)
            {
                Settings st = Open();
                List<RememberedPerson> l = Read(st);
                foreach (RememberedPerson q in l) if (q.Server == server && q.Id == id) { q.Token = newToken; q.LastUsed = usedAt; }
                Write(st, l);
            }
        }

        public static void Remove(string server, string id)
        {
            lock (gate)
            {
                Settings st = Open();
                List<RememberedPerson> l = Read(st);
                l.RemoveAll(delegate(RememberedPerson q) { return q.Server == server && q.Id == id; });
                Write(st, l);
            }
        }

        public static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds; }
    }
}
