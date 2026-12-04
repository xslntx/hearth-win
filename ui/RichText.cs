using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Hearth.UI
{
    public sealed class RichItem
    {
        public string Text = "";          // for text items
        public string EmojiFile = "";     // for emoji items
        public string Link = "";          // URL when this word is a link
        public int Start;                 // index of the first character in the source string
        public int Length;                // number of source characters covered
        public Rectangle Rect;            // relative to the block origin
        public bool IsEmoji { get { return EmojiFile.Length > 0; } }
        public int Line;
    }

    public sealed class RichLine
    {
        public int Top;
        public int Height;
        public int Start;                 // source index at the start of the line
        public int End;                   // source index after the last character on it
        public List<RichItem> Items = new List<RichItem>();
    }

    /// <summary>
    /// Text laid out by hand so colour emoji can sit inline with it: words are measured and
    /// drawn with GDI (TextRenderer, crisp ClearType), emoji are GDI+ images, and a line
    /// wraps at spaces (or inside a word that is wider than the block). URLs become links.
    /// The same layout drives the message bubbles and the composer.
    /// </summary>
    public sealed class RichBlock
    {
        public readonly List<RichLine> Lines = new List<RichLine>();
        public Size Size;
        public string Source = "";
        public Font Font;
        public int EmojiSize;
        public int LineHeight;

        private static readonly Regex UrlRx = new Regex(@"^(https?://[^\s<>""]+|www\.[^\s<>""]+)$", RegexOptions.IgnoreCase);
        private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.Left | TextFormatFlags.Top;

        private static readonly Dictionary<Font, Font> underline = new Dictionary<Font, Font>();

        public static Font UnderlineOf(Font f)
        {
            lock (underline)
            {
                Font u;
                if (!underline.TryGetValue(f, out u))
                {
                    u = new Font(f, f.Style | FontStyle.Underline);
                    underline[f] = u;
                }
                return u;
            }
        }

        public static int Measure(string text, Font f)
        {
            if (text.Length == 0) return 0;
            // Measure with sentinels so GDI does not drop leading or trailing spaces.
            int with = TextRenderer.MeasureText("|" + text + "|", f, new Size(100000, 1000), Flags).Width;
            int bars = TextRenderer.MeasureText("||", f, new Size(100000, 1000), Flags).Width;
            return Math.Max(0, with - bars);
        }

        public static RichBlock Layout(string text, Font font, int maxWidth, bool links)
        {
            RichBlock b = new RichBlock();
            b.Source = text;
            b.Font = font;
            int fh = font.Height;
            b.EmojiSize = (int)Math.Round(fh * 1.15);
            b.LineHeight = Math.Max(fh, b.EmojiSize) + 1;
            if (maxWidth < 20) maxWidth = 20;
            int spaceW = Math.Max(1, Measure(" ", font));

            RichLine line = NewLine(b, 0);
            int x = 0;
            int i = 0;
            int n = text.Length;
            while (i < n)
            {
                char c = text[i];
                if (c == '\r') { i++; continue; }
                if (c == '\n')
                {
                    line.End = i;
                    i++;
                    line = NewLine(b, i);
                    x = 0;
                    continue;
                }
                if (c == ' ' || c == '\t')
                {
                    int s = i;
                    while (i < n && (text[i] == ' ' || text[i] == '\t')) i++;
                    int w = spaceW * (i - s);
                    if (x > 0 && x + w > maxWidth)
                    {
                        // trailing spaces never force a wrap, but they must not start a line
                        line.End = i;
                        line = NewLine(b, i);
                        x = 0;
                    }
                    else if (x > 0)
                    {
                        AddItem(line, new RichItem(), " ", null, s, i - s, x, w, b);
                        x += w;
                        line.End = i;
                    }
                    else
                    {
                        // leading spaces on a line keep their width (indentation the user typed)
                        AddItem(line, new RichItem(), " ", null, s, i - s, x, w, b);
                        x += w;
                        line.End = i;
                    }
                    continue;
                }
                int clen = Emoji.ClusterLength(text, i);
                if (clen > 0)
                {
                    string seq = text.Substring(i, clen);
                    string file = Emoji.FileFor(seq);
                    if (file != null && !Emoji.Unavailable(file))
                    {
                        int w = b.EmojiSize + 2;
                        if (x > 0 && x + w > maxWidth) { line.End = i; line = NewLine(b, i); x = 0; }
                        RichItem it = new RichItem();
                        AddItem(line, it, "", file, i, clen, x, w, b);
                        x += w;
                        i += clen;
                        line.End = i;
                        continue;
                    }
                    // no image: keep the characters as a word using the system font below
                }
                // a word: up to the next space, newline or emoji image
                int ws = i;
                while (i < n && text[i] != ' ' && text[i] != '\t' && text[i] != '\n' && text[i] != '\r')
                {
                    int cl = Emoji.ClusterLength(text, i);
                    if (cl > 0 && i > ws)
                    {
                        string f2 = Emoji.FileFor(text.Substring(i, cl));
                        if (f2 != null && !Emoji.Unavailable(f2)) break;
                    }
                    if (cl > 0 && i == ws) { i += cl; continue; }
                    i++;
                }
                string word = text.Substring(ws, i - ws);
                string link = null;
                if (links && UrlRx.IsMatch(TrimUrl(word)))
                {
                    string u = TrimUrl(word);
                    link = u.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "http://" + u : u;
                }
                Font drawFont = link != null ? UnderlineOf(font) : font;
                int ww = Measure(word, drawFont);
                if (x > 0 && x + ww > maxWidth) { line.End = ws; line = NewLine(b, ws); x = 0; }
                if (ww > maxWidth)
                {
                    // a very long word: break it between characters
                    int p = 0;
                    while (p < word.Length)
                    {
                        int take = 1;
                        while (p + take < word.Length && Measure(word.Substring(p, take + 1), drawFont) <= maxWidth - x) take++;
                        if (char.IsHighSurrogate(word[p + take - 1]) && p + take < word.Length) take++;
                        string piece = word.Substring(p, take);
                        int pw = Measure(piece, drawFont);
                        if (x > 0 && x + pw > maxWidth) { line.End = ws + p; line = NewLine(b, ws + p); x = 0; }
                        AddItem(line, new RichItem(), piece, null, ws + p, take, x, pw, b);
                        line.Items[line.Items.Count - 1].Link = link ?? "";
                        x += pw;
                        line.End = ws + p + take;
                        p += take;
                        if (p < word.Length) { line = NewLine(b, ws + p); x = 0; }
                    }
                    continue;
                }
                RichItem wi = new RichItem();
                AddItem(line, wi, word, null, ws, i - ws, x, ww, b);
                wi.Link = link ?? "";
                x += ww;
                line.End = i;
            }
            line.End = Math.Max(line.End, n);

            int y = 0;
            int maxX = 0;
            foreach (RichLine l in b.Lines)
            {
                l.Top = y;
                l.Height = b.LineHeight;
                foreach (RichItem it in l.Items)
                {
                    it.Rect.Y += y;
                    if (it.Rect.Right > maxX && it.Text != " ") maxX = it.Rect.Right;
                }
                y += l.Height;
            }
            b.Size = new Size(Math.Min(maxX, maxWidth), y);
            return b;
        }

        private static string TrimUrl(string w)
        {
            return w.TrimEnd('.', ',', ')', ']', '!', '?', ';', ':', '\'', '"');
        }

        private static RichLine NewLine(RichBlock b, int start)
        {
            RichLine l = new RichLine();
            l.Start = start;
            l.End = start;
            b.Lines.Add(l);
            return l;
        }

        private static void AddItem(RichLine line, RichItem it, string text, string file, int start, int len, int x, int w, RichBlock b)
        {
            it.Text = text;
            it.EmojiFile = file ?? "";
            it.Start = start;
            it.Length = len;
            it.Line = b.Lines.Count - 1;
            int h = file != null ? b.EmojiSize : b.Font.Height;
            it.Rect = new Rectangle(x, (b.LineHeight - h) / 2, w, h);
            line.Items.Add(it);
        }

        // ------------------------------------------------------------ drawing

        public void Draw(Graphics g, Point origin, Color color, Color linkColor)
        {
            InterpolationMode old = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            foreach (RichLine l in Lines)
            {
                foreach (RichItem it in l.Items)
                {
                    Rectangle r = it.Rect;
                    r.Offset(origin);
                    if (it.IsEmoji)
                    {
                        Image img = Emoji.Get(it.EmojiFile);
                        if (img != null)
                        {
                            Rectangle ir = new Rectangle(r.X + 1, r.Y, EmojiSize, EmojiSize);
                            g.DrawImage(img, ir);
                        }
                    }
                    else if (it.Text != " ")
                    {
                        bool link = it.Link.Length > 0;
                        TextRenderer.DrawText(g, it.Text, link ? UnderlineOf(Font) : Font, new Point(r.X, r.Y), link ? linkColor : color, Flags);
                    }
                }
            }
            g.InterpolationMode = old;
        }

        public string LinkAt(Point local)
        {
            foreach (RichLine l in Lines)
            {
                foreach (RichItem it in l.Items)
                {
                    if (it.Link.Length > 0 && it.Rect.Contains(local)) return it.Link;
                }
            }
            return null;
        }

        /// <summary>First URL in a text (for the link preview), or null.</summary>
        public static string FirstUrl(string text)
        {
            foreach (string w in text.Split(new char[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = TrimUrl(w);
                if (UrlRx.IsMatch(t) && t.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return t;
            }
            return null;
        }

        // ------------------------------------------------------------ caret geometry (the composer)

        /// <summary>Where the caret is for a source index: x,y of the top of the caret and the line index.</summary>
        public Point CaretPoint(int index, out int lineIndex)
        {
            if (Lines.Count == 0) { lineIndex = 0; return new Point(0, 0); }
            int li = 0;
            for (int k = 0; k < Lines.Count; k++)
            {
                if (index >= Lines[k].Start) li = k;
            }
            // a caret at a wrap point belongs to the start of the next line, unless that line is a hard newline break
            lineIndex = li;
            RichLine l = Lines[li];
            int x = 0;
            foreach (RichItem it in l.Items)
            {
                if (index <= it.Start) { x = it.Rect.X; return new Point(x, l.Top); }
                if (index < it.Start + it.Length)
                {
                    if (it.IsEmoji) return new Point(it.Rect.X, l.Top);
                    string head = Source.Substring(it.Start, index - it.Start);
                    return new Point(it.Rect.X + Measure(head, it.Link.Length > 0 ? UnderlineOf(Font) : Font), l.Top);
                }
                x = it.Rect.Right;
            }
            return new Point(x, l.Top);
        }

        /// <summary>The source index nearest to a point.</summary>
        public int IndexAt(Point p)
        {
            if (Lines.Count == 0) return 0;
            int li = Lines.Count - 1;
            for (int k = 0; k < Lines.Count; k++)
            {
                if (p.Y < Lines[k].Top + Lines[k].Height) { li = k; break; }
            }
            RichLine l = Lines[li];
            int idx = l.Start;
            foreach (RichItem it in l.Items)
            {
                if (p.X >= it.Rect.Right) { idx = it.Start + it.Length; continue; }
                if (p.X <= it.Rect.X) { return it.Start; }
                if (it.IsEmoji) return p.X < it.Rect.X + it.Rect.Width / 2 ? it.Start : it.Start + it.Length;
                int best = it.Start;
                for (int k = 1; k <= it.Length; k++)
                {
                    int w = Measure(Source.Substring(it.Start, k), it.Link.Length > 0 ? UnderlineOf(Font) : Font);
                    if (it.Rect.X + w > p.X)
                    {
                        int prev = Measure(Source.Substring(it.Start, k - 1), it.Link.Length > 0 ? UnderlineOf(Font) : Font);
                        return (p.X - (it.Rect.X + prev) < (it.Rect.X + w) - p.X) ? it.Start + k - 1 : it.Start + k;
                    }
                    best = it.Start + k;
                }
                return best;
            }
            return Math.Min(idx, Source.Length);
        }
    }
}
