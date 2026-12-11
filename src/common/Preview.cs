// Preview of the glass, shared by the TWAIN data source dialog and the app: the cached preview image
// (%LOCALAPPDATA%\hpscan\preview.png) and the rubber-band area-selection control.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HpCommon
{
    /// <summary>The cached preview image of the glass and the scan that produces it.</summary>
    public static class PreviewCache
    {
        // Previews are downscaled to about this many pixels wide.
        private const int PreviewWidth = 440;

        /// <summary>Folder holding the cache.</summary>
        public static string Dir
        {
            get { return Env.DataDir; }
        }

        /// <summary>Full path of the cached preview PNG.</summary>
        public static string PreviewPath
        {
            get { return Path.Combine(Dir, "preview.png"); }
        }

        /// <summary>The preview scan: whole glass, 300 dpi colour (a setting verified on the scanner), never the user's dpi.</summary>
        public static ScanSpec Spec()
        {
            return new ScanSpec { XDpi = 300, YDpi = 300, Bits = 16, X = 0, Y = 0, W = AreaPane.GW, H = AreaPane.GH };
        }

        /// <summary>Reads the cached preview (copied into memory so the file stays free). Returns null if there is none.</summary>
        /// <param name="when">The file's last write time, or DateTime.MinValue if there is no preview.</param>
        public static Bitmap LoadPreview(out DateTime when)
        {
            when = DateTime.MinValue;
            try
            {
                string path = PreviewPath;
                if (!File.Exists(path))
                {
                    return null;
                }

                when = File.GetLastWriteTime(path);

                // Bitmap keeps its stream open; the second Bitmap copy detaches the pixels from the file bytes.
                using (var ms = new MemoryStream(File.ReadAllBytes(path)))
                using (var image = new Bitmap(ms))
                {
                    return new Bitmap(image);
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Describes how old the preview is, e.g. "Preview from 2026-01-02 10:00 (5 min ago)".</summary>
        public static string Age(DateTime when)
        {
            if (when == DateTime.MinValue)
            {
                return "No preview yet";
            }

            var age = DateTime.Now - when;
            string text;
            if (age.TotalSeconds < 60)
            {
                text = "just now";
            }
            else if (age.TotalMinutes < 60)
            {
                text = (int)age.TotalMinutes + " min ago";
            }
            else if (age.TotalHours < 48)
            {
                text = (int)age.TotalHours + " h ago";
            }
            else
            {
                text = (int)age.TotalDays + " days ago";
            }

            return "Preview from " + when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " (" + text + ")";
        }

        /// <summary>
        /// Box-filter downscale of the scanned TIFF (gamma-corrected like the delivered image) to about 440 px wide;
        /// the caller saves it with <see cref="SavePreview"/>.
        /// </summary>
        public static Bitmap MakePreview(string tif)
        {
            using (var image = Img.Open(tif))
            {
                // Integer shrink factor, rounded up so the result is never wider than PreviewWidth.
                int factor = Math.Max(1, (image.W + PreviewWidth - 1) / PreviewWidth);
                int outWidth = image.W / factor;
                int outHeight = image.H / factor;
                if (outWidth < 1 || outHeight < 1)
                {
                    throw new Exception("Preview image is empty");
                }

                var bitmap = new Bitmap(outWidth, outHeight, PixelFormat.Format24bppRgb);
                var data = bitmap.LockBits(new Rectangle(0, 0, outWidth, outHeight), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int sourceRowBytes = image.W * image.Spp;
                    var rows = new byte[factor * sourceRowBytes];
                    var line = new byte[Math.Abs(data.Stride)];
                    var sums = new int[outWidth * 3];
                    for (int oy = 0; oy < outHeight; oy++)
                    {
                        image.ReadRows(oy * factor, factor, rows, 0, sourceRowBytes, 8);
                        Array.Clear(sums, 0, sums.Length);
                        for (int y = 0; y < factor; y++)
                        {
                            for (int ox = 0; ox < outWidth; ox++)
                            {
                                for (int x = 0; x < factor; x++)
                                {
                                    int si = y * sourceRowBytes + (ox * factor + x) * image.Spp;
                                    if (image.Spp >= 3)
                                    {
                                        sums[ox * 3] += rows[si];
                                        sums[ox * 3 + 1] += rows[si + 1];
                                        sums[ox * 3 + 2] += rows[si + 2];
                                    }
                                    else
                                    {
                                        // Gray: replicate into all three channels.
                                        sums[ox * 3] += rows[si];
                                        sums[ox * 3 + 1] += rows[si];
                                        sums[ox * 3 + 2] += rows[si];
                                    }
                                }
                            }
                        }

                        int count = factor * factor;

                        // Bitmap rows are BGR: swap the R and B sums.
                        for (int ox = 0; ox < outWidth; ox++)
                        {
                            line[ox * 3] = (byte)(sums[ox * 3 + 2] / count);
                            line[ox * 3 + 1] = (byte)(sums[ox * 3 + 1] / count);
                            line[ox * 3 + 2] = (byte)(sums[ox * 3] / count);
                        }

                        Marshal.Copy(line, 0, new IntPtr(data.Scan0.ToInt64() + (long)oy * data.Stride), outWidth * 3);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }

                return bitmap;
            }
        }

        /// <summary>Saves the preview as the cache PNG (written to a temp file first, so a reader never sees half a file). Failures are logged.</summary>
        public static void SavePreview(Bitmap b)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string temp = PreviewPath + ".tmp";
                b.Save(temp, ImageFormat.Png);
                if (File.Exists(PreviewPath))
                {
                    File.Delete(PreviewPath);
                }

                File.Move(temp, PreviewPath);
            }
            catch (Exception x)
            {
                Env.Log("preview save: " + x.Message);
            }
        }
    }

    /// <summary>The glass (215.9 x 297.2 mm) with an optional preview; the user selects the scan area on it.</summary>
    public sealed class AreaPane : Control
    {
        /// <summary>Glass width in mm.</summary>
        public const double GW = 215.9;

        /// <summary>Glass height in mm.</summary>
        public const double GH = 297.2;

        /// <summary>Smallest selectable width or height in mm.</summary>
        public const double Min = 2;

        // Hit-test result flags: which edges of the selection the pointer is on.
        private const int HitLeft = 1;
        private const int HitRight = 2;
        private const int HitTop = 4;
        private const int HitBottom = 8;
        private const int HitInside = 16;
        private const int HitHorizontalEdges = HitLeft | HitRight;
        private const int HitVerticalEdges = HitTop | HitBottom;

        // Drag modes.
        private const int DragNone = 0;
        private const int DragNewBand = 1;
        private const int DragMove = 2;
        private const int DragResize = 3;

        // Pixel distance within which the pointer counts as on an edge.
        private const int Near = 6;

        // Half the size of a resize handle square, in pixels.
        private const int HandleHalf = 3;

        /// <summary>Selection left edge in mm.</summary>
        public double L;

        /// <summary>Selection top edge in mm.</summary>
        public double T;

        /// <summary>Selection width in mm.</summary>
        public double W = GW;

        /// <summary>Selection height in mm.</summary>
        public double H = GH;

        /// <summary>Preview image drawn under the selection; null shows a hint instead.</summary>
        public Image Preview;

        /// <summary>Raised when the user changes the selection (not by <see cref="SetRect"/>).</summary>
        public event EventHandler Changed;

        // Drag state: mode, the hit flags at press time, the anchor point, the selection and pointer at press time (mm).
        private int _drag;
        private int _flags;
        private double _anchorX;
        private double _anchorY;
        private double _startLeft;
        private double _startTop;
        private double _startWidth;
        private double _startHeight;
        private double _startMouseX;
        private double _startMouseY;

        /// <summary>Creates the control (double-buffered, redraws on resize).</summary>
        public AreaPane()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = false;
            BackColor = Color.FromArgb(225, 225, 225);
        }

        // Pixels per mm; the 1 px border on each side is excluded.
        private double ScaleX
        {
            get { return (Width - 2) / GW; }
        }

        private double ScaleY
        {
            get { return (Height - 2) / GH; }
        }

        private double MmX(int px)
        {
            return (px - 1) / ScaleX;
        }

        private double MmY(int py)
        {
            return (py - 1) / ScaleY;
        }

        /// <summary>Converts a horizontal position in mm to a control pixel.</summary>
        public int PxX(double mm)
        {
            return 1 + (int)Math.Round(mm * ScaleX);
        }

        /// <summary>Converts a vertical position in mm to a control pixel.</summary>
        public int PxY(double mm)
        {
            return 1 + (int)Math.Round(mm * ScaleY);
        }

        private static double Round1(double v)
        {
            return Math.Round(v, 1);
        }

        private static double Clamp(double v, double lo, double hi)
        {
            return v < lo ? lo : v > hi ? hi : v;
        }

        /// <summary>Sets the selection (clamped to the glass, rounded to 0.1 mm); no Changed event.</summary>
        public void SetRect(double l, double t, double w, double h)
        {
            w = Clamp(w, Min, GW);
            h = Clamp(h, Min, GH);
            l = Clamp(l, 0, GW - w);
            t = Clamp(t, 0, GH - h);
            L = Round1(l);
            T = Round1(t);
            W = Round1(w);
            H = Round1(h);

            // Rounding each value separately can push the far edge past the glass by 0.1 mm.
            if (L + W > GW)
            {
                W = Round1(GW - L);
            }

            if (T + H > GH)
            {
                H = Round1(GH - T);
            }

            Invalidate();
        }

        private void Fire()
        {
            if (Changed != null)
            {
                Changed(this, EventArgs.Empty);
            }
        }

        private Rectangle SelectionPixels()
        {
            int x1 = PxX(L);
            int y1 = PxY(T);
            int x2 = PxX(L + W);
            int y2 = PxY(T + H);
            return Rectangle.FromLTRB(x1, y1, x2, y2);
        }

        /// <summary>Returns the Hit* flags for a pointer position (0 = outside, HitInside = body of the selection).</summary>
        private int Hit(int px, int py)
        {
            var r = SelectionPixels();
            int flags = 0;
            bool inX = px >= r.Left - Near && px <= r.Right + Near;
            bool inY = py >= r.Top - Near && py <= r.Bottom + Near;
            if (inY)
            {
                if (Math.Abs(px - r.Left) <= Near)
                {
                    flags |= HitLeft;
                }
                else if (Math.Abs(px - r.Right) <= Near)
                {
                    flags |= HitRight;
                }
            }

            if (inX)
            {
                if (Math.Abs(py - r.Top) <= Near)
                {
                    flags |= HitTop;
                }
                else if (Math.Abs(py - r.Bottom) <= Near)
                {
                    flags |= HitBottom;
                }
            }

            if (flags == 0 && r.Contains(px, py))
            {
                flags = HitInside;
            }

            return flags;
        }

        private static Cursor CursorFor(int flags)
        {
            // Left+right or top+bottom at once (a very thin selection) has no sensible resize direction.
            if (flags == (HitLeft | HitRight) || flags == (HitTop | HitBottom) || flags == 0)
            {
                return flags == 0 ? Cursors.Cross : Cursors.Default;
            }

            // Corners.
            if (flags == (HitLeft | HitTop) || flags == (HitRight | HitBottom))
            {
                return Cursors.SizeNWSE;
            }

            if (flags == (HitRight | HitTop) || flags == (HitLeft | HitBottom))
            {
                return Cursors.SizeNESW;
            }

            if ((flags & HitHorizontalEdges) != 0 && (flags & HitVerticalEdges) == 0)
            {
                return Cursors.SizeWE;
            }

            if ((flags & HitVerticalEdges) != 0 && (flags & HitHorizontalEdges) == 0)
            {
                return Cursors.SizeNS;
            }

            return Cursors.SizeAll;
        }

        // Mouse handling is public so the dialog's self-test can drive it.

        /// <summary>Starts a drag: resize an edge, move the selection, or draw a new band.</summary>
        public void Press(int x, int y)
        {
            _flags = Hit(x, y);

            // Whole glass selected: a drag starts a new band.
            if (W >= GW - 0.1 && H >= GH - 0.1)
            {
                _flags = 0;
            }

            _startMouseX = MmX(x);
            _startMouseY = MmY(y);
            _startLeft = L;
            _startTop = T;
            _startWidth = W;
            _startHeight = H;
            if (_flags == HitInside)
            {
                _drag = DragMove;
            }
            else if (_flags != 0)
            {
                _drag = DragResize;
            }
            else
            {
                _drag = DragNewBand;
                _anchorX = Clamp(_startMouseX, 0, GW);
                _anchorY = Clamp(_startMouseY, 0, GH);
            }

            Capture = true;
        }

        /// <summary>Continues a drag (or just updates the cursor when none is active).</summary>
        public void MoveTo(int x, int y)
        {
            if (_drag == DragNone)
            {
                Cursor = CursorFor(Hit(x, y));
                return;
            }

            double mx = Clamp(MmX(x), 0, GW);
            double my = Clamp(MmY(y), 0, GH);
            if (_drag == DragNewBand)
            {
                SetRect(Math.Min(_anchorX, mx), Math.Min(_anchorY, my), Math.Max(Min, Math.Abs(mx - _anchorX)), Math.Max(Min, Math.Abs(my - _anchorY)));
            }
            else if (_drag == DragMove)
            {
                SetRect(_startLeft + (MmX(x) - _startMouseX), _startTop + (MmY(y) - _startMouseY), _startWidth, _startHeight);
            }
            else
            {
                double l = _startLeft;
                double t = _startTop;
                double r = _startLeft + _startWidth;
                double b = _startTop + _startHeight;

                // Each dragged edge follows the pointer but keeps at least Min mm from the opposite edge.
                if ((_flags & HitLeft) != 0)
                {
                    l = Math.Min(mx, r - Min);
                }

                if ((_flags & HitRight) != 0)
                {
                    r = Math.Max(mx, l + Min);
                }

                if ((_flags & HitTop) != 0)
                {
                    t = Math.Min(my, b - Min);
                }

                if ((_flags & HitBottom) != 0)
                {
                    b = Math.Max(my, t + Min);
                }

                SetRect(l, t, r - l, b - t);
            }

            Fire();
        }

        /// <summary>Ends a drag.</summary>
        public void Release(int x, int y)
        {
            if (_drag == DragNewBand && W <= Min + 0.05 && H <= Min + 0.05)
            {
                // A plain click keeps the selection.
                SetRect(_startLeft, _startTop, _startWidth, _startHeight);
                Fire();
            }

            _drag = DragNone;
            Capture = false;
            Cursor = CursorFor(Hit(x, y));
        }

        /// <summary>Starts a drag on the area.</summary>
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Press(e.X, e.Y);
            }

            base.OnMouseDown(e);
        }

        /// <summary>Moves or resizes the area while dragging.</summary>
        protected override void OnMouseMove(MouseEventArgs e)
        {
            MoveTo(e.X, e.Y);
            base.OnMouseMove(e);
        }

        /// <summary>Ends a drag.</summary>
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Release(e.X, e.Y);
            }

            base.OnMouseUp(e);
        }

        /// <summary>Paints the image, the area and its handles.</summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var inner = new Rectangle(1, 1, Width - 2, Height - 2);
            g.Clear(Color.White);
            if (Preview != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(Preview, inner);
            }
            else
            {
                using (var brush = new SolidBrush(Color.FromArgb(238, 238, 238)))
                {
                    g.FillRectangle(brush, inner);
                }

                using (var font = new Font("Segoe UI", 9f))
                {
                    var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString("No preview yet\nDrag to select an area", font, Brushes.Gray, inner, format);
                }
            }

            var selection = SelectionPixels();

            // Dim everything outside the selection.
            using (var dim = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
            {
                var oldClip = g.Clip;
                g.SetClip(selection, CombineMode.Exclude);
                g.FillRectangle(dim, inner);
                g.Clip = oldClip;
            }

            using (var pen = new Pen(Color.FromArgb(230, 30, 30), 2f))
            {
                g.DrawRectangle(pen, selection.X, selection.Y, selection.Width, selection.Height);
            }

            // Eight resize handles: corners and edge midpoints (the centre of the 3 x 3 grid is skipped).
            int[] xs = { selection.Left, (selection.Left + selection.Right) / 2, selection.Right };
            int[] ys = { selection.Top, (selection.Top + selection.Bottom) / 2, selection.Bottom };
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    if (i == 1 && j == 1)
                    {
                        continue;
                    }

                    g.FillRectangle(Brushes.White, xs[i] - HandleHalf, ys[j] - HandleHalf, 2 * HandleHalf, 2 * HandleHalf);
                    g.DrawRectangle(Pens.Black, xs[i] - HandleHalf, ys[j] - HandleHalf, 2 * HandleHalf, 2 * HandleHalf);
                }
            }

            g.DrawRectangle(Pens.Gray, 0, 0, Width - 1, Height - 1);
        }
    }
}
