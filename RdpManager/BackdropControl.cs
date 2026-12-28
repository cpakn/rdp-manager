using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RdpManager
{
    /// <summary>
    /// Idle backdrop: the centipede-over-lycoris scene (rendered from centipede.py), played as a
    /// looping sequence of JPEG frames. Frames are read one at a time from backdrop.frames next to
    /// the exe ("RDPF", count, fps, then len+bytes per frame) and stretched by GDI, which is several
    /// times cheaper than GDI+. The loop tail cross-fades into the head so it's seamless. Stands still
    /// while the program is in the background. Falls back to backdrop.png (still).
    /// </summary>
    public sealed class BackdropControl : Control
    {
        private const int FadeFrames = 10;

        private FileStream _file;
        private long[] _offsets;
        private int[] _lengths;
        private byte[] _buffer = Array.Empty<byte>();
        private int _fps = 15;
        private int _index;
        private Bitmap _current;
        private readonly Timer _timer;

        public BackdropControl()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.SessionBg;
            // Every paint covers the whole control with one opaque picture: no buffer needed.
            SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, false);

            OpenFrames();
            try { _current = _file != null ? Decode(0) : LoadStill(); } catch { }

            _timer = new Timer { Interval = Math.Max(15, 1000 / _fps) };
            _timer.Tick += (s, e) => Advance();
            if (_file != null) _timer.Start();
        }

        private void OpenFrames()
        {
            FileStream f = null;
            try
            {
                string p = Path.Combine(AppContext.BaseDirectory, "backdrop.frames");
                if (!File.Exists(p)) return;
                f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var br = new BinaryReader(f);
                if (new string(br.ReadChars(4)) != "RDPF") { f.Dispose(); return; }
                int count = br.ReadInt32(), fps = br.ReadInt32();
                if (count <= FadeFrames * 2 || count > 10000) { f.Dispose(); return; }
                _offsets = new long[count];
                _lengths = new int[count];
                for (int i = 0; i < count; i++)
                {
                    _lengths[i] = br.ReadInt32();
                    _offsets[i] = f.Position;
                    if (_lengths[i] <= 0 || f.Position + _lengths[i] > f.Length) { f.Dispose(); return; }
                    f.Seek(_lengths[i], SeekOrigin.Current);
                }
                _fps = Math.Min(Math.Max(fps, 5), 60);
                _file = f;
            }
            catch { f?.Dispose(); _file = null; }
        }

        private static Bitmap LoadStill()
        {
            string p = Path.Combine(AppContext.BaseDirectory, "backdrop.png");
            return File.Exists(p) ? new Bitmap(p) : null;
        }

        private Bitmap Decode(int i)
        {
            if (_buffer.Length < _lengths[i]) _buffer = new byte[_lengths[i] * 5 / 4];
            _file.Seek(_offsets[i], SeekOrigin.Begin);
            _file.ReadExactly(_buffer, 0, _lengths[i]);
            using (var ms = new MemoryStream(_buffer, 0, _lengths[i], false))
            using (var img = new Bitmap(ms))
                return img.Clone(new Rectangle(0, 0, img.Width, img.Height), PixelFormat.Format24bppRgb);
        }

        private void Advance()
        {
            if (!Visible || Form.ActiveForm == null) return;   // nobody is looking
            try
            {
                int n = _offsets.Length;
                if (++_index >= n) _index = FadeFrames; // head frames were already shown blended into the tail
                Bitmap next = Decode(_index);

                // Cross-fade the loop tail into the head for a seamless loop.
                int k = _index - (n - FadeFrames);
                if (k >= 0)
                    using (var head = Decode(k))
                    using (var g = Graphics.FromImage(next))
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(new ColorMatrix { Matrix33 = (k + 1f) / (FadeFrames + 1f) });
                        g.DrawImage(head, new Rectangle(0, 0, next.Width, next.Height),
                            0, 0, head.Width, head.Height, GraphicsUnit.Pixel, ia);
                    }

                _current?.Dispose();
                _current = next;
                Invalidate();
            }
            catch { /* skip a bad frame */ }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int Size, Width, Height; public short Planes, BitCount;
            public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant;
        }

        [DllImport("gdi32.dll")]
        private static extern int StretchDIBits(IntPtr dc, int dx, int dy, int dw, int dh, int sx, int sy, int sw, int sh,
            IntPtr bits, ref BITMAPINFOHEADER info, uint usage, uint rop);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (_current == null || Width <= 0 || Height <= 0) { g.Clear(Theme.SessionBg); return; }

            // "cover": fill the whole area, center-crop (no letterbox bars).
            int iw = _current.Width, ih = _current.Height;
            double k = Math.Max((double)Width / iw, (double)Height / ih);
            int dw = (int)Math.Ceiling(iw * k), dh = (int)Math.Ceiling(ih * k);

            var data = _current.LockBits(new Rectangle(0, 0, iw, ih), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            IntPtr dc = g.GetHdc();
            try
            {
                var h = new BITMAPINFOHEADER { Size = 40, Width = iw, Height = -ih, Planes = 1, BitCount = 24 };
                SetStretchBltMode(dc, 4);            // HALFTONE: smooth
                SetBrushOrgEx(dc, 0, 0, IntPtr.Zero);
                StretchDIBits(dc, (Width - dw) / 2, (Height - dh) / 2, dw, dh, 0, 0, iw, ih, data.Scan0, ref h, 0, 0x00CC0020);
            }
            finally { g.ReleaseHdc(dc); _current.UnlockBits(data); }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (_file == null || _timer == null) return;
            if (Visible) _timer.Start(); else _timer.Stop();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _current?.Dispose(); _current = null;
                _file?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
