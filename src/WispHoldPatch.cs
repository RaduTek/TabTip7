using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace TabTip7
{
    /// <summary>
    /// Hides the system press-and-hold (right-click) animation in WPF apps while keeping the right-click itself.
    /// WPF gets touch and pen through WISP (wisp.dll, loaded in the WPF process), which draws that animation with
    /// dwmapi!DwmRenderGesture on every hold, and also lets DWM draw its own hold animation by passing DWMSC_ALL
    /// to dwmapi!DwmShowContact (the one seen on Windows 8.1). No per-window setting turns either off short of
    /// turning off press-and-hold. So every module of the WPF process that imports either function (normally or
    /// delay-loaded) gets its import slot pointed at a small stub: the one for DwmRenderGesture drops the
    /// right-tap, press-and-hold and hold-abort gestures (pen and touch), the one for DwmShowContact clears
    /// DWMSC_HOLD; everything else goes on to DWM unchanged.
    /// Only the import slots change; RestoreAll puts the originals back. If TabTip7 dies first, the patch
    /// lasts until that process exits and only affects that animation.
    /// </summary>
    internal static class WispHoldPatch
    {
        sealed class Slot { public long Address, Original, Stub; }
        sealed class Patched
        {
            public IntPtr Process; public bool Is32;
            public readonly List<Slot> Slots = new List<Slot>();
            public readonly Dictionary<string, long> Stubs = new Dictionary<string, long>();   // function -> stub in the process
        }

        static readonly string[] Functions = { "DwmRenderGesture", "DwmShowContact" };
        static readonly Dictionary<uint, Patched> patched = new Dictionary<uint, Patched>();
        static readonly Dictionary<uint, int> scanned = new Dictionary<uint, int>();   // process -> module count when last scanned
        static readonly HashSet<string> logged = new HashSet<string>();   // one log line per process and outcome

        const uint PROCESS_QUERY_INFORMATION = 0x0400, PROCESS_VM_READ = 0x0010, PROCESS_VM_WRITE = 0x0020,
            PROCESS_VM_OPERATION = 0x0008, SYNCHRONIZE = 0x00100000;
        const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000;
        const uint PAGE_READWRITE = 0x04, PAGE_EXECUTE_READ = 0x20;
        const uint LIST_MODULES_ALL = 3;

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] static extern bool IsWow64Process(IntPtr h, out bool wow64);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, IntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, IntPtr size, uint protect, out uint old);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool FlushInstructionCache(IntPtr h, IntPtr addr, IntPtr size);
        [DllImport("psapi.dll", SetLastError = true)] static extern bool EnumProcessModulesEx(IntPtr h, [Out] IntPtr[] mods, int cb, out int needed, uint filter);
        [DllImport("psapi.dll", CharSet = CharSet.Unicode)] static extern uint GetModuleBaseName(IntPtr h, IntPtr mod, StringBuilder name, int size);

        static void LogOnce(uint pid, string what)
        {
            if (logged.Add(pid + ":" + what)) Log.Write("WISP hold patch, process " + pid + ": " + what);
        }

        /// <summary>
        /// Patches the import slots of the DWM functions in the process that are not patched yet. Cheap when no
        /// module was loaded since the last call; modules loaded later (wisp.dll comes after uxtheme.dll, which
        /// imports DwmShowContact too) are picked up by a later call.
        /// </summary>
        public static void Ensure(uint pid)
        {
            Patched p;
            if (patched.TryGetValue(pid, out p) && WaitForSingleObject(p.Process, 0) == 0)
            {
                CloseHandle(p.Process);   // exited; the id is someone else's now
                patched.Remove(pid);
                scanned.Remove(pid);
                p = null;
            }
            IntPtr h = p != null ? p.Process
                : OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION | SYNCHRONIZE, false, pid);
            if (h == IntPtr.Zero) { LogOnce(pid, "can't open it (error " + Marshal.GetLastWin32Error() + "; elevated?)"); return; }
            try
            {
                bool is32;
                if (p != null) is32 = p.Is32;
                else
                {
                    bool wow64;
                    IsWow64Process(h, out wow64);
                    is32 = wow64 || !Environment.Is64BitOperatingSystem;
                    if (!is32 && IntPtr.Size == 4) { LogOnce(pid, "64-bit, can't patch from 32-bit"); return; }
                }
                int ptr = is32 ? 4 : 8;

                IntPtr[] handles = ModuleHandles(h);
                int seen;
                if (scanned.TryGetValue(pid, out seen) && seen == handles.Length) return;   // nothing new loaded since the last look
                scanned[pid] = handles.Length;
                List<KeyValuePair<string, long>> modules = ModuleNames(h, handles);
                long dwm = 0;
                foreach (KeyValuePair<string, long> m in modules)
                    if (string.Equals(m.Key, "dwmapi.dll", StringComparison.OrdinalIgnoreCase)) dwm = m.Value;
                if (dwm == 0) { LogOnce(pid, "dwmapi.dll not loaded yet"); return; }

                if (p == null) p = new Patched { Process = h, Is32 = is32 };
                var report = new StringBuilder();
                foreach (string function in Functions)
                {
                    // Every import slot of the function, in any module of the process, not patched yet.
                    var slots = new List<long>();
                    var names = new StringBuilder();
                    foreach (KeyValuePair<string, long> m in modules)
                    {
                        var found = new List<long>();
                        try
                        {
                            FindImportSlots(h, m.Value, 1, ptr, function, found);    // normal imports
                            FindImportSlots(h, m.Value, 13, ptr, function, found);   // delay-load imports
                        }
                        catch (InvalidOperationException) { }                        // unreadable module: skip it
                        found.RemoveAll(a => p.Slots.Exists(s => s.Address == a));
                        if (found.Count == 0) continue;
                        slots.AddRange(found);
                        names.Append(names.Length > 0 ? ", " : "").Append(m.Key);
                    }
                    if (slots.Count == 0) continue;

                    long stub;
                    if (!p.Stubs.TryGetValue(function, out stub))
                    {
                        long real = FindExport(h, dwm, function);
                        if (real == 0) { LogOnce(pid, function + " export not found"); continue; }
                        stub = WriteStub(h, pid, MakeStub(function, is32, real));
                        if (stub == 0) continue;
                        p.Stubs[function] = stub;
                    }
                    int done = 0;
                    foreach (long s in slots)
                    {
                        long original = ReadPtr(h, s, ptr);
                        if (WritePtr(h, s, stub, ptr)) { p.Slots.Add(new Slot { Address = s, Original = original, Stub = stub }); done++; }
                        else LogOnce(pid, "writing an import slot failed: " + Marshal.GetLastWin32Error());
                    }
                    if (done > 0) report.Append(report.Length > 0 ? "; " : "").Append(function + " x" + done + " in " + names);
                }
                if (p.Slots.Count == 0) { LogOnce(pid, "nothing imports the DWM gesture functions (yet)"); return; }
                patched[pid] = p;
                if (report.Length > 0) Log.Write("WISP hold patch, process " + pid + ": applied to " + report + (is32 ? " (32-bit)" : ""));
            }
            catch (Exception ex) { LogOnce(pid, "failed: " + ex.Message); }
            finally { if (!patched.ContainsKey(pid)) CloseHandle(h); }   // kept open while patched, for the restore
        }

        public static void RestoreAll()
        {
            foreach (KeyValuePair<uint, Patched> e in patched)
            {
                Patched p = e.Value;
                int ptr = p.Is32 ? 4 : 8;
                // Only slots that still hold the stub. The stub stays allocated: a thread may be running it.
                foreach (Slot s in p.Slots)
                {
                    try
                    {
                        if (WaitForSingleObject(p.Process, 0) != 0 && ReadPtr(p.Process, s.Address, ptr) == s.Stub)
                            WritePtr(p.Process, s.Address, s.Original, ptr);
                    }
                    catch (Exception ex) { Log.Write("WISP hold patch: restore failed in " + e.Key + ": " + ex.Message); }
                }
                CloseHandle(p.Process);
            }
            patched.Clear();
            scanned.Clear();
        }

        static byte[] MakeStub(string function, bool is32, long real)
        {
            if (function == "DwmShowContact") return is32 ? ContactStub32((uint)real) : ContactStub64(real);
            return is32 ? GestureStub32((uint)real) : GestureStub64(real);
        }

        /// <summary>Copies a stub into the process as executable code; returns its address, or 0.</summary>
        static long WriteStub(IntPtr h, uint pid, byte[] stub)
        {
            IntPtr mem = VirtualAllocEx(h, IntPtr.Zero, (IntPtr)stub.Length, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (mem == IntPtr.Zero) { LogOnce(pid, "VirtualAllocEx failed: " + Marshal.GetLastWin32Error()); return 0; }
            uint old;
            if (!Write(h, mem.ToInt64(), stub) || !VirtualProtectEx(h, mem, (IntPtr)stub.Length, PAGE_EXECUTE_READ, out old))
            { LogOnce(pid, "writing the stub failed: " + Marshal.GetLastWin32Error()); return 0; }
            FlushInstructionCache(h, mem, (IntPtr)stub.Length);
            return mem.ToInt64();
        }

        // DwmShowContact(DWORD dwPointerID, DWM_SHOWCONTACT eShowContact) tells DWM which visuals to draw for a
        // contact. WISP passes DWMSC_ALL when a contact starts, so DWM runs its own press-and-hold animation
        // (Windows 8.1). The stub clears DWMSC_HOLD (0x8) and passes the call on.
        static byte[] ContactStub64(long real)
        {
            var b = new List<byte> {
                0x83, 0xE2, 0xF7,         // and edx, ~DWMSC_HOLD
                0x48, 0xB8 };             // mov rax, real
            b.AddRange(BitConverter.GetBytes(real));
            b.AddRange(new byte[] { 0xFF, 0xE0 });   // jmp rax
            return b.ToArray();
        }

        static byte[] ContactStub32(uint real)
        {
            var b = new List<byte> {
                0x83, 0x64, 0x24, 0x08, 0xF7,   // and dword ptr [esp+8], ~DWMSC_HOLD
                0xB8 };                         // mov eax, real
            b.AddRange(BitConverter.GetBytes(real));
            b.AddRange(new byte[] { 0xFF, 0xE0 });   // jmp eax
            return b.ToArray();
        }

        // DwmRenderGesture(GESTURE_TYPE gt, UINT cContacts, const DWORD* pdwPointerID, const POINT* pPoints).
        // Dropped: GT_PEN_RIGHTTAP..GT_PEN_PRESSANDHOLDABORT (2-4) and GT_TOUCH_RIGHTTAP..GT_TOUCH_PRESSANDHOLDABORT (7-9).
        static byte[] GestureStub64(long real)
        {
            var b = new List<byte> {
                0x8D, 0x41, 0xFE,         // lea eax, [rcx-2]
                0x83, 0xF8, 0x02,         // cmp eax, 2
                0x76, 0x14,               // jbe skip
                0x8D, 0x41, 0xF9,         // lea eax, [rcx-7]
                0x83, 0xF8, 0x02,         // cmp eax, 2
                0x76, 0x0C,               // jbe skip
                0x48, 0xB8 };             // mov rax, real
            b.AddRange(BitConverter.GetBytes(real));
            b.AddRange(new byte[] {
                0xFF, 0xE0,               // jmp rax
                0x31, 0xC0,               // skip: xor eax, eax (S_OK)
                0xC3 });                  // ret
            return b.ToArray();
        }

        static byte[] GestureStub32(uint real)
        {
            var b = new List<byte> {
                0x8B, 0x44, 0x24, 0x04,   // mov eax, [esp+4]
                0x83, 0xE8, 0x02,         // sub eax, 2
                0x83, 0xF8, 0x02,         // cmp eax, 2
                0x76, 0x0F,               // jbe skip
                0x83, 0xE8, 0x05,         // sub eax, 5
                0x83, 0xF8, 0x02,         // cmp eax, 2
                0x76, 0x07,               // jbe skip
                0xB8 };                   // mov eax, real
            b.AddRange(BitConverter.GetBytes(real));
            b.AddRange(new byte[] {
                0xFF, 0xE0,               // jmp eax
                0x31, 0xC0,               // skip: xor eax, eax (S_OK)
                0xC2, 0x10, 0x00 });      // ret 16 (stdcall, 4 arguments)
            return b.ToArray();
        }

        static IntPtr[] ModuleHandles(IntPtr h)
        {
            var mods = new IntPtr[1024];
            int needed;
            if (!EnumProcessModulesEx(h, mods, mods.Length * IntPtr.Size, out needed, LIST_MODULES_ALL)) return new IntPtr[0];
            Array.Resize(ref mods, Math.Min(mods.Length, needed / IntPtr.Size));
            return mods;
        }

        static List<KeyValuePair<string, long>> ModuleNames(IntPtr h, IntPtr[] handles)
        {
            var list = new List<KeyValuePair<string, long>>();
            var sb = new StringBuilder(260);
            foreach (IntPtr m in handles)
            {
                sb.Length = 0;
                if (GetModuleBaseName(h, m, sb, sb.Capacity) > 0) list.Add(new KeyValuePair<string, long>(sb.ToString(), m.ToInt64()));
            }
            return list;
        }

        /// <summary>The image's data directory entry (RVA, size); works for 32- and 64-bit images.</summary>
        static void Directory(IntPtr h, long b, int index, out uint rva, out uint size)
        {
            long nt = b + ReadU32(h, b + 0x3C);
            long opt = nt + 24;
            bool pe64 = ReadU16(h, opt) == 0x20B;
            long dir = opt + (pe64 ? 112 : 96) + index * 8;
            rva = ReadU32(h, dir);
            size = ReadU32(h, dir + 4);
        }

        static long FindExport(IntPtr h, long b, string name)
        {
            uint rva, size;
            Directory(h, b, 0, out rva, out size);
            if (rva == 0) return 0;
            long ed = b + rva;
            uint count = ReadU32(h, ed + 24), funcs = ReadU32(h, ed + 28), names = ReadU32(h, ed + 32), ords = ReadU32(h, ed + 36);
            for (uint i = 0; i < count; i++)
            {
                if (ReadString(h, b + ReadU32(h, b + names + i * 4)) != name) continue;
                ushort ord = ReadU16(h, b + ords + i * 2);
                uint f = ReadU32(h, b + funcs + ord * 4u);
                if (f >= rva && f < rva + size) return 0;   // forwarded export
                return b + f;
            }
            return 0;
        }

        /// <summary>
        /// Adds the import slots of a function from a DWM import library (dwmapi.dll, or an API set
        /// named after it), from the normal (directory 1) or delay-load (directory 13) import table.
        /// </summary>
        static void FindImportSlots(IntPtr h, long b, int dirIndex, int ptr, string function, List<long> slots)
        {
            uint rva, size;
            Directory(h, b, dirIndex, out rva, out size);
            if (rva == 0) return;
            bool delay = dirIndex == 13;
            int descSize = delay ? 32 : 20;
            for (long d = b + rva; ; d += descSize)
            {
                uint dllName, iat, names;
                if (delay) { dllName = ReadU32(h, d + 4); iat = ReadU32(h, d + 12); names = ReadU32(h, d + 16); }
                else { names = ReadU32(h, d); dllName = ReadU32(h, d + 12); iat = ReadU32(h, d + 16); }
                if (dllName == 0) return;
                if (names == 0) names = iat;   // no separate name table: the (unbound) IAT has the names
                if (ReadString(h, b + dllName).IndexOf("dwm", StringComparison.OrdinalIgnoreCase) < 0) continue;
                for (int i = 0; i < 4096; i++)
                {
                    long entry = ReadPtr(h, b + names + i * ptr, ptr);
                    if (entry == 0) break;
                    bool byOrdinal = ptr == 8 ? entry < 0 : (entry & 0x80000000) != 0;
                    if (!byOrdinal && ReadString(h, b + (uint)entry + 2) == function) slots.Add(b + iat + i * ptr);
                }
            }
        }

        static byte[] Read(IntPtr h, long addr, int n)
        {
            var buf = new byte[n];
            IntPtr got;
            if (!ReadProcessMemory(h, (IntPtr)addr, buf, (IntPtr)n, out got) || got.ToInt64() != n)
                throw new InvalidOperationException("ReadProcessMemory at 0x" + addr.ToString("X") + " failed: " + Marshal.GetLastWin32Error());
            return buf;
        }

        static ushort ReadU16(IntPtr h, long a) { return BitConverter.ToUInt16(Read(h, a, 2), 0); }
        static uint ReadU32(IntPtr h, long a) { return BitConverter.ToUInt32(Read(h, a, 4), 0); }
        static long ReadPtr(IntPtr h, long a, int ptr) { return ptr == 8 ? BitConverter.ToInt64(Read(h, a, 8), 0) : ReadU32(h, a); }

        static string ReadString(IntPtr h, long a)
        {
            // In 64-byte chunks, which never cross a page boundary (a string ending near one stays readable).
            var sb = new StringBuilder();
            while (sb.Length < 256)
            {
                int n = 64 - (int)(a & 63);
                byte[] buf = Read(h, a, n);
                for (int i = 0; i < n; i++)
                {
                    if (buf[i] == 0) return sb.ToString();
                    sb.Append((char)buf[i]);
                }
                a += n;
            }
            return sb.ToString();
        }

        static bool Write(IntPtr h, long addr, byte[] data)
        {
            IntPtr w;
            return WriteProcessMemory(h, (IntPtr)addr, data, (IntPtr)data.Length, out w) && w.ToInt64() == data.Length;
        }

        /// <summary>Writes a pointer into a (possibly read-only) import slot.</summary>
        static bool WritePtr(IntPtr h, long slot, long value, int ptr)
        {
            byte[] data = ptr == 8 ? BitConverter.GetBytes(value) : BitConverter.GetBytes((uint)value);
            uint old;
            bool unprotected = VirtualProtectEx(h, (IntPtr)slot, (IntPtr)ptr, PAGE_READWRITE, out old);
            bool ok = Write(h, slot, data);
            if (unprotected) VirtualProtectEx(h, (IntPtr)slot, (IntPtr)ptr, old, out old);
            return ok;
        }
    }
}
