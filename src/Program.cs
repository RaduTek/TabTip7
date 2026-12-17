using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;

namespace TabTip7
{
    internal static class Log
    {
        public static bool Enabled;
        // Not next to the exe: under ClickOnce that is a per-version cache folder that updates delete.
        static readonly string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TabTip7");
        static readonly string path = Path.Combine(dir, "TabTip7.log");
        static bool dirReady;

        public static void Write(string s)
        {
            if (!Enabled) return;
            try
            {
                if (!dirReady) { Directory.CreateDirectory(dir); dirReady = true; }
                File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff ") + s + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Settings in HKCU\Software\TabTip7 (string values).</summary>
    internal static class Settings
    {
        const string KeyPath = @"Software\TabTip7";
        const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "TabTip7";
        static readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static void Load()
        {
            values.Clear();
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
            {
                if (k == null) { ImportIni(); return; }
                foreach (string name in k.GetValueNames())
                {
                    object v = k.GetValue(name);
                    if (v != null) values[name] = Convert.ToString(v, CultureInfo.InvariantCulture);
                }
            }
        }

        /// <summary>One-time move of an older TabTip7.ini into the registry.</summary>
        static void ImportIni()
        {
            string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TabTip7.ini");
            if (!File.Exists(ini)) return;
            try
            {
                foreach (var line in File.ReadAllLines(ini))
                {
                    string l = line.Trim();
                    if (l.Length == 0 || l[0] == ';' || l[0] == '#' || l[0] == '[') continue;
                    int eq = l.IndexOf('=');
                    if (eq > 0) Set(l.Substring(0, eq).Trim(), l.Substring(eq + 1).Trim());
                }
                File.Move(ini, ini + ".imported");
                Log.Write("Imported settings from " + ini);
            }
            catch (IOException ex) { Log.Write("INI import failed: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Write("INI import failed: " + ex.Message); }
        }

        public static string Get(string key, string fallback)
        {
            string v;
            return values.TryGetValue(key, out v) ? v : fallback;
        }

        public static void Set(string key, string value)
        {
            values[key] = value;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.SetValue(key, value, RegistryValueKind.String);
        }

        public static void Remove(string key)
        {
            values.Remove(key);
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.DeleteValue(key, false);
        }

        public static bool StartOnLogon
        {
            get
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunPath))
                    return k != null && k.GetValue(RunName) != null;
            }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunPath))
                {
                    if (value) k.SetValue(RunName, LogonCommand(), RegistryValueKind.String);
                    else k.DeleteValue(RunName, false);
                }
            }
        }

