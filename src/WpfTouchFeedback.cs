using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace TabTip7
{
    /// <summary>
    /// Turns off the system tap feedback in WPF apps while TabTip7 runs.
    /// WPF gets touch and pen through WISP (wisp.dll, loaded in the WPF process), which has DWM draw its own
    /// feedback and ignores SPI_SETCONTACTVISUALIZATION. WISP ORs the window's
    /// "MicrosoftTabletPenServiceProperty" bits into the gesture flags WPF reports, so setting the
    /// feedback-off bits on WPF windows works even though WPF answers WM_TABLET_QUERYSYSTEMGESTURESTATUS itself.
    /// The bits are put on existing WPF windows at start, on new ones as they are created and shown, and removed on exit.
    /// Those bits don't cover the press-and-hold animation; WispHoldPatch handles that in the same WPF processes.
    /// </summary>
    internal static class WpfTouchFeedback
    {
        const string PropName = "MicrosoftTabletPenServiceProperty";
        // TABLET_DISABLE_PENTAPFEEDBACK | TABLET_DISABLE_PENBARRELFEEDBACK: visuals only, gestures keep working.
        const int Bits = 0x00000008 | 0x00000010;

        const uint EVENT_OBJECT_CREATE = 0x8000, EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_SHOW = 0x8002;
        const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
        const int OBJID_WINDOW = 0;

        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        delegate bool EnumProc(IntPtr hwnd, IntPtr param);

        [DllImport("user32.dll")]
        static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr param);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.POINT pt);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetProp(IntPtr hwnd, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr hwnd, string name);

        static readonly WinEventProc onEvent = OnWinEvent;   // kept alive: the hook calls it
        static readonly EnumProc onEnum = OnEnum;
        static readonly uint ownPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        static readonly StringBuilder cls = new StringBuilder(64);
        // Window -> the bits this app added (those it was missing), so exit takes back only those.
        static readonly Dictionary<IntPtr, int> added = new Dictionary<IntPtr, int>();
        static readonly HashSet<uint> wpfPids = new HashSet<uint>();   // processes seen with WPF windows
        static IntPtr hook;

        /// <summary>Must be called on a thread that runs a message loop (the hook's events arrive there).</summary>
        public static void Disable()
        {
            if (hook != IntPtr.Zero) return;
            // Create, destroy and show (adjacent event ids). WPF sets the property itself right after creating
            // the window, overwriting it, so the bits are added again when the window is shown.
            hook = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_SHOW, IntPtr.Zero, onEvent, 0, 0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            if (hook == IntPtr.Zero) Log.Write("WPF touch feedback: SetWinEventHook failed");
            EnumWindows(onEnum, IntPtr.Zero);
            Log.Write("WPF touch feedback off on " + added.Count + " existing window(s)");
        }

        public static void Restore()
        {
            if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; }
            foreach (KeyValuePair<IntPtr, int> w in added)
            {
                if (!IsWindow(w.Key)) continue;
                int rest = GetProp(w.Key, PropName).ToInt32() & ~w.Value;
                if (rest == 0) RemoveProp(w.Key, PropName);
                else SetProp(w.Key, PropName, new IntPtr(rest));
            }
            added.Clear();
            wpfPids.Clear();
            WispHoldPatch.RestoreAll();
        }

        /// <summary>
        /// A touch or pen contact went down: patch the WPF app under it if its wisp.dll was not loaded yet when
        /// its windows appeared (the hold animation only starts after the hold time, so this is in time).
        /// </summary>
        public static void OnContactDown(Point pt)
        {
            if (hook == IntPtr.Zero) return;
            IntPtr hwnd = WindowFromPoint(new Native.POINT(pt.X, pt.Y));
            if (hwnd == IntPtr.Zero) return;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (wpfPids.Contains(pid)) WispHoldPatch.Ensure(pid);
        }

        static bool OnEnum(IntPtr hwnd, IntPtr param)
        {
            Apply(hwnd);
            EnumChildWindows(hwnd, onEnum, IntPtr.Zero);   // WPF hosted in other apps (ElementHost) is a child window
            return true;
        }

        static void OnWinEvent(IntPtr h, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
            if (ev == EVENT_OBJECT_DESTROY) added.Remove(hwnd);
            else Apply(hwnd);
        }

        static void Apply(IntPtr hwnd)
        {
            cls.Length = 0;
            if (GetClassName(hwnd, cls, cls.Capacity) == 0 || !cls.ToString().StartsWith("HwndWrapper[", StringComparison.Ordinal)) return;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == ownPid) return;
            wpfPids.Add(pid);
            WispHoldPatch.Ensure(pid);

            int cur = GetProp(hwnd, PropName).ToInt32();
            int missing = Bits & ~cur;
            if (missing == 0) return;   // the app already turned it off itself
            int had;
            added.TryGetValue(hwnd, out had);
            if (SetProp(hwnd, PropName, new IntPtr(cur | missing))) added[hwnd] = had | missing;
            else Log.Write("WPF touch feedback: SetProp on " + hwnd + " failed: " + Marshal.GetLastWin32Error());
        }
    }
}
