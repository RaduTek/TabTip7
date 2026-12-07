using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TabTip7
{
    internal static class Log
    {
        public static bool Enabled;
        static readonly string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TabTip7.log");

        public static void Write(string s)
        {
            if (!Enabled) return;
            try { File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff ") + s + Environment.NewLine); }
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
                    if (value) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"", RegistryValueKind.String);
                    else k.DeleteValue(RunName, false);
                }
            }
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

        public static bool TryParseFeedback(string s, out FeedbackStyle style)
        {
            style = FeedbackStyle.Touch;
            if (string.Equals(s, "touch", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(s, "pen", StringComparison.OrdinalIgnoreCase)) { style = FeedbackStyle.Pen; return true; }
            return false;
        }
    }

    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool mouse = false;
            string feedbackArg = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--mouse") mouse = true;
                else if (args[i] == "--log") Log.Enabled = true;
                else if (args[i] == "--feedback" && i + 1 < args.Length) feedbackArg = args[++i];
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
                Assets.Init();

                FeedbackStyle? overrideStyle = null;
                if (feedbackArg != null)
                {
                    FeedbackStyle s;
                    if (!Settings.TryParseFeedback(feedbackArg, out s))
                    {
                        MessageBox.Show("Unknown feedback style \"" + feedbackArg + "\". Use touch or pen.",
                            "Win7 Tablet", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    overrideStyle = s;
                }
                SystemTouchSettings.Disable();
                try { Application.Run(new TrayContext(mouse, overrideStyle)); }
                finally { SystemTouchSettings.Restore(); }
            }
        }
    }

    internal sealed class TrayContext : ApplicationContext, ITouchSink
    {
        public const string OpenEventName = "TabTip7.OpenKeyboard";
        readonly EventWaitHandle openEvent;
        readonly RegisteredWaitHandle openWait;

        const int CmdToggleKeyboard = 1, CmdSettings = 2, CmdMouseMode = 3, CmdExit = 4;

        readonly NotifyIcon tray;
        readonly HostWindow host;
        readonly Animator animator;
        readonly TouchFeedback feedback;
        readonly RawTouchSource raw;
        readonly FeedbackSet touchSet, penSet;
        TabletController tablet;
        MouseSimSource mouseSim;
        SettingsForm settingsForm;
        FeedbackStyle? overrideStyle;

        public TrayContext(bool mouse, FeedbackStyle? overrideStyle)
        {
            this.overrideStyle = overrideStyle;
            Log.Write("---- start");
            Func<string, SpriteStrip> load = n => new SpriteStrip(Assets.Get(n));
            touchSet = new FeedbackSet { Tap = load("UIHub_2270"), DoubleTap = load("UIHub_2272"), Hold = load("UIHub_2273"), HoldDone = load("UIHub_2271") };
            penSet = new FeedbackSet { Tap = load("UIHub_261"), DoubleTap = load("UIHub_262"), Hold = load("UIHub_264"), HoldDone = load("UIHub_263") };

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

        // Touch contacts go to the feedback visuals and to the tab's swipe detection.
        public void ContactDown(int id, Point pt, bool pen)
        {
            if (tablet != null) tablet.OnActivity();
            feedback.ContactDown(id, pt, pen);
            if (tablet != null) tablet.SwipeDown(id, pt);
        }

        public void ContactMove(int id, Point pt, bool pen)
        {
            if (tablet != null) tablet.OnActivity();
            feedback.ContactMove(id, pt, pen);
            if (tablet != null) tablet.SwipeMove(id, pt);
        }

        public void ContactUp(int id, Point pt, bool pen)
        {
            if (tablet != null) tablet.OnActivity();
            feedback.ContactUp(id, pt, pen);
            if (tablet != null) tablet.SwipeUp(id);
        }

        /// <summary>(Re)reads settings and rebuilds the keyboard, tab and hint with them.</summary>
        void ApplySettings()
        {
            FeedbackStyle style;
            Settings.TryParseFeedback(Settings.Get("feedback", "touch"), out style);
            feedback.Style = overrideStyle ?? style;
            feedback.HoldSpeed = Settings.GetSpeed("rightclickspeed", 2.0);
            feedback.DecayDelayMs = Settings.GetInt("holddecaydelay", 3000, 0, 600000);
            feedback.DecayFadeMs = Settings.GetInt("holddecayfade", 1000, 0, 60000);
            Log.Write("Feedback " + feedback.Style + ", ring speed " + feedback.HoldSpeed.ToString(CultureInfo.InvariantCulture)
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
                        settingsForm = new SettingsForm(() => { overrideStyle = null; ApplySettings(); });
                        settingsForm.Show();
                    }
                    settingsForm.Activate();
                    break;
                case CmdMouseMode:
                    SetMouseMode(mouseSim == null);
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
                }
            }
            base.Dispose(disposing);
        }
    }
}
