using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CoreTaskManager
{
    // Small dark confirmation box. Button labels: prefix "!" = red action, "*" = default (Enter).
    // The last button is the Esc/cancel answer. Returns the index of the clicked button, or -1.
    sealed class DarkDialog : Form
    {
        readonly string title, message, warning;
        readonly float S;
        readonly Font fTitle, fBody;
        readonly List<FlatBtn> buttons = new List<FlatBtn>();
        Rectangle rTitle, rMsg, rWarn;
        int result = -1;

        public static int Ask(Form owner, float s, string title, string message, string warning, params string[] labels)
        {
            using (var d = new DarkDialog(s, title, message, warning, labels))
            {
                d.ShowDialog(owner);
                return d.result;
            }
        }

        DarkDialog(float s, string title, string message, string warning, string[] labels)
        {
            S = s;
            this.title = title;
            this.message = message;
            this.warning = warning;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            KeyPreview = true;
            BackColor = Theme.Panel;
            DoubleBuffered = true;
            Text = title;
            fTitle = new Font("Segoe UI Semibold", 16f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            fBody = new Font("Segoe UI", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);

            int pad = (int)(22 * S), w = (int)(420 * S), inner = w - 2 * pad;
            var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            int y = pad;
            rTitle = new Rectangle(pad, y, inner, TextRenderer.MeasureText(title, fTitle, new Size(inner, 0), flags).Height);
            y = rTitle.Bottom + (int)(8 * S);
            rMsg = new Rectangle(pad, y, inner, string.IsNullOrEmpty(message) ? 0 : TextRenderer.MeasureText(message, fBody, new Size(inner, 0), flags).Height);
            y = rMsg.Bottom;
            if (!string.IsNullOrEmpty(warning))
            {
                y += (int)(12 * S);
                int wi = inner - (int)(24 * S);
                int wh = TextRenderer.MeasureText(warning, fBody, new Size(wi, 0), flags).Height + (int)(18 * S);
                rWarn = new Rectangle(pad, y, inner, wh);
                y = rWarn.Bottom;
            }
            y += (int)(22 * S);

            int bh = (int)(34 * S), gap = (int)(8 * S), x = w - pad;
            for (int i = labels.Length - 1; i >= 0; i--)
            {
                string l = labels[i];
                var b = new FlatBtn();
                b.Danger = l.StartsWith("!") || l.StartsWith("*!");
                bool def = l.StartsWith("*") || l.StartsWith("!*");
                b.Text = l.TrimStart('!', '*');
                b.Font = fBody;
                b.Radius = 6 * S;
                int bw = Math.Max((int)(96 * S), TextRenderer.MeasureText(b.Text, fBody).Width + (int)(32 * S));
                x -= bw;
                b.Bounds = new Rectangle(x, y, bw, bh);
                x -= gap;
                int idx = i;
                b.Click += delegate { result = idx; Close(); };
                Controls.Add(b);
                buttons.Insert(0, b);
                if (def) AcceptButton = b;
                if (i == labels.Length - 1) CancelButton = b;
            }
            ClientSize = new Size(w, y + bh + pad);
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; /* CS_DROPSHADOW */ return cp; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            var accept = AcceptButton as Control;
            if (accept != null) accept.Focus();
            else if (buttons.Count > 0) buttons[buttons.Count - 1].Focus();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(g, title, fTitle, rTitle, Theme.TextHi, flags);
            if (rMsg.Height > 0) TextRenderer.DrawText(g, message, fBody, rMsg, Theme.TextMid, flags);
            if (!string.IsNullOrEmpty(warning))
            {
                Theme.FillRound(g, Color.FromArgb(28, Theme.Warn), rWarn, 7 * S);
                Theme.FillRound(g, Theme.Warn, new RectangleF(rWarn.X, rWarn.Y + 6 * S, 3 * S, rWarn.Height - 12 * S), 1.5f * S);
                var tr = new Rectangle(rWarn.X + (int)(14 * S), rWarn.Y + (int)(9 * S), rWarn.Width - (int)(24 * S), rWarn.Height - (int)(18 * S));
                TextRenderer.DrawText(g, warning, fBody, tr, Color.FromArgb(252, 211, 77), flags);
            }
            using (var pen = new Pen(Theme.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fTitle.Dispose(); fBody.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
