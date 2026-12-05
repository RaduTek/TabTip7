using System;
using System.Drawing;

namespace Win7Tablet
{
    internal enum FeedbackStyle { Touch, Pen }

    internal sealed class FeedbackSet
    {
        public SpriteStrip Tap, DoubleTap, Hold, HoldDone;
    }

    /// <summary>
    /// Windows 7 style touch feedback: ripple on tap, double ripple on double-tap,
    /// a ring that draws itself during press-and-hold, and a glow when the hold completes.
    /// </summary>
    internal sealed class TouchFeedback : ITouchSink
    {
        public FeedbackStyle Style = FeedbackStyle.Touch; // which Win7 visual set to draw
        public int HoldStartMs = 250;     // delay before the hold ring appears
        public int HoldCompleteMs = 1000; // time at which the ring closes (right-click point) at speed 1
        public double HoldSpeed = 2.0;    // ring drawing speed multiplier (ini: rightclickspeed)
        public int DecayDelayMs = 3000;   // closed ring stays this long before fading (ini: holddecaydelay, 0 = never)
        public int DecayFadeMs = 1000;    // fade-out duration (ini: holddecayfade)
        public int TapFrameMs = 25;
        public int DoneFrameMs = 30;

        /// <summary>Contacts starting where this returns true get no feedback (e.g. on the keyboard).</summary>
        public Func<Point, bool> Ignore;
        public event Action<Point> Pressed;  // every first-finger touch down
        public event Action<Point, bool> Tapped;   // completed single taps (not holds, drags or multi-finger); bool = pen

        readonly Animator anim;
        readonly FeedbackSet touch, pen;
        readonly int moveTol, doubleTol;
        readonly long doubleTime;

        int contacts;
        int primary = -1;
        Point downPt;
        long downTime;
        bool cancelled, holdDone;
        bool noVisuals, primaryPen;   // pen contacts are tracked for taps only (no rings or ripples)
        long holdDoneTime;
        Animation holdAnim;
        long lastTapTime = long.MinValue / 2;
        Point lastTapPt;

        public TouchFeedback(Animator anim, FeedbackSet touch, FeedbackSet pen)
        {
            this.anim = anim;
            this.touch = touch;
            this.pen = pen;
            float scale;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            moveTol = (int)(10 * scale);
            doubleTol = (int)(20 * scale);
            doubleTime = Native.GetDoubleClickTime();
        }

        FeedbackSet Set { get { return Style == FeedbackStyle.Pen ? pen : touch; } }

        public void ContactDown(int id, Point pt, bool pen)
        {
            contacts++;
            Log.Write("down " + id + " " + pt + " (contacts " + contacts + ")");
            if (contacts == 1)
            {
                primary = id;
                downPt = pt;
                downTime = Clock.Now;
                cancelled = Ignore != null && Ignore(pt);
                holdDone = false;
                primaryPen = pen;
                noVisuals = pen;
                var h = Pressed;
                if (h != null) h(pt);
            }
            else
            {
                // Multi-finger input: no tap/hold feedback, as in Windows 7.
                cancelled = true;
                StopHold();
            }
        }

        public void ContactMove(int id, Point pt, bool pen)
        {
            if (id != primary || cancelled || holdDone) return;
            if (Dist(pt, downPt) > moveTol)
            {
                cancelled = true;
                StopHold();
            }
        }

        public void ContactUp(int id, Point pt, bool pen)
        {
            if (contacts > 0) contacts--;
            Log.Write("up " + id + " " + pt);
            if (id != primary) return;
            primary = -1;
            bool wasCancelled = cancelled, wasHold = holdDone;
            StopHold();
            if (wasHold)
            {
                if (!noVisuals) anim.Play(Set.HoldDone, downPt, DoneFrameMs);
                return;
            }
            if (wasCancelled) return;

            long now = Clock.Now;
            bool dbl = now - lastTapTime <= doubleTime && Dist(downPt, lastTapPt) <= doubleTol;
            if (!noVisuals) anim.Play(dbl ? Set.DoubleTap : Set.Tap, downPt, TapFrameMs);
            lastTapTime = dbl ? long.MinValue / 2 : now;
            lastTapPt = downPt;
            var tapped = Tapped;
            if (tapped != null) tapped(downPt, primaryPen);
        }

        /// <summary>Called on every animation tick to advance the press-and-hold ring.</summary>
        public void Tick()
        {
            if (primary < 0 || cancelled) return;
            long now = Clock.Now;
            if (holdDone)
            {
                UpdateDecay(now);
                return;
            }
            long t = now - downTime;
            if (t < HoldStartMs) return;
            SpriteStrip s = Set.Hold;
            double ringMs = (HoldCompleteMs - HoldStartMs) / HoldSpeed;
            double p = (t - HoldStartMs) / Math.Max(1.0, ringMs);
            if (!noVisuals)
            {
                if (holdAnim == null) holdAnim = anim.Hold(s, downPt);
                anim.SetFrame(holdAnim, (int)(Math.Min(1.0, p) * (s.Count - 1)));
            }
            if (p >= 1)
            {
                holdDone = true; // last frame (closed ring) stays up until release or decay
                holdDoneTime = now;
            }
        }

        /// <summary>
        /// Press-and-hold decay: if the finger stays down long after the ring closed, the ring
        /// fades out and the gesture is abandoned (releasing afterwards shows nothing).
        /// </summary>
        void UpdateDecay(long now)
        {
            if (DecayDelayMs <= 0 || holdAnim == null) return;
            long sinceFade = now - holdDoneTime - DecayDelayMs;
            if (sinceFade < 0) return;
            double f = DecayFadeMs <= 0 ? 1.0 : (double)sinceFade / DecayFadeMs;
            if (f >= 1)
            {
                StopHold();
                holdDone = false;
                cancelled = true;
                Log.Write("press-and-hold decayed");
                return;
            }
            anim.SetAlpha(holdAnim, (byte)Math.Round(255 * (1 - f)));
        }

        void StopHold()
        {
            anim.Stop(holdAnim);
            holdAnim = null;
        }

        static double Dist(Point a, Point b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }
}
