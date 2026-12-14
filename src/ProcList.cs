using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace CoreTaskManager
{
    sealed class Row
    {
        public Group G;          // always set
        public Proc P;           // null for an app (group) row
        public bool Child;       // a process shown under its expanded app
        public bool HasKids, Expanded;
        public string Key { get { return P != null ? P.RowKey : G.RowKey; } }
        public long Ram { get { return P != null ? P.Ram : G.Ram; } }
        public double Cpu { get { return P != null ? P.Cpu : G.Cpu; } }
    }

    // Owner-drawn, virtual list. Selection is kept by key, so refreshes never lose it.
    sealed class ProcList : Control
    {
        List<Row> rows = new List<Row>();
        float S = 1;
        Font fBody, fSmall, fHead;
        int top, sel = -1, hover = -1, hoverHead;
        string selKey;
        bool dragThumb;
        int dragY, dragTop;
        long maxRam = 1;
        float nameL, nameR, cntL, cntR, cpuL, cpuR, ramL, ramR;

        public bool SortCpu, Flat, Held;
        public event Action<Row> ToggleRequested, EndRequested;
        public event Action<Row, Point> MenuRequested;
        public event Action<bool> SortRequested;
        public event Action<char> TypeAhead;
        public event Action<Group> InfoNeeded;
        public event Action SelectionChanged;

        public ProcList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Bg;
            TabStop = true;
        }

        int RowH { get { return (int)Math.Round(30 * S); } }
        int HeadH { get { return (int)Math.Round(32 * S); } }
        int ViewH { get { return Math.Max(0, Height - HeadH); } }
        int ContentH { get { return rows.Count * RowH; } }
        int MaxTop { get { return Math.Max(0, ContentH - ViewH); } }
        float SbW { get { return 10 * S; } }

        public void SetScale(float s, Font body, Font small, Font head)
        {
            S = s; fBody = body; fSmall = small; fHead = head;
            Columns();
            Invalidate();
        }

        void Columns()
        {
            float pad = 12 * S;
            ramR = Width - SbW - pad;
            ramL = ramR - 96 * S;
            cpuR = ramL - 10 * S;
            cpuL = cpuR - 58 * S;
            cntR = cpuL - 10 * S;
            cntL = cntR - 54 * S;
            nameL = pad;
            nameR = cntL - 8 * S;
        }

        protected override void OnResize(EventArgs e)
        {
            Columns();
            top = Math.Max(0, Math.Min(top, MaxTop));
            base.OnResize(e);
        }

        public Row Selected { get { return sel >= 0 && sel < rows.Count ? rows[sel] : null; } }

        public void SetRows(List<Row> nr, bool selectFirstIfLost)
        {
            string before = selKey;
            rows = nr;
            maxRam = 1;
            foreach (Row r in rows) if (!r.Child && r.Ram > maxRam) maxRam = r.Ram;
            sel = -1;
            if (selKey != null)
                for (int i = 0; i < rows.Count; i++)
                    if (rows[i].Key == selKey) { sel = i; break; }
            if (sel < 0 && selectFirstIfLost && rows.Count > 0) sel = 0;
            selKey = sel >= 0 ? rows[sel].Key : null;
            top = Math.Max(0, Math.Min(top, MaxTop));
            Invalidate();
            if (before != selKey && SelectionChanged != null) SelectionChanged();
        }

        public void SelectKey(string key)
        {
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].Key == key) { Select(i); return; }
        }

        void Select(int i)
        {
            if (rows.Count == 0) return;
            i = Math.Max(0, Math.Min(rows.Count - 1, i));
            sel = i;
            selKey = rows[i].Key;
            EnsureVisible(i);
            Invalidate();
            if (SelectionChanged != null) SelectionChanged();
        }

        void EnsureVisible(int i)
        {
            int y = i * RowH;
            if (y < top) top = y;
            else if (y + RowH > top + ViewH) top = y + RowH - ViewH;
            top = Math.Max(0, Math.Min(top, MaxTop));
        }

        int lastMouse = Environment.TickCount - 60000;

        // True while the user is pointing at rows (moved the mouse here in the last 3 s), so rows
        // don't move under the cursor. A pointer just parked on the list doesn't freeze the order.
        public bool PointerOverRows()
        {
            if (!Visible || Environment.TickCount - lastMouse > 3000) return false;
            Point p = PointToClient(Cursor.Position);
            return p.X >= 0 && p.X < Width && p.Y >= HeadH && p.Y < Height;
        }

        int IndexAt(int y)
        {
            if (y < HeadH) return -1;
            int i = (y - HeadH + top) / RowH;
            return i >= 0 && i < rows.Count ? i : -1;
        }

        // ---------------- painting ----------------

        protected override void OnPaint(PaintEventArgs e)
        {
            if (fBody == null) return;
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            // Header
            int hh = HeadH;
            Theme.FillRound(g, Theme.Panel, new RectangleF(4 * S, 2 * S, Width - 8 * S, hh - 6 * S), 7 * S);
            var hr = new RectangleF(0, 2 * S, 0, hh - 6 * S);
            float nx = nameL + 16 * S;
            Theme.Text(g, "Name", fHead, new RectangleF(nx, hr.Y, nameR - nx, hr.Height), Theme.TextLo, false);
            if (Held)
            {
                float w = Theme.Measure(g, "Name", fHead);
                Theme.Text(g, "order held while you point at the list", fSmall,
                    new RectangleF(nx + w + 10 * S, hr.Y, nameR - nx - w - 10 * S, hr.Height), Color.FromArgb(84, 90, 102), false);
            }
            Theme.Text(g, Flat ? "PID" : "Count", fHead, new RectangleF(cntL, hr.Y, cntR - cntL, hr.Height), Theme.TextLo, true);
            Theme.Text(g, SortCpu ? "CPU ▾" : "CPU", fHead, new RectangleF(cpuL - 20 * S, hr.Y, cpuR - cpuL + 20 * S, hr.Height),
                SortCpu ? Theme.Cpu : hoverHead == 1 ? Theme.TextHi : Theme.TextLo, true);
            Theme.Text(g, SortCpu ? "Memory" : "Memory ▾", fHead, new RectangleF(ramL - 20 * S, hr.Y, ramR - ramL + 14 * S, hr.Height),
                !SortCpu ? Theme.Mem : hoverHead == 2 ? Theme.TextHi : Theme.TextLo, true);

            // Rows
            g.SetClip(new Rectangle(0, hh, Width, ViewH));
            int rh = RowH;
            int first = top / rh, last = Math.Min(rows.Count - 1, (top + ViewH) / rh);
            for (int i = first; i <= last; i++) DrawRow(g, i, hh + i * rh - top, rh);
            g.ResetClip();
            if (rows.Count == 0)
                TextRenderer.DrawText(g, "No matching processes", fBody,
                    Rectangle.Round(new RectangleF(0, hh + 20 * S, Width, 30 * S)), Theme.TextLo,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            // Scrollbar
            if (ContentH > ViewH)
            {
                RectangleF t = Thumb();
                Theme.FillRound(g, Color.FromArgb(dragThumb ? 130 : 80, 160, 170, 190), t, t.Width / 2);
            }
        }

        RectangleF Thumb()
        {
            float vh = ViewH;
            float th = Math.Max(28 * S, vh * vh / Math.Max(1, ContentH));
            float ty = HeadH + (vh - th) * (MaxTop > 0 ? top / (float)MaxTop : 0);
            return new RectangleF(Width - 7 * S, ty + 2 * S, 4 * S, th - 4 * S);
        }

        void DrawRow(Graphics g, int i, int y, int rh)
        {
            Row r = rows[i];
            Group gr = r.G;
            var bg = new RectangleF(4 * S, y + 1 * S, Width - 8 * S - SbW + 4 * S, rh - 2 * S);
            if (i == sel)
            {
                Theme.FillRound(g, Focused ? Theme.Sel : Theme.SelDim, bg, 7 * S);
                Theme.FillRound(g, Theme.Mem, new RectangleF(bg.X + 1 * S, bg.Y + 7 * S, 3 * S, bg.Height - 14 * S), 1.5f * S);
            }
            else if (i == hover) Theme.FillRound(g, Theme.Hover, bg, 7 * S);

            // Memory bar, relative to the biggest app on the list.
            float frac = (float)Math.Min(1.0, r.Ram / (double)maxRam);
            if (frac > 0.003f)
                Theme.FillRound(g, Color.FromArgb(r.Child ? 26 : 42, Theme.Mem),
                    new RectangleF(ramL, y + 7 * S, Math.Max(3 * S, (ramR - ramL + 6 * S) * frac), rh - 14 * S), 4 * S);

            var line = new RectangleF(0, y, 0, rh);
            float x;
            if (r.Child)
            {
                // Tree guide under the app icon.
                float gx = nameL + 16 * S + 9 * S;
                bool lastKid = i + 1 >= rows.Count || !rows[i + 1].Child;
                using (var pen = new Pen(Theme.Border, Math.Max(1f, S)))
                {
                    g.DrawLine(pen, gx, y, gx, lastKid ? y + rh / 2f : y + rh);
                    g.DrawLine(pen, gx, y + rh / 2f, gx + 9 * S, y + rh / 2f);
                }
                x = nameL + 16 * S + 26 * S;
                string pid = "PID " + r.P.Pid.ToString(CultureInfo.InvariantCulture);
                float w = Theme.Measure(g, pid, fSmall);
                Theme.Text(g, pid, fSmall, new RectangleF(x, y, Math.Min(w + 2, nameR - x), rh), Theme.TextMid, false);
                x += w + 10 * S;
                if (r.P.Title != null && nameR - x > 24 * S)
                    Theme.Text(g, r.P.Title, fSmall, new RectangleF(x, y, nameR - x, rh), Theme.TextLo, false);
            }
            else
            {
                if (r.HasKids) Chevron(g, nameL + 6 * S, y + rh / 2f, r.Expanded);
                x = nameL + 16 * S;
                float ip = (float)Math.Round(18 * S);
                Icon(g, gr, x, y + (rh - ip) / 2f, ip);
                x += ip + 9 * S;
                float w = Theme.Measure(g, gr.Display, fBody);
                Theme.Text(g, gr.Display, fBody, new RectangleF(x, y, Math.Min(w + 2, nameR - x), rh), Theme.TextHi, false);
                x += w + 9 * S;
                string sub = Flat ? (r.P.Title ?? gr.Description) : gr.Description;
                if (sub != null && nameR - x > 24 * S)
                    Theme.Text(g, sub, fSmall, new RectangleF(x, y, nameR - x, rh), Theme.TextLo, false);
            }

            // Count / PID
            string cnt = Flat ? r.P.Pid.ToString(CultureInfo.InvariantCulture)
                : r.Child ? null : gr.Procs.Count.ToString(CultureInfo.InvariantCulture);
            if (cnt != null)
                Theme.Text(g, cnt, fSmall, new RectangleF(cntL, y, cntR - cntL, rh),
                    !Flat && gr.Procs.Count == 1 ? Theme.TextLo : Theme.TextMid, true);

            double cpu = r.Cpu;
            Theme.Text(g, Theme.Pct(cpu), r.Child ? fSmall : fBody, new RectangleF(cpuL, y, cpuR - cpuL, rh),
                cpu >= 5 ? Theme.Cpu : cpu >= 0.5 ? Theme.TextMid : Theme.TextLo, true);
            Theme.Text(g, Theme.Bytes(r.Ram), r.Child ? fSmall : fBody, new RectangleF(ramL, y, ramR - ramL, rh),
                r.Child ? Theme.TextMid : Theme.TextHi, true);
        }

        void Chevron(Graphics g, float cx, float cy, bool open)
        {
            using (var pen = new Pen(Theme.TextMid, Math.Max(1.2f, 1.5f * S)))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                float a = 3.5f * S;
                if (open)
                    g.DrawLines(pen, new[] { new PointF(cx - a, cy - a / 2), new PointF(cx, cy + a / 2), new PointF(cx + a, cy - a / 2) });
                else
                    g.DrawLines(pen, new[] { new PointF(cx - a / 2, cy - a), new PointF(cx + a / 2, cy), new PointF(cx - a / 2, cy + a) });
            }
        }

        void Icon(Graphics g, Group gr, float x, float y, float size)
        {
            Bitmap b = gr.Icon;
            if (b != null) { g.DrawImage(b, new RectangleF(x, y, size, size)); return; }
            if (!gr.InfoRequested && InfoNeeded != null) InfoNeeded(gr);
            var r = new RectangleF(x, y, size, size);
            Theme.FillRound(g, Theme.PanelHot, r, 4 * S);
            string letter = gr.Display.Length > 0 ? gr.Display.Substring(0, 1).ToUpperInvariant() : "?";
            TextRenderer.DrawText(g, letter, fSmall, Rectangle.Round(r), Theme.TextMid,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        // ---------------- input ----------------

        int HeadHit(int x)
        {
            if (x >= cpuL - 20 * S && x < cpuR + 5 * S) return 1;
            if (x >= ramL - 20 * S && x < Width - SbW) return 2;
            return 0;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            lastMouse = Environment.TickCount;
            if (ContentH > ViewH && e.X >= Width - 14 * S && e.Y >= HeadH)
            {
                RectangleF t = Thumb();
                if (e.Y >= t.Y - 4 * S && e.Y <= t.Bottom + 4 * S) { dragThumb = true; dragY = e.Y; dragTop = top; Capture = true; }
                else { top = Math.Max(0, Math.Min(MaxTop, top + (e.Y < t.Y ? -ViewH : ViewH))); }
                Invalidate();
                return;
            }
            if (e.Y < HeadH)
            {
                int h = HeadHit(e.X);
                if (h != 0 && e.Button == MouseButtons.Left && SortRequested != null) SortRequested(h == 1);
                return;
            }
            int i = IndexAt(e.Y);
            if (i < 0) return;
            Select(i);
            Row r = rows[i];
            if (e.Button == MouseButtons.Left && r.HasKids && e.X < nameL + 16 * S && ToggleRequested != null) ToggleRequested(r);
            if (e.Button == MouseButtons.Right && MenuRequested != null) MenuRequested(r, PointToScreen(e.Location));
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int i = IndexAt(e.Y);
            if (e.Button == MouseButtons.Left && i >= 0 && rows[i].HasKids && e.X >= nameL + 16 * S && ToggleRequested != null)
                ToggleRequested(rows[i]);
            base.OnMouseDoubleClick(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            lastMouse = Environment.TickCount;
            if (dragThumb)
            {
                float vh = ViewH, th = Math.Max(28 * S, vh * vh / Math.Max(1, ContentH));
                top = (int)(dragTop + (e.Y - dragY) * MaxTop / Math.Max(1f, vh - th));
                top = Math.Max(0, Math.Min(MaxTop, top));
                Invalidate();
                return;
            }
            int h = IndexAt(e.Y), hh = e.Y < HeadH ? HeadHit(e.X) : 0;
            if (h != hover || hh != hoverHead) { hover = h; hoverHead = hh; Invalidate(); }
            Cursor = hh != 0 ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragThumb) { dragThumb = false; Capture = false; Invalidate(); }
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = -1; hoverHead = 0;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            lastMouse = Environment.TickCount;
            top = Math.Max(0, Math.Min(MaxTop, top - e.Delta * 3 * RowH / 120));
            hover = IndexAt(e.Y);
            Invalidate();
            base.OnMouseWheel(e);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys k)
        {
            switch (k & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
                case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End: case Keys.Enter:
                    return true;
            }
            return base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            Row r = Selected;
            int page = Math.Max(1, ViewH / RowH - 1);
            switch (e.KeyCode)
            {
                case Keys.Down: Select(sel < 0 ? 0 : sel + 1); break;
                case Keys.Up: Select(sel < 0 ? 0 : sel - 1); break;
                case Keys.PageDown: Select(sel + page); break;
                case Keys.PageUp: Select(sel - page); break;
                case Keys.Home: Select(0); break;
                case Keys.End: Select(rows.Count - 1); break;
                case Keys.Right:
                    if (r != null && r.HasKids && !r.Expanded && ToggleRequested != null) ToggleRequested(r);
                    else if (r != null && r.Expanded) Select(sel + 1);
                    break;
                case Keys.Left:
                    if (r != null && r.Child) { int i = sel; while (i > 0 && rows[i].Child) i--; Select(i); }
                    else if (r != null && r.Expanded && ToggleRequested != null) ToggleRequested(r);
                    break;
                case Keys.Enter:
                    if (r != null && r.HasKids && ToggleRequested != null) ToggleRequested(r);
                    break;
                case Keys.Delete:
                    if (r != null && EndRequested != null) EndRequested(r);
                    break;
                case Keys.Apps:
                    OpenMenuForKeyboard();
                    break;
                case Keys.F10:
                    if (e.Shift) { OpenMenuForKeyboard(); e.SuppressKeyPress = true; }
                    break;
                default:
                    base.OnKeyDown(e);
                    return;
            }
            e.Handled = true;
        }

        void OpenMenuForKeyboard()
        {
            Row r = Selected;
            if (r == null || MenuRequested == null) return;
            EnsureVisible(sel);
            MenuRequested(r, PointToScreen(new Point((int)(nameL + 60 * S), HeadH + sel * RowH - top + RowH)));
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (!char.IsControl(e.KeyChar) && TypeAhead != null) { TypeAhead(e.KeyChar); e.Handled = true; }
            base.OnKeyPress(e);
        }
    }
}
