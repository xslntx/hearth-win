using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// hearth.exe --skin-sheet DIR: one window with every skinned part in a known place (all states), saved as
    /// sheet.png / sheet-inactive.png with sheet.txt listing "name x y w h" in window pixels. tools\luna-compare.py
    /// re-renders the same parts from the extracted bitmaps and compares the pixels. A debugging aid.
    /// </summary>
    public static class SkinSheet
    {
        private sealed class Canvas : Control
        {
            public readonly List<string> Names = new List<string>();
            public readonly List<Rectangle> Rects = new List<Rectangle>();

            public Canvas()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            private void Add(string name, Rectangle r) { Names.Add(name); Rects.Add(r); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(BackColor);
                Names.Clear();
                Rects.Clear();
                int k = LunaSkin.K;
                int x = 0;
                // tab items: normal, hot, selected, disabled, focused
                for (int i = 0; i < 5; i++)
                {
                    Rectangle r = new Rectangle(x, 0, 54 * k, 21 * k);
                    LunaSkin.DrawPart(g, "tab.tabitem", "tabitem", i, r);
                    Add("tabitem" + i, r);
                    x += 56 * k;
                }
                x = 0;
                for (int i = 0; i < 3; i++)
                {
                    Rectangle r = new Rectangle(x, 26 * k, 90 * k, 28 * k);
                    LunaSkin.DrawPart(g, "start::button", "startbutton", i, r);
                    Add("startbutton" + i, r);
                    x += 94 * k;
                }
                Rectangle hd = new Rectangle(0, 58 * k, 120 * k, 18 * k);
                LunaSkin.DrawPart(g, "header.headeritem", "listviewheader", 0, hd);
                Add("header0", hd);
                Rectangle st = new Rectangle(126 * k, 58 * k, 150 * k, 20 * k);
                LunaSkin.DrawPart(g, "status", "statusbackground", 0, st);
                Add("status", st);
                Rectangle tb = new Rectangle(0, 82 * k, 280 * k, 30 * k);
                LunaSkin.DrawPart(g, "taskbar.backgroundbottom", "taskbarbackground", 0, tb);
                Add("taskbar", tb);
                Rectangle tt = new Rectangle(0, 140 * k, 80 * k, 20 * k);
                LunaSkin.DrawPart(g, "traynotifyhoriz::traynotify.background", "taskbartray", 0, tt);
                Add("tray", tt);
                for (int i = 0; i < 4; i++)
                {
                    Rectangle r = new Rectangle(i * 40 * k, 116 * k, 38 * k, 22 * k);
                    LunaSkin.DrawPart(g, "combobox.dropdownbutton", "combobutton", i, r);
                    Add("combobutton" + i, r);
                }
                Rectangle tp = new Rectangle(170 * k, 116 * k, 110 * k, 40 * k);
                LunaSkin.DrawPart(g, "taskband::toolbar.button", "taskbandbutton", 0, tp);
                Add("taskbandbutton0", tp);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        private static void CaptureAsIs(Form f, string path)
        {
            using (Bitmap b = new Bitmap(f.Width, f.Height))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    IntPtr hdc = g.GetHdc();
                    PrintWindow(f.Handle, hdc, 2);
                    g.ReleaseHdc(hdc);
                }
                b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        public static int Run(string dir, string[] args)
        {
            Dpi.Init();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string sch = Environment.GetEnvironmentVariable("HEARTH_SCHEME");
            string drk = Environment.GetEnvironmentVariable("HEARTH_DARK");
            Scheme.Apply(!string.IsNullOrEmpty(sch) ? sch : "msn", drk == "1");
            Luna.Recolor();
            Directory.CreateDirectory(dir);
            int k = LunaSkin.K;
            Color face = LunaSkin.Active ? LunaSkin.Sys("btnface", Luna.Panel) : Luna.Panel;
            List<string> lines = new List<string>();
            lines.Add("scheme " + Scheme.Name + " dark " + (Scheme.Dark ? 1 : 0) + " k " + k + " active " + (LunaSkin.Active ? 1 : 0));

            LunaForm other = new LunaForm();
            other.Text = "Inactive window";
            other.Icon = Luna.WindowIcon;
            other.ClientSize = new Size(200, 80);
            other.StartPosition = FormStartPosition.Manual;
            other.Location = new Point(700, 60);
            other.BackColor = face;
            other.Show();

            LunaForm f = new LunaForm();
            f.Text = "Luna parts";
            f.Icon = Luna.WindowIcon;
            f.BackColor = face;
            f.ClientSize = new Size(620 * k + 20, 330 * k);
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(10, 0);
            List<Control> items = new List<Control>();
            List<string> names = new List<string>();

            int y = 8 * k;
            // push buttons: normal, hot, pressed, default, disabled
            string[] bn = new string[] { "normal", "hot", "pressed", "default", "disabled" };
            for (int i = 0; i < 5; i++)
            {
                GlossButton b = new GlossButton();
                b.Text = "OK";
                b.Bounds = new Rectangle(8 * k + i * 64 * k, y, 60 * k, 23 * k);
                if (i == 1) b.ForceState(true, false);
                if (i == 2) b.ForceState(true, true);
                if (i == 3) b.NotifyDefault(true);
                if (i == 4) b.Enabled = false;
                f.Controls.Add(b);
                items.Add(b);
                names.Add("button_" + bn[i]);
            }
            y += 30 * k;
            for (int i = 0; i < 3; i++)
            {
                GlossButton b = new GlossButton();
                b.Text = "Call";
                b.Green = true;
                b.Bounds = new Rectangle(8 * k + i * 84 * k, y, (i == 2 ? 90 : 64) * k, (i == 2 ? 28 : 22) * k); if (i == 2) b.Text = "Answer";
                if (i == 1) b.ForceState(true, false);
                if (i == 2) b.ForceState(true, true);
                f.Controls.Add(b);
                items.Add(b);
                names.Add("call_" + bn[i]);
            }
            y += 32 * k;
            // check boxes and radio buttons: unchecked and checked, normal hot pressed disabled
            string[] sn = new string[] { "normal", "hot", "pressed", "disabled" };
            for (int row = 0; row < 4; row++)
            {
                for (int i = 0; i < 4; i++)
                {
                    LunaCheckBox c = new LunaCheckBox();
                    c.Radio = row >= 2;
                    c.Text = "";
                    c.Checked = row % 2 == 1;
                    c.Bounds = new Rectangle(8 * k + i * 30 * k, y + row * 20 * k, 20 * k, 18 * k);
                    if (i == 1) c.ForceState(true, false);
                    if (i == 2) c.ForceState(true, true);
                    if (i == 3) c.Enabled = false;
                    f.Controls.Add(c);
                    items.Add(c);
                    names.Add((row >= 2 ? "radio" : "check") + (row % 2 == 1 ? "_on_" : "_off_") + sn[i]);
                }
            }
            LunaCheckBox labelled = new LunaCheckBox();
            labelled.Text = "Show the time on each message";
            labelled.Checked = true;
            labelled.Bounds = new Rectangle(140 * k, y, 170 * k, 20 * k);
            f.Controls.Add(labelled);
            items.Add(labelled);
            names.Add("check_labelled");
            y += 84 * k;
            // scroll bars: normal, thumb hot, thumb pressed, up arrow pressed, disabled
            string[] scn = new string[] { "normal", "thumbhot", "thumbpressed", "uppressed", "disabled" };
            for (int i = 0; i < 5; i++)
            {
                LunaScrollBar sb = new LunaScrollBar();
                sb.Bounds = new Rectangle(8 * k + i * 24 * k, y, 17 * k, 100 * k);
                sb.Minimum = 0; sb.Maximum = 299; sb.LargeChange = 100; sb.SmallChange = 10;
                sb.Value = 60;
                if (i == 1) sb.ForceParts(2, -1);
                if (i == 2) sb.ForceParts(2, 2);
                if (i == 3) sb.ForceParts(0, 0);
                if (i == 4) sb.Enabled = false;
                f.Controls.Add(sb);
                items.Add(sb);
                names.Add("scroll_" + scn[i]);
            }
            for (int i = 0; i < 3; i++)
            {
                LunaProgress p = new LunaProgress();
                p.Bounds = new Rectangle(140 * k, y + i * 24 * k, 170 * k, 19 * k);
                p.Maximum = 100;
                p.Value = i == 0 ? 0 : i == 1 ? 50 : 100;
                f.Controls.Add(p);
                items.Add(p);
                names.Add("progress_" + (i == 0 ? "0" : i == 1 ? "50" : "100"));
            }
            LunaGroupBox gb = new LunaGroupBox();
            gb.Text = "Group box";
            gb.BackColor = face;
            gb.Bounds = new Rectangle(140 * k, y + 76 * k, 170 * k, 30 * k);
            f.Controls.Add(gb);
            items.Add(gb);
            names.Add("groupbox");
            y += 108 * k;
            LunaTabPane tp = new LunaTabPane();
            tp.BackColor = face;
            tp.Bounds = new Rectangle(330 * k, 176 * k, 100 * k, 40 * k);
            f.Controls.Add(tp);
            items.Add(tp);
            names.Add("tabpane");
            Canvas cv = new Canvas();
            cv.BackColor = face;
            cv.Bounds = new Rectangle(330 * k, 8 * k, 280 * k, 160 * k);
            // the canvas is placed last, below the other items
            f.ClientSize = new Size(620 * k + 20, y + 4 * k);
            f.Controls.Add(cv);

            foreach (Control c in f.Controls) c.TabStop = false;
            f.Show();
            other.Show();
            f.Activate();
            for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(60); }
            f.Activate();
            for (int i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(60); }

            for (int i = 0; i < items.Count; i++)
            {
                Rectangle r = items[i].Bounds;
                lines.Add(names[i] + " " + r.X + " " + r.Y + " " + r.Width + " " + r.Height);
            }
            Shots.Capture(f, Path.Combine(dir, "sheet.png"));
            Rectangle cb = cv.Bounds;
            for (int i = 0; i < cv.Names.Count; i++)
            {
                Rectangle r = cv.Rects[i];
                lines.Add(cv.Names[i] + " " + (cb.X + r.X) + " " + (cb.Y + r.Y) + " " + r.Width + " " + r.Height);
            }
            lines.Add("window " + f.Width + " " + f.Height);
            // f is the active window: the second one is captured as it is, inactive
            for (int i = 0; i < 4; i++) { Application.DoEvents(); Thread.Sleep(60); }
            CaptureAsIs(other, Path.Combine(dir, "sheet-inactive.png"));
            lines.Add("inactive " + other.Width + " " + other.Height);
            File.WriteAllText(Path.Combine(dir, "sheet.txt"), string.Join("\n", lines.ToArray()), Encoding.ASCII);
            f.Close();
            other.Close();
            return 0;
        }
    }
}
