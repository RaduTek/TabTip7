using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace TabTip7
{
    internal interface ITouchSink
    {
        void ContactDown(int id, Point pt, bool pen);
        void ContactMove(int id, Point pt, bool pen);
        void ContactUp(int id, Point pt, bool pen);
        /// <summary>A pen report: whether it hovers above the screen (in range, tip up) and its barrel button is held.</summary>
        void PenHover(Point pt, bool hovering, bool barrel);
    }

    /// <summary>Hidden top-level window that receives WM_INPUT.</summary>
    internal sealed class HostWindow : NativeWindow, IDisposable
    {
        public event Action<IntPtr> Input;
        public event Action DisplayChanged;

        // Windows 8 and later animate a rotation, and the taskbar moves (changing the work area)
        // after WM_DISPLAYCHANGE, so layouts are redone a few times while things settle.
        static readonly int[] SettleMs = { 150, 500, 1000, 2000 };
        readonly System.Windows.Forms.Timer settle = new System.Windows.Forms.Timer();
        long changedAt;
        int settleStep;

        public HostWindow()
        {
            CreateHandle(new CreateParams { Caption = "TabTip7Host" });
            settle.Tick += OnSettleTick;
        }

        void OnDisplayChange()
        {
            RaiseDisplayChanged();
            changedAt = Clock.Now;
            settleStep = 0;
            settle.Interval = SettleMs[0];
            settle.Start();
        }

        void OnSettleTick(object sender, EventArgs e)
        {
            settle.Stop();
            RaiseDisplayChanged();
            if (++settleStep < SettleMs.Length)
            {
                settle.Interval = (int)Math.Max(1, SettleMs[settleStep] - (Clock.Now - changedAt));
                settle.Start();
            }
        }

        void RaiseDisplayChanged()
        {
            var h = DisplayChanged;
            if (h == null) return;
            try { h(); }
            catch (Exception ex) { Log.Write("Display change error: " + ex); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_INPUT)
            {
                var h = Input;
                if (h != null)
                {
                    try { h(m.LParam); }
                    catch (Exception ex) { Log.Write("WM_INPUT error: " + ex); }
                }
            }
            else if (m.Msg == Native.WM_DISPLAYCHANGE)
            {
                OnDisplayChange(); // resolution or rotation changed
            }
            else if (m.Msg == Native.WM_SETTINGCHANGE && (int)(long)m.WParam == Native.SPI_SETWORKAREA)
            {
                OnDisplayChange(); // taskbar moved or resized
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            settle.Dispose();
            DestroyHandle();
        }
    }

    /// <summary>
    /// Reads touch-screen digitizer reports through Raw Input. Unlike promoted mouse messages,
    /// this sees contacts in real time (needed for the press-and-hold ring) and works no matter
    /// which window has focus.
    /// </summary>
    internal sealed class RawTouchSource
    {
        const int OK = Native.HIDP_STATUS_SUCCESS;
        const ushort PAGE_GENERIC = 0x01, PAGE_DIGITIZER = 0x0D;
        const ushort USAGE_X = 0x30, USAGE_Y = 0x31, USAGE_TIP = 0x42, USAGE_IN_RANGE = 0x32, USAGE_BARREL = 0x44, USAGE_CONTACT_ID = 0x51, USAGE_CONTACT_COUNT = 0x54;
        const int StaleMs = 1500;

        sealed class Slot { public ushort Link; public int XMin, XMax, YMin, YMax; public bool HasId; }
        sealed class Device { public IntPtr Preparsed; public readonly List<Slot> Slots = new List<Slot>(); public bool HasCount; public ushort CountLink; public bool IsPen; }
        sealed class Contact { public Point Pt; public long LastSeen; public bool Pen; }
        const int PenIdOffset = 0x10000; // keeps pen and touch contact ids apart

        readonly ITouchSink sink;
        readonly Dictionary<IntPtr, Device> devices = new Dictionary<IntPtr, Device>();
        readonly Dictionary<int, Contact> down = new Dictionary<int, Contact>();
        readonly ushort[] usageBuf = new ushort[64];

        Rectangle screenBounds;
        int orientation;

        public RawTouchSource(ITouchSink sink)
        {
            this.sink = sink;
            RefreshDisplay();
        }

        /// <summary>Re-reads the primary screen's bounds and rotation (call on WM_DISPLAYCHANGE).</summary>
        public void RefreshDisplay()
        {
            Rectangle bounds = Display.Bounds;
            var dm = new Native.DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(Native.DEVMODE));
            int rot = Native.EnumDisplaySettings(Display.DeviceName, Native.ENUM_CURRENT_SETTINGS, ref dm)
                ? dm.dmDisplayOrientation : Native.DMDO_DEFAULT;
            if (bounds == screenBounds && rot == orientation) return;
            screenBounds = bounds;
            orientation = rot;
            Log.Write("Display: " + screenBounds + ", rotation " + (orientation * 90) + " degrees");
        }

        /// <summary>
        /// Maps a digitizer position (normalized 0..1 in the panel's native orientation)
        /// to screen pixels, accounting for display rotation.
        /// </summary>
        Point ToScreen(double u, double v)
        {
            double sx, sy;
            switch (orientation)
            {
                case Native.DMDO_90:  sx = 1 - v; sy = u;     break; // portrait
                case Native.DMDO_180: sx = 1 - u; sy = 1 - v; break; // landscape (flipped)
                case Native.DMDO_270: sx = v;     sy = 1 - u; break; // portrait (flipped)
                default:              sx = u;     sy = v;     break;
            }
            Rectangle r = screenBounds; // width/height already reflect the rotation
            return new Point(r.Left + (int)Math.Round(sx * (r.Width - 1)), r.Top + (int)Math.Round(sy * (r.Height - 1)));
        }

        public bool Register(IntPtr hwnd)
        {
            var rid = new[]
            {
                new Native.RAWINPUTDEVICE { UsagePage = PAGE_DIGITIZER, Usage = 0x04 /* touch screen */, Flags = Native.RIDEV_INPUTSINK, Target = hwnd },
                new Native.RAWINPUTDEVICE { UsagePage = PAGE_DIGITIZER, Usage = 0x02 /* pen */, Flags = Native.RIDEV_INPUTSINK, Target = hwnd }
            };
            bool ok = Native.RegisterRawInputDevices(rid, (uint)rid.Length, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE)));
            Log.Write("Register touch screen and pen raw input: " + (ok ? "ok" : "failed, error " + Marshal.GetLastWin32Error()));
            return ok;
        }

        public void HandleInput(IntPtr hRawInput)
        {
            uint headerSize = (uint)(8 + 2 * IntPtr.Size);
            uint size = 0;
            Native.GetRawInputData(hRawInput, Native.RID_INPUT, IntPtr.Zero, ref size, headerSize);
            if (size == 0) return;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (Native.GetRawInputData(hRawInput, Native.RID_INPUT, buf, ref size, headerSize) != size) return;
                if (Marshal.ReadInt32(buf, 0) != Native.RIM_TYPEHID) return;
                IntPtr hDevice = Marshal.ReadIntPtr(buf, 8);
                int sizeHid = Marshal.ReadInt32(buf, (int)headerSize);
                int count = Marshal.ReadInt32(buf, (int)headerSize + 4);
                Device dev = GetDevice(hDevice);
                if (dev == null || sizeHid <= 0) return;
                var report = new byte[sizeHid];
                for (int i = 0; i < count; i++)
                {
                    Marshal.Copy(IntPtr.Add(buf, (int)headerSize + 8 + i * sizeHid), report, 0, sizeHid);
                    ParseReport(dev, report);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        Device GetDevice(IntPtr h)
        {
            Device dev;
            if (devices.TryGetValue(h, out dev)) return dev;
            dev = null;
            uint size = 0;
            Native.GetRawInputDeviceInfo(h, Native.RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
            if (size > 0)
            {
                IntPtr pp = Marshal.AllocHGlobal((int)size); // kept for the life of the process
                if (Native.GetRawInputDeviceInfo(h, Native.RIDI_PREPARSEDDATA, pp, ref size) == size)
                    dev = BuildDevice(pp);
                if (dev == null) Marshal.FreeHGlobal(pp);
            }
            Log.Write("Digitizer " + h + ": " + (dev == null ? "unusable" : (dev.IsPen ? "pen, " : "touch, ") + dev.Slots.Count + " contact slot(s), contact count " + (dev.HasCount ? "yes" : "no")));
            devices[h] = dev;
            return dev;
        }

        static Device BuildDevice(IntPtr pp)
        {
            var caps = new byte[64];
            if (Native.HidP_GetCaps(pp, caps) != OK) return null;
            ushort nValue = BitConverter.ToUInt16(caps, 48); // NumberInputValueCaps
            if (nValue == 0) return null;
            var vc = new byte[72 * nValue]; // sizeof(HIDP_VALUE_CAPS) == 72
            ushort len = nValue;
            if (Native.HidP_GetValueCaps(Native.HidP_Input, vc, ref len, pp) != OK) return null;

            // HIDP_CAPS starts with the top-level collection's Usage: 0x02 = pen, 0x04 = touch screen.
            var dev = new Device { Preparsed = pp, IsPen = BitConverter.ToUInt16(caps, 0) == 0x02 };
            var xs = new Dictionary<ushort, Slot>();
            var ys = new Dictionary<ushort, int[]>();
            var ids = new HashSet<ushort>();
            for (int i = 0; i < len; i++)
            {
                int o = i * 72;
                ushort page = BitConverter.ToUInt16(vc, o);
                ushort link = BitConverter.ToUInt16(vc, o + 6);
                bool isRange = vc[o + 12] != 0;
                int bits = BitConverter.ToUInt16(vc, o + 18);
                int lmin = BitConverter.ToInt32(vc, o + 40), lmax = BitConverter.ToInt32(vc, o + 44);
                if (lmax <= lmin && bits > 0 && bits < 32) { lmin = 0; lmax = (1 << bits) - 1; }
                ushort usage = BitConverter.ToUInt16(vc, o + 56);
                if (isRange) continue;
                if (page == PAGE_GENERIC && usage == USAGE_X) xs[link] = new Slot { Link = link, XMin = lmin, XMax = lmax };
                else if (page == PAGE_GENERIC && usage == USAGE_Y) ys[link] = new[] { lmin, lmax };
                else if (page == PAGE_DIGITIZER && usage == USAGE_CONTACT_ID) ids.Add(link);
                else if (page == PAGE_DIGITIZER && usage == USAGE_CONTACT_COUNT) { dev.HasCount = true; dev.CountLink = link; }
            }
            foreach (var kv in xs)
            {
                int[] y;
                if (!ys.TryGetValue(kv.Key, out y)) continue;
                kv.Value.YMin = y[0];
                kv.Value.YMax = y[1];
                kv.Value.HasId = ids.Contains(kv.Key);
                dev.Slots.Add(kv.Value);
            }
            dev.Slots.Sort((a, b) => a.Link.CompareTo(b.Link));
            return dev.Slots.Count > 0 ? dev : null;
        }

        void ParseReport(Device dev, byte[] r)
        {
            uint len = (uint)r.Length;
            int contactCount = -1;
            if (dev.HasCount)
            {
                uint v;
                if (Native.HidP_GetUsageValue(Native.HidP_Input, PAGE_DIGITIZER, dev.CountLink, USAGE_CONTACT_COUNT, out v, dev.Preparsed, r, len) == OK)
                    contactCount = (int)v;
            }
            // Assumes the touch screen covers the primary monitor (typical for tablets).
            long now = Clock.Now;
            for (int i = 0; i < dev.Slots.Count; i++)
            {
                if (contactCount > 0 && i >= contactCount) break;
                Slot s = dev.Slots[i];
                uint x, y, id = (uint)i;
                if (Native.HidP_GetUsageValue(Native.HidP_Input, PAGE_GENERIC, s.Link, USAGE_X, out x, dev.Preparsed, r, len) != OK) continue;
                if (Native.HidP_GetUsageValue(Native.HidP_Input, PAGE_GENERIC, s.Link, USAGE_Y, out y, dev.Preparsed, r, len) != OK) continue;
                if (s.HasId) Native.HidP_GetUsageValue(Native.HidP_Input, PAGE_DIGITIZER, s.Link, USAGE_CONTACT_ID, out id, dev.Preparsed, r, len);

                bool tip = false, inRange = false, barrel = false;
                uint n = (uint)usageBuf.Length;
                if (Native.HidP_GetUsages(Native.HidP_Input, PAGE_DIGITIZER, s.Link, usageBuf, ref n, dev.Preparsed, r, len) == OK)
                    for (int j = 0; j < n; j++)
                    {
                        if (usageBuf[j] == USAGE_TIP) tip = true;
                        else if (usageBuf[j] == USAGE_IN_RANGE) inRange = true;
                        else if (usageBuf[j] == USAGE_BARREL) barrel = true;
                    }

                // Hybrid-mode continuation report (count 0): only trust slots that are touching.
                if (contactCount == 0 && !tip) continue;

                double u = (double)((int)x - s.XMin) / Math.Max(1, s.XMax - s.XMin);
                double v = (double)((int)y - s.YMin) / Math.Max(1, s.YMax - s.YMin);
                var pt = ToScreen(Math.Max(0, Math.Min(1, u)), Math.Max(0, Math.Min(1, v)));
                Update(dev.IsPen ? (int)id + PenIdOffset : (int)id, tip, pt, now, dev.IsPen);
                if (dev.IsPen) sink.PenHover(pt, inRange && !tip, barrel);
            }
        }

        void Update(int id, bool tip, Point pt, long now, bool pen)
        {
            Contact c;
            bool known = down.TryGetValue(id, out c);
            if (tip)
            {
                if (!known)
                {
                    down[id] = new Contact { Pt = pt, LastSeen = now, Pen = pen };
                    sink.ContactDown(id, pt, pen);
                }
                else
                {
                    c.LastSeen = now;
                    if (c.Pt != pt) { c.Pt = pt; sink.ContactMove(id, pt, pen); }
                }
            }
            else if (known)
            {
                down.Remove(id);
                sink.ContactUp(id, pt, pen);
            }
        }

        /// <summary>Releases contacts whose "up" report was missed.</summary>
        public void Sweep()
        {
            if (down.Count == 0) return;
            long now = Clock.Now;
            List<int> stale = null;
            foreach (var kv in down)
                if (now - kv.Value.LastSeen > StaleMs) (stale ?? (stale = new List<int>())).Add(kv.Key);
            if (stale == null) return;
            foreach (int id in stale)
            {
                var c = down[id];
                down.Remove(id);
                sink.ContactUp(id, c.Pt, c.Pen);
            }
        }
    }

    /// <summary>Drives the feedback with the real mouse's left button, for testing without a touch screen.</summary>
    internal sealed class MouseSimSource : IDisposable
    {
        readonly ITouchSink sink;
        readonly SynchronizationContext ui;
        readonly Native.LowLevelProc proc;
        IntPtr hook;
        bool down;

        public MouseSimSource(ITouchSink sink)
        {
            this.sink = sink;
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            proc = HookProc;
            hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, proc, Native.GetModuleHandle(null), 0);
            Log.Write("Mouse test mode hook: " + (hook != IntPtr.Zero ? "ok" : "failed"));
        }

        IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                var m = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                uint extra = (uint)(m.dwExtraInfo.ToInt64() & 0xFFFFFFFF);
                bool fromTouchOrPen = (extra & 0xFFFFFF00) == 0xFF515700; // MI_WP_SIGNATURE
                if (!fromTouchOrPen)
                {
                    int msg = wParam.ToInt32();
                    var pt = new Point(m.pt.X, m.pt.Y);
                    // Deferred so the hook returns immediately (low-level hooks have a timeout).
                    if (msg == Native.WM_LBUTTONDOWN) { down = true; ui.Post(_ => sink.ContactDown(0, pt, false), null); }
                    else if (msg == Native.WM_MOUSEMOVE && down) ui.Post(_ => sink.ContactMove(0, pt, false), null);
                    else if (msg == Native.WM_LBUTTONUP && down) { down = false; ui.Post(_ => sink.ContactUp(0, pt, false), null); }
                }
            }
            return Native.CallNextHookEx(hook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }
    }
}
