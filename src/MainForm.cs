using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CoreTaskManager
{
    sealed class MainForm : Form
    {
        const int RefreshMs = 1500;
        const string RegKey = @"Software\CoreTaskManager";

        // Ending these would crash or restart Windows.
        static readonly HashSet<string> Critical = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system", "idle", "registry", "memory compression", "secure system", "smss.exe", "csrss.exe",
            "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "lsaiso.exe"
        };

        readonly Sampler sampler = new Sampler();
        readonly ProcList list = new ProcList();
        readonly TextBox search = new TextBox();
        readonly FlatBtn btnApps = new FlatBtn(), btnProcs = new FlatBtn(), btnEnd = new FlatBtn();
        readonly Timer timer = new Timer();
        readonly HashSet<string> expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly bool elevated;
        readonly int myPid = Process.GetCurrentProcess().Id;
        string filter = "", pendingSelect;
        bool flat;
        float S = 1;
        Font fBody, fSmall, fLabel, fBig, fBtn;
        RectangleF rMem, rBar, rInfo, rSearch, rFoot;
        string status;
        Color statusColor;
        DateTime statusUntil;
        ContextMenuStrip menu;

        public MainForm(string select)
        {
            pendingSelect = select;
            try { elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch { }
            Text = elevated ? "Core Task Manager (Admin)" : "Core Task Manager";
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.TextHi;
            DoubleBuffered = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) S = g.DpiX / 96f;

            search.BorderStyle = BorderStyle.None;
            search.BackColor = Theme.Panel;
            search.ForeColor = Theme.TextHi;
            search.TextChanged += delegate { filter = search.Text.Trim().ToLowerInvariant(); Rebuild(true); };
            search.KeyDown += SearchKeyDown;
            search.GotFocus += delegate { Invalidate(Rectangle.Round(rSearch)); };
            search.LostFocus += delegate { Invalidate(Rectangle.Round(rSearch)); };

            btnApps.Text = "Apps";
            btnProcs.Text = "Processes";
            foreach (FlatBtn b in new[] { btnApps, btnProcs }) b.NoFocus();
            btnApps.Click += delegate { SetFlat(false); };
            btnProcs.Click += delegate { SetFlat(true); };
            btnEnd.Text = "End task";
            btnEnd.Danger = true;
            btnEnd.NoFocus();
            btnEnd.Click += delegate { EndRow(list.Selected, false); };

            list.ToggleRequested += Toggle;
            list.EndRequested += r => EndRow(r, false);
            list.MenuRequested += ShowMenu;
            list.SortRequested += cpu => { if (sampler.SortCpu != cpu) { sampler.SortCpu = cpu; list.SortCpu = cpu; Tick(true); } };
            list.TypeAhead += c => { search.Focus(); search.AppendText(c.ToString()); };
            list.InfoNeeded += g => sampler.RequestInfo(g, list);
            list.SelectionChanged += delegate { btnEnd.Enabled = list.Selected != null; Invalidate(Rectangle.Round(rFoot)); };

            Controls.Add(search);
            Controls.Add(btnApps);
            Controls.Add(btnProcs);
            Controls.Add(btnEnd);
            Controls.Add(list);

            LoadSettings();
            btnApps.Checked = !flat;
            btnProcs.Checked = flat;
            list.Flat = flat;
            list.SortCpu = sampler.SortCpu;
            btnEnd.Enabled = false;

            timer.Interval = RefreshMs;
            timer.Tick += delegate { Tick(false); };
        }

        // ---------------- lifecycle ----------------

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.DarkTitle(Handle);
            S = Native.Scale(Handle);
            ApplyScale();
            Native.SendMessage(search.Handle, Native.EM_SETCUEBANNER, (IntPtr)1, "Search name, description, window title or PID   (Ctrl+F)");
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            sampler.Sample();
            Rebuild(false);
            ActiveControl = list;
            // A quick second sample so CPU numbers show up without waiting a full interval.
            var first = new Timer { Interval = 350 };
            first.Tick += delegate { first.Stop(); first.Dispose(); Tick(false); timer.Start(); };
            first.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            timer.Stop();
            SaveSettings();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            sampler.Dispose();
            base.OnFormClosed(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState != FormWindowState.Minimized) { DoLayoutNow(); Invalidate(); }
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (timer.Enabled) Tick(false);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_DPICHANGED)
            {
                S = ((m.WParam.ToInt64() >> 16) & 0xFFFF) / 96f;
                var rc = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
                ApplyScale();
                Bounds = new Rectangle(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        Font MakeFont(string family, float px) { return new Font(family, px * S, FontStyle.Regular, GraphicsUnit.Pixel); }

        void ApplyScale()
        {
            foreach (Font f in new[] { fBody, fSmall, fLabel, fBig, fBtn }) if (f != null) f.Dispose();
            fBody = MakeFont("Segoe UI", 13f);
            fSmall = MakeFont("Segoe UI", 11.5f);
            fLabel = MakeFont("Segoe UI Semibold", 11.5f);
            fBig = MakeFont("Segoe UI Semibold", 17f);
            fBtn = MakeFont("Segoe UI Semibold", 12.5f);
            search.Font = fBody;
            foreach (FlatBtn b in new[] { btnApps, btnProcs, btnEnd }) { b.Font = fBtn; b.Radius = 7 * S; }
            list.SetScale(S, fBody, fSmall, fLabel);
            MinimumSize = new Size((int)(460 * S), (int)(420 * S));
            DoLayoutNow();
            Invalidate();
        }

        void DoLayoutNow()
        {
            if (fBody == null) return;
            float W = ClientSize.Width, H = ClientSize.Height, pad = 16 * S;
            float y = 12 * S;
            rMem = new RectangleF(pad, y, W - 2 * pad, 28 * S); y += 30 * S;
            rBar = new RectangleF(pad, y, W - 2 * pad, 8 * S); y += 8 * S + 6 * S;
            rInfo = new RectangleF(pad, y, W - 2 * pad, 20 * S); y += 20 * S + 12 * S;

            float segW = 92 * S, segH = 34 * S;
            rSearch = new RectangleF(pad, y, W - 2 * pad - 2 * segW - 14 * S, segH);
            btnApps.Bounds = Rectangle.Round(new RectangleF(rSearch.Right + 10 * S, y, segW, segH));
            btnProcs.Bounds = Rectangle.Round(new RectangleF(rSearch.Right + 14 * S + segW, y, segW, segH));
            int th = search.PreferredHeight;
            search.Bounds = Rectangle.Round(new RectangleF(rSearch.X + 34 * S, rSearch.Y + (segH - th) / 2f + 1, rSearch.Width - 44 * S, th));
            y += segH + 10 * S;

            float footH = 56 * S;
            rFoot = new RectangleF(0, H - footH, W, footH);
            list.Bounds = Rectangle.Round(new RectangleF(pad - 6 * S, y, W - 2 * pad + 12 * S, Math.Max(40 * S, rFoot.Y - y)));
            float bw = 112 * S, bh = 36 * S;
            btnEnd.Bounds = Rectangle.Round(new RectangleF(W - pad - bw, rFoot.Y + (footH - bh) / 2f, bw, bh));
        }

        // ---------------- data ----------------

        void Tick(bool force)
        {
            if (WindowState == FormWindowState.Minimized) return;
            if (force) sampler.ForceResort();
            sampler.Frozen = !force && (list.PointerOverRows() || (menu != null && menu.Visible));
            sampler.Sample();
            list.Held = sampler.Frozen;
            Rebuild(false);
            Invalidate(Rectangle.Round(new RectangleF(0, 0, ClientSize.Width, rSearch.Y)));
            Invalidate(Rectangle.Round(rFoot));
        }

        void Rebuild(bool selectFirstIfLost)
        {
            var rows = new List<Row>();
            string f = filter;
            if (!flat)
            {
                foreach (Group g in sampler.GroupOrder)
                {
                    bool groupMatch = f.Length == 0 || GroupMatches(g, f);
                    List<Proc> kids = null;
                    if (!groupMatch)
                    {
                        foreach (Proc p in g.Procs)
                            if (ProcMatches(p, f)) (kids ?? (kids = new List<Proc>())).Add(p);
                        if (kids == null) continue;
                    }
                    bool many = g.Procs.Count > 1;
                    bool open = many && (expanded.Contains(g.Key) || kids != null);
                    rows.Add(new Row { G = g, HasKids = many, Expanded = open });
                    if (open)
                        foreach (Proc p in kids ?? g.Procs)
                            rows.Add(new Row { G = g, P = p, Child = true });
                }
            }
            else
            {
                foreach (Proc p in sampler.FlatOrder)
                    if (f.Length == 0 || GroupMatches(p.Group, f) || ProcMatches(p, f))
                        rows.Add(new Row { G = p.Group, P = p });
            }
            list.SetRows(rows, selectFirstIfLost && f.Length > 0);
            if (pendingSelect != null)
            {
                Group g = sampler.FindGroup(pendingSelect);
                if (g != null) list.SelectKey(g.RowKey);
                pendingSelect = null;
            }
            btnEnd.Enabled = list.Selected != null;
        }

        static bool GroupMatches(Group g, string f)
        {
            if (g.Key.Contains(f)) return true;
            string d = g.DescLower;
            return d != null && d.Contains(f);
        }

        static bool ProcMatches(Proc p, string f)
        {
            if (char.IsDigit(f[0]) && p.Pid.ToString(CultureInfo.InvariantCulture).StartsWith(f)) return true;
            return p.Title != null && p.Title.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void Toggle(Row r)
        {
            if (r == null || r.G == null || r.Child || !r.HasKids) return;
            if (!expanded.Remove(r.G.Key)) expanded.Add(r.G.Key);
            bool childSelected = list.Selected != null && list.Selected.Child && list.Selected.G == r.G;
            Rebuild(false);
            if (childSelected || list.Selected == null) list.SelectKey(r.G.RowKey);
        }

        void SetFlat(bool f)
        {
            if (flat == f) return;
            flat = f;
            btnApps.Checked = !f;
            btnProcs.Checked = f;
            btnApps.Invalidate();
            btnProcs.Invalidate();
            list.Flat = f;
            Rebuild(false);
            list.Focus();
        }

        // ---------------- keyboard ----------------

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); return true; }
            if (keyData == Keys.F5) { Tick(false); return true; }
            if (keyData == (Keys.Control | Keys.D1)) { SetFlat(false); return true; }
            if (keyData == (Keys.Control | Keys.D2)) { SetFlat(true); return true; }
            if (keyData == Keys.Escape && !search.Focused && search.Text.Length > 0) { search.Clear(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void SearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                if (search.Text.Length > 0) search.Clear(); else list.Focus();
                e.SuppressKeyPress = e.Handled = true;
            }
            else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Enter)
            {
                list.Focus();
                e.SuppressKeyPress = e.Handled = true;
            }
        }

        // ---------------- painting ----------------

        protected override void OnPaint(PaintEventArgs e)
        {
            if (fBody == null) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Memory headline
            double total = sampler.TotalPhys, avail = sampler.AvailPhys, used = Math.Max(0, total - avail);
            double frac = total > 0 ? used / total : 0;
            Color barC = frac >= 0.9 ? Theme.Bad : frac >= 0.8 ? Theme.Warn : Theme.Mem;
            float x = rMem.X;
            Theme.Text(g, "MEMORY", fLabel, new RectangleF(x, rMem.Y, 80 * S, rMem.Height), Theme.Mem, false);
            x += Theme.Measure(g, "MEMORY", fLabel) + 12 * S;
            string usedS = Theme.Gb(used) + " used";
            Theme.Text(g, usedS, fBig, new RectangleF(x, rMem.Y, rMem.Right - x, rMem.Height), Theme.TextHi, false);
            x += Theme.Measure(g, usedS, fBig) + 8 * S;
            string ofS = "of " + Theme.Gb(total) + "  ·  " + Math.Round(frac * 100).ToString(CultureInfo.InvariantCulture) + "%";
            Theme.Text(g, ofS, fBody, new RectangleF(x, rMem.Y + 2 * S, rMem.Right - x, rMem.Height), Theme.TextMid, false);
            Theme.Text(g, Theme.Gb(avail) + " free", fBody, new RectangleF(rMem.X, rMem.Y + 2 * S, rMem.Width, rMem.Height),
                frac >= 0.9 ? Theme.Bad : Theme.Good, true);

            Theme.FillRound(g, Theme.Track, rBar, rBar.Height / 2);
            if (frac > 0) Theme.FillRound(g, barC, new RectangleF(rBar.X, rBar.Y, Math.Max(rBar.Height, (float)(rBar.Width * frac)), rBar.Height), rBar.Height / 2);

            x = rInfo.X;
            Theme.Text(g, "CPU", fLabel, new RectangleF(x, rInfo.Y, 40 * S, rInfo.Height), Theme.Cpu, false);
            x += Theme.Measure(g, "CPU", fLabel) + 6 * S;
            string info = Theme.Pct(sampler.TotalCpu) + "   ·   " + sampler.ProcessCount + " processes   ·   " + sampler.AppCount + " apps";
            Theme.Text(g, info, fSmall, new RectangleF(x, rInfo.Y, rInfo.Right - x, rInfo.Height), Theme.TextMid, false);
            if (elevated) Theme.Text(g, "ADMIN", fLabel, rInfo, Theme.Warn, true);

            // Search box
            Theme.FillRound(g, Theme.Panel, rSearch, 8 * S);
            if (search.Focused)
                using (var pen = new Pen(Color.FromArgb(120, Theme.Mem), Math.Max(1f, S)))
                using (var p = Theme.Round(rSearch, 8 * S)) g.DrawPath(pen, p);
            using (var pen = new Pen(Theme.TextLo, Math.Max(1.4f, 1.6f * S)))
            {
                float cx = rSearch.X + 17 * S, cy = rSearch.Y + rSearch.Height / 2 - 1 * S, rr = 5 * S;
                g.DrawEllipse(pen, cx - rr, cy - rr, rr * 2, rr * 2);
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx + rr * 0.72f, cy + rr * 0.72f, cx + rr * 1.55f, cy + rr * 1.55f);
            }

            // Footer
            using (var pen = new Pen(Theme.Divider, Math.Max(1f, S))) g.DrawLine(pen, 0, rFoot.Y, rFoot.Right, rFoot.Y);
            string s;
            Color c;
            if (status != null && DateTime.Now < statusUntil) { s = status; c = statusColor; }
            else { s = Summary(); c = Theme.TextMid; }
            float pad = 16 * S;
            Theme.Text(g, s, fBody, new RectangleF(pad, rFoot.Y, btnEnd.Left - 2 * pad, rFoot.Height), c, false);
        }

        string Summary()
        {
            Row r = list.Selected;
            if (r == null) return "Select an app, then press Del or click End task.  Right-click for more.";
            if (r.P == null)
            {
                int n = r.G.Procs.Count;
                return r.G.Display + "  ·  " + n + (n == 1 ? " process" : " processes") + "  ·  " +
                       Theme.Bytes(r.G.Ram) + "  ·  CPU " + Theme.Pct(r.G.Cpu);
            }
            return r.G.Display + "  ·  PID " + r.P.Pid + "  ·  " + Theme.Bytes(r.P.Ram) + "  ·  CPU " + Theme.Pct(r.P.Cpu) +
                   (r.P.Title != null ? "  ·  " + r.P.Title : "");
        }

        void Status(string s, Color c)
        {
            status = s;
            statusColor = c;
            statusUntil = DateTime.Now.AddSeconds(8);
            Invalidate(Rectangle.Round(rFoot));
        }

        // ---------------- context menu ----------------

        void ShowMenu(Row r, Point at)
        {
            if (r == null) return;
            if (menu != null) menu.Dispose();
            menu = new ContextMenuStrip();
            menu.Renderer = new DarkRenderer();
            menu.ShowImageMargin = false;
            menu.Font = fBody;
            menu.BackColor = Theme.Panel;
            int n = r.G.Procs.Count;
            if (r.P == null)
            {
                Add(menu, n > 1 ? "End task  (" + n + " processes)" : "End task", "Del", true, delegate { EndRow(r, false); });
            }
            else
            {
                Add(menu, "End process " + r.P.Pid, "Del", true, delegate { EndRow(r, false); });
                if (n > 1) Add(menu, "End all of " + r.G.Display + "  (" + n + ")", null, true, delegate { EndRow(r, true); });
            }
            menu.Items.Add(new ToolStripSeparator());
            if (!flat && r.P == null && r.HasKids)
                Add(menu, r.Expanded ? "Hide processes" : "Show processes", "→", false, delegate { Toggle(r); });
            var open = Add(menu, "Open file location", null, false, delegate { OpenLocation(r.G); });
            open.Enabled = r.G.Path != null;
            Add(menu, "Copy name", null, false, delegate { try { Clipboard.SetText(r.G.Name); } catch { } });
            if (r.G.Path != null) Add(menu, "Copy path", null, false, delegate { try { Clipboard.SetText(r.G.Path); } catch { } });
            menu.Show(at);
        }

        ToolStripMenuItem Add(ContextMenuStrip m, string text, string keys, bool danger, EventHandler click)
        {
            var it = new ToolStripMenuItem(text);
            it.ForeColor = Theme.TextHi;
            it.Padding = new Padding(0, (int)(3 * S), 0, (int)(3 * S));
            if (keys != null) it.ShortcutKeyDisplayString = keys;
            if (danger) it.Tag = "danger";
            it.Click += click;
            m.Items.Add(it);
            return it;
        }

        static void OpenLocation(Group g)
        {
            if (g.Path == null) return;
            try { Process.Start("explorer.exe", "/select,\"" + g.Path + "\""); } catch { }
        }

        // ---------------- ending processes ----------------

        static string Warning(string key)
        {
            switch (key)
            {
                case "dwm.exe": return "Desktop Window Manager draws your screen. The display will flicker or go black for a moment while Windows restarts it.";
                case "explorer.exe": return "This closes the taskbar, Start menu, desktop icons and any File Explorer windows until Explorer starts again.";
                case "svchost.exe": return "This hosts Windows services. Ending it can break networking, sound, updates or other parts of Windows until you restart.";
                case "sihost.exe":
                case "ctfmon.exe":
                case "fontdrvhost.exe":
                case "startmenuexperiencehost.exe":
                case "shellexperiencehost.exe":
                    return "This is part of Windows (shell, typing or fonts). Ending it can break parts of the desktop until you sign out.";
            }
            return null;
        }

        void EndRow(Row r, bool wholeApp)
        {
            if (r == null) return;
            Group g = r.G;
            bool single = r.P != null && !wholeApp;
            var targets = single ? new List<Proc> { r.P } : new List<Proc>(g.Procs);
            targets.RemoveAll(p => p.Pid == myPid);
            string name = single ? g.Display + " (PID " + r.P.Pid + ")" : g.Display;

            if (Critical.Contains(g.Key) || targets.Exists(p => p.Pid == 0 || p.Pid == 4))
            {
                DarkDialog.Ask(this, S, "Can't end " + g.Display,
                    g.Display + " is a core part of Windows. Ending it would crash or restart the PC, so Core Task Manager won't do it.", null, "*OK");
                return;
            }
            if (targets.Count == 0)
            {
                DarkDialog.Ask(this, S, "That's Core Task Manager", "Close the window to exit it.", null, "*OK");
                return;
            }
            if (!single && g.Key == "svchost.exe" && targets.Count > 1)
            {
                DarkDialog.Ask(this, S, "Not all of them",
                    "Ending every svchost process at once would take down most of Windows. Expand the app and end a single svchost process instead.", null, "*OK");
                return;
            }

            long ram = 0;
            foreach (Proc p in targets) ram += p.Ram;
            string title = targets.Count == 1 ? "End " + name + "?" : "End " + name + "  (" + targets.Count + " processes)?";
            string msg = "Frees about " + Theme.Bytes(ram) + " of memory. Anything unsaved in it will be lost.";
            string warn = Warning(g.Key);
            bool isExplorer = g.Key == "explorer.exe";
            int answer;
            if (isExplorer) answer = DarkDialog.Ask(this, S, title, msg, warn, "*Restart Explorer", "!End task", "Cancel");
            else if (warn != null) answer = DarkDialog.Ask(this, S, title, msg, warn, "!End task", "*Cancel");
            else answer = DarkDialog.Ask(this, S, title, msg, null, "*!End task", "Cancel");

            bool restartExplorer = isExplorer && answer == 0;
            bool go = isExplorer ? answer == 0 || answer == 1 : answer == 0;
            if (!go) return;

            int ended = 0, gone = 0, denied = 0, failed = 0, lastErr = 0;
            var waits = new List<IntPtr>();
            foreach (Proc p in targets)
            {
                int err;
                switch (Kill(p, waits, out err))
                {
                    case 0: ended++; break;
                    case 1: gone++; break;
                    case 2: denied++; break;
                    default: failed++; lastErr = err; break;
                }
            }
            var sw = Stopwatch.StartNew();
            foreach (IntPtr h in waits)
            {
                long left = 700 - sw.ElapsedMilliseconds;
                if (left > 0) Native.WaitForSingleObject(h, (uint)left);
                Native.CloseHandle(h);
            }

            if (restartExplorer) RestartExplorerSoon();

            if (ended + gone > 0 && denied == 0 && failed == 0)
                Status("Ended " + name + (targets.Count > 1 ? "  ·  " + targets.Count + " processes" : "") + "  ·  freed about " + Theme.Bytes(ram), Theme.Good);
            else if (failed > 0 && denied == 0)
                Status("Couldn't end " + name + " (" + new Win32Exception(lastErr).Message.TrimEnd('.') + ")", Theme.Bad);

            Tick(false);

            if (denied > 0)
            {
                string part = ended > 0 ? "Ended " + ended + " of " + targets.Count + " processes, but Windows refused the other " + denied + ". " : "";
                if (!elevated)
                {
                    Status("Access denied: " + name + " runs as administrator", Theme.Bad);
                    int a = DarkDialog.Ask(this, S, "Access denied",
                        part + name + " runs with administrator rights, so Windows won't let a normal app end it. " +
                        "Restart Core Task Manager as administrator, then try again.", null, "*Restart as admin", "Cancel");
                    if (a == 0) RestartAsAdmin(g.Name);
                }
                else
                {
                    Status("Access denied: Windows protects " + name, Theme.Bad);
                    DarkDialog.Ask(this, S, "Access denied",
                        part + name + " is a protected process (for example antivirus or a system service). Windows doesn't let any app end it, even as administrator.",
                        null, "*OK");
                }
            }
        }

        // 0 = ended, 1 = already gone, 2 = access denied, 3 = other failure
        static int Kill(Proc p, List<IntPtr> waits, out int err)
        {
            err = 0;
            IntPtr h = Native.OpenProcess(Native.PROCESS_TERMINATE | Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.SYNCHRONIZE, false, p.Pid);
            if (h == IntPtr.Zero)
            {
                err = Marshal.GetLastWin32Error();
                return err == Native.ERROR_ACCESS_DENIED ? 2 : err == Native.ERROR_INVALID_PARAMETER ? 1 : 3;
            }
            long created, exit, kernel, user;
            // The PID may have been reused by a different process since the last refresh.
            if (Native.GetProcessTimes(h, out created, out exit, out kernel, out user) && created != p.CreateTime)
            {
                Native.CloseHandle(h);
                return 1;
            }
            if (!Native.TerminateProcess(h, 1))
            {
                err = Marshal.GetLastWin32Error();
                bool exited = Native.WaitForSingleObject(h, 0) == 0;
                Native.CloseHandle(h);
                if (exited) return 1;
                return err == Native.ERROR_ACCESS_DENIED ? 2 : 3;
            }
            waits.Add(h);
            return 0;
        }

        void RestartExplorerSoon()
        {
            var t = new Timer { Interval = 1500 };
            t.Tick += delegate
            {
                t.Stop();
                t.Dispose();
                if (Process.GetProcessesByName("explorer").Length > 0) return;   // Windows already restarted it
                try { Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")); }
                catch { Status("Explorer didn't restart. Press Win+R, type explorer, press Enter.", Theme.Warn); }
            };
            t.Start();
        }

        void RestartAsAdmin(string select)
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, "--select \"" + select + "\"");
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                Close();
            }
            catch (Win32Exception)
            {
                Status("Restart as administrator was cancelled.", Theme.TextMid);
            }
        }

        // ---------------- settings ----------------

        void LoadSettings()
        {
            int w = 600, h = 760, x = int.MinValue, y = int.MinValue;
            bool max = false;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegKey))
                    if (k != null)
                    {
                        w = (int)k.GetValue("W", w);
                        h = (int)k.GetValue("H", h);
                        x = (int)k.GetValue("X", x);
                        y = (int)k.GetValue("Y", y);
                        max = (int)k.GetValue("Max", 0) == 1;
                        flat = (int)k.GetValue("Flat", 0) == 1;
                        sampler.SortCpu = (int)k.GetValue("SortCpu", 0) == 1;
                    }
            }
            catch { }
            var size = new Size((int)(Math.Max(460, w) * S), (int)(Math.Max(420, h) * S));
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            var rect = new Rectangle(x, y, size.Width, size.Height);
            bool onScreen = false;
            foreach (Screen sc in Screen.AllScreens)
                if (sc.WorkingArea.IntersectsWith(new Rectangle(x + 40, y + 10, 120, 40))) onScreen = true;
            if (x == int.MinValue || !onScreen)
                rect = new Rectangle(wa.X + (wa.Width - size.Width) / 2, wa.Y + (wa.Height - size.Height) / 2,
                    Math.Min(size.Width, wa.Width), Math.Min(size.Height, wa.Height));
            Bounds = rect;
            if (max) WindowState = FormWindowState.Maximized;
        }

        void SaveSettings()
        {
            try
            {
                Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RegKey))
                {
                    k.SetValue("X", b.X);
                    k.SetValue("Y", b.Y);
                    k.SetValue("W", (int)(b.Width / S));
                    k.SetValue("H", (int)(b.Height / S));
                    k.SetValue("Max", WindowState == FormWindowState.Maximized ? 1 : 0);
                    k.SetValue("Flat", flat ? 1 : 0);
                    k.SetValue("SortCpu", sampler.SortCpu ? 1 : 0);
                }
            }
            catch { }
        }
    }
}
