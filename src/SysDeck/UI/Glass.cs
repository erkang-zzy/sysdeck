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
    /// 亚克力（毛玻璃）工具：把窗口做成逐像素透明的分层窗口，由 DWM 在背后做模糊，
    /// 再叠上我们自己画的半透明玻璃板 + 圆角。WinForms 的普通窗口做不到真模糊，只能走这条路。
    /// </summary>
    internal static class Acrylic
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

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader pbmi, uint usage,
            out IntPtr ppvBits, IntPtr hSection, uint offset);

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(IntPtr dest, IntPtr src, int length);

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
        private static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

        [DllImport("user32.dll")]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dstDc, ref Point dst, ref Size size,
            IntPtr srcDc, ref Point src, int colorKey, ref BlendFunction blend, int flags);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr dc);

        public static bool BlurEnabled = true;

        private const int WcaAccentPolicy = 19;
        private const int DwmwaCornerPreference = 33;
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int AccentEnableAcrylicBlurBehind = 4;
        private const int DwmBbEnable = 0x1;
        private const int DwmBbBlurRegion = 0x2;

        [StructLayout(LayoutKind.Sequential)]
        private struct DwmBlurBehind
        {
            public int dwFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fEnable;
            public IntPtr hRgnBlur;
            [MarshalAs(UnmanagedType.Bool)] public bool fTransitionOnMaximized;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref DwmBlurBehind blur);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseW, int ellipseH);

        /// <summary>
        /// 建一个圆角矩形区域给 DWM 用。返回的句柄要一直留着——DWM 每帧合成时还要用它，
        /// 立刻删掉模糊就会时有时无。
        /// </summary>
        public static IntPtr CreateBlurRegion(int width, int height, float radius)
        {
            // 往里缩 3px：模糊区域完全藏在玻璃板里面，
            // 板子的圆角边缘之外就不会出现"模糊/不模糊"的硬分界（那才是角上那点锯齿）
            var d = Math.Max(2, (int)Math.Round((radius - 3f) * 2f));
            return CreateRoundRectRgn(3, 3, Math.Max(4, width - 3), Math.Max(4, height - 3), d, d);
        }

        /// <summary>圆角区域内的 DWM 背景模糊；区域外的部分不参与，所以不会在四角露出黑影。</summary>
        public static bool EnableBlurBehind(IntPtr hwnd, IntPtr region)
        {
            if (!BlurEnabled || hwnd == IntPtr.Zero || region == IntPtr.Zero) return false;

            var blur = new DwmBlurBehind
            {
                dwFlags = DwmBbEnable | DwmBbBlurRegion,
                fEnable = true,
                hRgnBlur = region
            };
            return DwmEnableBlurBehindWindow(hwnd, ref blur) == 0;
        }

        public static void DeleteRgn(IntPtr region)
        {
            if (region != IntPtr.Zero) DeleteObject(region);
        }

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hwnd, IntPtr hRgn, bool redraw);

        /// <summary>
        /// 用原生 SetWindowRgn 把窗口裁成圆角：坐标是物理像素，不会被 WinForms 的 DPI 缩放再乘一遍。
        /// 弧线比玻璃板大 3px，裁切落在完全透明处，板子的抗锯齿边得以保留。
        /// </summary>
        public static void SetRoundRegion(IntPtr hwnd, int width, int height, float radius)
        {
            if (hwnd == IntPtr.Zero || width <= 0 || height <= 0) return;

            var d = Math.Max(2, (int)Math.Round((radius + 3f) * 2f));
            var rgn = CreateRoundRectRgn(-3, -3, width + 3, height + 3, d, d);
            if (rgn == IntPtr.Zero) return;

            // 成功时区域所有权交给窗口，由系统释放；失败要自己删掉
            if (SetWindowRgn(hwnd, rgn, true) == 0) DeleteObject(rgn);
        }

        /// <summary>给窗口打开亚克力模糊。gradient 的高 8 位是透明度，低 24 位是 BGR 色调。</summary>
        public static void EnableBlur(IntPtr hwnd, uint gradient = 0x40101418)
        {
            var policy = new AccentPolicy
            {
                AccentState = AccentEnableAcrylicBlurBehind,
                AccentFlags = 0,
                GradientColor = unchecked((int)gradient)
            };

            var size = Marshal.SizeOf<AccentPolicy>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new WindowCompositionAttributeData { Attribute = WcaAccentPolicy, Data = ptr, SizeOfData = size };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        /// <summary>
        /// 关掉系统自带的圆角裁剪（DWMWCP_DONOTROUND）。
        /// 让系统再去切一个 8px 的圆角，会和我们自己画的 22px 圆角打架，角上就留下道小台阶。
        /// </summary>
        public static void Round(IntPtr hwnd)
        {
            var value = 1;
            DwmSetWindowAttribute(hwnd, DwmwaCornerPreference, ref value, sizeof(int));
        }

        /// <summary>让系统绘制的标题栏变成深色（列表类窗口用）。</summary>
        public static void DarkTitleBar(IntPtr hwnd)
        {
            var value = 1;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
        }

        /// <summary>把一张 32bppPArgb 位图推给分层窗口。必须自己建带 alpha 的 DIB，
        /// 用 Bitmap.GetHbitmap 会丢掉半透明（只剩透明/不透明两档）。</summary>
        public static void PushLayered(IntPtr hwnd, Bitmap bitmap, Point location)
        {
            var size = new Size(bitmap.Width, bitmap.Height);
            if (size.Width <= 0 || size.Height <= 0) return;

            // DIB 和兼容 DC 复用（只增不减）：面板拖滑块时每秒要推几十帧、长条动画每帧尺寸都在变，
            // 每帧新建一张近 1MB 的 DIB 纯属白烧内存分配器，还容易把 GDI 表刷爆。
            if (!EnsureSurface(size)) return;
            var memDc = _surfaceMemDc;
            var bits = _surfaceBits;
            var screenDc = _surfaceScreenDc;

            try
            {
                if (bits == IntPtr.Zero) return;

                var data = bitmap.LockBits(new Rectangle(0, 0, size.Width, size.Height), ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppPArgb);
                try
                {
                    var rowBytes = size.Width * 4;
                    var stride = _surfaceW * 4;                 // 画布可能比这张图大，按画布跨度落行
                    for (var y = 0; y < size.Height; y++)
                        CopyMemory(bits + y * stride, data.Scan0 + y * data.Stride, rowBytes);
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }

                var dst = location;
                var src = new Point(0, 0);
                var blend = new BlendFunction
                {
                    BlendOp = 0,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = 1
                };

                // 推之前把这张 DIB 挂到 DC 上：UpdateLayeredWindow 读的是 DC 里当前选中的位图，
                // 上一帧结束后我们把 DIB 摘回去了，不重新挂上就会推一张空图/直接失败。
                var previous = SelectObject(memDc, _surfaceDib);
                bool ok;
                try
                {
                    ok = UpdateLayeredWindow(hwnd, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
                }
                finally
                {
                    SelectObject(memDc, previous);
                }

                if (!ok)
                    PushDiag($"UpdateLayeredWindow 失败 hwnd={hwnd} size={size.Width}x{size.Height} " +
                             $"err={Marshal.GetLastWin32Error()} canvas={_surfaceW}x{_surfaceH}");
            }
            finally
            {
                // 只把位图从 DC 里摘出来，DIB/DC 本身留着下一帧接着用
                if (_surfaceOldBitmap != IntPtr.Zero) SelectObject(memDc, _surfaceOldBitmap);
            }
        }

        /// <summary>推图失败/绘制抛异常时留一行报错，出事时能直接看出是哪一步没把像素送上去。</summary>
        internal static void PushDiag(string text)
        {
            try
            {
                var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sysdeck_push.log");
                var info = new System.IO.FileInfo(path);
                if (info.Exists && info.Length > 200 * 1024) System.IO.File.Delete(path);
                System.IO.File.AppendAllText(path,
                    DateTime.Now.ToString("MM-dd HH:mm:ss.fff") + " " + text + Environment.NewLine);
            }
            catch
            {
                // 记日志本身别再抛
            }
        }

        // 复用中的“画布”：屏幕 DC + 兼容 DC + 一张不小于最大窗口的 DIB
        private static IntPtr _surfaceScreenDc;
        private static IntPtr _surfaceMemDc;
        private static IntPtr _surfaceDib;
        private static IntPtr _surfaceOldBitmap;
        private static IntPtr _surfaceBits;
        private static int _surfaceW, _surfaceH;

        private static bool EnsureSurface(Size size)
        {
            if (_surfaceDib != IntPtr.Zero && size.Width <= _surfaceW && size.Height <= _surfaceH) return true;
            ReleaseSurface();

            // 建的时候留点余量（+25% 再按 64 对齐），动画里尺寸一帧帧变大也不用重开画布
            var w = ((int)(size.Width * 1.25f) + 80) & ~63;
            var h = ((int)(size.Height * 1.25f) + 80) & ~63;

            _surfaceScreenDc = GetDC(IntPtr.Zero);
            if (_surfaceScreenDc == IntPtr.Zero) return false;
            _surfaceMemDc = CreateCompatibleDC(_surfaceScreenDc);
            if (_surfaceMemDc == IntPtr.Zero) { ReleaseSurface(); return false; }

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

            _surfaceDib = CreateDIBSection(_surfaceMemDc, ref header, 0, out _surfaceBits, IntPtr.Zero, 0);
            if (_surfaceDib == IntPtr.Zero || _surfaceBits == IntPtr.Zero) { ReleaseSurface(); return false; }

            _surfaceOldBitmap = SelectObject(_surfaceMemDc, _surfaceDib);
            _surfaceW = w;
            _surfaceH = h;
            return true;
        }

        /// <summary>退出前把复用的 GDI 资源还回去（进程结束时系统也会收，但自检里要干净）。</summary>
        public static void ReleaseSurface()
        {
            if (_surfaceMemDc != IntPtr.Zero && _surfaceOldBitmap != IntPtr.Zero)
                SelectObject(_surfaceMemDc, _surfaceOldBitmap);
            _surfaceOldBitmap = IntPtr.Zero;
            if (_surfaceDib != IntPtr.Zero) DeleteObject(_surfaceDib);
            _surfaceDib = IntPtr.Zero;
            _surfaceBits = IntPtr.Zero;
            if (_surfaceMemDc != IntPtr.Zero) DeleteDC(_surfaceMemDc);
            _surfaceMemDc = IntPtr.Zero;
            if (_surfaceScreenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, _surfaceScreenDc);
            _surfaceScreenDc = IntPtr.Zero;
            _surfaceW = _surfaceH = 0;
        }
    }

    /// <summary>
    /// 玻璃窗口基类：分层窗口 + 半透明圆角玻璃板 + 自绘内容。
    /// 子类不要往 Controls 里放控件（分层窗口里的子控件是画不出来的），全部在 <see cref="PaintContent"/> 里画。
    /// </summary>
    public abstract class GlassForm : Form
    {
        private int _tintAlpha = 178;
        private readonly System.Collections.Generic.Dictionary<long, Bitmap> _frames = new();
        private readonly System.Collections.Generic.List<long> _frameOrder = new();
        private Size _regionSize = Size.Empty;
        private IntPtr _blurRegion = IntPtr.Zero;
        private Size _baseSize = Size.Empty;
        private int _resizeEdge;
        private Point _resizeStartCursor;
        private Size _resizeStartSize;
        private Point _resizeStartLocation;

        /// <summary>动画逐帧改尺寸时，跳过 Resize/Location 触发的重画，由动画自己每帧推一张。</summary>
        protected bool SuspendRender { get; set; }

        /// <summary>窗口仍然可用（没在关闭/已释放）——异步回调回来时要先看一眼这个。</summary>
        protected bool Alive => !IsDisposed && !Disposing;

        /// <summary>是否允许拖边缩放（等比缩放，像放大镜那样把整块界面一起放大）。</summary>
        protected bool CanResize { get; set; }

        // ---------- 全局底板不透明度 ----------

        private static int _globalAlpha = 240;

        /// <summary>所有玻璃窗共用的底板 alpha；100% 时是 255，完全不透明。</summary>
        public static int GlobalAlpha => _globalAlpha;

        public static void SetGlobalAlpha(int alpha)
        {
            var next = Num.Clamp(alpha, 120, 255);
            if (next == _globalAlpha) return;
            _globalAlpha = next;
        }

        /// <summary>把新的底板 alpha 立刻刷到所有已打开的窗口上。</summary>
        public static void RefreshAllAlpha()
        {
            foreach (Form form in Application.OpenForms)
                if (form is GlassForm glass && glass.Alive && form.Visible) glass.Render();
        }

        /// <summary>
        /// 本窗实际使用的底板 alpha。默认是一块不透明的磨砂板：
        /// 设置页、内存页、详情页这些都要"看得见自己、不看见桌面"，透过去会跟壁纸花纹打架。
        /// 只有小长条覆盖它——「透明度」那张滑条只管长条，别的页面不跟着掉。
        /// </summary>
        protected virtual int Alpha => 255;

        private const float MinZoom = 0.8f;
        private const float MaxZoom = 1.6f;

        /// <summary>相对初始尺寸的缩放倍数。小长条这类"宽度会变"的窗口要覆盖它，否则会被当成放大。</summary>
        protected virtual float Zoom => _baseSize.Width > 0 ? Width / (float)_baseSize.Width : 1f;

        protected bool Resizing => _resizeEdge != 0;

        protected GlassForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint, true);
        }

        /// <summary>玻璃底色透明度（0–255）。越大越实，越小越透。</summary>
        protected int TintAlpha
        {
            get => _tintAlpha;
            set
            {
                _tintAlpha = Num.Clamp(value, 40, 255);
                Render();
            }
        }

        protected float DpiScale => Math.Max(DeviceDpi, Num.WindowDpi(Handle)) / 96f;

        /// <summary>是否画那张玻璃底板（收起时由把手自己画）。</summary>
        protected virtual bool DrawPlate => true;

        /// <summary>底板配色是否跟着全局主题走（主页面、详情面板跟；小长条自己画深色，不跟）。</summary>
        protected virtual bool Themed => false;

        /// <summary>四边是否压一圈深色边（球这种小圆不压，免得边比内容还粗）。</summary>
        protected virtual bool DrawDarkEdge => true;

        /// <summary>
        /// 是否允许窗口被激活（抢前台焦点）。默认 false。
        /// 这类界面全靠鼠标操作，点了不该把前台从游戏手里抢走：一旦抢走，全屏游戏会退出全屏、
        /// 任务栏跟着弹出来。需要键盘输入、或要跑 ShowDialog 的窗口把它改成 true。
        /// </summary>
        protected virtual bool AllowActivation => true;

        protected override bool ShowWithoutActivation => !AllowActivation;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
                if (!AllowActivation)
                {
                    cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE：点击不夺前台焦点
                    cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW：不进 Alt+Tab
                }
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Acrylic.Round(Handle);
        }

        /// <summary>句柄刚建好时窗口还没显示，部分系统会把模糊丢掉，显示后再补一次。</summary>
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Acrylic.Round(Handle);
            if (_baseSize.IsEmpty) _baseSize = Size;   // 记下初始尺寸，后面按它算缩放倍数
            _regionSize = new Size(-1, -1); // 强制重新套一遍区域 + 模糊
            Render();
        }

        // ---------- 拖边等比缩放 ----------

        /// <summary>鼠标落在窗口边缘时开始缩放，返回 true 表示这次按下被缩放接管。</summary>
        protected bool BeginResize(Point client)
        {
            if (!CanResize) return false;

            var grip = Math.Max(4f, 6f * DpiScale);
            var edge = 0;
            if (client.X <= grip) edge |= 1;
            else if (client.X >= Width - grip) edge |= 2;
            if (client.Y <= grip) edge |= 4;
            else if (client.Y >= Height - grip) edge |= 8;

            if (edge == 0) return false;

            _resizeEdge = edge;
            _resizeStartCursor = Cursor.Position;
            _resizeStartSize = Size;
            _resizeStartLocation = Location;
            return true;
        }

        protected void ResizeToCursor()
        {
            if (_resizeEdge == 0 || _baseSize.Width <= 0) return;

            var ratio = _baseSize.Height / (float)_baseSize.Width;
            var dx = Cursor.Position.X - _resizeStartCursor.X;
            var dy = Cursor.Position.Y - _resizeStartCursor.Y;

            float width;
            if ((_resizeEdge & 3) != 0)
                width = _resizeStartSize.Width + (((_resizeEdge & 1) != 0) ? -dx : dx);
            else
                width = (_resizeStartSize.Height + (((_resizeEdge & 4) != 0) ? -dy : dy)) / ratio;

            width = Num.Clamp(width, _baseSize.Width * MinZoom, _baseSize.Width * MaxZoom);

            var w = (int)Math.Round(width);
            var h = (int)Math.Round(w * ratio);
            var x = _resizeStartLocation.X + (((_resizeEdge & 1) != 0) ? _resizeStartSize.Width - w : 0);
            var y = _resizeStartLocation.Y + (((_resizeEdge & 4) != 0) ? _resizeStartSize.Height - h : 0);

            Bounds = new Rectangle(x, y, w, h);
        }

        protected void EndResize() => _resizeEdge = 0;

        /// <summary>悬停在边缘时给出缩放光标。</summary>
        protected void UpdateResizeCursor(Point client)
        {
            if (!CanResize || _resizeEdge != 0) return;

            var grip = Math.Max(4f, 6f * DpiScale);
            var left = client.X <= grip;
            var right = client.X >= Width - grip;
            var top = client.Y <= grip;
            var bottom = client.Y >= Height - grip;

            Cursor cursor;
            if ((left && top) || (right && bottom)) cursor = Cursors.SizeNWSE;
            else if ((right && top) || (left && bottom)) cursor = Cursors.SizeNESW;
            else if (left || right) cursor = Cursors.SizeWE;
            else if (top || bottom) cursor = Cursors.SizeNS;
            else return;

            Cursor = cursor;
        }

        /// <summary>这个点是否落在可拖拽的边/角上。</summary>
        protected bool IsResizeEdge(Point client)
        {
            if (!CanResize) return false;

            var grip = Math.Max(4f, 6f * DpiScale);
            return client.X <= grip || client.X >= Width - grip ||
                   client.Y <= grip || client.Y >= Height - grip;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // 背景交给 DWM，不在这里画
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Render();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (IsHandleCreated && !SuspendRender) Render();
        }

        /// <summary>
        /// 分层窗口的像素不是窗口自己画的，位置变了必须把位图按新位置重新推一次，
        /// 否则会出现"窗口在 A，内容还留在 B"的错位。
        /// </summary>
        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (IsHandleCreated && Visible && !SuspendRender) Render();
        }

        /// <summary>
        /// 动画期间窗口尺寸每帧都在变，重算圆角模糊区域要连着调 DWM（建区域、设模糊、删区域），
        /// 一帧几次很吃时间，光标看着就卡。动画开始时置 true，最后一帧再恢复。
        /// </summary>
        protected bool SkipRegionSync;

        /// <summary>
        /// 只把当前这帧按新位置再推一次，不重画。
        /// 拖整块玻璃时用：内容没变，只是窗口挪了，重新走一遍绘制纯属浪费。
        /// </summary>
        protected void PushPixels()
        {
            if (IsDisposed || Disposing || !IsHandleCreated || !Visible) return;

            var size = new Size(Math.Max(1, Width), Math.Max(1, Height));
            Acrylic.PushLayered(Handle, FrameFor(size), new Point(Left, Top));
            _pushedSize = size;
        }

        /// <summary>最近一次真正推上屏幕的那张图的尺寸。窗口尺寸和它对不上，屏幕上就是旧图被裁一刀。</summary>
        private Size _pushedSize = Size.Empty;

        /// <summary>屏幕上那层像素是否还跟窗口当前尺寸一致。</summary>
        protected bool PushedMatchesWindow =>
            _pushedSize != Size.Empty && _pushedSize == new Size(Math.Max(1, Width), Math.Max(1, Height));

        /// <summary>无视 SuspendRender 强推一帧（落定、尺寸兜底时用：那时候必须真的推出去）。</summary>
        protected void ForceRender()
        {
            var keep = SuspendRender;
            SuspendRender = false;
            try { Render(); }
            finally { SuspendRender = keep; }
        }

        /// <summary>
        /// 分层窗口的像素是自己贴上去的：窗口尺寸变了却没人重推，Windows 就把上一张图按新窗口
        /// 裁一刀摆在那儿——屏幕上于是出现"半截长条""文字被横切""只剩线的一小截""看着有线却点不到"
        /// （透明区域不参与命中测试，鼠标直接穿透）。这条兜底每 80ms 对一次账，谁改了尺寸都能补上。
        /// </summary>
        protected void EnsurePushed()
        {
            if (IsDisposed || Disposing || !IsHandleCreated || !Visible) return;
            if (PushedMatchesWindow) return;
            ForceRender();
            if (!PushedMatchesWindow)
                Acrylic.PushDiag($"EnsurePushed 推完还是对不上 窗口={Width}x{Height} 已推={_pushedSize}");
        }

        /// <summary>重画整块玻璃（Invalidate 在分层窗口里不会触发内容，必须显式重推）。</summary>
        protected void Render()
        {
            // 关窗过程中各种异步/事件还可能回来触发重绘，窗口已经没了就直接跳过
            if (SuspendRender || IsDisposed || Disposing || !IsHandleCreated) return;

            try
            {
                var size = new Size(Math.Max(1, Width), Math.Max(1, Height));
                var frame = FrameFor(size);

                if (!SkipRegionSync) SyncRegion(size);
                DrawFrame(frame, size);
                Acrylic.PushLayered(Handle, frame, new Point(Left, Top));
                _pushedSize = size;
            }
            catch (Exception ex)
            {
                // 某一帧画崩了（比如尺寸算成 0、GDI+ 参数非法）不能往外抛：
                // 动画是 async 链，异常一冒泡整条链就断在半路，屏幕就定格成残影、_animating 也永远卡 true。
                System.Diagnostics.Debug.WriteLine("SysDeck.Render: " + ex);
                Acrylic.PushDiag("Render 异常 窗口=" + Width + "x" + Height + " : " + ex.GetType().Name + " " +
                                 ex.Message + Environment.NewLine + ex.StackTrace);
            }
        }

        /// <summary>
        /// 窗口裁成圆角、并让 DWM 只在这个圆角内做背景模糊。
        /// 亚克力是整个矩形生效的，圆角外会露出一块发暗的模糊，四个角就成了"黑尖"。
        /// </summary>
        private void SyncRegion(Size size)
        {
            if (_regionSize == size && _blurRegion != IntPtr.Zero) return;
            _regionSize = size;

            var radius = RadiusFor(size);

            // 不再用 SetWindowRgn 硬裁：裁切没有抗锯齿，弧线上会留下台阶和一层露底的"尖尖"。
            // 圆角交给玻璃板自己画（GDI+ 抗锯齿边），DWM 模糊区域往里缩，角外自然就是干净的桌面。
            var region = Acrylic.CreateBlurRegion(size.Width, size.Height, radius);
            Acrylic.EnableBlurBehind(Handle, region);

            var previous = _blurRegion;
            _blurRegion = region;
            Acrylic.DeleteRgn(previous);
        }

        /// <summary>
        /// 按尺寸复用位图：动画每帧尺寸都不同，如果每帧新 new 一张，
        /// 一次收起/展开要丢掉十几张位图，GC 一压上来就掉帧。
        /// 上限按"字节预算"算而不是按张数：小长条一张才 96KB，十来个宽度能全盖住；
        /// 但面板那种 1366×900 一张就 4.7MB，按 10 张算最坏能堆到 13MB 纯属浪费。
        /// 现在总量卡在 24MB，且永远至少留 1 张（超预算也不会把当前这张挤掉）。
        /// </summary>
        private const long FrameBudgetBytes = 24L * 1024 * 1024;

        private long _frameBytes;

        private Bitmap FrameFor(Size size)
        {
            var key = ((long)size.Width << 32) | (uint)size.Height;

            if (_frames.TryGetValue(key, out var cached)) return cached;

            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            var bytes = (long)size.Width * size.Height * 4;
            _frames[key] = bitmap;
            _frameOrder.Add(key);
            _frameBytes += bytes;

            while (_frameOrder.Count > 1 && _frameBytes > FrameBudgetBytes)
            {
                var oldest = _frameOrder[0];
                _frameOrder.RemoveAt(0);
                if (_frames.TryGetValue(oldest, out var victim))
                {
                    _frames.Remove(oldest);
                    _frameBytes -= (long)victim.Width * victim.Height * 4;
                    victim.Dispose();
                }
            }

            return bitmap;
        }

        /// <summary>把当前画面合成到位图（背景是透明的，仅供预览/调试截图用）。</summary>
        internal Bitmap Compose()
        {
            var size = new Size(Math.Max(1, Width), Math.Max(1, Height));
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            DrawFrame(bitmap, size);
            return bitmap;
        }

        private void DrawFrame(Bitmap target, Size size)
        {
            using var g = Graphics.FromImage(target);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingMode = CompositingMode.SourceOver;
            g.Clear(Color.Transparent);

            if (DrawPlate)
                PaintPlate(g, size);

            PaintContent(g, size, DpiScale * Zoom);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _plateCache?.Dispose();
                _plateCache = null;

                foreach (var bitmap in _frames.Values) bitmap.Dispose();
                _frames.Clear();
                _frameOrder.Clear();
                _frameBytes = 0;

                Acrylic.DeleteRgn(_blurRegion);
                _blurRegion = IntPtr.Zero;
            }

            base.Dispose(disposing);
        }

        private void PaintPlate(Graphics g, Size size)
        {
            // 底板这一层（渐变 + 高光 + 深边 + 描边）画一次要好几毫秒，而它只有"尺寸/主题/透明度"变了才需要重画。
            // 鼠标划过按钮时每帧都要重推一张整窗位图，不缓存的话光底板就把一帧的预算吃完了，悬停看着发粘。
            var themeKey = Themed ? 1 : 0;
            if (_plateCache != null && _plateCacheSize == size && _plateCacheAlpha == Alpha
                && _plateCacheTheme == themeKey && _plateCacheKind == (int)Theme.Kind)
            {
                g.DrawImageUnscaled(_plateCache, 0, 0);
                return;
            }

            _plateCache?.Dispose();
            _plateCache = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            using (var pg = Graphics.FromImage(_plateCache))
            {
                pg.SmoothingMode = SmoothingMode.AntiAlias;
                pg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                pg.CompositingMode = CompositingMode.SourceOver;
                pg.Clear(Color.Transparent);
                DrawPlateCore(pg, size);
            }

            _plateCacheSize = size;
            _plateCacheAlpha = Alpha;
            _plateCacheTheme = themeKey;
            _plateCacheKind = (int)Theme.Kind;
            g.DrawImageUnscaled(_plateCache, 0, 0);
        }

        private Bitmap? _plateCache;
        private Size _plateCacheSize;
        private int _plateCacheAlpha = -1;
        private int _plateCacheTheme = -1;
        private int _plateCacheKind = -1;

        /// <summary>主题/配色换了就把底板缓存作废，下一帧重画。</summary>
        protected void InvalidatePlate()
        {
            _plateCache?.Dispose();
            _plateCache = null;
        }

        private void DrawPlateCore(Graphics g, Size size)
        {
            var radius = RadiusFor(size);
            // 从 0,0 铺满整窗：留半像素的边会让角上露出一条细缝
            var rect = new RectangleF(0f, 0f, size.Width, size.Height);

            using var path = RoundedPath(rect, radius);

            // 跟着主题的窗（主页面、详情面板）用当前配色，其余窗保持原来的白霜
            var pal = Themed ? Theme.P : Theme.Of(ThemeKind.Frost);

            // 底色：半透明的玻璃面，让 DWM 模糊后的壁纸透上来
            var alpha = Alpha;

            // 不透明的那几张（设置、内存、详情）α 必须一路给到 255。
            // UpdateLayeredWindow 的 SourceConstantAlpha=255 时走的是"逐像素 alpha"，
            // 底板自己 α 不到 255，底下桌面的字就真的会透上来 —— 以前 248/226 就是这么漏的。
            // 但整块拉平 255 就没立体感了，所以改用颜色压暗一点代替 alpha 收淡。
            var bottomAlpha = alpha >= 250 ? 255 : Math.Max(60, alpha - 22);
            var bottomColor = alpha >= 250
                ? Color.FromArgb(
                    Math.Max(0, pal.PlateBottom.R - 9),
                    Math.Max(0, pal.PlateBottom.G - 8),
                    Math.Max(0, pal.PlateBottom.B - 6))
                : pal.PlateBottom;

            using (var fill = new LinearGradientBrush(
                new RectangleF(0, 0, size.Width, size.Height),
                Color.FromArgb(alpha, pal.PlateTop),
                Color.FromArgb(bottomAlpha, bottomColor),
                90f))
            {
                g.FillPath(fill, path);
            }

            // 顶部高光：模拟玻璃的一层反光。
            // 整块高度铺满，靠色标自然淡到透明，避免只填"上半块"时在中线留下硬边。
            using (var sheen = new LinearGradientBrush(
                new RectangleF(0, 0, size.Width, size.Height),
                Color.FromArgb(pal.Sheen, 255, 255, 255), Color.FromArgb(0, 255, 255, 255),
                90f))
            {
                g.SetClip(path);
                g.FillRectangle(sheen, 0, 0, size.Width, size.Height);
                g.ResetClip();
            }

            // 四周压一圈深色：上下左右边缘收暗，中间内容区保持原来的霜白（深色主题不压）
            if (DrawDarkEdge && pal.DarkEdge) PaintDarkEdge(g, rect, path, radius, pal.Edge);

            // 内圈细高光：比暗边靠里一点点，保留玻璃的层次
            using (var inner = new Pen(Color.FromArgb(pal.DarkEdge ? 40 : 96, 255, 255, 255), 1f))
            {
                using var innerPath = RoundedPath(RectangleF.Inflate(rect, -1.2f, -1.2f), radius - 1.2f);
                g.DrawPath(inner, innerPath);
            }

            using (var border = new Pen(pal.DarkEdge
                ? Color.FromArgb(175, pal.Edge)
                : Color.FromArgb(190, 255, 255, 255), 1f))
            {
                using var borderPath = RoundedPath(RectangleF.Inflate(rect, -0.5f, -0.5f), radius - 0.5f);
                g.DrawPath(border, borderPath);
            }
        }

        /// <summary>沿圆角内侧画一圈深色窄框，再往内渐淡，做出"边缘深、中间亮"的框。</summary>
        private void PaintDarkEdge(Graphics g, RectangleF rect, GraphicsPath path, float radius, Color edge)
        {
            var zoom = Zoom <= 0 ? 1f : Zoom;
            var solid = Math.Max(2.2f, 3.4f * DpiScale * zoom);
            var fade = Math.Max(3f, 6f * DpiScale * zoom);
            const int steps = 8;
            var step = fade / steps;

            g.SetClip(path);

            // 最外圈：实色深框，边界一眼能看出来
            using (var frame = RoundedPath(RectangleF.Inflate(rect, -solid / 2f, -solid / 2f),
                       Math.Max(1f, radius - solid / 2f)))
            using (var pen = new Pen(Color.FromArgb(205, edge), solid))
                g.DrawPath(pen, frame);

            // 往里渐淡，避免一条硬线
            for (var i = 0; i < steps; i++)
            {
                var inset = solid + step * i + step / 2f;
                var alpha = (int)Math.Round(96 * Math.Pow(1 - i / (float)steps, 1.3));
                using var ring = RoundedPath(RectangleF.Inflate(rect, -inset, -inset),
                    Math.Max(1f, radius - inset));
                using var pen = new Pen(Color.FromArgb(alpha, edge), step);
                g.DrawPath(pen, ring);
            }
            g.ResetClip();
        }

        protected virtual float RadiusFor(Size size)
        {
            var radius = 18f * DpiScale * (Zoom <= 0 ? 1f : Zoom);
            return Math.Min(radius, Math.Min(size.Width, size.Height) / 2f);
        }

        /// <summary>子类在这里画内容（坐标是物理像素，需要自己乘 DpiScale）。</summary>
        protected abstract void PaintContent(Graphics g, Size size, float scale);

        protected static GraphicsPath RoundedPath(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            var d = Math.Max(1f, Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height)));
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected static void TextOut(Graphics g, string text, Font font, Color color, RectangleF rect,
            ContentAlignment align = ContentAlignment.MiddleLeft)
        {
            using var brush = new SolidBrush(color);
            g.DrawString(text, font, brush, rect, FormatFor(align));
        }

        /// <summary>描边/垫底统一用的深色：只在浅色底上撑轮廓，别用纯黑，太硬。</summary>
        protected static readonly Color HaloInk = Color.FromArgb(10, 14, 22);

        /// <summary>
        /// 带一圈深色描边的文字。底板拉到全透时，白字要压在花花绿绿的壁纸上也认得出，
        /// 靠的就是这圈影子（RTSS 的 OSD shadow、Rainmeter 的 StringEffect=Shadow 都是这个思路）。
        /// 八向偏 0.9px 各画一遍：只画上下左右四个方向时，笔画末端缺一块，小字号看着发毛。
        /// </summary>
        protected static void TextOutOutlined(Graphics g, string text, Font font, Color color, RectangleF rect,
            ContentAlignment align, int outlineAlpha)
        {
            if (outlineAlpha > 0 && !string.IsNullOrEmpty(text))
            {
                var f = FormatFor(align);
                using var halo = new SolidBrush(Color.FromArgb(outlineAlpha, HaloInk));
                for (var i = 0; i < 8; i++)
                {
                    g.DrawString(text, font, halo,
                        new RectangleF(rect.X + HaloDx[i], rect.Y + HaloDy[i], rect.Width, rect.Height), f);
                }
            }

            TextOut(g, text, font, color, rect, align);
        }

        // 描边的八个偏移方向：先四个正方向，再四个斜角（斜角略小一点，手写体笔画不会被撑胖）
        private static readonly float[] HaloDx = { 0.9f, -0.9f, 0f, 0f, 0.75f, -0.75f, 0.75f, -0.75f };
        private static readonly float[] HaloDy = { 0f, 0f, 0.9f, -0.9f, 0.75f, 0.75f, -0.75f, -0.75f };

        // 对齐方式只有 9 种，每帧几十次 new StringFormat 纯属给 GC 添活。
        // StringFormat 不是线程安全的，所以按线程缓存（绘制本来都在 UI 线程，自检里偶尔别的线程也算得对）。
        [ThreadStatic] private static StringFormat?[]? _formats;

        private static StringFormat FormatFor(ContentAlignment align)
        {
            var index = align switch
            {
                ContentAlignment.TopLeft => 0,
                ContentAlignment.TopCenter => 1,
                ContentAlignment.TopRight => 2,
                ContentAlignment.MiddleLeft => 3,
                ContentAlignment.MiddleCenter => 4,
                ContentAlignment.MiddleRight => 5,
                ContentAlignment.BottomLeft => 6,
                ContentAlignment.BottomCenter => 7,
                _ => 8,
            };

            _formats ??= new StringFormat?[9];
            var cached = _formats[index];
            if (cached != null) return cached;

            var format = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = (index % 3) switch
                {
                    1 => StringAlignment.Center,
                    2 => StringAlignment.Far,
                    _ => StringAlignment.Near
                },
                LineAlignment = (index / 3) switch
                {
                    0 => StringAlignment.Near,
                    2 => StringAlignment.Far,
                    _ => StringAlignment.Center
                },
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip
            };
            _formats[index] = format;
            return format;
        }
    }
}








