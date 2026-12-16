using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace TabTip7
{
    /// <summary>
    /// The Windows 7 images (embedded into the exe by build.cmd from the assets folder)
    /// and helpers for DPI selection and 9-slice drawing.
    /// </summary>
    internal static class Assets
    {
        public static float Scale = 1f;   // screen DPI / 96
        public static int DpiIndex;       // 0..3 for resources that come in 96/120/144/192 DPI sizes

        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>();
        static Icon appIcon;

        public static void Init()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f;
            DpiIndex = Scale >= 1.75f ? 3 : Scale >= 1.375f ? 2 : Scale >= 1.125f ? 1 : 0;
        }

        static Stream Open(string resourceName)
        {
            Stream s = typeof(Assets).Assembly.GetManifestResourceStream(resourceName);
            if (s == null) throw new FileNotFoundException("Embedded resource missing (rebuild with build.cmd): " + resourceName);
            return s;
        }

        /// <summary>TabTip.exe's icon.</summary>
        public static Icon AppIcon
        {
            get
            {
                if (appIcon == null)
                    using (Stream s = Open("app.ico")) appIcon = new Icon(s);
                return appIcon;
            }
        }

        public static Icon AppIconSized(int size)
        {
            using (Stream s = Open("app.ico")) return new Icon(s, size, size);
        }

        public static Bitmap Get(string name)
        {
            Bitmap b;
            if (cache.TryGetValue(name, out b)) return b;
            using (Stream s = Open(name + ".png"))
            using (var src = new Bitmap(s))
            {
                b = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(b))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
                }
            }
            cache[name] = b;
            return b;
        }

        /// <summary>
        /// GDI region covering the pixels of a mask image that are mostly opaque (where glass blur goes).
        /// The caller owns the region and must DeleteObject it (DWM keeps its own copy).
        /// </summary>
        public static IntPtr MaskRegion(string name)
        {
            Bitmap m = Get(name);
            IntPtr region = NativeUI.CreateRectRgn(0, 0, 0, 0);
            BitmapData d = m.LockBits(new Rectangle(0, 0, m.Width, m.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[d.Stride];
                for (int y = 0; y < m.Height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), row, 0, d.Stride);
                    int x = 0;
                    while (x < m.Width)
                    {
                        if (row[x * 4 + 3] < 128) { x++; continue; }
                        int start = x;
                        while (x < m.Width && row[x * 4 + 3] >= 128) x++;
                        IntPtr run = NativeUI.CreateRectRgn(start, y, x, y + 1);
                        NativeUI.CombineRgn(region, region, run, NativeUI.RGN_OR);
                        Native.DeleteObject(run);
                    }
                }
            }
            finally { m.UnlockBits(d); }
            return region;
        }

        static readonly string[] DpiSuffixes = { "_96", "_120", "_144", "_192" };

        /// <summary>Name of the per-DPI image <paramref name="baseName"/>_96/_120/_144/_192 for a DPI index (default: the screen's).</summary>
        public static string DpiName(string baseName, int index = -1)
        {
            if (index < 0) index = DpiIndex;
            return baseName + DpiSuffixes[Math.Max(0, Math.Min(3, index))];
        }

        /// <summary>The per-DPI image <paramref name="baseName"/> at the screen's DPI.</summary>
        public static Bitmap Dpi(string baseName) { return Get(DpiName(baseName)); }

        public static int S(float v) { return (int)Math.Round(v * Scale); }

        /// <summary>Source rectangle of state <paramref name="index"/> in a vertical strip of <paramref name="count"/> states.</summary>
        public static Rectangle State(Bitmap b, int index, int count)
        {
            int h = b.Height / count;
            return new Rectangle(0, h * index, b.Width, h);
        }

        static readonly ImageAttributes tileAttrs = MakeAttrs(1f);

        static ImageAttributes MakeAttrs(float opacity)
        {
            var a = new ImageAttributes();
            a.SetWrapMode(WrapMode.TileFlipXY); // no edge bleeding when stretching slices
            if (opacity < 1f)
            {
                var cm = new ColorMatrix { Matrix33 = opacity };
                a.SetColorMatrix(cm);
            }
            return a;
        }

        /// <summary>
        /// Draws an image (or part of one) with 9-slice scaling. The borders are <paramref name="left"/>..
        /// <paramref name="bottom"/> pixels in the image and that times <paramref name="borderScale"/> on screen.
        /// </summary>
        public static void DrawNine(Graphics g, Bitmap img, Rectangle src, RectangleF dst,
            int left, int top, int right, int bottom, float opacity = 1f, float borderScale = 1f)
        {
            if (opacity <= 0f || dst.Width <= 0 || dst.Height <= 0) return;
            ImageAttributes attrs = opacity >= 1f ? tileAttrs : MakeAttrs(opacity);
            try
            {
                float dl = Math.Min(left * borderScale, dst.Width / 2), dr = Math.Min(right * borderScale, dst.Width / 2);
                float dt = Math.Min(top * borderScale, dst.Height / 2), db = Math.Min(bottom * borderScale, dst.Height / 2);
                float[] dx = { dst.Left, dst.Left + dl, dst.Right - dr, dst.Right };
                float[] dy = { dst.Top, dst.Top + dt, dst.Bottom - db, dst.Bottom };
                int[] sx = { src.Left, src.Left + left, src.Right - right, src.Right };
                int[] sy = { src.Top, src.Top + top, src.Bottom - bottom, src.Bottom };
                for (int r = 0; r < 3; r++)
                    for (int c = 0; c < 3; c++)
                    {
                        float w = dx[c + 1] - dx[c], h = dy[r + 1] - dy[r];
                        int sw = sx[c + 1] - sx[c], sh = sy[r + 1] - sy[r];
                        if (w <= 0 || h <= 0 || sw <= 0 || sh <= 0) continue;
                        var d = new RectangleF(dx[c], dy[r], w, h);
                        g.DrawImage(img, new[] { d.Location, new PointF(d.Right, d.Top), new PointF(d.Left, d.Bottom) },
                            new RectangleF(sx[c], sy[r], sw, sh), GraphicsUnit.Pixel, attrs);
                    }
            }
            finally
            {
                if (!ReferenceEquals(attrs, tileAttrs)) attrs.Dispose();
            }
        }

        /// <summary>Draws one state of a strip centered in a box, scaled by <paramref name="scale"/>.</summary>
        public static void DrawCentered(Graphics g, Bitmap img, Rectangle src, RectangleF box, float scale)
        {
            float w = src.Width * scale, h = src.Height * scale;
            // Whole-pixel position so unscaled (per-DPI) images stay crisp.
            var d = new RectangleF((float)Math.Round(box.X + (box.Width - w) / 2), (float)Math.Round(box.Y + (box.Height - h) / 2), w, h);
            g.DrawImage(img, new[] { d.Location, new PointF(d.Right, d.Top), new PointF(d.Left, d.Bottom) },
                src, GraphicsUnit.Pixel, tileAttrs);
        }
    }
}
