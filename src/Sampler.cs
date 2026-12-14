using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CoreTaskManager
{
    abstract class Item
    {
        public long Ram;    // private working set, bytes (what Task Manager calls "Memory")
        public double Cpu;  // percent of the whole machine
    }

    sealed class Proc : Item
    {
        public int Pid, ParentPid, Threads, Seen;
        public long Key, CreateTime, CpuTime;
        public string Name, RowKey, Title;
        public Group Group;
    }

    sealed class Group : Item
    {
        public readonly string Key, Name, Display, RowKey;
        public readonly List<Proc> Procs = new List<Proc>();   // ordered, biggest first
        public readonly List<Proc> Born = new List<Proc>();
        // Filled in once, off the UI thread.
        public volatile string Path, Description, DescLower;
        public volatile Bitmap Icon;
        public bool InfoRequested;
        public int[] InfoPids;

        public Group(string name)
        {
            Name = name;
            Key = name.ToLowerInvariant();
            RowKey = "g:" + Key;
            Display = Key.EndsWith(".exe") ? name.Substring(0, name.Length - 4) : name;
        }
    }

    // Samples all processes with NtQuerySystemInformation and keeps three orderings
    // (apps, processes inside each app, flat list) that change only when a value clearly overtakes
    // its neighbour, so rows don't flicker past each other on every refresh.
    sealed class Sampler : IDisposable
    {
        IntPtr buf;
        int bufSize = 1 << 20;
        readonly Dictionary<long, Proc> procs = new Dictionary<long, Proc>();
        readonly Dictionary<string, Group> groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        public readonly List<Group> GroupOrder = new List<Group>();
        public readonly List<Proc> FlatOrder = new List<Proc>();
        readonly List<Group> newGroups = new List<Group>();
        readonly List<Proc> born = new List<Proc>();
        readonly List<long> dead = new List<long>();
        readonly int ncpu = Environment.ProcessorCount;
        long lastTs;
        int stamp;
        bool sorted, sortedByCpu;

        public bool SortCpu, Frozen;
        public double TotalCpu;
        public int ProcessCount;
        public ulong TotalPhys, AvailPhys;

        readonly Dictionary<int, string> titles = new Dictionary<int, string>();
        readonly Native.EnumWindowsProc enumCb;
        readonly StringBuilder sb = new StringBuilder(260);

        readonly BlockingCollection<Group> infoQueue = new BlockingCollection<Group>();
        Control ui;

        public Sampler()
        {
            enumCb = OnWindow;
            var t = new Thread(InfoWorker);
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public void ForceResort() { sorted = false; }

        public void Sample()
        {
            stamp++;
            uint st;
            int ret;
            while (true)
            {
                if (buf == IntPtr.Zero) buf = Marshal.AllocHGlobal(bufSize);
                st = Native.NtQuerySystemInformation(Native.SystemProcessInformation, buf, bufSize, out ret);
                if (st != Native.STATUS_INFO_LENGTH_MISMATCH) break;
                Marshal.FreeHGlobal(buf);
                buf = IntPtr.Zero;
                bufSize = Math.Max(bufSize * 2, ret + 256 * 1024);
            }
            if (st != 0) return;

            long ts = Stopwatch.GetTimestamp();
            double wall = lastTs == 0 ? 0 : (ts - lastTs) * 1e7 / Stopwatch.Frequency;
            lastTs = ts;
            double denom = wall * ncpu;

            CollectTitles();
            born.Clear();
            newGroups.Clear();

            // SYSTEM_PROCESS_INFORMATION offsets (same on x86 up to ImageName).
            int P = IntPtr.Size;
            const int nameOff = 0x38;
            int after = nameOff + 2 * P;
            int pidOff = (after + 4 + P - 1) / P * P;

            int off = 0, count = 0;
            double idle = -1;
            while (true)
            {
                IntPtr e = buf + off;
                int next = Marshal.ReadInt32(e, 0);
                int pid = (int)(long)Marshal.ReadIntPtr(e, pidOff);
                long create = Marshal.ReadInt64(e, 0x20);
                long cpuT = Marshal.ReadInt64(e, 0x28) + Marshal.ReadInt64(e, 0x30);
                long key = unchecked(create ^ ((long)pid << 40) ^ pid);
                Proc p;
                if (!procs.TryGetValue(key, out p))
                {
                    p = new Proc();
                    p.Pid = pid;
                    p.CreateTime = create;
                    p.Key = key;
                    p.RowKey = "p:" + key.ToString(CultureInfo.InvariantCulture);
                    int len = (ushort)Marshal.ReadInt16(e, nameOff);
                    IntPtr nb = Marshal.ReadIntPtr(e, nameOff + P);
                    p.Name = pid == 0 ? "Idle" : (nb == IntPtr.Zero || len == 0) ? "System" : Marshal.PtrToStringUni(nb, len / 2);
                    p.ParentPid = (int)(long)Marshal.ReadIntPtr(e, pidOff + P);
                    p.CpuTime = cpuT;
                    procs[key] = p;
                    if (pid != 0) born.Add(p);
                }
                else
                {
                    double d = cpuT - p.CpuTime;
                    p.CpuTime = cpuT;
                    p.Cpu = denom > 0 ? Math.Max(0, Math.Min(100, d * 100.0 / denom)) : 0;
                }
                p.Ram = Marshal.ReadInt64(e, 0x08);
                p.Threads = Marshal.ReadInt32(e, 0x04);
                p.Seen = stamp;
                string t;
                p.Title = titles.TryGetValue(pid, out t) ? t : null;
                if (pid == 0) idle = p.Cpu; else count++;
                if (next == 0) break;
                off += next;
            }

            // Drop processes that exited.
            dead.Clear();
            foreach (var kv in procs) if (kv.Value.Seen != stamp) dead.Add(kv.Key);
            foreach (long k in dead)
            {
                Proc p = procs[k];
                procs.Remove(k);
                if (p.Group != null) p.Group.Procs.Remove(p);
            }
            if (dead.Count > 0) FlatOrder.RemoveAll(x => x.Seen != stamp);

            foreach (Proc p in born)
            {
                Group g;
                if (!groups.TryGetValue(p.Name, out g))
                {
                    g = new Group(p.Name);
                    groups[p.Name] = g;
                    newGroups.Add(g);
                }
                p.Group = g;
                g.Born.Add(p);
            }

            bool full = !sorted || sortedByCpu != SortCpu;
            List<string> empty = null;
            foreach (Group g in groups.Values)
            {
                long ram = 0;
                double cpu = 0;
                foreach (Proc p in g.Procs) { ram += p.Ram; cpu += p.Cpu; }
                foreach (Proc p in g.Born) { ram += p.Ram; cpu += p.Cpu; }
                g.Ram = ram;
                g.Cpu = cpu;
                if (g.Procs.Count + g.Born.Count == 0) { (empty ?? (empty = new List<string>())).Add(g.Key); continue; }
                Arrange(g.Procs, g.Born, SortCpu, Frozen, full);
                g.Born.Clear();
            }
            if (empty != null)
            {
                foreach (string k in empty) groups.Remove(k);
                GroupOrder.RemoveAll(g => g.Procs.Count == 0);
            }
            Arrange(GroupOrder, newGroups, SortCpu, Frozen, full);
            Arrange(FlatOrder, born, SortCpu, Frozen, full);
            sorted = true;
            sortedByCpu = SortCpu;

            TotalCpu = idle >= 0 && denom > 0 ? Math.Max(0, Math.Min(100, 100 - idle)) : 0;
            ProcessCount = count;
            var ms = new Native.MEMORYSTATUSEX();
            ms.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
            if (Native.GlobalMemoryStatusEx(ref ms)) { TotalPhys = ms.ullTotalPhys; AvailPhys = ms.ullAvailPhys; }
        }

        public int AppCount { get { return GroupOrder.Count; } }

        public bool IsRunning(string exeName)
        {
            Group g;
            return groups.TryGetValue(exeName, out g) && g.Procs.Count > 0;
        }

        public Group FindGroup(string exeName)
        {
            Group g;
            return groups.TryGetValue(exeName, out g) ? g : null;
        }

        // ---------- ordering with hysteresis ----------

        static int CmpRam(Item a, Item b)
        {
            int c = b.Ram.CompareTo(a.Ram);
            return c != 0 ? c : b.Cpu.CompareTo(a.Cpu);
        }

        static int CmpCpu(Item a, Item b)
        {
            int c = b.Cpu.CompareTo(a.Cpu);
            return c != 0 ? c : b.Ram.CompareTo(a.Ram);
        }

        // a should move above b only when clearly bigger.
        static bool Above(Item a, Item b, bool cpu)
        {
            if (cpu) return a.Cpu > b.Cpu + 0.4;
            return a.Ram > b.Ram + b.Ram / 25 + 256 * 1024;
        }

        static void Arrange<T>(List<T> order, List<T> fresh, bool cpu, bool frozen, bool full) where T : Item
        {
            Comparison<T> cmp = cpu ? (Comparison<T>)((a, b) => CmpCpu(a, b)) : (a, b) => CmpRam(a, b);
            if (full)
            {
                order.AddRange(fresh);
                order.Sort(cmp);
                return;
            }
            if (!frozen)
            {
                for (int i = 1; i < order.Count; i++)
                    for (int j = i; j > 0 && Above(order[j], order[j - 1], cpu); j--)
                    {
                        T tmp = order[j]; order[j] = order[j - 1]; order[j - 1] = tmp;
                    }
            }
            if (fresh.Count > 1) fresh.Sort(cmp);
            foreach (T f in fresh)
            {
                if (frozen) { order.Add(f); continue; }
                int i = 0;
                while (i < order.Count && cmp(order[i], f) <= 0) i++;
                order.Insert(i, f);
            }
        }

        // ---------- window titles (to tell processes of one app apart) ----------

        void CollectTitles()
        {
            titles.Clear();
            try { Native.EnumWindows(enumCb, IntPtr.Zero); } catch { }
        }

        bool OnWindow(IntPtr h, IntPtr l)
        {
            if (!Native.IsWindowVisible(h) || Native.GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            int cloaked;
            if (Native.DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out cloaked, 4) == 0 && cloaked != 0) return true;
            sb.Length = 0;
            if (Native.InternalGetWindowText(h, sb, sb.Capacity) <= 0) return true;
            int pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (!titles.ContainsKey(pid)) titles[pid] = sb.ToString();
            return true;
        }

        // ---------- app path, description and icon (background thread) ----------

        public void RequestInfo(Group g, Control owner)
        {
            if (g.InfoRequested) return;
            g.InfoRequested = true;
            g.InfoPids = g.Procs.ConvertAll(p => p.Pid).ToArray();
            ui = owner;
            infoQueue.Add(g);
        }

        public static string ImagePath(int pid)
        {
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var s = new StringBuilder(1024);
                int size = s.Capacity;
                return Native.QueryFullProcessImageName(h, 0, s, ref size) ? s.ToString(0, size) : null;
            }
            finally { Native.CloseHandle(h); }
        }

        void InfoWorker()
        {
            foreach (Group g in infoQueue.GetConsumingEnumerable())
            {
                try
                {
                    int[] pids = g.InfoPids;
                    string path = null;
                    for (int i = 0; i < pids.Length && i < 6 && path == null; i++) path = ImagePath(pids[i]);
                    if (path == null) continue;
                    string desc = null;
                    try { desc = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch { }
                    if (desc != null)
                    {
                        desc = desc.Trim();
                        if (desc.Length == 0 || desc.Equals(g.Name, StringComparison.OrdinalIgnoreCase) ||
                            desc.Equals(g.Display, StringComparison.OrdinalIgnoreCase)) desc = null;
                    }
                    Bitmap bmp = null;
                    try
                    {
                        using (Icon ic = Icon.ExtractAssociatedIcon(path))
                            if (ic != null) bmp = ic.ToBitmap();
                    }
                    catch { }
                    g.Path = path;
                    g.Description = desc;
                    g.DescLower = desc != null ? desc.ToLowerInvariant() : null;
                    g.Icon = bmp;
                    Control c = ui;
                    if (c != null && c.IsHandleCreated) c.BeginInvoke((MethodInvoker)c.Invalidate);
                }
                catch { }
            }
        }

        public void Dispose()
        {
            infoQueue.CompleteAdding();
            if (buf != IntPtr.Zero) { Marshal.FreeHGlobal(buf); buf = IntPtr.Zero; }
        }
    }
}
