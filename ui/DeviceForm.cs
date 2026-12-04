using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Hearth.App;
using Hearth.Calls;

namespace Hearth.UI
{
    /// <summary>Choose the microphone and speakers for calls (and watch the microphone level). Applies to the running call too.</summary>
    public sealed class DeviceForm : LunaDialog
    {
        private readonly Settings settings;
        private readonly CallEngine engine;
        private readonly ComboBox mic = new ComboBox();
        private readonly ComboBox speaker = new ComboBox();
        private readonly Panel bar = new BufferedPanel();
        private readonly Timer tick = new Timer();
        private readonly MicMeter meter = new MicMeter();
        private readonly CallEngine.DeviceList list;
        private double shown;

        public DeviceForm(Settings settings, CallEngine engine) : base("Microphone and speakers", 380, 250)
        {
            this.settings = settings;
            this.engine = engine;
            list = CallEngine.ListDevices();
            Controls.Add(Lbl("Microphone", 12, 12, 200, 14));
            mic.DropDownStyle = ComboBoxStyle.DropDownList;
            mic.SetBounds(12, 28, 354, 21);
            mic.Items.Add("System default");
            int ms = 0;
            for (int i = 0; i < list.Recording.Count; i++) { mic.Items.Add(list.Recording[i]); if (list.RecordingIds[i] == settings.Get("call.mic", "x")) ms = i + 1; }
            mic.SelectedIndex = ms;
            Controls.Add(mic);
            Controls.Add(Lbl("Speakers", 12, 58, 200, 14));
            speaker.DropDownStyle = ComboBoxStyle.DropDownList;
            speaker.SetBounds(12, 74, 354, 21);
            speaker.Items.Add("System default");
            int ss = 0;
            for (int i = 0; i < list.Playout.Count; i++) { speaker.Items.Add(list.Playout[i]); if (list.PlayoutIds[i] == settings.Get("call.speaker", "x")) ss = i + 1; }
            speaker.SelectedIndex = ss;
            Controls.Add(speaker);
            Controls.Add(Lbl("Microphone level (speak to test)", 12, 108, 300, 14));
            bar.SetBounds(12, 126, 354, 14);
            bar.Paint += new PaintEventHandler(PaintBar);
            Controls.Add(bar);
            Label note = Lbl(list.Error.Length > 0 ? "The audio devices could not be listed: " + list.Error : "Changes take effect at once, also in a call that is running.", 12, 150, 354, 30);
            note.ForeColor = Luna.Meta;
            Controls.Add(note);
            GlossButton ok = Btn("OK", 206, 206, 75, 26);
            ok.DialogResult = DialogResult.OK;
            GlossButton cancel = Btn("Cancel", 289, 206, 75, 26);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
            Dpi.Apply(this);
            ok.Click += new EventHandler(delegate { Save(); });
            Shown += new EventHandler(delegate
            {
                meter.Start(MicName());
                tick.Interval = 60;
                tick.Tick += new EventHandler(delegate { shown = Math.Max(meter.Level, shown * 0.8); bar.Invalidate(); });
                tick.Start();
            });
            mic.SelectedIndexChanged += new EventHandler(delegate { meter.Stop(); meter.Start(MicName()); });
        }

        private string MicName() { return mic.SelectedIndex > 0 ? list.Recording[mic.SelectedIndex - 1] : null; }

        private void PaintBar(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Luna.M(226, 233, 241));
            int w = (int)(bar.Width * Math.Min(1.0, shown));
            using (SolidBrush b = new SolidBrush(shown > 0.85 ? Luna.Away : Luna.Online)) g.FillRectangle(b, 0, 0, w, bar.Height);
            using (Pen p = new Pen(Luna.Border)) g.DrawRectangle(p, 0, 0, bar.Width - 1, bar.Height - 1);
        }

        private void Save()
        {
            string micId = mic.SelectedIndex > 0 ? list.RecordingIds[mic.SelectedIndex - 1] : "";
            string spkId = speaker.SelectedIndex > 0 ? list.PlayoutIds[speaker.SelectedIndex - 1] : "";
            settings.Set("call.mic", micId);
            settings.Set("call.micname", MicName() ?? "");
            settings.Set("call.speaker", spkId);
            settings.Save();
            if (engine != null)
            {
                if (micId.Length > 0) engine.SelectMic(micId);
                if (spkId.Length > 0) engine.SelectSpeaker(spkId);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            tick.Stop();
            meter.Stop();
            base.OnFormClosed(e);
        }
    }
}
