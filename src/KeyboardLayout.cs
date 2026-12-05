using System;
using System.Collections.Generic;

namespace Win7Tablet
{
    internal enum KeyKind { Char, Text, Modifier, Caps, Fn, Space, Glyph }
    internal enum KeyGlyph { None, Enter, Up, Down, Left, Right, Win, Menu }
    internal enum ModGroup { None, Shift, Ctrl, Alt, Win }

    /// <summary>One key. Positions are in the Windows 7 layout units: the board is 512 x 5 rows.</summary>
    internal sealed class KeyDef
    {
        public int Scan;            // set-1 scan code (without the E0 prefix)
        public bool Extended;       // E0-prefixed key
        public int Vk;              // fixed virtual key; 0 = derive from the active keyboard layout
        public KeyKind Kind;
        public ModGroup Group;
        public string Text;         // fixed label for Text/Modifier/Caps/Fn keys
        public KeyGlyph Glyph;
        public int Row;
        public float X, W;
        public bool IsoEnter;       // L-shaped: top part on Row, bottom part on Row + 1 from BottomX to X + W
        public float BottomX;
        public int FnVk, FnScan;    // replacement when Fn is active (F1-F12 on the number row)
        public string FnText;
    }

    internal static class KeyboardLayouts
    {
        // Widths come from tabskb.dll's stylesheet: BaseKey = 32, BaseKey15 = 48, BaseKey20 = 64,
        // BaseKey25 = 80, BaseKey30 = 96, BaseKey50 = 160. Every row adds up to 512.
        sealed class RowBuilder
        {
            readonly List<KeyDef> keys;
            readonly int row;
            float x;
            public RowBuilder(List<KeyDef> keys, int row) { this.keys = keys; this.row = row; }

            public KeyDef Add(KeyDef k, float width)
            {
                k.Row = row;
                k.X = x;
                k.W = width;
                x += width;
                keys.Add(k);
                return k;
            }

            public void Chars(int firstScan, int count)
            {
                for (int i = 0; i < count; i++) Add(new KeyDef { Scan = firstScan + i, Kind = KeyKind.Char }, 32);
            }
        }

        static KeyDef Text(int scan, int vk, string text) { return new KeyDef { Scan = scan, Vk = vk, Kind = KeyKind.Text, Text = text }; }
        static KeyDef Ext(int scan, int vk, KeyGlyph glyph) { return new KeyDef { Scan = scan, Extended = true, Vk = vk, Kind = KeyKind.Glyph, Glyph = glyph }; }
        static KeyDef Mod(int scan, bool ext, int vk, ModGroup g, string text)
        {
            return new KeyDef { Scan = scan, Extended = ext, Vk = vk, Kind = KeyKind.Modifier, Group = g, Text = text };
        }
        static KeyDef Char(int scan) { return new KeyDef { Scan = scan, Kind = KeyKind.Char }; }
        static KeyDef Del() { return new KeyDef { Scan = 0x53, Extended = true, Vk = 0x2E, Kind = KeyKind.Text, Text = "Del" }; }
        static KeyDef Caps() { return new KeyDef { Scan = 0x3A, Vk = 0x14, Kind = KeyKind.Caps, Text = "Caps" }; }

