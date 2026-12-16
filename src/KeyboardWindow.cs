using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TabTip7
{
    /// <summary>
    /// The Windows 7 Input Panel keyboard: a resizable glass window that never takes focus, draws
    /// its frame as active, and types into whatever application has focus.
    /// </summary>
    internal sealed class KeyboardWindow : NativeWindow, IDisposable
    {
        enum Btn { None, Pen, Keyboard, Tools, Close }

        sealed class KeyState
        {
            public int Pointers;          // touch/mouse contacts currently holding the key
            public long ReleasedAt = long.MinValue / 2;
        }

        // Outer-window measurements at 96 DPI, taken from a Windows 7 screenshot.
        const float KeysLeft = 11.4f, KeysRight = 11.4f, KeysTop = 42, KeysBottom = 13.4f, KeyGap = 4;
        public static readonly Size DefaultSize = new Size(830, 320);

        public int PressDecayMs = 750;
        public float FontScale = 1.3f;   // label size relative to the Windows 7 keyboard
        public event Action CloseRequested;
        public event Action<Point> ToolsRequested;   // screen point under the Tools button
        public event Action BoundsCommitted;          // user finished moving or resizing

        readonly List<KeyDef> keys;
        readonly Dictionary<KeyDef, KeyState> state = new Dictionary<KeyDef, KeyState>();
        readonly Dictionary<ModGroup, KeyDef> latched = new Dictionary<ModGroup, KeyDef>();
        readonly Dictionary<int, KeyDef> pointerKeys = new Dictionary<int, KeyDef>();
        readonly Dictionary<int, Btn> pointerBtns = new Dictionary<int, Btn>();
        readonly KeyLabels labels = new KeyLabels();
        readonly Dictionary<float, Font> fonts = new Dictionary<float, Font>();
        readonly Timer timer;
        readonly Bitmap[][] tex; // [shape][normal, hover, pressed]

        DibSurface surface;           // what WM_PAINT shows; redrawn only when something changed
        DibSurface baseLayer;         // every key and button at rest, reused until the labels or size change
        bool dirty = true, baseDirty = true;
        bool toolsMenuOpen;           // the Tools button stays pressed while its menu is up
        float closeGlow;              // 0..1, fades in while the close button is hovered or pressed
        long lastTick;
        const float CloseGlowFadeMs = 150;
        bool baseShift, baseCaps, baseFn;
        bool capsOn, fnOn, trackingMouse;
        KeyDef hoverKey, repeatKey;
        Btn hoverBtn;
        long nextRepeat, nextLabelCheck;
        int bL, bR, bB; // non-client border widths
        // The client area reaches this far into the right and bottom frame so the grip can sit
        // closer to the window's corner (the frame there is glass either way).
        static int FrameOverlap { get { return Assets.S(2.4f); } }

        const int MousePointer = -1;

        public KeyboardWindow(bool iso)
        {
            keys = KeyboardLayouts.Build(iso);
            foreach (var k in keys) state[k] = new KeyState();
            tex = new Bitmap[4][];
            string[] parts = { "Key", "Key_IsoEnterTopLeft", "Key_IsoEnterTopRight", "Key_IsoEnterBottom" };
            for (int i = 0; i < 4; i++)
                tex[i] = new[] { Assets.Get(parts[i] + "_Normal"), Assets.Get(parts[i] + "_Hover"), Assets.Get(parts[i] + "_Pressed") };

            CreateHandle(new CreateParams
            {
                Caption = "Input Panel",
                Style = Native.WS_POPUP | NativeUI.WS_THICKFRAME | NativeUI.WS_CLIPCHILDREN,
                ExStyle = Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE,
                Width = Assets.S(DefaultSize.Width),
                Height = Assets.S(DefaultSize.Height)
            });
            NativeUI.DisableTabletGestures(Handle);
            ExtendGlass();

            timer = new Timer { Interval = 15 };
            timer.Tick += OnTick;
        }

        // ---------------------------------------------------------------- public API

        public bool Visible { get { return NativeUI.IsWindowVisible(Handle); } }

        public Rectangle Bounds
        {
            get { NativeUI.RECT r; NativeUI.GetWindowRect(Handle, out r); return r.ToRectangle(); }
        }

        public void ShowAt(Rectangle bounds)
        {
            if (labels.Refresh()) baseDirty = true;
            capsOn = (Control.IsKeyLocked(Keys.CapsLock));
            // Size and draw everything while hidden, then show it cloaked until the first paint is
            // on screen, so the window never appears blank.
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, bounds.X, bounds.Y, bounds.Width, bounds.Height, Native.SWP_NOACTIVATE);
            Render();
            NativeUI.Cloak(Handle, true);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | NativeUI.SWP_SHOWWINDOW);
            ForceActiveFrame();
            Invalidate();
            NativeUI.UpdateWindow(Handle);
            NativeUI.Cloak(Handle, false);
            timer.Start();
        }

        /// <summary>Moves the window and paints the newly uncovered part right away (it's just a copy of the finished frame).</summary>
        public void MoveTo(int x, int y)
        {
            Native.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | NativeUI.SWP_NOZORDER);
            NativeUI.UpdateWindow(Handle);
        }

        public void HideWindow()
        {
            ReleaseAll();
            closeGlow = 0;
            Native.ShowWindow(Handle, Native.SW_HIDE);
            timer.Stop();
        }

        public void Dispose()
        {
            timer.Dispose();
            if (surface != null) surface.Dispose();
            if (baseLayer != null) baseLayer.Dispose();
            foreach (var f in fonts.Values) f.Dispose();
            DestroyHandle();
        }

        // ---------------------------------------------------------------- window plumbing

        void ExtendGlass()
        {
            var m = new NativeUI.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 }; // whole window is glass
            NativeUI.DwmExtendFrameIntoClientArea(Handle, ref m);
        }

        /// <summary>The Win7 panel always draws its frame in the focused style.</summary>
        void ForceActiveFrame() { NativeUI.SendMessage(Handle, NativeUI.WM_NCACTIVATE, new IntPtr(1), IntPtr.Zero); }

        /// <summary>The picture changed: redraw it at the next paint.</summary>
        void Invalidate()
        {
            dirty = true;
            NativeUI.InvalidateRect(Handle, IntPtr.Zero, false);
        }

        void MeasureBorders()
        {
            NativeUI.RECT wr, cr;
            NativeUI.GetWindowRect(Handle, out wr);
            NativeUI.GetClientRect(Handle, out cr);
            var o = new Native.POINT(0, 0);
            NativeUI.ClientToScreen(Handle, ref o);
            bL = o.X - wr.Left;
            bR = wr.Right - (o.X + cr.Right);
            bB = wr.Bottom - (o.Y + cr.Bottom);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case NativeUI.WM_NCCALCSIZE:
                    if (m.WParam != IntPtr.Zero)
                    {
                        // Keep the side and bottom frame, drop the top one: the toolbar sits there.
                        int top = Marshal.ReadInt32(m.LParam, 4);
                        base.WndProc(ref m);
                        Marshal.WriteInt32(m.LParam, 4, top);
                        Marshal.WriteInt32(m.LParam, 8, Marshal.ReadInt32(m.LParam, 8) + FrameOverlap);
                        Marshal.WriteInt32(m.LParam, 12, Marshal.ReadInt32(m.LParam, 12) + FrameOverlap);
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    break;
                case NativeUI.WM_NCACTIVATE:
                    // Never draw the frame as inactive. Deactivation (e.g. when the Tools menu moves the
                    // foreground around) is swallowed outright: passing it on, even flipped to "active",
                    // can leave DWM drawing the inactive (white) border.
                    if (m.WParam == IntPtr.Zero) { m.Result = new IntPtr(1); return; }
                    break;
                case NativeUI.WM_NCHITTEST:
                    base.WndProc(ref m);
                    if (m.Result.ToInt64() == NativeUI.HTCLIENT) m.Result = new IntPtr(HitTest(ScreenToClient(m.LParam)));
                    return;
                case 0x00A3: // WM_NCLBUTTONDBLCLK: no maximize on double-tap of the toolbar
                    return;
                case NativeUI.WM_MOUSEACTIVATE:
                    m.Result = new IntPtr(NativeUI.MA_NOACTIVATE);
                    return;
                case NativeUI.WM_POINTERACTIVATE:
                    m.Result = new IntPtr(NativeUI.PA_NOACTIVATE);
                    return;
                case NativeUI.WM_ERASEBKGND:
                    m.Result = new IntPtr(1);
                    return;
                case NativeUI.WM_PAINT:
                    Paint();
                    return;
                case NativeUI.WM_SIZE:
                    MeasureBorders();
                    baseDirty = true;
                    Invalidate();
                    break;
                case NativeUI.WM_GETMINMAXINFO:
                    {
                        var mmi = (NativeUI.MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(NativeUI.MINMAXINFO));
                        mmi.ptMinTrackSize = new Native.POINT(Assets.S(DefaultSize.Width / 2), Assets.S(DefaultSize.Height / 2));
                        Marshal.StructureToPtr(mmi, m.LParam, false);
                        m.Result = IntPtr.Zero;
                        return;
                    }
                case NativeUI.WM_EXITSIZEMOVE:
                    {
                        var h = BoundsCommitted;
                        if (h != null) h();
                        break;
                    }
                case NativeUI.WM_DWMCOMPOSITIONCHANGED:
                    ExtendGlass();
                    break;

                case NativeUI.WM_POINTERDOWN:
                case NativeUI.WM_POINTERUPDATE:
                case NativeUI.WM_POINTERUP:
                case NativeUI.WM_POINTERLEAVE:
                    if (HandleTouchPointer(ref m)) return;
                    break;

                case NativeUI.WM_LBUTTONDOWN:
                    if (NativeUI.IsPromotedMouseMessage()) return;
                    NativeUI.SetCapture(Handle);
                    PointerDown(MousePointer, ClientPoint(m.LParam));
                    return;
                case NativeUI.WM_MOUSEMOVE:
                    if (NativeUI.IsPromotedMouseMessage()) return;
                    TrackLeave();
                    UpdateHover(ClientPoint(m.LParam));
                    return;
                case NativeUI.WM_LBUTTONUP:
                    if (NativeUI.IsPromotedMouseMessage()) return;
                    PointerUp(MousePointer, ClientPoint(m.LParam));
                    NativeUI.ReleaseCapture();
                    return;
                case NativeUI.WM_CAPTURECHANGED:
                    if (pointerKeys.ContainsKey(MousePointer) || pointerBtns.ContainsKey(MousePointer))
                        PointerUp(MousePointer, new Point(-10000, -10000));
                    break;
                case NativeUI.WM_MOUSELEAVE:
                    trackingMouse = false;
                    SetHover(null, Btn.None);
                    return;
            }
            base.WndProc(ref m);
        }

        /// <summary>
        /// Touch and pen go straight to the keys (no press-and-hold delay, no mouse promotion).
        /// A pen hovering above the screen highlights the key under it, as a mouse does.
        /// </summary>
        bool HandleTouchPointer(ref Message m)
        {
            uint id = (uint)(m.WParam.ToInt64() & 0xFFFF);
            int type = NativeUI.PointerType(m.WParam);
            if (type != NativeUI.PT_TOUCH && type != NativeUI.PT_PEN) return false;
            bool pen = type == NativeUI.PT_PEN;
            bool inContact = ((m.WParam.ToInt64() >> 16) & NativeUI.POINTER_FLAG_INCONTACT) != 0;
            Point pt = ScreenToClient(m.LParam);
            if (m.Msg == NativeUI.WM_POINTERDOWN) PointerDown((int)id, pt);
            else if (m.Msg == NativeUI.WM_POINTERUP) PointerUp((int)id, pt);
            else if (m.Msg == NativeUI.WM_POINTERUPDATE && pen && !inContact) UpdateHover(pt);
            else if (m.Msg == NativeUI.WM_POINTERLEAVE && pen) SetHover(null, Btn.None);
            m.Result = IntPtr.Zero;
            return true;
        }

        void TrackLeave()
        {
            if (trackingMouse) return;
            var tme = new NativeUI.TRACKMOUSEEVENT
            {
                cbSize = Marshal.SizeOf(typeof(NativeUI.TRACKMOUSEEVENT)),
                dwFlags = NativeUI.TME_LEAVE,
                hwndTrack = Handle
            };
            trackingMouse = NativeUI.TrackMouseEvent(ref tme);
        }

        Point ScreenToClient(IntPtr lParam)
        {
            var p = new Native.POINT(NativeUI.LoWord(lParam), NativeUI.HiWord(lParam));
            NativeUI.ScreenToClient(Handle, ref p);
            return new Point(p.X, p.Y);
        }

        static Point ClientPoint(IntPtr lParam) { return new Point(NativeUI.LoWord(lParam), NativeUI.HiWord(lParam)); }

        Size ClientSize
        {
            get { NativeUI.RECT r; NativeUI.GetClientRect(Handle, out r); return new Size(r.Right, r.Bottom); }
        }

        // ---------------------------------------------------------------- geometry

        int OuterX(float v) { return Assets.S(v) - bL; } // outer-window x (96 DPI) -> client x

        RectangleF KeyArea
        {
            get
            {
                Size c = ClientSize;
                float gap = Assets.S(KeyGap);
                float left = OuterX(KeysLeft), top = Assets.S(KeysTop);
                float right = c.Width - (Assets.S(KeysRight) - bR) + gap;
                float bottom = c.Height - (Assets.S(KeysBottom) - bB) + gap;
                return RectangleF.FromLTRB(left, top, right, bottom);
            }
        }

        /// <summary>Visible key shape(s): [0] = main part, [1] = ISO Enter bottom part.</summary>
        RectangleF[] KeyRects(KeyDef k, RectangleF area)
        {
            float ux = area.Width / 512f, uy = area.Height / 5f, gap = Assets.S(KeyGap);
            var main = new RectangleF(area.X + k.X * ux, area.Y + k.Row * uy, k.W * ux - gap, uy - gap);
            if (!k.IsoEnter) return new[] { main };
            var bottom = new RectangleF(area.X + k.BottomX * ux, area.Y + (k.Row + 1) * uy, (k.X + k.W - k.BottomX) * ux - gap, uy - gap);
            return new[] { main, bottom };
        }

        KeyDef KeyAt(Point p)
        {
            RectangleF area = KeyArea;
            float ux = area.Width / 512f, uy = area.Height / 5f;
            foreach (var k in keys)
            {
                // Hit cells include the gaps so there are no dead zones between keys.
                var cell = new RectangleF(area.X + k.X * ux, area.Y + k.Row * uy, k.W * ux, uy);
                if (cell.Contains(p)) return k;
                if (k.IsoEnter)
                {
                    var b = new RectangleF(area.X + k.BottomX * ux, area.Y + (k.Row + 1) * uy, (k.X + k.W - k.BottomX) * ux, uy);
                    if (b.Contains(p)) return k;
                }
            }
            return null;
        }

        Rectangle BtnRect(Btn b)
        {
            Size c = ClientSize;
            switch (b)
            {
                case Btn.Pen: return new Rectangle(OuterX(10), Assets.S(1), Assets.S(44), Assets.S(31));
                case Btn.Keyboard: return new Rectangle(OuterX(54), Assets.S(1), Assets.S(42), Assets.S(31));
                case Btn.Tools: return new Rectangle(OuterX(106), Assets.S(1), Assets.S(80), Assets.S(31));
                case Btn.Close: return new Rectangle(c.Width - (Assets.S(10) - bR) - Assets.S(58), Assets.S(2), Assets.S(58), Assets.S(23));
            }
            return Rectangle.Empty;
        }

        Btn BtnAt(Point p)
        {
            foreach (Btn b in new[] { Btn.Close, Btn.Tools, Btn.Keyboard, Btn.Pen })
                if (BtnRect(b).Contains(p)) return b;
            return Btn.None;
        }

        Rectangle GripRect
        {
            get
            {
                Size c = ClientSize;
                int s = Assets.S(13);
                int ov = FrameOverlap; // 3 px closer to the corner than before the overlap (at 120 DPI)
                return new Rectangle(c.Width - s - ov - Math.Max(0, Assets.S(3) - bR - ov) + ov,
                    c.Height - s - ov - Math.Max(0, Assets.S(3) - bB - ov) + ov, s, s);
            }
        }

        int HitTest(Point p)
        {
            Size c = ClientSize;
            int band = Assets.S(5);
            if (p.Y < band)
            {
                if (p.X < Assets.S(12)) return NativeUI.HTTOPLEFT;
                if (p.X >= c.Width - Assets.S(12)) return NativeUI.HTTOPRIGHT;
                if (BtnAt(p) == Btn.None) return NativeUI.HTTOP;
            }
            Rectangle grip = GripRect;
            grip.Inflate(Assets.S(3), Assets.S(3));
            if (grip.Contains(p)) return NativeUI.HTBOTTOMRIGHT;
            // The strips of frame covered by the client area still resize.
            bool atRight = p.X >= c.Width - FrameOverlap, atBottom = p.Y >= c.Height - FrameOverlap;
            if (atRight && atBottom) return NativeUI.HTBOTTOMRIGHT;
            if (atRight) return NativeUI.HTRIGHT;
            if (atBottom) return NativeUI.HTBOTTOM;
            if (BtnAt(p) != Btn.None || KeyAt(p) != null) return NativeUI.HTCLIENT;
            return NativeUI.HTCAPTION; // drag the panel by any empty area
        }

        // ---------------------------------------------------------------- input

        void PointerDown(int id, Point p)
        {
            Btn b = BtnAt(p);
            if (b != Btn.None)
            {
                pointerBtns[id] = b;
                Invalidate();
                return;
            }
            KeyDef k = KeyAt(p);
            if (k == null) return;
            pointerKeys[id] = k;
            state[k].Pointers++;
            KeyPressed(k);
            Invalidate();
        }

        void PointerUp(int id, Point p)
        {
            Btn b;
            if (pointerBtns.TryGetValue(id, out b))
            {
                pointerBtns.Remove(id);
                Invalidate();
                if (BtnAt(p) == b) Click(b);
                return;
            }
            KeyDef k;
            if (!pointerKeys.TryGetValue(id, out k)) return;
            pointerKeys.Remove(id);
            KeyState st = state[k];
            st.Pointers = Math.Max(0, st.Pointers - 1);
            st.ReleasedAt = Clock.Now;
            KeyReleased(k);
            Invalidate();
        }

        void ReleaseAll()
        {
            foreach (var id in new List<int>(pointerKeys.Keys)) PointerUp(id, new Point(-10000, -10000));
            pointerBtns.Clear();
            foreach (var k in new List<KeyDef>(latched.Values)) SendKey(k, true);
            latched.Clear();
            fnOn = false;
            hoverKey = null;
            hoverBtn = Btn.None;
        }

        void UpdateHover(Point p)
        {
            Btn b = BtnAt(p);
            SetHover(b == Btn.None ? KeyAt(p) : null, b);
        }

        void SetHover(KeyDef k, Btn b)
        {
            if (k == hoverKey && b == hoverBtn) return;
            hoverKey = k;
            hoverBtn = b;
            Invalidate();
        }

        void Click(Btn b)
        {
            if (b == Btn.Close)
            {
                var h = CloseRequested;
                if (h != null) h();
            }
            else if (b == Btn.Tools)
            {
                Rectangle r = BtnRect(Btn.Tools);
                var pt = new Native.POINT(r.Left, r.Bottom);
                NativeUI.ClientToScreen(Handle, ref pt);
                var h = ToolsRequested;
                if (h == null) return;
                // The menu is modal: show the button as opened until it closes.
                toolsMenuOpen = true;
                Invalidate();
                NativeUI.UpdateWindow(Handle);
                try { h(new Point(pt.X, pt.Y)); }
                finally
                {
                    toolsMenuOpen = false;
                    ForceActiveFrame();
                    Invalidate();
                }
            }
            // Pen (handwriting) is not implemented; Keyboard is already selected.
        }

        void KeyPressed(KeyDef k)
        {
            switch (k.Kind)
            {
                case KeyKind.Modifier:
                    {
                        KeyDef current;
                        if (latched.TryGetValue(k.Group, out current))
                        {
                            latched.Remove(k.Group);
                            // A second tap on a latched Windows key sends it on its own (opens Start).
                            if (k.Group == ModGroup.Win) { SendKey(k, false); SendKey(k, true); }
                        }
                        else latched[k.Group] = k;
                        return;
                    }
                case KeyKind.Caps:
                    SendKey(k, false);
                    SendKey(k, true);
                    capsOn = !capsOn;
                    return;
                case KeyKind.Fn:
                    fnOn = !fnOn;
                    return;
            }
            foreach (ModGroup g in new[] { ModGroup.Ctrl, ModGroup.Alt, ModGroup.Shift, ModGroup.Win })
            {
                KeyDef mod;
                if (latched.TryGetValue(g, out mod)) SendKey(mod, false);
            }
            SendKey(k, false);
            repeatKey = k;
            nextRepeat = Clock.Now + (SystemInformation.KeyboardDelay + 1) * 250;
        }

        void KeyReleased(KeyDef k)
        {
            if (k.Kind == KeyKind.Modifier || k.Kind == KeyKind.Caps || k.Kind == KeyKind.Fn) return;
            SendKey(k, true);
            if (repeatKey == k) repeatKey = null;
            // Latched modifiers and Fn apply to one key only.
            foreach (ModGroup g in new[] { ModGroup.Win, ModGroup.Shift, ModGroup.Alt, ModGroup.Ctrl })
            {
                KeyDef mod;
                if (latched.TryGetValue(g, out mod)) SendKey(mod, true);
            }
            latched.Clear();
            fnOn = false;
        }

        void SendKey(KeyDef k, bool up)
        {
            if (fnOn && k.FnVk != 0) KeySender.Send(k.FnVk, k.FnScan, false, up);
            else KeySender.Send(labels.VkFor(k), k.Scan, k.Extended, up);
        }

        void OnTick(object sender, EventArgs e)
        {
            long now = Clock.Now;
            float dt = lastTick == 0 ? 0 : now - lastTick;
            lastTick = now;
            float glowTarget = hoverBtn == Btn.Close || BtnPressed(Btn.Close) ? 1f : 0f;
            if (closeGlow != glowTarget)
            {
                float step = Math.Max(dt, 1) / CloseGlowFadeMs;
                closeGlow = glowTarget > closeGlow ? Math.Min(glowTarget, closeGlow + step) : Math.Max(glowTarget, closeGlow - step);
                Invalidate();
            }
            if (repeatKey != null && now >= nextRepeat)
            {
                SendKey(repeatKey, false);
                double cps = 2.5 + SystemInformation.KeyboardSpeed * 27.5 / 31.0;
                nextRepeat = now + (long)(1000 / cps);
            }
            if (now >= nextLabelCheck)
            {
                nextLabelCheck = now + 500;
                if (labels.Refresh()) { baseDirty = true; Invalidate(); }
            }
            foreach (var st in state.Values)
                if (now - st.ReleasedAt < PressDecayMs + 30) { Invalidate(); break; }
        }

        // ---------------------------------------------------------------- painting

        void Paint()
        {
            NativeUI.PAINTSTRUCT ps;
            IntPtr hdc = NativeUI.BeginPaint(Handle, out ps);
            try
            {
                Size c = ClientSize;
                if (dirty || surface == null || surface.Width != c.Width || surface.Height != c.Height) Render();
                surface.BlitTo(hdc);
            }
            finally { NativeUI.EndPaint(Handle, ref ps); }
        }

        static Graphics NewGraphics(DibSurface s)
        {
            Graphics g = Graphics.FromImage(s.Bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // ClearType can't render on alpha
            return g;
        }

        /// <summary>
        /// Builds the frame: a copy of the at-rest layer, with only the keys and buttons that are
        /// pressed, fading or hovered drawn again on top.
        /// </summary>
        void Render()
        {
            Size c = ClientSize;
            if (surface == null || surface.Width != Math.Max(1, c.Width) || surface.Height != Math.Max(1, c.Height))
            {
                if (surface != null) surface.Dispose();
                if (baseLayer != null) baseLayer.Dispose();
                surface = new DibSurface(c.Width, c.Height);
                baseLayer = new DibSurface(c.Width, c.Height);
                baseDirty = true;
            }
            bool shift = latched.ContainsKey(ModGroup.Shift);
            if (baseDirty || shift != baseShift || capsOn != baseCaps || fnOn != baseFn)
            {
                baseShift = shift; baseCaps = capsOn; baseFn = fnOn;
                RenderBase(c, shift);
                baseDirty = false;
            }

            surface.CopyFrom(baseLayer);
            using (var g = NewGraphics(surface))
            {
                if (hoverBtn != Btn.None || pointerBtns.Count > 0 || toolsMenuOpen || closeGlow > 0)
                {
                    g.SetClip(new Rectangle(0, 0, c.Width, BtnRect(Btn.Pen).Bottom + Assets.S(4)));
                    g.Clear(Color.Transparent);
                    DrawToolbar(g, c, false);
                    g.ResetClip();
                }
                RectangleF area = KeyArea;
                long now = Clock.Now;
                float half = Assets.S(KeyGap) / 2f;
                foreach (var k in keys)
                {
                    float press = PressAmount(k, now);
                    if (press <= 0 && k != hoverKey) continue;
                    RectangleF[] r = KeyRects(k, area);
                    using (var clip = new Region(RectangleF.Inflate(r[0], half, half)))
                    {
                        if (r.Length > 1) clip.Union(RectangleF.Inflate(r[1], half, half));
                        g.SetClip(clip, CombineMode.Replace);
                    }
                    g.Clear(Color.Transparent);
                    DrawKey(g, k, r, press, k == hoverKey, shift);
                    g.ResetClip();
                }
            }
            dirty = false;
        }

        void RenderBase(Size c, bool shift)
        {
            using (var g = NewGraphics(baseLayer))
            {
                g.Clear(Color.Transparent); // transparent = glass
                DrawToolbar(g, c, true);
                RectangleF area = KeyArea;
                foreach (var k in keys) DrawKey(g, k, KeyRects(k, area), 0, false, shift);
                Bitmap grip = Assets.Get("Keyboard_SizeGrip");
                Assets.DrawCentered(g, grip, new Rectangle(0, 0, grip.Width, grip.Height), GripRect, Assets.Scale);
            }
        }

        bool BtnPressed(Btn b) { return pointerBtns.ContainsValue(b); }

        /// <summary>Draws the toolbar; <paramref name="atRest"/> ignores hover and pressed states.</summary>
        void DrawToolbar(Graphics g, Size c, bool atRest)
        {
            Btn hover = atRest ? Btn.None : hoverBtn;
            Func<Btn, bool> pressed = b => !atRest && BtnPressed(b);
            // Segmented Pen | Keyboard switch. States: 0 normal, 1 hover/selected, 2 pressed.
            int i4 = Assets.S(4);
            Bitmap segL = Assets.Get("Toolbar_SegmentLeft"), segR = Assets.Get("Toolbar_SegmentRight");
            int penState = pressed(Btn.Pen) ? 2 : hover == Btn.Pen ? 1 : 0;
            int kbState = pressed(Btn.Keyboard) || hover == Btn.Keyboard ? 2 : 1;
            Assets.DrawNine(g, segL, Assets.State(segL, penState, 3), BtnRect(Btn.Pen), i4, i4, i4, i4);
            Assets.DrawNine(g, segR, Assets.State(segR, kbState, 3), BtnRect(Btn.Keyboard), i4, i4, i4, i4);
            // Icons come in per-DPI sizes, so they're drawn 1:1.
            Bitmap pen = Assets.Dpi("Toolbar_HandwritingIcon"), kb = Assets.Dpi("Toolbar_KeyboardIcon");
            Assets.DrawCentered(g, pen, Assets.State(pen, hover == Btn.Pen ? 1 : 0, 4), BtnRect(Btn.Pen), 1f);
            Assets.DrawCentered(g, kb, Assets.State(kb, 0, 4), BtnRect(Btn.Keyboard), 1f);

            // "Tools" on its button background (0 idle = nothing, 1 hover, 2 pressed or menu open),
            // with the glass text glow and its drop-down arrow.
            Rectangle tools = BtnRect(Btn.Tools);
            bool toolsDown = pressed(Btn.Tools) || (!atRest && toolsMenuOpen);
            int toolsState = toolsDown ? 2 : hover == Btn.Tools ? 1 : 0;
            if (toolsState > 0)
            {
                Bitmap toolsBg = Assets.Get("Toolbar_MenuButton");
                Rectangle bg = Rectangle.Inflate(tools, -Assets.S(4), -Assets.S(4)); // the touch area stays the full size
                Assets.DrawNine(g, toolsBg, Assets.State(toolsBg, toolsState, 3), bg, 3, 3, 3, 3, 1f, Assets.Scale);
            }
            Font f = FontPx(Assets.S(12));
            var textPos = new PointF(tools.X + Assets.S(10), tools.Y + (tools.Height - f.GetHeight()) / 2);
            using (var glowBrush = new SolidBrush(Color.FromArgb(70, 255, 255, 255)))
                for (int dx = -2; dx <= 2; dx++)
                    for (int dy = -2; dy <= 2; dy++)
                        if (dx != 0 || dy != 0) g.DrawString("Tools", f, glowBrush, textPos.X + dx, textPos.Y + dy);
            using (var textBrush = new SolidBrush(Color.FromArgb(30, 30, 30)))
                g.DrawString("Tools", f, textBrush, textPos);
            Bitmap arrow = Assets.Dpi("Toolbar_ToolsArrow");
            int arrowState = toolsState;
            Assets.DrawCentered(g, arrow, Assets.State(arrow, arrowState, 3),
                new RectangleF(tools.X + Assets.S(56), tools.Y, Assets.S(16), tools.Height), 1f);

            // Close button: 0 normal, 1 hover, 2 pressed.
            Rectangle close = BtnRect(Btn.Close);
            int closeState = pressed(Btn.Close) ? 2 : hover == Btn.Close ? 1 : 0;
            Bitmap closeBg = Assets.Get("Toolbar_CloseButton"), closeX = Assets.Dpi("Toolbar_CloseGlyph");
            int i6 = Assets.S(6);
            if (!atRest && closeGlow > 0)
            {
                // The glow's clear middle (10, 8, 9, 9 px from its edges) sits just inside the button.
                Bitmap glow = Assets.Get("Toolbar_CloseButtonGlow");
                var glowRect = Rectangle.FromLTRB(close.Left - Assets.S(8), close.Top - Assets.S(7), close.Right + Assets.S(7), close.Bottom + Assets.S(8));
                Assets.DrawNine(g, glow, new Rectangle(0, 0, glow.Width, glow.Height), glowRect, 10, 8, 9, 9, closeGlow, Assets.Scale);
            }
            Assets.DrawNine(g, closeBg, Assets.State(closeBg, closeState, 4), close, i6, i6, i6, i6);
            Assets.DrawCentered(g, closeX, Assets.State(closeX, closeState, 4), close, 1f);
        }

        float PressAmount(KeyDef k, long now)
        {
            KeyState st = state[k];
            if (st.Pointers > 0) return 1;
            if (k.Kind == KeyKind.Modifier && latched.ContainsKey(k.Group)) return 1;
            if (k.Kind == KeyKind.Caps && capsOn) return 1;
            if (k.Kind == KeyKind.Fn && fnOn) return 1;
            long dt = now - st.ReleasedAt;
            return dt < PressDecayMs ? 1f - (float)dt / PressDecayMs : 0f;
        }

        void DrawKey(Graphics g, KeyDef k, RectangleF[] r, float press, bool hovered, bool shift)
        {
            bool hover = hovered && press < 1;
            DrawKeyShape(g, k, r, 0, 1f);
            if (hover) DrawKeyShape(g, k, r, 1, 1f);
            if (press > 0) DrawKeyShape(g, k, r, 2, press);
            DrawLabel(g, k, r[0], press, shift);
        }

        void DrawKeyShape(Graphics g, KeyDef k, RectangleF[] r, int stateIndex, float opacity)
        {
            int e = 5; // corner size in the 11x30 textures
            if (!k.IsoEnter)
            {
                Bitmap t = tex[0][stateIndex];
                Assets.DrawNine(g, t, new Rectangle(0, 0, t.Width, t.Height), r[0], e, e, e, e, opacity);
                return;
            }
            // ISO Enter (an L rotated 180 degrees): top-right and bottom pieces form the right column,
            // the top-left piece is the overhang on the upper row.
            RectangleF top = r[0], bottom = r[1];
            Bitmap tl = tex[1][stateIndex], tr = tex[2][stateIndex], bt = tex[3][stateIndex];
            float join = (top.Bottom + bottom.Top) / 2;
            Assets.DrawNine(g, tr, new Rectangle(0, 0, tr.Width, tr.Height),
                RectangleF.FromLTRB(bottom.Left, top.Top, bottom.Right, join + e), e, e, e, 1, opacity);
            Assets.DrawNine(g, bt, new Rectangle(0, 0, bt.Width, bt.Height),
                RectangleF.FromLTRB(bottom.Left, join, bottom.Right, bottom.Bottom), e, 1, e, e, opacity);
            Assets.DrawNine(g, tl, new Rectangle(0, 0, tl.Width, tl.Height),
                RectangleF.FromLTRB(top.Left, top.Top, bottom.Left + e, top.Bottom), e, e, 1, e, opacity);
        }

        Font FontPx(float px)
        {
            px = (float)Math.Round(Math.Max(6f, px) * 2) / 2;
            Font f;
            if (!fonts.TryGetValue(px, out f))
            {
                f = new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel);
                fonts[px] = f;
            }
            return f;
        }

        static Color Lerp(Color a, Color b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        void DrawLabel(Graphics g, KeyDef k, RectangleF r, float press, bool shift)
        {
            float kh = r.Height, fs = FontScale;
            // Labels are white; on a pressed (white) key they turn black.
            Color bright = Lerp(Color.White, Color.Black, press);
            Color dim = Lerp(Color.FromArgb(165, 165, 165), Color.FromArgb(70, 70, 70), press);
            float left = r.X + kh * 0.08f, top = r.Y + kh * 0.12f;
            Font word = FontPx(kh * 0.27f * fs);

            if (fnOn && k.FnText != null)
            {
                DrawAtCapTop(g, k.FnText, word, bright, left, top, false);
                return;
            }
            switch (k.Kind)
            {
                case KeyKind.Space:
                    return;
                case KeyKind.Glyph:
                    DrawGlyph(g, k.Glyph, r, bright);
                    return;
                case KeyKind.Char:
                    break;
                default:
                    if (k.Glyph != KeyGlyph.None) DrawGlyph(g, k.Glyph, r, bright);
                    else DrawAtCapTop(g, k.Text, word, bright, left, top, false);
                    return;
            }

            string[] t = labels.For(k);
            string lower = t[0], upper = t[1];
            if (lower.Length == 0 && upper.Length == 0) return;
            Font big = FontPx(kh * 0.36f * fs);
            bool letter = lower.Length == 1 && char.IsLetter(lower[0]) && upper == lower.ToUpperInvariant();
            if (letter)
            {
                bool caps = shift ^ capsOn;
                DrawAtCapTop(g, caps ? upper : lower, big, bright, left, top, false);
            }
            else if (upper.Length > 0 && upper != lower)
            {
                // Shifted character small at top-left, base character larger to the right below it.
                // The one that would be typed right now is the bright one.
                DrawAtCapTop(g, upper, FontPx(kh * 0.29f * fs), shift ? bright : dim, left, top, false);
                DrawAtCapTop(g, lower, big, shift ? dim : bright, r.Right - kh * 0.09f, r.Y + kh * 0.41f, true);
            }
            else DrawAtCapTop(g, lower.Length > 0 ? lower : upper, big, bright, left, top, false);
        }

        /// <summary>Draws text so the top of its capital letters sits at <paramref name="capTop"/>.</summary>
        static void DrawAtCapTop(Graphics g, string s, Font f, Color c, float x, float capTop, bool rightAligned)
        {
            if (string.IsNullOrEmpty(s)) return;
            FontFamily ff = f.FontFamily;
            float ascent = f.Size * ff.GetCellAscent(f.Style) / ff.GetEmHeight(f.Style);
            float y = capTop - (ascent - f.Size * 0.70f); // Segoe UI capitals are 0.70 em tall
            using (var fmt = new StringFormat(StringFormatFlags.NoClip) { Alignment = rightAligned ? StringAlignment.Far : StringAlignment.Near })
            using (var b = new SolidBrush(c))
                g.DrawString(s, f, b, new PointF(x, y), fmt);
        }

        /// <summary>
        /// The Windows flag on the Win key: four panes of a waving flag. Each pane is a patch of a
        /// curved grid (an S-shaped wave across, leaning left towards the bottom), traced with
        /// enough points that the edges stay smooth curves at any size.
        /// </summary>
        static PointF FlagPoint(float x, float y, float w, float h)
        {
            float wave = 0.10f * x - 0.055f * (float)Math.Sin(2 * Math.PI * x); // right side lower, S-curve
            float lean = 0.10f * (1 - y);                                          // bottom shifted left
            return new PointF((0.9f * x + lean) * w, (0.86f * y + wave + 0.04f) * h);
        }

        static void FillFlag(Graphics g, Brush brush, float x0, float y0, float w, float h)
        {
            const float gap = 0.045f;
            const int n = 12;
            for (int pane = 0; pane < 4; pane++)
            {
                float ax = pane % 2 == 0 ? 0 : 0.5f + gap, bx = pane % 2 == 0 ? 0.5f - gap : 1;
                float ay = pane < 2 ? 0 : 0.5f + gap, by = pane < 2 ? 0.5f - gap : 1;
                var pts = new List<PointF>(4 * n);
                for (int i = 0; i < n; i++) pts.Add(FlagPoint(ax + (bx - ax) * i / n, ay, w, h));
                for (int i = 0; i < n; i++) pts.Add(FlagPoint(bx, ay + (by - ay) * i / n, w, h));
                for (int i = 0; i < n; i++) pts.Add(FlagPoint(bx - (bx - ax) * i / n, by, w, h));
                for (int i = 0; i < n; i++) pts.Add(FlagPoint(ax, by - (by - ay) * i / n, w, h));
                for (int i = 0; i < pts.Count; i++) pts[i] = new PointF(pts[i].X + x0, pts[i].Y + y0);
                g.FillPolygon(brush, pts.ToArray());
            }
        }

        void DrawGlyph(Graphics g, KeyGlyph glyph, RectangleF r, Color c)
        {
            float kh = r.Height, fs = FontScale;
            float left = r.X + kh * 0.08f, top = r.Y + kh * 0.08f;
            Font arrows = FontPx(kh * 0.24f * fs * 1.7f);
            switch (glyph)
            {
                case KeyGlyph.Up: DrawAtCapTop(g, "\u2191", arrows, c, left, top, false); return;
                case KeyGlyph.Down: DrawAtCapTop(g, "\u2193", arrows, c, left, top, false); return;
                case KeyGlyph.Left: DrawAtCapTop(g, "\u2190", arrows, c, left, top, false); return;
                case KeyGlyph.Right: DrawAtCapTop(g, "\u2192", arrows, c, left, top, false); return;
            }
            float x = r.X + kh * 0.11f, y = r.Y + kh * 0.1f;
            float w = Math.Max(1f, kh * 0.028f * fs);
            using (var pen = new Pen(c, w))
            using (var brush = new SolidBrush(c))
            {
                switch (glyph)
                {
                    case KeyGlyph.Enter:
                        {
                            // Long left arrow with a short riser at its right end.
                            float len = kh * 0.45f * fs, yy = y + kh * 0.1f * fs, head = kh * 0.06f * fs;
                            g.DrawLine(pen, x, yy, x + len, yy);
                            g.DrawLine(pen, x + len, yy, x + len, yy - kh * 0.08f * fs);
                            g.DrawLine(pen, x, yy, x + head, yy - head * 0.75f);
                            g.DrawLine(pen, x, yy, x + head, yy + head * 0.75f);
                            break;
                        }
                    case KeyGlyph.Win:
                        {
                            float fw = kh * 0.26f * fs, fh = fw * 0.93f;
                            FillFlag(g, brush, left, r.Y + kh * 0.1f, fw, fh);
                            break;
                        }
                    case KeyGlyph.Menu:
                        {
                            float mw = kh * 0.15f * fs, mh = kh * 0.19f * fs;
                            g.DrawRectangle(pen, x, y, mw, mh);
                            for (int i = 1; i <= 3; i++)
                                g.DrawLine(pen, x + mw * 0.25f, y + mh * i / 4.5f, x + mw * 0.75f, y + mh * i / 4.5f);
                            break;
                        }
                }
            }
        }
    }
}
