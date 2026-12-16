using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TabTip7
{
    /// <summary>
    /// Per-pixel-alpha window that reacts to touch and mouse but never takes focus.
    /// Touch is handled through WM_POINTER so there's no press-and-hold delay.
    /// </summary>
    internal abstract class InteractiveLayeredWindow : NativeWindow, IDisposable
    {
        DibSurface surface;
        bool mouseDown, trackingMouse;
        int touchId = -1;
        protected Point Position;
        protected bool Hovering;
        protected byte Alpha = 255;   // overall window opacity

        protected InteractiveLayeredWindow()
        {
            CreateHandle(new CreateParams
            {
                Style = Native.WS_POPUP,
                ExStyle = Native.WS_EX_LAYERED | Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE,
                Width = 1,
                Height = 1
            });
            NativeUI.DisableTabletGestures(Handle);
        }

        string blurMask;

        /// <summary>Glass blur behind the window, limited to the opaque part of a mask image (null = no blur).</summary>
        protected void SetBlurMask(string maskResource)
        {
            if (maskResource == blurMask) return;
            blurMask = maskResource;
            IntPtr region = IntPtr.Zero;
            if (maskResource != null)
            {
                // Blur is cosmetic: a missing mask must never take the app down.
                try { region = Assets.MaskRegion(maskResource); }
                catch (System.IO.FileNotFoundException ex) { Log.Write("Blur mask unavailable: " + ex.Message); maskResource = null; }
            }
            var bb = new NativeUI.DWM_BLURBEHIND
            {
                dwFlags = NativeUI.DWM_BB_ENABLE | NativeUI.DWM_BB_BLURREGION,
                fEnable = maskResource != null,
                hRgnBlur = region
            };
            int hr = NativeUI.DwmEnableBlurBehindWindow(Handle, ref bb);
            if (region != IntPtr.Zero) Native.DeleteObject(region);
            if (hr != 0) Log.Write("DwmEnableBlurBehindWindow failed: 0x" + hr.ToString("X"));
        }

        public bool Visible { get { return NativeUI.IsWindowVisible(Handle); } }

        public Rectangle Bounds
        {
            get { return surface == null ? Rectangle.Empty : new Rectangle(Position, new Size(surface.Width, surface.Height)); }
        }

        /// <summary>Draws a bitmap (scaled to the given size) into the window at a screen position.</summary>
        protected void Present(Bitmap img, Rectangle src, int x, int y, int w, int h)
        {
            if (surface == null || surface.Width != w || surface.Height != h)
            {
                if (surface != null) surface.Dispose();
                surface = new DibSurface(w, h);
            }
            using (var g = Graphics.FromImage(surface.Bitmap))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(img, new Rectangle(0, 0, w, h), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel);
            }
            Position = new Point(x, y);
            surface.PresentLayered(Handle, x, y, Alpha);
        }

        public void Show()
        {
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        public virtual void Hide()
        {
            Native.ShowWindow(Handle, Native.SW_HIDE);
            mouseDown = false;
            touchId = -1;
            if (Hovering) { Hovering = false; OnHover(false); }
        }

        protected abstract void OnPress(Point screen, bool touch);
        protected abstract void OnDrag(Point screen);
        protected abstract void OnRelease(Point screen, bool touch, bool inside);
        protected virtual void OnHover(bool hovering) { }

        Point ScreenPt(IntPtr lParam) { return new Point(NativeUI.LoWord(lParam), NativeUI.HiWord(lParam)); }
        Point ClientToScreenPt(IntPtr lParam) { return new Point(Position.X + NativeUI.LoWord(lParam), Position.Y + NativeUI.HiWord(lParam)); }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case NativeUI.WM_MOUSEACTIVATE:
                    m.Result = new IntPtr(NativeUI.MA_NOACTIVATE);
                    return;
                case NativeUI.WM_POINTERACTIVATE:
                    m.Result = new IntPtr(NativeUI.PA_NOACTIVATE);
                    return;
                case NativeUI.WM_POINTERDOWN:
                case NativeUI.WM_POINTERUPDATE:
                case NativeUI.WM_POINTERUP:
                    {
                        uint id = (uint)(m.WParam.ToInt64() & 0xFFFF);
                        int type = NativeUI.PointerType(m.WParam);
                        if (type != NativeUI.PT_TOUCH && type != NativeUI.PT_PEN) break;
                        Point p = ScreenPt(m.LParam);
                        if (m.Msg == NativeUI.WM_POINTERDOWN && touchId < 0) { touchId = (int)id; OnPress(p, true); }
                        else if (m.Msg == NativeUI.WM_POINTERUPDATE && touchId == (int)id) OnDrag(p);
                        else if (m.Msg == NativeUI.WM_POINTERUP && touchId == (int)id) { touchId = -1; OnRelease(p, true, Bounds.Contains(p)); }
                        m.Result = IntPtr.Zero;
                        return;
                    }
                case NativeUI.WM_LBUTTONDOWN:
                    if (NativeUI.IsPromotedMouseMessage()) return;
                    mouseDown = true;
                    NativeUI.SetCapture(Handle);
                    OnPress(ClientToScreenPt(m.LParam), false);
                    return;
                case NativeUI.WM_MOUSEMOVE:
                    {
                        if (NativeUI.IsPromotedMouseMessage()) return;
                        if (!trackingMouse)
                        {
                            var tme = new NativeUI.TRACKMOUSEEVENT
                            {
                                cbSize = Marshal.SizeOf(typeof(NativeUI.TRACKMOUSEEVENT)),
                                dwFlags = NativeUI.TME_LEAVE,
                                hwndTrack = Handle
                            };
                            trackingMouse = NativeUI.TrackMouseEvent(ref tme);
                        }
                        if (!Hovering) { Hovering = true; OnHover(true); }
                        if (mouseDown) OnDrag(ClientToScreenPt(m.LParam));
                        return;
                    }
                case NativeUI.WM_LBUTTONUP:
                    {
                        if (NativeUI.IsPromotedMouseMessage()) return;
                        if (!mouseDown) return;
                        mouseDown = false;
                        Point p = ClientToScreenPt(m.LParam);
                        NativeUI.ReleaseCapture();
                        OnRelease(p, false, Bounds.Contains(p));
                        return;
                    }
                case NativeUI.WM_MOUSELEAVE:
                    trackingMouse = false;
                    if (Hovering && !mouseDown) { Hovering = false; OnHover(false); }
                    return;
            }
            base.WndProc(ref m);
        }

        public virtual void Dispose()
        {
            if (surface != null) surface.Dispose();
            DestroyHandle();
        }
    }

    /// <summary>
    /// The tab on the screen edge. It peeks out a little; hover or touch slides it out fully,
    /// tapping it again opens the keyboard, and it can be dragged up and down its edge.
    /// </summary>
    internal sealed class EdgeTab : InteractiveLayeredWindow
    {
        public bool RightSide;
        public double PosFraction = 0.5;  // tab center, as a fraction of the work area height
        public int PeekPx = 5;            // tab body visible when collapsed, at 96 DPI (shadow not counted)
        public int SlideMs = 150;
        public int SwipePx = 80;          // swipe distance that opens the keyboard, at 96 DPI
        public int CollapseDelayMs = 3000;

        public event Action Activated;
        public event Action PositionCommitted;

        readonly Timer timer;
        double extent, animFrom, animTo;   // 0 = collapsed, 1 = fully out
        long animStart, collapseAt = long.MaxValue, fadeStart;
        double fadeFrom, fadeTo = 255;
        public int FadeMs = 300;
        bool pressed, dragging, expandedAtPress, away;
        int pressX, pressY, pressTop;

        public EdgeTab()
        {
            timer = new Timer { Interval = 15 };
            timer.Tick += OnTick;
        }

        Bitmap Image { get { return Assets.Dpi(RightSide ? "EdgeTab_Right" : "EdgeTab_Left"); } }

        public int CenterY { get { return Position.Y + Image.Height / 2; } }

        /// <summary>True while the tab is sliding off screen (or gone) because nothing was touched for a while.</summary>
        public bool Away { get { return away; } }

        /// <summary>True while the user is interacting with the tab (touching, dragging or hovering over it).</summary>
        public bool Busy { get { return pressed || dragging || Hovering; } }

        /// <summary>Fades the tab out, then hides its window.</summary>
        public void SlideAway()
        {
            if (away || Busy) return;
            away = true;
            collapseAt = long.MaxValue;
            AnimateTo(0);
            FadeTo(0);
        }

        /// <summary>Fades the tab back in (tucked in) after SlideAway.</summary>
        public void Wake()
        {
            if (!away) return;
            away = false;
            Layout();
            Show();
            timer.Start();
            AnimateTo(0);
            FadeTo(255);
        }

        void FadeTo(double target)
        {
            fadeFrom = Alpha;
            fadeTo = target;
            fadeStart = Clock.Now;
        }

        public void ShowTab()
        {
            away = false;
            Alpha = 255;
            fadeFrom = fadeTo = 255;
            extent = animFrom = animTo = 0;
            collapseAt = long.MaxValue;
            Layout();
            Show();
            timer.Start();
        }

        public override void Hide()
        {
            timer.Stop();
            pressed = dragging = false;
            base.Hide();
        }

        /// <summary>Slides the tab back in (e.g. when the screen is touched somewhere else).</summary>
        public void Collapse()
        {
            if (pressed || dragging) return;
            collapseAt = long.MaxValue;
            AnimateTo(0);
        }

        /// <summary>Screen area where a swipe towards the middle of the screen opens the keyboard.</summary>
        public Rectangle SwipeZone
        {
            get
            {
                Rectangle wa = Display.WorkArea;
                int h = Image.Height, top = Position.Y, reach = Assets.S(40);
                // From the edge itself (fingers often land on the bezel) to a bit past the tucked-in tab.
                return RightSide
                    ? Rectangle.FromLTRB(wa.Right - reach, top - Assets.S(16), wa.Right + 1, top + h + Assets.S(16))
                    : Rectangle.FromLTRB(wa.Left - 1, top - Assets.S(16), wa.Left + reach, top + h + Assets.S(16));
            }
        }

        public void Layout()
        {
            Bitmap img = Image;
            Rectangle wa = Display.WorkArea;
            int w = img.Width, h = img.Height;
            SetBlurMask(Assets.DpiName(RightSide ? "EdgeTab_Right_BlurMask" : "EdgeTab_Left_BlurMask"));
            int peek = Math.Min(w, ShadowWidth(img) + Assets.S(PeekPx));
            int visible = peek + (int)Math.Round((w - peek) * extent);
            int x = RightSide ? wa.Right - visible : wa.Left - (w - visible);
            int y = wa.Top + (int)Math.Round(PosFraction * wa.Height) - h / 2;
            y = Math.Max(wa.Top, Math.Min(wa.Bottom - h, y));
            Present(img, new Rectangle(0, 0, w, h), x, y, w, h);
        }

        /// <summary>Width of the soft shadow on the screen-facing side of the tab image.</summary>
        int ShadowWidth(Bitmap img)
        {
            int y = img.Height / 2, w = img.Width;
            for (int i = 0; i < w; i++)
            {
                int x = RightSide ? i : w - 1 - i; // scan from the outer (shadow) side inwards
                if (img.GetPixel(x, y).A >= 250) return i;
            }
            return 0;
        }

        void AnimateTo(double target)
        {
            if (Math.Abs(animTo - target) < 0.001 && (Clock.Now - animStart) < SlideMs) return;
            if (Math.Abs(extent - target) < 0.001) { animFrom = animTo = target; return; }
            animFrom = extent;
            animTo = target;
            animStart = Clock.Now;
        }

        void OnTick(object sender, EventArgs e)
        {
            long now = Clock.Now;
            if (!away && !pressed && !Hovering && now >= collapseAt)
            {
                collapseAt = long.MaxValue;
                AnimateTo(0);
            }
            if (extent != animTo)
            {
                double t = SlideMs <= 0 ? 1 : Math.Min(1.0, (now - animStart) / (double)SlideMs);
                double eased = 1 - Math.Pow(1 - t, 3);
                extent = animFrom + (animTo - animFrom) * eased;
                if (t >= 1) extent = animTo;
                Layout();
            }
            if (Alpha != fadeTo)
            {
                double t = FadeMs <= 0 ? 1 : Math.Min(1.0, (now - fadeStart) / (double)FadeMs);
                Alpha = (byte)Math.Round(t >= 1 ? fadeTo : fadeFrom + (fadeTo - fadeFrom) * t);
                Layout();
            }
            if (away && Alpha == 0) Hide();   // fully faded out: stop drawing it
        }

        protected override void OnHover(bool hovering)
        {
            if (hovering) { collapseAt = long.MaxValue; AnimateTo(1); }
            else if (!pressed) collapseAt = Clock.Now + 300;
        }

        protected override void OnPress(Point screen, bool touch)
        {
            pressed = true;
            dragging = false;
            expandedAtPress = extent > 0.99 && animTo > 0.99;
            pressX = screen.X;
            pressY = screen.Y;
            pressTop = Position.Y;
            collapseAt = long.MaxValue;
            AnimateTo(1);
        }

        protected override void OnDrag(Point screen)
        {
            if (!pressed) return;
            int inward = RightSide ? pressX - screen.X : screen.X - pressX;
            int vertical = Math.Abs(screen.Y - pressY);
            if (!dragging && inward > Assets.S(SwipePx) && inward > vertical)
            {
                // Swipe from the tab into the screen: open the keyboard.
                pressed = false;
                var a = Activated;
                if (a != null) a();
                return;
            }
            if (!dragging && vertical > Assets.S(8) && vertical >= inward) dragging = true;
            if (!dragging) return;
            Rectangle wa = Display.WorkArea;
            int h = Image.Height;
            int top = Math.Max(wa.Top, Math.Min(wa.Bottom - h, pressTop + (screen.Y - pressY)));
            PosFraction = (top + h / 2.0 - wa.Top) / wa.Height;
            Layout();
        }

        protected override void OnRelease(Point screen, bool touch, bool inside)
        {
            pressed = false;
            if (dragging)
            {
                dragging = false;
                var h = PositionCommitted;
                if (h != null) h();
                collapseAt = Clock.Now + (touch ? CollapseDelayMs : 300);
                return;
            }
            if (inside && expandedAtPress)
            {
                var h = Activated;
                if (h != null) h();
                return;
            }
            // First touch only slides the tab out; it slides back if not used.
            collapseAt = Clock.Now + (touch || !Hovering ? CollapseDelayMs : long.MaxValue / 2);
        }

        public override void Dispose()
        {
            timer.Dispose();
            base.Dispose();
        }
    }

    /// <summary>The small keyboard icon that pops up next to a text field after tapping it.</summary>
    internal sealed class HintButton : InteractiveLayeredWindow
    {
        public event Action Activated;
        public bool Pen;     // Hint_Keyboard_Pen or Hint_Keyboard_Touch
        public bool Larger;  // use the next DPI size up
        Point center;

        int SizeIndex { get { return Assets.DpiIndex + (Larger ? 1 : 0); } } // DpiName clamps to the largest size

        Bitmap Image
        {
            get
            {
                return Assets.Get(Assets.DpiName(Pen ? "Hint_Keyboard_Pen" : "Hint_Keyboard_Touch", SizeIndex));
            }
        }

        public void ShowAt(Point c)
        {
            center = c;
            Render();
            Show();
        }

        public Size NormalSize { get { return Image.Size; } }

        void Render()
        {
            Bitmap img = Image;
            SetBlurMask(Pen ? null : Assets.DpiName("Hint_Keyboard_Touch_BlurMask", SizeIndex));
            Present(img, new Rectangle(0, 0, img.Width, img.Height),
                center.X - img.Width / 2, center.Y - img.Height / 2, img.Width, img.Height);
        }

        protected override void OnHover(bool hovering) { }
        protected override void OnPress(Point screen, bool touch) { }
        protected override void OnDrag(Point screen) { }

        protected override void OnRelease(Point screen, bool touch, bool inside)
        {
            if (!inside) return;
            var h = Activated;
            if (h != null) h();
        }
    }
}
