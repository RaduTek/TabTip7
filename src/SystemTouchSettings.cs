using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TabTip7
{
    /// <summary>
    /// Turns off the Windows 8+ touch and pen visual feedback and the touch keyboard's auto-invoke while the app runs,
    /// and puts the previous values back on exit.
    /// </summary>
    internal static class SystemTouchSettings
    {
        const uint SPI_GETCONTACTVISUALIZATION = 0x2018, SPI_SETCONTACTVISUALIZATION = 0x2019;
        const uint SPI_GETGESTUREVISUALIZATION = 0x201A, SPI_SETGESTUREVISUALIZATION = 0x201B;
        const uint SPI_GETPENVISUALIZATION = 0x201E, SPI_SETPENVISUALIZATION = 0x201F;

        const string TipKeyPath = @"Software\Microsoft\TabletTip\1.7";
        const string AutoInvoke = "EnableDesktopModeAutoInvoke";
        const string BackupPath = @"Software\TabTip7\Backup";

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, ref uint value, uint winIni);

        // The SET actions take the value itself in pvParam (not a pointer to it).
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
        static extern bool SystemParametersInfoSet(uint action, uint param, IntPtr value, uint winIni);

        static bool applied;
        static uint? contact, gesture, penVis;

        public static void Disable()
        {
            if (applied) return;
            applied = true;

            // Touch feedback: changed in the running session only (not written to the registry),
            // so even after a crash it is back to normal at the next logon.
            uint v = 0;
            if (SystemParametersInfo(SPI_GETCONTACTVISUALIZATION, 0, ref v, 0)) contact = v;
            if (SystemParametersInfo(SPI_GETGESTUREVISUALIZATION, 0, ref v, 0)) gesture = v;
            if (SystemParametersInfo(SPI_GETPENVISUALIZATION, 0, ref v, 0)) penVis = v;
            Set(SPI_SETCONTACTVISUALIZATION, 0);
            Set(SPI_SETGESTUREVISUALIZATION, 0);
            Set(SPI_SETPENVISUALIZATION, 0); // the app draws the Windows 7 pen feedback itself

            // Touch keyboard auto-open: a registry value. The original is kept in a backup key until
            // restored, so a crashed run doesn't make the next run mistake "0" for the user's setting.
            try
            {
                using (RegistryKey backup = Registry.CurrentUser.CreateSubKey(BackupPath))
                using (RegistryKey tip = Registry.CurrentUser.CreateSubKey(TipKeyPath))
                {
                    if (backup.GetValue(AutoInvoke) == null)
                    {
                        object old = tip.GetValue(AutoInvoke);
                        backup.SetValue(AutoInvoke, old == null ? "none" : Convert.ToString(old), RegistryValueKind.String);
                    }
                    tip.SetValue(AutoInvoke, 0, RegistryValueKind.DWord);
                }
            }
            catch (Exception ex) { Log.Write("Could not disable touch keyboard auto-invoke: " + ex.Message); }
        }

        public static void Restore()
        {
            if (!applied) return;
            applied = false;
            if (contact.HasValue) Set(SPI_SETCONTACTVISUALIZATION, contact.Value);
            if (gesture.HasValue) Set(SPI_SETGESTUREVISUALIZATION, gesture.Value);
            if (penVis.HasValue) Set(SPI_SETPENVISUALIZATION, penVis.Value);
            RestoreAutoInvoke();
        }

        /// <summary>Also repairs a previous run that did not exit cleanly (see the backup key in Disable).</summary>
        static void RestoreAutoInvoke()
        {
            try
            {
                using (RegistryKey backup = Registry.CurrentUser.OpenSubKey(BackupPath, true))
                {
                    if (backup == null) return;
                    string old = backup.GetValue(AutoInvoke) as string;
                    if (old == null) return;
                    using (RegistryKey tip = Registry.CurrentUser.CreateSubKey(TipKeyPath))
                    {
                        int n;
                        if (old == "none") tip.DeleteValue(AutoInvoke, false);
                        else if (int.TryParse(old, out n)) tip.SetValue(AutoInvoke, n, RegistryValueKind.DWord);
                    }
                    backup.DeleteValue(AutoInvoke, false);
                }
            }
            catch (Exception ex) { Log.Write("Could not restore touch keyboard auto-invoke: " + ex.Message); }
        }

        const uint SPIF_SENDCHANGE = 0x2;

        // Broadcast (not saved): otherwise components that cache the setting keep drawing feedback until
        // something else happens to broadcast a settings change (seen on Windows 8.1).
        static void Set(uint action, uint value)
        {
            if (!SystemParametersInfoSet(action, 0, (IntPtr)value, SPIF_SENDCHANGE))
                Log.Write("SystemParametersInfo 0x" + action.ToString("X") + " failed: " + Marshal.GetLastWin32Error());
        }
    }
}
