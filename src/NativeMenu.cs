using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Win7Tablet
{
    /// <summary>Win32 popup menus (themed like every other menu on the system).</summary>
    internal static class NativeMenu
    {
        public sealed class Item
        {
            public int Id;
            public string Text;
            public bool Checked, Default, Separator;

            public static Item Sep() { return new Item { Separator = true }; }
            public static Item Of(int id, string text) { return new Item { Id = id, Text = text }; }
        }

        const uint MF_STRING = 0x0, MF_GRAYED = 0x1, MF_CHECKED = 0x8, MF_SEPARATOR = 0x800;
        const uint TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20, TPM_NONOTIFY = 0x80, TPM_RETURNCMD = 0x100;

        [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);
        [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
        [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Shows a menu at a screen point and returns the chosen item's Id (0 if dismissed).
        /// The app that had focus gets it back afterwards, so typing continues where it was.
        /// </summary>
        public static int Show(IntPtr owner, Point pt, bool alignBottom, params Item[] items)
        {
            IntPtr previous = NativeUI.GetForegroundWindow();
            IntPtr menu = CreatePopupMenu();
            try
            {
                foreach (var it in items)
                {
                    if (it.Separator) { AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null); continue; }
                    uint flags = MF_STRING | (it.Checked ? MF_CHECKED : 0);
                    AppendMenu(menu, flags, new UIntPtr((uint)it.Id), it.Text);
                    if (it.Default) SetMenuDefaultItem(menu, (uint)it.Id, 0);
                }
                // The owner must be foreground or the menu won't close when tapping elsewhere.
                SetForegroundWindow(owner);
                int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY | (alignBottom ? TPM_BOTTOMALIGN : 0),
                    pt.X, pt.Y, owner, IntPtr.Zero);
                PostMessage(owner, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
                return cmd;
            }
            finally
            {
                DestroyMenu(menu);
                if (previous != IntPtr.Zero && previous != owner) SetForegroundWindow(previous);
            }
        }
    }
}
