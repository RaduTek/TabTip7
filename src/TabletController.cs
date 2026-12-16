using System;
using System.Drawing;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace TabTip7
{
    /// <summary>Owns the keyboard, the edge tab and the text-field hint, and moves between them.</summary>
    internal sealed class TabletController : IDisposable
    {
        public int SlideMs = 250;
        public bool HintEnabled = true;
        public bool AlignWithField;   // opened from the icon: line up with the field instead of centering
        bool openedFromField;         // closes without sliding back into the tab
        bool docked, dockedBottom;    // opened from the icon at the top or bottom edge and not moved since
        bool lastInputPen;            // the most recent contact on the screen was the pen
        bool penKeyboard;             // the keyboard was opened with the pen: smaller, with its own saved size

        readonly KeyboardWindow keyboard;
        readonly EdgeTab tab;
        readonly HintButton hint;
        readonly SynchronizationContext ui;
        readonly System.Windows.Forms.Timer slideTimer, idleTimer;
        readonly int autoHideMs;      // hide the tab after this long without touch (0 = never)
        long lastActivity = Clock.Now;

        /// <summary>The keyboard's Tools button was pressed; the point is below the button, in screen pixels.</summary>
        public event Action<Point> ToolsRequested;

        Rectangle slideFrom, slideTo;
        long slideStart;
        Action slideDone;
        Rectangle hintField;
        int checkSerial;

        public TabletController()
        {
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            keyboard = new KeyboardWindow(Settings.Get("keyboardshape", "ansi").Equals("iso", StringComparison.OrdinalIgnoreCase))
            {
                PressDecayMs = Settings.GetInt("keypressdecay", 750, 0, 10000),
                FontScale = (float)Settings.GetDouble("keyfontscale", 1.3, 0.5, 3)
            };
            keyboard.CloseRequested += CloseKeyboard;
            keyboard.ToolsRequested += p =>
            {
                var h = ToolsRequested;
                if (h != null) h(p);
            };
            keyboard.BoundsCommitted += () => { docked = false; SaveKeyboardSize(); };

            tab = new EdgeTab
            {
                RightSide = Settings.Get("tabside", "left").Equals("right", StringComparison.OrdinalIgnoreCase),
                PosFraction = Settings.GetDouble("tabpos", 0.5, 0, 1),
                PeekPx = Settings.GetInt("tabpeek", 5, 0, 200),
                SlideMs = Settings.GetInt("tabslidems", 150, 0, 5000),
                SwipePx = Settings.GetInt("tabswipedist", 80, 10, 200),
                CollapseDelayMs = Settings.GetInt("tabcollapsedelay", 3000, 0, 600000)
            };
            tab.Activated += OpenFromTab;
            tab.PositionCommitted += () =>
            {
                double pos = tab.PosFraction;
                Settings.Set("tabpos", pos.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            };

            hint = new HintButton { Larger = Settings.Get("hintsize", "normal").Equals("large", StringComparison.OrdinalIgnoreCase) };
            hint.Activated += () => OpenNearField(hintField);

            SlideMs = Settings.GetInt("kbslidems", 250, 0, 5000);
            HintEnabled = !Settings.Get("hint", "on").Equals("off", StringComparison.OrdinalIgnoreCase);
            AlignWithField = Settings.Get("kbalignfield", "off").Equals("on", StringComparison.OrdinalIgnoreCase);

            slideTimer = new System.Windows.Forms.Timer { Interval = 15 };
            slideTimer.Tick += OnSlideTick;

            autoHideMs = Settings.GetInt("tabautohide", 5000, 0, 600000);
            idleTimer = new System.Windows.Forms.Timer { Interval = 250 };
            idleTimer.Tick += OnIdleTick;
            if (autoHideMs > 0) idleTimer.Start();

            tab.ShowTab();
        }

        /// <summary>Any touch or pen contact on the screen: bring the tab back if it had slid away.</summary>
        public void OnActivity(bool pen)
        {
            lastActivity = Clock.Now;
            lastInputPen = pen;
            tab.Wake();
        }

        void OnIdleTick(object sender, EventArgs e)
        {
            long now = Clock.Now;
            if (keyboard.Visible || !tab.Visible || tab.Away || tab.Busy) { lastActivity = now; return; }
            if (now - lastActivity >= autoHideMs) tab.SlideAway();
        }

        public bool KeyboardVisible { get { return keyboard.Visible; } }

        /// <summary>The pen keyboard starts at this fraction of the touch keyboard's default size.</summary>
        const float PenScale = 0.75f;

        // Touch and pen keyboards remember their sizes separately.
        string WidthKey { get { return penKeyboard ? "kbwidthpen" : "kbwidth"; } }
        string HeightKey { get { return penKeyboard ? "kbheightpen" : "kbheight"; } }

        /// <summary>Picks the touch or pen keyboard for the input that is opening it.</summary>
        void ChooseKeyboard()
        {
            penKeyboard = lastInputPen;
            Log.Write("Opening the " + (penKeyboard ? "pen" : "touch") + " keyboard");
        }

        Size KeyboardSize
        {
            get
            {
                int w = Settings.GetInt(WidthKey, 0, 0, 10000), h = Settings.GetInt(HeightKey, 0, 0, 10000);
                float f = penKeyboard ? PenScale : 1f;
                Size def = new Size(Assets.S(KeyboardWindow.DefaultSize.Width * f), Assets.S(KeyboardWindow.DefaultSize.Height * f));
                Rectangle wa = Display.WorkArea;
                return new Size(Math.Min(wa.Width, w > 0 ? w : def.Width), Math.Min(wa.Height, h > 0 ? h : def.Height));
            }
        }

        void SaveKeyboardSize()
        {
            Rectangle b = keyboard.Bounds;
            Settings.Set(WidthKey, b.Width.ToString());
            Settings.Set(HeightKey, b.Height.ToString());
        }

        // ---------------------------------------------------------------- opening and closing

        /// <summary>Slides the keyboard in from the tab's edge to the screen's horizontal center, level with the tab.</summary>
        public void OpenFromTab()
        {
            if (keyboard.Visible) return;
            hint.Hide();
            ChooseKeyboard();
            Rectangle wa = Display.WorkArea;
            Size s = KeyboardSize;
            int y = Clamp(tab.CenterY - s.Height / 2, wa.Top, wa.Bottom - s.Height);
            var target = new Rectangle(wa.Left + (wa.Width - s.Width) / 2, y, s.Width, s.Height);
            var start = target;
            start.X = tab.RightSide ? wa.Right : wa.Left - s.Width;
            openedFromField = docked = false;
            tab.Hide();
            keyboard.ShowAt(start);
            Slide(start, target, null);
        }

        /// <summary>
        /// Opens the keyboard without animation at the top or bottom edge, clear of the field;
        /// centered on the screen, or lined up with the field if AlignWithField is set.
        /// At the bottom it sits on the screen's real edge, covering the taskbar.
        /// </summary>
        public void OpenNearField(Rectangle field)
        {
            hint.Hide();
            ChooseKeyboard();
            Rectangle wa = Display.WorkArea;
            Size s = KeyboardSize;
            int fieldCenterX = field.Left + field.Width / 2, fieldCenterY = field.Top + field.Height / 2;
            int x = AlignWithField
                ? Clamp(fieldCenterX - s.Width / 2, wa.Left, wa.Right - s.Width)
                : wa.Left + (wa.Width - s.Width) / 2;
            dockedBottom = fieldCenterY < wa.Top + wa.Height / 2;
            int y = dockedBottom ? Display.Bounds.Bottom - s.Height : wa.Top;
            slideTimer.Stop();
            openedFromField = docked = true;
            tab.Hide();
            keyboard.ShowAt(new Rectangle(x, y, s.Width, s.Height));
        }

        /// <summary>
        /// Slides the keyboard back into the tab's edge, then shows the tab again.
        /// If it was opened from the text field icon it just disappears.
        /// </summary>
        public void CloseKeyboard()
        {
            if (!keyboard.Visible) return;
            if (openedFromField)
            {
                slideTimer.Stop();
                keyboard.HideWindow();
                tab.ShowTab();
                return;
            }
            Rectangle from = keyboard.Bounds;
            Rectangle wa = Display.WorkArea;
            Rectangle to = from;
            to.X = tab.RightSide ? wa.Right : wa.Left - from.Width;
            Slide(from, to, () =>
            {
                keyboard.HideWindow();
                tab.ShowTab();
            });
        }

        void Slide(Rectangle from, Rectangle to, Action done)
        {
            slideFrom = from;
            slideTo = to;
            slideDone = done;
            slideStart = Clock.Now;
            if (SlideMs <= 0) { FinishSlide(); return; }
            slideTimer.Start();
        }

        void OnSlideTick(object sender, EventArgs e)
        {
            double t = Math.Min(1.0, (Clock.Now - slideStart) / (double)SlideMs);
            if (t >= 1) { FinishSlide(); return; }
            double eased = 1 - Math.Pow(1 - t, 3);
            keyboard.MoveTo(
                (int)Math.Round(slideFrom.X + (slideTo.X - slideFrom.X) * eased),
                (int)Math.Round(slideFrom.Y + (slideTo.Y - slideFrom.Y) * eased));
        }

        void FinishSlide()
        {
            slideTimer.Stop();
            keyboard.MoveTo(slideTo.X, slideTo.Y);
            Action done = slideDone;
            slideDone = null;
            if (done != null) done();
        }

        public void OnDisplayChanged()
        {
            if (keyboard.Visible)
            {
                Rectangle wa = Display.WorkArea;
                Rectangle b = keyboard.Bounds;
                int x = Clamp(b.X, wa.Left, wa.Right - b.Width);
                int y = !docked ? Clamp(b.Y, wa.Top, wa.Bottom - b.Height)
                    : dockedBottom ? Display.Bounds.Bottom - b.Height : wa.Top;
                keyboard.MoveTo(x, y);
            }
            else if (tab.Visible) tab.Layout();
            hint.Hide();
        }

        static int Clamp(int v, int min, int max) { return Math.Max(min, Math.Min(Math.Max(min, max), v)); }

        // ---------------------------------------------------------------- text field hint

        /// <summary>Any touch outside the hint dismisses it; any touch away from the tab tucks it in.</summary>
        public void OnTouchDown(Point pt)
        {
            if (hint.Visible && !hint.Bounds.Contains(pt)) hint.Hide();
            if (tab.Visible && !tab.Bounds.Contains(pt) && !tab.SwipeZone.Contains(pt)) tab.Collapse();
        }

        // ---------------------------------------------------------------- swipe from the tab
        // Watched on the raw touch stream rather than through the tab window, so it works even when
        // the finger starts on the bezel or the few pixels of the tucked-in tab are missed.

        int swipeId = -1;
        Point swipeStart;

        public void SwipeDown(int id, Point pt)
        {
            if (swipeId == -1 && tab.Visible && !keyboard.Visible && tab.SwipeZone.Contains(pt))
            {
                swipeId = id;
                swipeStart = pt;
            }
        }

        public void SwipeMove(int id, Point pt)
        {
            if (id != swipeId) return;
            int inward = tab.RightSide ? swipeStart.X - pt.X : pt.X - swipeStart.X;
            int vertical = Math.Abs(pt.Y - swipeStart.Y);
            if (vertical > Assets.S(60) && vertical > inward) { swipeId = -1; return; } // moving the tab instead
            if (inward >= Assets.S(tab.SwipePx) && inward > vertical)
            {
                swipeId = -1;
                OpenFromTab();
            }
        }

        public void SwipeUp(int id)
        {
            if (id == swipeId) swipeId = -1;
        }

        /// <summary>After a tap, check (off the UI thread) whether it landed in an editable field.</summary>
        public void OnTap(Point pt, bool pen)
        {
            if (!HintEnabled || keyboard.Visible) return;
            int serial = ++checkSerial;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(150); // let the tapped app move focus first
                Rectangle field = Rectangle.Empty;
                try { field = FocusedEditableField(pt); }
                catch (Exception ex) { Log.Write("UI Automation error: " + ex.Message); }
                ui.Post(__ =>
                {
                    if (serial != checkSerial || keyboard.Visible) return;
                    if (field.IsEmpty) hint.Hide();
                    else { hint.Pen = pen; ShowHint(pt, field); }
                }, null);
            });
        }

        static Rectangle FocusedEditableField(Point tap)
        {
            AutomationElement el = AutomationElement.FocusedElement;
            if (el == null) return Rectangle.Empty;
            ControlType ct = el.Current.ControlType;
            if (ct != ControlType.Edit && ct != ControlType.Document) return Rectangle.Empty;
            object vp;
            bool hasValue = el.TryGetCurrentPattern(ValuePattern.Pattern, out vp);
            if (hasValue && ((ValuePattern)vp).Current.IsReadOnly) return Rectangle.Empty;
            if (ct == ControlType.Document && !hasValue) return Rectangle.Empty; // e.g. a web page, not an editor
            System.Windows.Rect r = el.Current.BoundingRectangle;
            if (r.IsEmpty) return Rectangle.Empty;
            var rect = Rectangle.FromLTRB((int)r.Left, (int)r.Top, (int)r.Right, (int)r.Bottom);
            Rectangle hit = rect;
            hit.Inflate(Assets.S(8), Assets.S(8));
            Log.Write("Tap in " + ct.ProgrammaticName + " " + rect + (hit.Contains(tap) ? "" : " (tap outside, ignored)"));
            return hit.Contains(tap) ? rect : Rectangle.Empty;
        }

        void ShowHint(Point tap, Rectangle field)
        {
            hintField = field;
            Size s = hint.NormalSize;
            Rectangle wa = Display.WorkArea;
            int cx = Clamp(tap.X, wa.Left + s.Width / 2, wa.Right - s.Width / 2);
            int cy;
            if (field.Height > s.Height * 3) cy = tap.Y + s.Height;          // big field: just below the tap
            else if (field.Bottom + s.Height <= wa.Bottom) cy = field.Bottom + s.Height / 2;
            else cy = field.Top - s.Height / 2;                               // no room below: above the field
            hint.ShowAt(new Point(cx, Clamp(cy, wa.Top + s.Height / 2, wa.Bottom - s.Height / 2)));
        }

        public void Dispose()
        {
            slideTimer.Dispose();
            idleTimer.Dispose();
            keyboard.Dispose();
            tab.Dispose();
            hint.Dispose();
        }
    }
}
