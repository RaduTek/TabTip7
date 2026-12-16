using System;
using System.Drawing;

namespace TabTip7
{
    internal sealed class FeedbackSet
    {
        public SpriteStrip Tap, DoubleTap, Hold, HoldDone;
        public SpriteStrip BarrelHover;   // pen only: ring under the hovering pen while its barrel button is held
    }

    /// <summary>
    /// Windows 7 style touch feedback: ripple on tap, double ripple on double-tap,
    /// a ring that draws itself during press-and-hold, and a glow when the hold completes.
    /// Each gesture uses the touch or the pen look depending on what started it.
    /// </summary>
    internal sealed class TouchFeedback : ITouchSink
    {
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
        bool primaryPen;              // the gesture was started by the pen
        long holdDoneTime;
        Animation holdAnim;
        long lastTapTime = long.MinValue / 2;
        Animation barrelAnim;
        long lastPenReport;
        const int PenGoneMs = 250;     // hide the barrel ring if the pen stops reporting (left the screen)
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

        FeedbackSet Set { get { return primaryPen ? pen : touch; } }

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
                anim.Play(Set.HoldDone, downPt, DoneFrameMs);
                return;
            }
            if (wasCancelled) return;

            long now = Clock.Now;
            bool dbl = now - lastTapTime <= doubleTime && Dist(downPt, lastTapPt) <= doubleTol;
            anim.Play(dbl ? Set.DoubleTap : Set.Tap, downPt, TapFrameMs);
            lastTapTime = dbl ? long.MinValue / 2 : now;
            lastTapPt = downPt;
            var tapped = Tapped;
            if (tapped != null) tapped(downPt, primaryPen);
        }

        /// <summary>Shows the barrel ring under a hovering pen while its button is held, following the pen.</summary>
        public void PenHover(Point pt, bool hovering, bool barrel)
        {
            lastPenReport = Clock.Now;
            if (!hovering || !barrel || pen.BarrelHover == null) { StopBarrel(); return; }
            if (barrelAnim == null) barrelAnim = anim.Hold(pen.BarrelHover, pt);
            else anim.MoveTo(barrelAnim, pt);
        }

        void StopBarrel()
        {
            anim.Stop(barrelAnim);
            barrelAnim = null;
        }

        /// <summary>Called on every animation tick to advance the press-and-hold ring.</summary>
        public void Tick()
        {
            if (barrelAnim != null && Clock.Now - lastPenReport > PenGoneMs) StopBarrel();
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
            if (holdAnim == null) holdAnim = anim.Hold(s, downPt);
            anim.SetFrame(holdAnim, (int)(Math.Min(1.0, p) * (s.Count - 1)));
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
