using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SysDeck.UI
{
    /// <summary>
    /// 分层窗口 + 亚克力模糊 + 自绘玻璃板。照 SysPilot 的做法：像素必须自己建一张 32bpp 的 DIB
    /// 再推给 UpdateLayeredWindow，用 Graphics.GetHdc 那条路 alpha 会丢，窗口就整块透明看不见。
    /// </summary>
    internal abstract class GlassForm : Form
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public int GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BlendFunction
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

        [DllImport("user32.dll")]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Point pptDst,
            ref Size psize, IntPtr hdcSrc, ref Point pptSrc, int crKey, ref BlendFunction pblend, int dwFlags);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader pbmi, uint usage,
            out IntPtr ppvBits, IntPtr hSection, uint offset);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hwnd, IntPtr hRgn, bool redraw);

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(IntPtr dest, IntPtr src, int length);

        private const int AccentEnableAcrylicBlurBehind = 4;

        private Bitmap _frame;
        private Size _frameSize = Size.Empty;

        private Timer _settle;
        private int _settleTicks;

        private IntPtr _screenDc, _memDc, _dib, _oldBitmap, _bits;
        private int _canvasW, _canvasH;
        private Size _clipSize = Size.Empty;

        /// <summary>圆角半径（物理像素）。</summary>
        protected virtual int Radius => 14;

        /// <summary>玻璃板不透明度：255 全实、越小越透。</summary>
        protected virtual int PlateAlpha => 230;

        /// <summary>是否要系统亚克力模糊。压在游戏画面上的 OSD 不要，模糊没意义还费一格合成。</summary>
        protected virtual bool AcrylicEnabled => true;

        protected GlassForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.CanvasWarm;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000;   // WS_EX_LAYERED
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // 背景交给 DWM
        }

        protected override void OnPaint(PaintEventArgs e) => Render();

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var noRound = 1;
            DwmSetWindowAttribute(Handle, 33, ref noRound, sizeof(int));
            if (AcrylicEnabled) ApplyAcrylic();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (AcrylicEnabled) ApplyAcrylic();
            Render();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (IsHandleCreated && Visible) Render();
        }

        /// <summary>
        /// 亚克力会把整块窗口矩形都涂上模糊底色，圆角外那四个角就成了灰方块。
        /// 用圆角区域把窗口裁掉，裁切线藏在玻璃板自己的抗锯齿边外面。
        /// </summary>
        private void SyncClip(Size size)
        {
            if (_clipSize == size || !IsHandleCreated) return;
            _clipSize = size;

            var d = Math.Max(4, (Radius + 4) * 2);
            var rgn = CreateRoundRectRgn(-2, -2, size.Width + 2, size.Height + 2, d, d);
            if (rgn == IntPtr.Zero) return;
            if (SetWindowRgn(Handle, rgn, true) == 0) DeleteObject(rgn);
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (IsHandleCreated && Visible && _frame != null) Push();
        }

        /// <summary>亚克力：Win11 上只有这个才有真模糊（DwmEnableBlurBehindWindow 早就不干活了）。</summary>
        private void ApplyAcrylic()
        {
            if (!IsHandleCreated) return;

            var policy = new AccentPolicy
            {
                AccentState = AccentEnableAcrylicBlurBehind,
                AccentFlags = 0,
                GradientColor = unchecked((int)0x40100C08)
            };

            var size = Marshal.SizeOf<AccentPolicy>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new WindowCompositionAttributeData { Attribute = 19, Data = ptr, SizeOfData = size };
                SetWindowCompositionAttribute(Handle, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        /// <summary>重画并推到屏幕。</summary>
        protected void Render()
        {
            if (!IsHandleCreated || IsDisposed || Disposing) return;

            var size = new Size(Math.Max(1, Width), Math.Max(1, Height));
            SyncClip(size);
            if (_frame == null || _frameSize != size)
            {
                _frame?.Dispose();
                _frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                _frameSize = size;
            }

            using (var g = Graphics.FromImage(_frame))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingMode = CompositingMode.SourceOver;
                g.Clear(Color.Transparent);
                Theme.Prepare(g);
                PaintPlate(g, size);
                PaintContent(g, size);
            }

            Push();
        }

        protected void ForceRender() => Render();

        /// <summary>
        /// 刚 Show 出来时第一次 UpdateLayeredWindow 有时不生效（窗口已可见但画面还是透明），
        /// 隔几帧补推两三次即可稳定，避免"要点一下才出现"。
        /// </summary>
        protected void RenderSoon(int times = 3)
        {
            if (IsDisposed) return;

            if (_settle == null)
            {
                _settle = new Timer { Interval = 70 };
                _settle.Tick += (s, e) =>
                {
                    if (++_settleTicks >= times || !Visible) _settle.Stop();
                    Render();
                };
            }

            _settleTicks = 0;
            _settle.Stop();
            _settle.Start();
        }

        private void Push()
        {
            if (_frame == null || !IsHandleCreated || !Visible) return;

            var size = _frameSize;
            if (!EnsureSurface(size)) return;

            var data = _frame.LockBits(new Rectangle(0, 0, size.Width, size.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var rowBytes = size.Width * 4;
                var stride = _canvasW * 4;
                for (var y = 0; y < size.Height; y++)
                    CopyMemory(_bits + y * stride, data.Scan0 + y * data.Stride, rowBytes);
            }
            finally
            {
                _frame.UnlockBits(data);
            }

            var dst = new Point(Left, Top);
            var src = new Point(0, 0);
            var blend = new BlendFunction
            {
                BlendOp = 0,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = 1
            };

            var previous = SelectObject(_memDc, _dib);
            try
            {
                UpdateLayeredWindow(Handle, _screenDc, ref dst, ref size, _memDc, ref src, 0, ref blend, 2);
            }
            finally
            {
                SelectObject(_memDc, previous);
            }
        }

        private bool EnsureSurface(Size size)
        {
            if (_dib != IntPtr.Zero && size.Width <= _canvasW && size.Height <= _canvasH) return true;
            ReleaseSurface();

            var w = ((int)(size.Width * 1.25f) + 64) & ~31;
            var h = ((int)(size.Height * 1.25f) + 64) & ~31;

            _screenDc = GetDC(IntPtr.Zero);
            if (_screenDc == IntPtr.Zero) return false;
            _memDc = CreateCompatibleDC(_screenDc);
            if (_memDc == IntPtr.Zero) { ReleaseSurface(); return false; }

            var header = new BitmapInfoHeader
            {
                biSize = Marshal.SizeOf<BitmapInfoHeader>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
                biSizeImage = w * h * 4
            };

            _dib = CreateDIBSection(_memDc, ref header, 0, out _bits, IntPtr.Zero, 0);
            if (_dib == IntPtr.Zero || _bits == IntPtr.Zero) { ReleaseSurface(); return false; }

            _oldBitmap = SelectObject(_memDc, _dib);
            _canvasW = w;
            _canvasH = h;
            return true;
        }

        private void ReleaseSurface()
        {
            if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero) SelectObject(_memDc, _oldBitmap);
            _oldBitmap = IntPtr.Zero;
            if (_dib != IntPtr.Zero) DeleteObject(_dib);
            _dib = IntPtr.Zero;
            _bits = IntPtr.Zero;
            if (_memDc != IntPtr.Zero) DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
            if (_screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, _screenDc);
            _screenDc = IntPtr.Zero;
            _canvasW = _canvasH = 0;
        }

        /// <summary>玻璃底板：半透明渐变 + 顶部反光 + 暖色压边 + 内圈高光。</summary>
        private void PaintPlate(Graphics g, Size size)
        {
            var rect = new RectangleF(0, 0, size.Width, size.Height);
            using var path = Theme.RoundF(rect, Radius);

            using (var fill = new LinearGradientBrush(rect,
                       Color.FromArgb(PlateAlpha, Theme.Canvas),
                       Color.FromArgb(Math.Max(70, PlateAlpha - 26), Theme.CanvasDeep), 90f))
            {
                g.FillPath(fill, path);
            }

            using (var sheen = new LinearGradientBrush(rect,
                       Color.FromArgb(78, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
            {
                g.SetClip(path);
                g.FillRectangle(sheen, 0, 0, size.Width, size.Height);
                g.ResetClip();
            }

            // 一层极细的噪点：玻璃面不是纯色，凑近看有一点颗粒才像磨砂
            using (var grain = new TextureBrush(NoiseTile()))
            {
                g.SetClip(path);
                g.FillRectangle(grain, 0, 0, size.Width, size.Height);
                g.ResetClip();
            }

            // 外圈暖色压深，往里渐淡
            g.SetClip(path);
            for (var i = 0; i < 3; i++)
            {
                var inset = 0.4f + i * 0.8f;
                var alpha = (int)Math.Round(150 * Math.Pow(1 - i / 3f, 1.6));
                using var ring = Theme.RoundF(RectangleF.Inflate(rect, -inset, -inset), Math.Max(2f, Radius - inset));
                using var pen = new Pen(Color.FromArgb(alpha, 118, 92, 68), 1f);
                g.DrawPath(pen, ring);
            }
            g.ResetClip();

            using (var inner = new Pen(Color.FromArgb(80, 255, 255, 255), 1f))
            {
                using var innerPath = Theme.RoundF(RectangleF.Inflate(rect, -1.8f, -1.8f), Math.Max(2f, Radius - 1.8f));
                g.DrawPath(inner, innerPath);
            }
        }

        private static Bitmap _noise;

        /// <summary>磨砂颗粒贴图（只建一次，平铺用）。</summary>
        private static Bitmap NoiseTile()
        {
            if (_noise != null) return _noise;

            var tile = new Bitmap(96, 96, PixelFormat.Format32bppPArgb);
            var rnd = new Random(20261220);
            for (var y = 0; y < 96; y++)
            {
                for (var x = 0; x < 96; x++)
                {
                    var light = rnd.Next(0, 2) == 0;
                    var alpha = rnd.Next(4, 16);
                    tile.SetPixel(x, y, light
                        ? Color.FromArgb(alpha, 255, 255, 255)
                        : Color.FromArgb(alpha, 132, 104, 78));
                }
            }

            _noise = tile;
            return tile;
        }

        protected abstract void PaintContent(Graphics g, Size size);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _settle?.Stop();
                _settle?.Dispose();
                _settle = null;
                ReleaseSurface();
                _frame?.Dispose();
                _frame = null;
            }
            base.Dispose(disposing);
        }
    }
}
