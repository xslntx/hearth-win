using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Hearth.Model;

namespace Hearth.App
{
    /// <summary>
    /// hearth.exe --seed-demo SERVER: fills a scratch server with a believable
    /// conversation (replies, reactions, an edit, pictures, a file, an encrypted
    /// group) so the windows can be reviewed with real content. Writes to the server
    /// you name, so never point it at production.
    /// </summary>
    public static class DemoSeed
    {
        private static string MakeAvatar(string letter, Color c)
        {
            string path = Path.Combine(Path.GetTempPath(), "hearth-avatar-" + letter + ".png");
            using (Bitmap bmp = new Bitmap(256, 256))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (System.Drawing.Drawing2D.LinearGradientBrush br = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 256, 256), Color.White, c, 60f))
                        g.FillRectangle(br, 0, 0, 256, 256);
                    using (Font f = new Font("Trebuchet MS", 120, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(letter, f, Brushes.White, new RectangleF(0, 0, 256, 256), sf);
                    }
                }
                bmp.Save(path, ImageFormat.Png);
            }
            return path;
        }

        public static int Run(string server)
        {
            Session a = new Session(server);
            a.SignIn("me", "password123");
            a.Load();
            Session b = ProtocolSelfTest.SecondSession(server, "me", "password123");
            b.Load();
            RoomInfo dm = a.OpenDm(b.Me.Id);
            a.OpenRoom(dm.Id, 10);
            b.OpenRoom(dm.Id, 10);

            a.SetAvatar(MakeAvatar("M", Color.FromArgb(70, 130, 220)));
            b.SetAvatar(MakeAvatar("A", Color.FromArgb(220, 110, 90)));
            Msg m1 = b.SendText(dm.Id, "Hey! Did you see the new butterfly?", null);
            Msg m2 = a.SendText(dm.Id, "Yes, it looks great 😊", null);
            Msg m3 = b.SendText(dm.Id, "It does. I also wrote a much longer message on purpose, to check that the bubbles wrap at a sensible width and that the text stays readable when a sentence runs across several lines of the conversation window.", null);
            Msg m4 = a.SendText(dm.Id, "Replying to the long one: wrapping looks right to me.", m3.Id);
            b.React(m2, "❤️");
            b.React(m2, "👍");
            a.React(m3, "👍");
            Msg m5 = a.SendText(dm.Id, "Typo here", null);
            a.Edit(m5, "Typo fixed here");

            string png = Path.Combine(Path.GetTempPath(), "hearth-demo.png");
            using (Bitmap bmp = new Bitmap(420, 240))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    using (System.Drawing.Drawing2D.LinearGradientBrush br = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 420, 240), Color.FromArgb(120, 190, 255), Color.FromArgb(20, 80, 190), 45f))
                    {
                        g.FillRectangle(br, 0, 0, 420, 240);
                    }
                    using (Font f = new Font("Trebuchet MS", 28, FontStyle.Bold))
                    {
                        g.DrawString("A picture", f, Brushes.White, 20, 90);
                    }
                }
                bmp.Save(png, ImageFormat.Png);
            }
            b.SendFile(dm.Id, png, "look at this");
            string doc = Path.Combine(Path.GetTempPath(), "notes.txt");
            File.WriteAllText(doc, "meeting notes\r\n");
            a.SendFile(dm.Id, doc, null);
            b.SendText(dm.Id, "Thanks, got the notes. 🎉🦋 Link: https://example.com/", null);

            // an encrypted group
            a.Keys.Ensure(a.Api, true);
            b.Keys.Ensure(b.Api, false);
            a.Keys.Ensure(a.Api, false);
            b.Keys.Ensure(b.Api, false);
            List<string> ids = new List<string>();
            ids.Add(b.Me.Id);
            RoomInfo enc = a.CreateGroup("Secret plans", ids, true);
            a.OpenRoom(enc.Id, 10);
            b.OpenRoom(enc.Id, 10);
            Msg e1 = a.SendText(enc.Id, "This room is end-to-end encrypted.", null);
            b.SendText(enc.Id, "The server only sees ciphertext. 🔒", e1.Id);
            a.SendFile(enc.Id, png, "encrypted picture");

            RoomInfo plain = a.CreateGroup("Weekend plans", ids, false);
            a.OpenRoom(plain.Id, 10);
            b.OpenRoom(plain.Id, 10);
            Msg g1 = a.SendText(plain.Id, "Anyone up for a hike on Saturday? 🥾☀️", null);
            b.SendText(plain.Id, "Count me in! I'll bring snacks 🍎🥪", g1.Id);
            a.SendText(plain.Id, "Meet at the trailhead at nine.", null);

            a.Nudge(dm.Id);
            Console.WriteLine("seeded " + server + ": DM " + dm.Id + ", group " + enc.Id);
            return 0;
        }
    }
}