        public static List<KeyDef> Build(bool iso)
        {
            var keys = new List<KeyDef>();

            var r0 = new RowBuilder(keys, 0);
            r0.Add(Text(0x01, 0x1B, "Esc"), 48);
            r0.Chars(0x29, 1);       // `
            r0.Chars(0x02, 12);      // 1..0 - =
            r0.Add(Text(0x0E, 0x08, "Bksp"), 48);

            var r1 = new RowBuilder(keys, 1);
            r1.Add(Text(0x0F, 0x09, "Tab"), 64);
            r1.Chars(0x10, 12);      // q..]
            if (!iso)
            {
                r1.Add(Char(0x2B), 32);   // \
                r1.Add(Del(), 32);
            }
            var enter = new KeyDef { Scan = 0x1C, Vk = 0x0D, Kind = KeyKind.Glyph, Glyph = KeyGlyph.Enter };
            if (iso) { enter.IsoEnter = true; r1.Add(enter, 64); }

            var r2 = new RowBuilder(keys, 2);
            r2.Add(Caps(), iso ? 72 : 80);
            r2.Chars(0x1E, 11);      // a..'
            if (iso)
            {
                r2.Add(Char(0x2B), 32);   // # / \ beside the L-shaped Enter
                enter.BottomX = 456;      // bottom part spans 456..512
            }
            else r2.Add(enter, 80);

            var r3 = new RowBuilder(keys, 3);
            r3.Add(Mod(0x2A, false, 0xA0, ModGroup.Shift, "Shift"), iso ? 48 : 96);
            if (iso) r3.Add(Char(0x56), 32);
            r3.Chars(0x2C, 10);      // z../
            if (iso)
            {
                r3.Add(Mod(0x36, false, 0xA1, ModGroup.Shift, "Shift"), 48);
                r3.Add(Ext(0x48, 0x26, KeyGlyph.Up), 32);
                r3.Add(Del(), 32);
            }
            else
            {
                r3.Add(Ext(0x48, 0x26, KeyGlyph.Up), 32);
                r3.Add(Mod(0x36, false, 0xA1, ModGroup.Shift, "Shift"), 64);
            }

            var r4 = new RowBuilder(keys, 4);
            r4.Add(Mod(0x1D, false, 0xA2, ModGroup.Ctrl, "Ctrl"), 48);
            var win = r4.Add(Mod(0x5B, true, 0x5B, ModGroup.Win, null), 32);
            win.Glyph = KeyGlyph.Win;
            r4.Add(Mod(0x38, false, 0xA4, ModGroup.Alt, "Alt"), 32);
            r4.Add(new KeyDef { Scan = 0x39, Vk = 0x20, Kind = KeyKind.Space }, 160);
            r4.Add(Mod(0x38, true, 0xA5, ModGroup.Alt, "Alt"), 32);
            r4.Add(Ext(0x5D, 0x5D, KeyGlyph.Menu), 32);
            r4.Add(Mod(0x1D, true, 0xA3, ModGroup.Ctrl, "Ctrl"), 48);
            r4.Add(Ext(0x4B, 0x25, KeyGlyph.Left), 32);
            r4.Add(Ext(0x50, 0x28, KeyGlyph.Down), 32);
            r4.Add(Ext(0x4D, 0x27, KeyGlyph.Right), 32);
            r4.Add(new KeyDef { Kind = KeyKind.Fn, Text = "Fn" }, 32);

            // Fn: number row becomes F1..F12.
            int[] fnScans = { 0x3B, 0x3C, 0x3D, 0x3E, 0x3F, 0x40, 0x41, 0x42, 0x43, 0x44, 0x57, 0x58 };
            foreach (var k in keys)
            {
                if (k.Row == 0 && k.Kind == KeyKind.Char && k.Scan >= 0x02 && k.Scan <= 0x0D)
                {
                    int i = k.Scan - 0x02;
                    k.FnVk = 0x70 + i;
                    k.FnScan = fnScans[i];
                    k.FnText = "F" + (i + 1);
                }
            }
            return keys;
        }
    }

    /// <summary>Character labels and virtual keys for the keyboard layout of the focused application.</summary>
    internal sealed class KeyLabels
    {
        IntPtr hkl = new IntPtr(-1);
        readonly Dictionary<KeyDef, string[]> cache = new Dictionary<KeyDef, string[]>();
        readonly byte[] keyState = new byte[256];
        readonly char[] buf = new char[8];

        /// <summary>Re-reads the foreground layout. Returns true if it changed.</summary>
        public bool Refresh()
        {
            IntPtr h = KeySender.ForegroundLayout();
            if (h == hkl || h == IntPtr.Zero) return false;
            hkl = h;
            cache.Clear();
            return true;
        }

        public int VkFor(KeyDef k)
        {
            if (k.Vk != 0) return k.Vk;
            return (int)KeySender.MapVirtualKeyEx((uint)k.Scan, KeySender.MAPVK_VSC_TO_VK_EX, hkl);
        }

        /// <summary>[0] = unshifted text, [1] = shifted text (either may be empty).</summary>
        public string[] For(KeyDef k)
        {
            string[] v;
            if (cache.TryGetValue(k, out v)) return v;
            int vk = VkFor(k);
            v = new[] { Translate(vk, k.Scan, false), Translate(vk, k.Scan, true) };
            cache[k] = v;
            return v;
        }

        string Translate(int vk, int scan, bool shift)
        {
            if (vk == 0) return "";
            Array.Clear(keyState, 0, keyState.Length);
            if (shift) keyState[0x10] = 0x80;
            int n = KeySender.ToUnicodeEx((uint)vk, (uint)scan, keyState, buf, buf.Length, 0, hkl);
            string s;
            if (n < 0)
            {
                // Dead key: its character is in buf[0]. Translate again to clear the pending state.
                s = buf[0].ToString();
                KeySender.ToUnicodeEx((uint)vk, (uint)scan, keyState, buf, buf.Length, 0, hkl);
            }
            else s = n > 0 ? new string(buf, 0, n) : "";
            // Control characters are not printable labels.
            return s.Length > 0 && char.IsControl(s[0]) ? "" : s;
        }
    }
}