        /// <summary>
        /// Under ClickOnce, rewrites an enabled logon entry so it goes through the Start menu shortcut.
        /// Fixes entries written by older builds that pointed at a version folder updates delete.
        /// </summary>
        public static void RepairStartOnLogon()
        {
            if (AppDomain.CurrentDomain.ActivationContext == null) return;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunPath, true))
                {
                    if (k == null) return;
                    string old = k.GetValue(RunName) as string;
                    if (old == null) return;
                    string cmd = LogonCommand();
                    if (!string.Equals(old, cmd, StringComparison.OrdinalIgnoreCase))
                    {
                        k.SetValue(RunName, cmd, RegistryValueKind.String);
                        Log.Write("Logon entry updated to " + cmd);
                    }
                }
            }
            catch (UnauthorizedAccessException ex) { Log.Write("Logon entry repair failed: " + ex.Message); }
            catch (System.Security.SecurityException ex) { Log.Write("Logon entry repair failed: " + ex.Message); }
        }

        /// <summary>
        /// The command for the Run key. A ClickOnce install is started through its .appref-ms shortcut,
        /// which stays put across updates and launches the current version; anything else by the exe path.
        /// </summary>
        static string LogonCommand()
        {
            string shortcut = ClickOnceShortcut();
            // Same form as Windows' own open verb for .appref-ms (ShOpenVerbShortcut %1|%2): rundll32 hands dfshim
            // the rest of the line as one string, so the path is not quoted, and '|' separates it from the (empty) arguments.
            if (shortcut != null) return "rundll32.exe dfshim.dll,ShOpenVerbShortcut " + shortcut + "|";
            return "\"" + Application.ExecutablePath + "\"";
        }

        /// <summary>The Start menu .appref-ms of this ClickOnce install, or null when not ClickOnce-deployed or not found.</summary>
        static string ClickOnceShortcut()
        {
            ActivationContext ctx = AppDomain.CurrentDomain.ActivationContext;
            if (ctx == null) return null;

            // The deployment manifest's <description> names the Start menu folder (publisher, optional suite) and file (product).
            string publisher = null, suite = null, product = null;
            try
            {
                var doc = new XmlDocument();
                using (var ms = new MemoryStream(ctx.DeploymentManifestBytes)) doc.Load(ms);
                foreach (XmlNode n in doc.GetElementsByTagName("description", "urn:schemas-microsoft-com:asm.v1"))
                {
                    foreach (XmlAttribute a in n.Attributes)
                    {
                        if (a.LocalName == "publisher") publisher = a.Value;
                        else if (a.LocalName == "suiteName") suite = a.Value;
                        else if (a.LocalName == "product") product = a.Value;
                    }
                }
            }
            catch (XmlException ex) { Log.Write("Deployment manifest unreadable: " + ex.Message); }
            if (string.IsNullOrEmpty(product)) return null;

            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string folder = string.IsNullOrEmpty(publisher) ? programs : Path.Combine(programs, publisher);
            if (!string.IsNullOrEmpty(suite)) folder = Path.Combine(folder, suite);
            string path = Path.Combine(folder, product + ".appref-ms");
            if (File.Exists(path)) return path;

            // Names with characters ClickOnce had to replace: look for the file by product name instead.
            try
            {
                foreach (string f in Directory.GetFiles(programs, "*.appref-ms", SearchOption.AllDirectories))
                    if (string.Equals(Path.GetFileNameWithoutExtension(f), product, StringComparison.OrdinalIgnoreCase)) return f;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Log.Write("ClickOnce shortcut not found: " + path);
            return null;
        }

        public static int GetInt(string key, int fallback, int min, int max)
        {
            string s = Get(key, null);
            if (s == null) return fallback;
            int v;
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= min && v <= max) return v;
            double d; // values saved from the dialog may be written as decimals
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d >= min && d <= max) return (int)Math.Round(d);
            Log.Write("Ignoring invalid " + key + "=" + s);
            return fallback;
        }

        public static double GetSpeed(string key, double fallback) { return GetDouble(key, fallback, 0.1, 10); }

        public static double GetDouble(string key, double fallback, double min, double max)
        {
            string s = Get(key, null);
            if (s == null) return fallback;
            double v;
            if (double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= min && v <= max)
                return v;
            Log.Write("Ignoring invalid " + key + "=" + s);
            return fallback;
        }

    }

    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool mouse = false, swapPen = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--mouse") mouse = true;
                else if (args[i] == "--log") Log.Enabled = true;
                else if (args[i] == "--swappen") swapPen = true;
            }

            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool first;
            using (new Mutex(true, "TabTip7.SingleInstance", out first))
            {
                if (!first)
                {
                    // Already running (e.g. launched again from a taskbar pin): ask it to open the keyboard.
                    try { using (var ev = EventWaitHandle.OpenExisting(TrayContext.OpenEventName)) ev.Set(); }
                    catch (WaitHandleCannotBeOpenedException) { }
                    catch (UnauthorizedAccessException) { }
                    return;
                }
                Settings.Load();
                Settings.RepairStartOnLogon();
                Assets.Init();

                SystemTouchSettings.Disable();
                WpfTouchFeedback.Disable();
                try { Application.Run(new TrayContext(mouse, swapPen)); }
                finally { WpfTouchFeedback.Restore(); SystemTouchSettings.Restore(); }
            }
        }
    }

    internal sealed class TrayContext : ApplicationContext, ITouchSink
    {
        public const string OpenEventName = "TabTip7.OpenKeyboard";
        readonly EventWaitHandle openEvent;
        readonly RegisteredWaitHandle openWait;

        const int CmdToggleKeyboard = 1, CmdSettings = 2, CmdMouseMode = 3, CmdExit = 4, CmdSwapPen = 5;

        readonly NotifyIcon tray;
        readonly HostWindow host;
        readonly Animator animator;
        readonly TouchFeedback feedback;
        readonly RawTouchSource raw;
        readonly FeedbackSet touchSet, penSet;
        TabletController tablet;
        MouseSimSource mouseSim;
        SettingsForm settingsForm;
        bool swapPen; // testing: touch acts as the pen and the pen as touch

        public TrayContext(bool mouse, bool swapPen)
        {
            this.swapPen = swapPen;
            Log.Write("---- start");
            Func<string, SpriteStrip> load = n => new SpriteStrip(Assets.Get(n));
            touchSet = new FeedbackSet { Tap = load("Feedback_Touch_Tap"), DoubleTap = load("Feedback_Touch_DoubleTap"), Hold = load("Feedback_Touch_Hold"), HoldDone = load("Feedback_Touch_HoldDone") };
            penSet = new FeedbackSet { Tap = load("Feedback_Pen_Tap"), DoubleTap = load("Feedback_Pen_DoubleTap"), Hold = load("Feedback_Pen_Hold"), HoldDone = load("Feedback_Pen_HoldDone"), BarrelHover = load("Feedback_Pen_BarrelHover") };

            animator = new Animator();
            feedback = new TouchFeedback(animator, touchSet, penSet);
            animator.Tick += feedback.Tick;

            host = new HostWindow();
            raw = new RawTouchSource(this);
            host.Input += raw.HandleInput;
            host.DisplayChanged += raw.RefreshDisplay;
            host.DisplayChanged += () => { if (tablet != null) tablet.OnDisplayChanged(); };
            raw.Register(host.Handle);
            animator.Tick += raw.Sweep;

            feedback.Ignore = NativeUI.IsOwnWindowAt;   // no ripples on the keyboard, tab or hint
            feedback.Pressed += p => { if (tablet != null) tablet.OnTouchDown(p); };
            feedback.Tapped += (p, pen) => { if (tablet != null) tablet.OnTap(p, pen); };

            tray = new NotifyIcon { Icon = Assets.AppIconSized(SystemInformation.SmallIconSize.Width), Text = "Tablet PC Input Panel", Visible = true };
            tray.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Right) ShowTrayMenu();
                else if (e.Button == MouseButtons.Left) Run(CmdToggleKeyboard);
            };

            ApplySettings();
            if (mouse) SetMouseMode(true);

            var ui = new WindowsFormsSynchronizationContext();
            openEvent = new EventWaitHandle(false, EventResetMode.AutoReset, OpenEventName);
            openWait = ThreadPool.RegisterWaitForSingleObject(openEvent, (s, timedOut) =>
                ui.Post(_ => { if (tablet != null && !tablet.KeyboardVisible) tablet.OpenFromTab(); }, null), null, -1, false);
        }

        // Touch and pen contacts go to the feedback visuals and to the tab's swipe detection.
        // Everything past this point sees the swapped input type when swapPen is on.
        public void ContactDown(int id, Point pt, bool pen)
        {
            pen ^= swapPen;
            if (tablet != null) tablet.OnActivity(pen);
            WpfTouchFeedback.OnContactDown(pt);
            feedback.ContactDown(id, pt, pen);
            if (tablet != null) tablet.SwipeDown(id, pt);
        }

        public void ContactMove(int id, Point pt, bool pen)
        {
            pen ^= swapPen;
            if (tablet != null) tablet.OnActivity(pen);
            feedback.ContactMove(id, pt, pen);
            if (tablet != null) tablet.SwipeMove(id, pt);
        }

        public void ContactUp(int id, Point pt, bool pen)
        {
            pen ^= swapPen;
            if (tablet != null) tablet.OnActivity(pen);
            feedback.ContactUp(id, pt, pen);
            if (tablet != null) tablet.SwipeUp(id);
        }

        // Only a real pen hovers, so this is not affected by the pen/touch swap.
        public void PenHover(Point pt, bool hovering, bool barrel)
        {
            feedback.PenHover(pt, hovering, barrel);
        }

        /// <summary>(Re)reads settings and rebuilds the keyboard, tab and hint with them.</summary>
        void ApplySettings()
        {
            feedback.HoldSpeed = Settings.GetSpeed("rightclickspeed", 2.0);
            feedback.DecayDelayMs = Settings.GetInt("holddecaydelay", 3000, 0, 600000);
            feedback.DecayFadeMs = Settings.GetInt("holddecayfade", 1000, 0, 60000);
            Log.Write("Feedback ring speed " + feedback.HoldSpeed.ToString(CultureInfo.InvariantCulture)
                + ", decay after " + feedback.DecayDelayMs + " ms, fade " + feedback.DecayFadeMs + " ms");

            if (tablet != null) tablet.Dispose();
            tablet = new TabletController();
            tablet.ToolsRequested += ShowToolsMenu;
        }

        void ShowTrayMenu()
        {
            int cmd = NativeMenu.Show(host.Handle, Cursor.Position, true,
                new NativeMenu.Item { Id = CmdToggleKeyboard, Text = tablet.KeyboardVisible ? "Hide keyboard" : "Show keyboard", Default = true },
                NativeMenu.Item.Sep(),
                NativeMenu.Item.Of(CmdSettings, "Settings..."),
                new NativeMenu.Item { Id = CmdMouseMode, Text = "Mouse test mode (left button acts as touch)", Checked = mouseSim != null },
                new NativeMenu.Item { Id = CmdSwapPen, Text = "Swap pen and touch (testing)", Checked = swapPen },
                NativeMenu.Item.Sep(),
                NativeMenu.Item.Of(CmdExit, "Exit"));
            Run(cmd);
        }

        void ShowToolsMenu(Point pt)
        {
            int cmd = NativeMenu.Show(host.Handle, pt, false,
                NativeMenu.Item.Of(CmdSettings, "Options..."),
                NativeMenu.Item.Sep(),
                NativeMenu.Item.Of(CmdExit, "Exit"));
            Run(cmd);
        }

        void Run(int cmd)
        {
            switch (cmd)
            {
                case CmdToggleKeyboard:
                    if (tablet.KeyboardVisible) tablet.CloseKeyboard(); else tablet.OpenFromTab();
                    break;
                case CmdSettings:
                    if (settingsForm == null || settingsForm.IsDisposed)
                    {
                        settingsForm = new SettingsForm(ApplySettings);
                        settingsForm.Show();
                    }
                    settingsForm.Activate();
                    break;
                case CmdMouseMode:
                    SetMouseMode(mouseSim == null);
                    break;
                case CmdSwapPen:
                    swapPen = !swapPen;
                    Log.Write("Swap pen and touch: " + (swapPen ? "on" : "off"));
                    break;
                case CmdExit:
                    ExitThread();
                    break;
            }
        }

        void SetMouseMode(bool on)
        {
            if (on && mouseSim == null) mouseSim = new MouseSimSource(this);
            else if (!on && mouseSim != null) { mouseSim.Dispose(); mouseSim = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SetMouseMode(false);
                openWait.Unregister(null);
                openEvent.Dispose();
                if (settingsForm != null && !settingsForm.IsDisposed) settingsForm.Dispose();
                tablet.Dispose();
                tray.Visible = false;
                tray.Dispose();
                animator.Dispose();
                host.Dispose();
                foreach (var set in new[] { touchSet, penSet })
                {
                    set.Tap.Dispose(); set.DoubleTap.Dispose(); set.Hold.Dispose(); set.HoldDone.Dispose();
                    if (set.BarrelHover != null) set.BarrelHover.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}
