using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace CoreTaskManager
{
    // Same palette as CoreGlance.
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(17, 19, 24);
        public static readonly Color Panel = Color.FromArgb(27, 30, 37);
        public static readonly Color PanelHot = Color.FromArgb(40, 45, 55);
        public static readonly Color Track = Color.FromArgb(36, 40, 49);
        public static readonly Color Divider = Color.FromArgb(33, 37, 45);
        public static readonly Color Border = Color.FromArgb(55, 61, 74);
        public static readonly Color Hover = Color.FromArgb(27, 30, 37);
        public static readonly Color Sel = Color.FromArgb(44, 49, 62);
        public static readonly Color SelDim = Color.FromArgb(35, 39, 49);
        public static readonly Color TextHi = Color.FromArgb(236, 239, 244);
        public static readonly Color TextMid = Color.FromArgb(158, 165, 178);
        public static readonly Color TextLo = Color.FromArgb(104, 111, 124);
        public static readonly Color Cpu = Color.FromArgb(34, 211, 238);
        public static readonly Color Mem = Color.FromArgb(167, 139, 250);
        public static readonly Color Good = Color.FromArgb(52, 211, 153);
        public static readonly Color Warn = Color.FromArgb(251, 191, 36);
        public static readonly Color Bad = Color.FromArgb(248, 113, 113);
        public static readonly Color Danger = Color.FromArgb(190, 52, 58);
        public static readonly Color DangerHot = Color.FromArgb(214, 66, 72);

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color c, RectangleF r, float rad)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var b = new SolidBrush(c))
            using (var p = Round(r, rad)) g.FillPath(b, p);
        }

        const TextFormatFlags Base = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;

        public static void Text(Graphics g, string s, Font f, RectangleF r, Color c, bool right)
        {
            if (string.IsNullOrEmpty(s) || r.Width < 1) return;
            var rc = new Rectangle((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));
            TextRenderer.DrawText(g, s, f, rc, c, Base | (right ? TextFormatFlags.Right : TextFormatFlags.Left));
        }

        public static float Measure(Graphics g, string s, Font f)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return TextRenderer.MeasureText(g, s, f, new Size(int.MaxValue, int.MaxValue), Base).Width;
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Bytes(long b)
        {
            double mb = b / 1048576.0;
            if (mb < 10) return mb.ToString("0.0", Inv) + " MB";
            if (mb < 1000) return mb.ToString("0", Inv) + " MB";
            double gb = mb / 1024.0;
            return gb.ToString(gb < 10 ? "0.00" : "0.0", Inv) + " GB";
        }

        public static string Gb(double bytes)
        {
            return (bytes / 1073741824.0).ToString("0.0", Inv) + " GB";
        }

        public static string Pct(double p)
        {
            if (p < 0.05) return "0%";
            if (p < 10) return p.ToString("0.0", Inv) + "%";
            return p.ToString("0", Inv) + "%";
        }
    }

    // Rounded, owner-drawn button that still behaves like a Button (Enter/Esc, focus, IButtonControl).
    sealed class FlatBtn : Button
    {
        public bool Danger, Checked;
        public float Radius = 6;
        bool hot, down;

        public FlatBtn()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
        }

        // For toolbar buttons that should never take focus away from the list.
        public void NoFocus() { SetStyle(ControlStyles.Selectable, false); TabStop = false; }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill, text;
            if (!Enabled) { fill = Theme.Panel; text = Theme.TextLo; }
            else if (Danger) { fill = hot ? Theme.DangerHot : Theme.Danger; text = Color.White; }
            else if (Checked) { fill = Color.FromArgb(hot ? 72 : 58, Theme.Mem); text = Theme.TextHi; }
            else { fill = hot ? Theme.PanelHot : Theme.Panel; text = hot ? Theme.TextHi : Color.FromArgb(205, 210, 220); }
            if (down && Enabled) fill = ControlPaint.Dark(fill, 0.05f);
            var r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Theme.FillRound(g, fill, r, Radius);
            if (Focused && ShowFocusCues)
                using (var pen = new Pen(Color.FromArgb(170, Theme.Mem), Math.Max(1f, Radius / 6f)))
                using (var p = Theme.Round(new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f), Radius)) g.DrawPath(pen, p);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Panel; } }
        public override Color MenuBorder { get { return Theme.Border; } }
        public override Color MenuItemBorder { get { return Theme.PanelHot; } }
        public override Color MenuItemSelected { get { return Theme.PanelHot; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.PanelHot; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.PanelHot; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Panel; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Panel; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Panel; } }
        public override Color SeparatorDark { get { return Theme.Border; } }
        public override Color SeparatorLight { get { return Theme.Panel; } }
    }

    sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var mi = e.Item as ToolStripMenuItem;
            bool danger = mi != null && "danger".Equals(mi.Tag);
            e.TextColor = !e.Item.Enabled ? Theme.TextLo : danger ? Theme.Bad : Theme.TextHi;
            base.OnRenderItemText(e);
        }
    }
}
