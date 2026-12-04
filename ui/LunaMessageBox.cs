using System;
using System.Drawing;
using System.Windows.Forms;

namespace Hearth.UI
{
    /// <summary>
    /// A message box in the Luna frame (same caption, icon and buttons as every other window) with the calls the client makes to
    /// MessageBox.Show: OK, OK/Cancel, Yes/No, an information, warning or question icon, a default button.
    /// </summary>
    public sealed class LunaMessageBox : LunaDialog
    {
        private readonly string message;
        private readonly Icon glyph;
        private Rectangle textRect;

        private LunaMessageBox(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton def)
            : base(caption.Length > 0 ? caption : "Hearth", 340, 120)
        {
            message = text;
            StartPosition = FormStartPosition.CenterParent;
            TopMost = false;
            switch (icon)
            {
                case MessageBoxIcon.Warning: glyph = SystemIcons.Warning; break;
                case MessageBoxIcon.Question: glyph = SystemIcons.Question; break;
                case MessageBoxIcon.Error: glyph = SystemIcons.Error; break;
                case MessageBoxIcon.Information: glyph = SystemIcons.Information; break;
                default: glyph = null; break;
            }
            int left = glyph != null ? 58 : 18;
            int textW = 340 - left - 18;
            Size ts = TextRenderer.MeasureText(text, Luna.Ui, new Size(textW, 600), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            int textH = Math.Max(32, ts.Height);
            textRect = new Rectangle(left, 18, textW, textH);
            int bottom = 18 + textH + 22;
            string[] labels; DialogResult[] results;
            switch (buttons)
            {
                case MessageBoxButtons.YesNo: labels = new string[] { "Yes", "No" }; results = new DialogResult[] { DialogResult.Yes, DialogResult.No }; break;
                case MessageBoxButtons.OKCancel: labels = new string[] { "OK", "Cancel" }; results = new DialogResult[] { DialogResult.OK, DialogResult.Cancel }; break;
                default: labels = new string[] { "OK" }; results = new DialogResult[] { DialogResult.OK }; break;
            }
            int bw = 78, gap = 8, x = 340 - 14 - labels.Length * bw - (labels.Length - 1) * gap;
            GlossButton first = null;
            for (int i = 0; i < labels.Length; i++)
            {
                GlossButton b = Btn(labels[i], x + i * (bw + gap), bottom, bw, 24);
                b.DialogResult = results[i];
                Controls.Add(b);
                if (first == null || (def == MessageBoxDefaultButton.Button2 && i == 1)) first = b;
            }
            ClientSize = new Size(340, bottom + 24 + 14);
            AcceptButton = first;
            CancelButton = labels.Length > 1 ? Controls[Controls.Count - 1] as IButtonControl : first;
            if (buttons == MessageBoxButtons.YesNo) CancelButton = null;
            Dpi.Apply(this);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); // frame, then design coordinates
            Graphics g = e.Graphics;
            if (glyph != null) g.DrawIcon(glyph, new Rectangle(Dpi.S(16), Dpi.S(16), Dpi.S(32), Dpi.S(32)));
            TextRenderer.DrawText(g, message, Luna.Ui, new Rectangle(Dpi.S(textRect.X) + Origin.X, Dpi.S(textRect.Y) + Origin.Y, Dpi.S(textRect.Width), Dpi.S(textRect.Height)), Luna.Ink, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        }

        /// <summary>A non-modal instance, for the screenshot tool.</summary>
        public static Form Preview(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return new LunaMessageBox(text, caption, buttons, icon, MessageBoxDefaultButton.Button1);
        }

        public static DialogResult Show(string text, string caption)
        {
            return Show(null, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);
        }

        public static DialogResult Show(IWin32Window owner, string text, string caption)
        {
            return Show(owner, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);
        }

        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return Show(null, text, caption, buttons, icon, MessageBoxDefaultButton.Button1);
        }

        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return Show(owner, text, caption, buttons, icon, MessageBoxDefaultButton.Button1);
        }

        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton def)
        {
            using (LunaMessageBox m = new LunaMessageBox(text, caption, buttons, icon, def))
            {
                if (owner == null) m.StartPosition = FormStartPosition.CenterScreen;
                DialogResult r = owner != null ? m.ShowDialog(owner) : m.ShowDialog();
                if (r == DialogResult.None || r == DialogResult.Cancel && buttons == MessageBoxButtons.YesNo) r = buttons == MessageBoxButtons.YesNo ? DialogResult.No : DialogResult.OK;
                return r;
            }
        }
    }
}
