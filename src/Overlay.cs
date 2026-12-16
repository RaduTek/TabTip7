using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace TabTip7
{
    internal static class Clock
    {
        static readonly Stopwatch sw = Stopwatch.StartNew();
        public static long Now { get { return sw.ElapsedMilliseconds; } }
    }

    /// <summary>A horizontal strip of square animation frames, pre-converted to GDI bitmaps.</summary>
    internal sealed class SpriteStrip : IDisposable
    {
        public readonly int FrameWidth, FrameHeight, Count;
        readonly IntPtr[] frames;

        public SpriteStrip(Bitmap src)
        {
            {
                FrameHeight = src.Height;
                FrameWidth = src.Height;
                Count = Math.Max(1, src.Width / src.Height);
                frames = new IntPtr[Count];
                for (int i = 0; i < Count; i++)
                {
                    using (var f = new Bitmap(FrameWidth, FrameHeight, PixelFormat.Format32bppArgb))
                    {
                        using (var g = Graphics.FromImage(f))
                        {
                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.DrawImage(src, new Rectangle(0, 0, FrameWidth, FrameHeight),
                                new Rectangle(i * FrameWidth, 0, FrameWidth, FrameHeight), GraphicsUnit.Pixel);
                        }
                        frames[i] = f.GetHbitmap(Color.FromArgb(0)); // premultiplied 32bpp DIB
                    }
                }
            }
        }

        public IntPtr this[int i] { get { return frames[i]; } }

        public void Dispose()
        {
            foreach (var h in frames) if (h != IntPtr.Zero) Native.DeleteObject(h);
        }
    }

    /// <summary>Click-through, non-activating, topmost per-pixel-alpha window.</summary>
    internal sealed class OverlayWindow : NativeWindow, IDisposable
    {
        public OverlayWindow()
        {
            CreateHandle(new CreateParams
            {
                Style = Native.WS_POPUP,
                ExStyle = Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOPMOST
                        | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE,
                Width = 1,
                Height = 1
            });
        }

        public void Draw(IntPtr hbmp, int x, int y, int w, int h, byte alpha)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            IntPtr mem = Native.CreateCompatibleDC(screen);
            IntPtr old = Native.SelectObject(mem, hbmp);
            try
            {
                var dst = new Native.POINT(x, y);
                var size = new Native.SIZE(w, h);
                var src = new Native.POINT(0, 0);
                var bf = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 };
                Native.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref bf, Native.ULW_ALPHA);
            }
            finally
            {
                Native.SelectObject(mem, old);
                Native.DeleteDC(mem);
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        public void Show()
        {
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        public void Hide() { Native.ShowWindow(Handle, Native.SW_HIDE); }

        public void Dispose() { DestroyHandle(); }
    }

    internal sealed class Animation
    {
        public SpriteStrip Strip;
        public OverlayWindow Window;
        public Point Center;
        public long Start;
        public int FrameMs;
        public bool Manual;     // frames driven by caller, not by time
        public int Frame = -1;
        public byte Alpha = 255;  // whole-window opacity, used for fade-outs
        public bool Done;
    }

    /// <summary>Plays sprite-strip animations in pooled overlay windows.</summary>
    internal sealed class Animator : IDisposable
    {
        readonly List<Animation> active = new List<Animation>();
        readonly Stack<OverlayWindow> pool = new Stack<OverlayWindow>();
        readonly List<OverlayWindow> all = new List<OverlayWindow>();
        readonly Timer timer;
        public event Action Tick;

        public Animator()
        {
            for (int i = 0; i < 4; i++) pool.Push(NewWindow());
            timer = new Timer { Interval = 15 };
            timer.Tick += OnTick;
            timer.Start();
        }

        OverlayWindow NewWindow()
        {
            var w = new OverlayWindow();
            all.Add(w);
            return w;
        }

        public Animation Play(SpriteStrip strip, Point center, int frameMs)
        {
            var a = Create(strip, center);
            a.FrameMs = Math.Max(1, frameMs);
            SetFrame(a, 0);
            return a;
        }

        public Animation Hold(SpriteStrip strip, Point center)
        {
            var a = Create(strip, center);
            a.Manual = true;
            SetFrame(a, 0);
            return a;
        }

        Animation Create(SpriteStrip strip, Point center)
        {
            var a = new Animation
            {
                Strip = strip,
                Window = pool.Count > 0 ? pool.Pop() : NewWindow(),
                Center = center,
                Start = Clock.Now
            };
            active.Add(a);
            return a;
        }

        public void SetFrame(Animation a, int frame)
        {
            if (a == null || a.Done) return;
            frame = Math.Max(0, Math.Min(a.Strip.Count - 1, frame));
            if (frame == a.Frame) return;
            bool first = a.Frame < 0;
            a.Frame = frame;
            Redraw(a);
            if (first) a.Window.Show();
        }

        public void MoveTo(Animation a, Point center)
        {
            if (a == null || a.Done || a.Center == center) return;
            a.Center = center;
            if (a.Frame >= 0) Redraw(a);
        }

        public void SetAlpha(Animation a, byte alpha)
        {
            if (a == null || a.Done || a.Alpha == alpha) return;
            a.Alpha = alpha;
            if (a.Frame >= 0) Redraw(a);
        }

        static void Redraw(Animation a)
        {
            int w = a.Strip.FrameWidth, h = a.Strip.FrameHeight;
            a.Window.Draw(a.Strip[a.Frame], a.Center.X - w / 2, a.Center.Y - h / 2, w, h, a.Alpha);
        }

        public void Stop(Animation a)
        {
            if (a == null || a.Done) return;
            a.Done = true;
            a.Window.Hide();
            active.Remove(a);
            pool.Push(a.Window);
        }

        void OnTick(object sender, EventArgs e)
        {
            long now = Clock.Now;
            foreach (var a in active.ToArray())
            {
                if (a.Manual) continue;
                int f = (int)((now - a.Start) / a.FrameMs);
                if (f >= a.Strip.Count) Stop(a);
                else SetFrame(a, f);
            }
            var t = Tick;
            if (t != null) t();
        }

        public void Dispose()
        {
            timer.Dispose();
            foreach (var w in all) w.Dispose();
        }
    }
}
