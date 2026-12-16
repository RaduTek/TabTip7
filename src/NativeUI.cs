using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TabTip7
{
    /// <summary>Win32 interop for the keyboard, edge tab and hint windows.</summary>
    internal static class NativeUI
    {
        public const int WM_MOVE = 0x0003, WM_SIZE = 0x0005, WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014;
        public const int WM_MOUSEACTIVATE = 0x0021, WM_GETMINMAXINFO = 0x0024;
        public const int WM_NCCALCSIZE = 0x0083, WM_NCHITTEST = 0x0084, WM_NCACTIVATE = 0x0086;
        public const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
        public const int WM_CAPTURECHANGED = 0x0215, WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232;
        public const int WM_POINTERUPDATE = 0x0245, WM_POINTERDOWN = 0x0246, WM_POINTERUP = 0x0247;
        public const int WM_POINTERLEAVE = 0x024A, WM_POINTERACTIVATE = 0x024B, WM_POINTERCAPTURECHANGED = 0x024C;
        public const int WM_MOUSELEAVE = 0x02A3, WM_DWMCOMPOSITIONCHANGED = 0x031E;
        public const int MA_NOACTIVATE = 3, PA_NOACTIVATE = 3;
        public const int HTCLIENT = 1, HTCAPTION = 2, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTRIGHT = 11, HTBOTTOM = 15, HTBOTTOMRIGHT = 17;
        public const int WS_THICKFRAME = 0x00040000, WS_CLIPCHILDREN = 0x02000000;
        public const int PT_TOUCH = 2, PT_PEN = 3;
        public const int POINTER_FLAG_INCONTACT = 0x4; // in the high word of a WM_POINTER* wParam

        /// <summary>Type of the pointer in a WM_POINTER* message, or 0 if unknown.</summary>
        public static int PointerType(IntPtr wParam)
        {
            int type;
            return GetPointerType((uint)(wParam.ToInt64() & 0xFFFF), out type) ? type : 0;
        }
        public const uint TME_LEAVE = 2;
        public const int SM_CXSIZEFRAME = 32, SM_CXPADDEDBORDER = 92;
        public const uint SWP_NOZORDER = 0x4, SWP_SHOWWINDOW = 0x40;
        public const uint GA_ROOT = 2;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
            public Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS { public int Left, Right, Top, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct PAINTSTRUCT
        {
            public IntPtr hdc;
            public int fErase;
            public RECT rcPaint;
            public int fRestore, fIncUpdate;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MINMAXINFO
        {
            public Native.POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("user32.dll")] public static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT ps);
        [DllImport("user32.dll")] public static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
        [DllImport("user32.dll")] public static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hwnd, ref Native.POINT pt);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr hwnd, ref Native.POINT pt);
        [DllImport("user32.dll")] public static extern IntPtr SetCapture(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr GetCapture();
        [DllImport("user32.dll")] public static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT tme);
        [DllImport("user32.dll")] public static extern IntPtr GetMessageExtraInfo();
        [DllImport("user32.dll")] public static extern bool GetPointerType(uint pointerId, out int pointerType);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Native.POINT pt);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint threadId);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr hdc, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("dwmapi.dll")] public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);
        [DllImport("user32.dll")] public static extern bool UpdateWindow(IntPtr hwnd);
        [DllImport("gdi32.dll")] public static extern bool GdiFlush();
        public const int DWMWA_CLOAK = 13; // Windows 8 and later
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Hides a window from the screen while it stays "visible" to the system (Windows 8+; no-op before).</summary>
        public static void Cloak(IntPtr hwnd, bool on)
        {
            int v = on ? 1 : 0;
            try { DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref v, 4); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        [DllImport("dwmapi.dll")] public static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref DWM_BLURBEHIND bb);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] public static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);

        public const int RGN_OR = 2;
        public const uint DWM_BB_ENABLE = 1, DWM_BB_BLURREGION = 2;

        [StructLayout(LayoutKind.Sequential)]
        public struct DWM_BLURBEHIND
        {
            public uint dwFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fEnable;
            public IntPtr hRgnBlur;
            [MarshalAs(UnmanagedType.Bool)] public bool fTransitionOnMaximized;
        }

        public static int LoWord(IntPtr p) { return unchecked((short)(long)p); }
        public static int HiWord(IntPtr p) { return unchecked((short)((long)p >> 16)); }

        /// <summary>True for mouse messages that Windows synthesized from touch or pen input.</summary>
        public static bool IsPromotedMouseMessage()
        {
            uint extra = (uint)(GetMessageExtraInfo().ToInt64() & 0xFFFFFFFF);
            return (extra & 0xFFFFFF00) == 0xFF515700;
        }

        static readonly uint ownPid = (uint)Process.GetCurrentProcess().Id;

        /// <summary>True if the window under a screen point belongs to this app.</summary>
        public static bool IsOwnWindowAt(Point pt)
        {
            IntPtr h = WindowFromPoint(new Native.POINT(pt.X, pt.Y));
            if (h == IntPtr.Zero) return false;
            IntPtr root = GetAncestor(h, GA_ROOT);
            uint pid;
            GetWindowThreadProcessId(root != IntPtr.Zero ? root : h, out pid);
            return pid == ownPid;
        }

        /// <summary>Opt a window out of press-and-hold, flicks and tap feedback (Tablet PC window property).</summary>
        public static void DisableTabletGestures(IntPtr hwnd)
        {
            // TABLET_DISABLE_PRESSANDHOLD | PENTAPFEEDBACK | PENBARRELFEEDBACK | FLICKS
            SetProp(hwnd, "MicrosoftTabletPenServiceProperty", new IntPtr(0x00000001 | 0x00000008 | 0x00000010 | 0x00010000));
        }
    }

    /// <summary>
    /// A 32bpp premultiplied DIB that GDI+ can draw into and that can be blitted to a glass window
    /// (alpha is kept) or pushed to a layered window.
    /// </summary>
    internal sealed class DibSurface : IDisposable
    {
        public readonly int Width, Height;
        public readonly Bitmap Bitmap;
        readonly IntPtr hbmp, memDC, oldObj;

        public DibSurface(int width, int height)
        {
            Width = Math.Max(1, width);
            Height = Math.Max(1, height);
            var bi = new NativeUI.BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf(typeof(NativeUI.BITMAPINFOHEADER)),
                biWidth = Width,
                biHeight = -Height, // top-down
                biPlanes = 1,
                biBitCount = 32
            };
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            memDC = Native.CreateCompatibleDC(screen);
            Native.ReleaseDC(IntPtr.Zero, screen);
            IntPtr bits;
            hbmp = NativeUI.CreateDIBSection(memDC, ref bi, 0, out bits, IntPtr.Zero, 0);
            oldObj = Native.SelectObject(memDC, hbmp);
            Bitmap = new Bitmap(Width, Height, Width * 4, PixelFormat.Format32bppPArgb, bits);
        }

        public IntPtr DC { get { return memDC; } }

        /// <summary>Copies another surface of the same size into this one, alpha included.</summary>
        public void CopyFrom(DibSurface other)
        {
            NativeUI.BitBlt(memDC, 0, 0, Width, Height, other.memDC, 0, 0, 0x00CC0020 /* SRCCOPY */);
            NativeUI.GdiFlush(); // finish before GDI+ draws on the bits
        }

        public void BlitTo(IntPtr hdc)
        {
            NativeUI.BitBlt(hdc, 0, 0, Width, Height, memDC, 0, 0, 0x00CC0020 /* SRCCOPY */);
        }

        /// <summary>Pushes the surface to a layered window at the given screen position.</summary>
        public void PresentLayered(IntPtr hwnd, int x, int y, byte alpha)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            try
            {
                var dst = new Native.POINT(x, y);
                var size = new Native.SIZE(Width, Height);
                var src = new Native.POINT(0, 0);
                var bf = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 };
                Native.UpdateLayeredWindow(hwnd, screen, ref dst, ref size, memDC, ref src, 0, ref bf, Native.ULW_ALPHA);
            }
            finally { Native.ReleaseDC(IntPtr.Zero, screen); }
        }

        public void Dispose()
        {
            Bitmap.Dispose();
            Native.SelectObject(memDC, oldObj);
            Native.DeleteObject(hbmp);
            Native.DeleteDC(memDC);
        }
    }

    /// <summary>Synthesizes keystrokes for the focused application.</summary>
    internal static class KeySender
    {
        const int INPUT_KEYBOARD = 1;
        const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2;
        public const uint MAPVK_VSC_TO_VK_EX = 3;

        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public int type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")]
        public static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr hkl);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int ToUnicodeEx(uint vk, uint scan, byte[] keyState, [Out] char[] buf, int bufSize, uint flags, IntPtr hkl);

        public static void Send(int vk, int scan, bool extended, bool up)
        {
            var input = new INPUT { type = INPUT_KEYBOARD };
            input.u.ki = new KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)scan,
                dwFlags = (extended ? KEYEVENTF_EXTENDEDKEY : 0) | (up ? KEYEVENTF_KEYUP : 0)
            };
            SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
        }

        /// <summary>Keyboard layout of the thread that owns the foreground window.</summary>
        public static IntPtr ForegroundLayout()
        {
            uint pid;
            uint tid = NativeUI.GetWindowThreadProcessId(NativeUI.GetForegroundWindow(), out pid);
            return NativeUI.GetKeyboardLayout(tid);
        }
    }
}
