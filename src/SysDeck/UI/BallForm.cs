using System;
using System.Drawing;
using System.Windows.Forms;

namespace SysDeck.UI
{
    /// <summary>
    /// 任务栏里的小圆球（托盘窗）：直接嵌在主任务栏的区域内，随任务栏高度/位置走。
    /// 固定在通知区域左边，不跟着鼠标拖；显示内存占用百分比，外圈按占用比例着色。
    /// 悬停或单击展开主窗，右键有菜单。
    /// </summary>
    public sealed class BallForm : GlassForm
    {
        private const int MinSize = 22;
        private const int MaxSize = 34;
        private const int SidePad = 4;

        private readonly MainForm _main;
        private readonly ContextMenuStrip _menu;
        private readonly ToolTip _tip = new() { InitialDelay = 300, ReshowDelay = 500, AutoPopDelay = 3000 };
        private readonly System.Windows.Forms.Timer _sync;
        private readonly System.Windows.Forms.Timer _hoverExpand;
        private readonly System.Windows.Forms.Timer _topWatch;

        private Font _fValue = new("Noto Sans SC", 12f, FontStyle.Bold);
        private float _fontSize;

        private int _ramPct = -1;
        private int _cpuPct;
        private int _cpuTemp;
        private bool _hover;

        private float _dpi = 1f;

        public BallForm(MainForm main)
        {
            _main = main;

            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Cursor = Cursors.Hand;
            Text = "SysDeck";

            // 球上的菜单也走主题自绘：位置在任务栏上，跟主界面一套观感才不突兀
            _menu = ThemedMenu.Create();
            // 不再放「展开主窗」：鼠标悬停球就会自动展开，菜单里这项是多余的
            _menu.Items.Add(ThemedMenu.ThemeMenu(_main.SetTheme));
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(ThemedMenu.Item("关于 SysDeck", () => _main.ShowAbout()));
            _menu.Items.Add(ThemedMenu.Item("退出", () => _main.ExitApplication()));

            _sync = new System.Windows.Forms.Timer { Interval = 600 };
            _sync.Tick += (_, _) => SyncWithTaskbar();

            // 360 球被点时，它的面板会瞬间盖到任务栏上方；用 120ms 的轻量检查把球重新顶回最上层。
            // （之前是 16ms，等于每秒 60 次 WindowFromPoint，白白占着 CPU 不让系统空闲）
            _topWatch = new System.Windows.Forms.Timer { Interval = 120 };
            _topWatch.Tick += (_, _) => KeepOnTop();

            // 悬停 520ms 就展开（鼠标只是路过不会弹），和 360 加速球一个手感
            _hoverExpand = new System.Windows.Forms.Timer { Interval = 520 };
            _hoverExpand.Tick += (_, _) =>
            {
                _hoverExpand.Stop();
                // 正在用右键菜单时不弹主窗，免得菜单还没点就被遮住
                if (_menu.Visible) return;
                // 主窗已经在台面上时，悬停球只做高亮，不再反复把主窗抢到前面
                if (_hover && !_main.Visible) ExpandRequested?.Invoke(this);
            };

            Load += (_, _) =>
            {
                _dpi = Math.Max(DeviceDpi, Num.WindowDpi(Handle)) / 96f;
                SyncWithTaskbar();
                _sync.Start();
                _topWatch.Start();
            };
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _sync.Stop();
            _topWatch.Stop();
            _hoverExpand.Stop();
            base.OnFormClosed(e);
        }

        /// <summary>单击（不是拖动）时请求展开主窗。</summary>
        public event Action<BallForm>? ExpandRequested;

        /// <summary>球在屏幕上的矩形，展开主窗时按它对齐。</summary>
        public Rectangle AnchorBounds => Bounds;



        // ---------- 与任务栏同步 ----------

        /// <summary>任务栏高度变了、被搬走、explorer 重启，都要跟着重新贴上去。</summary>
        private void SyncWithTaskbar()
        {
            if (!Alive) return;

            var query = Taskbar.Query();
            if (query is not { } taskbar)
            {
                Hide();          // 任务栏自动隐藏或重启中，先让开
                return;
            }

            if (!Visible) Show();

            // 和 360 加速球一样大：大约占任务栏高的 47%（60px 的栏 → 28px）
            var size = Num.Clamp((int)Math.Round(taskbar.Height * 0.47f), MinSize, MaxSize);

            // 默认落在通知区域（托盘图标+时钟）的左边，正好骑在空位上，不压任何图标
            var gap = (int)(6 * _dpi);
            var xMax = taskbar.Right - size - gap;
            if (Taskbar.TrayNotifyRect() is { Width: > 0 } tray)
            {
                // 托盘左边如果有 360 之类的加速球，就停在它左边；它退出后锚点换成托盘左缘，
                // 球会自动向右补上空出来的位置。
                var anchor = Taskbar.BallLeftNearTray(taskbar, tray) ?? tray.Left;
                xMax = Math.Min(xMax, anchor - size - gap);
            }

            var xMin = taskbar.Left + SidePad;

            // 固定靠右：紧贴通知区域左边，不再记忆/拖动
            var x = Num.Clamp(xMax, xMin, Math.Max(xMin, xMax));
            var y = taskbar.Top + (taskbar.Height - size) / 2;

            var target = new Rectangle(x, y, size, size);
            if (Bounds != target)
            {
                Bounds = target;
                Render();
            }

            KeepOnTop();
        }

        /// <summary>
        /// 托盘里别的球（比如 360）展开面板时会盖在我们上面，球看起来就"没了"。
        /// 每次同步检查一下球心那个点最上面是谁，不是自己就重新顶到最前。
        /// </summary>
        private void KeepOnTop()
        {
            if (!Alive || !IsHandleCreated || !Visible) return;

            // 被别的程序（比如 360 球展开面板）顶掉了显示状态，先恢复出来
            if (!IsWindowVisible(Handle))
            {
                Show();
                SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
                Render();
                return;
            }

            var center = new Point(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2);
            var covered = WindowFromPoint(center);
            if (covered == Handle || covered == IntPtr.Zero) return;

            SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            Render();
        }

        private const int HwndTopMost = -1;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        protected override bool ShowWithoutActivation => true;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, int insertAfter, int x, int y, int width, int height, uint flags);

        // ---------- 数值 ----------

        public void UpdateStats(int cpu, int temp, int ram)
        {
            _cpuPct = Num.Clamp(cpu, 0, 100);
            _cpuTemp = Math.Max(0, temp);
            _ramPct = Num.Clamp(ram, 0, 100);

            var cpuText = cpu < 0 ? "CPU 读取中" : $"CPU {_cpuPct}%";
            _tip.SetToolTip(this, temp > 0
                ? $"{cpuText} · {temp}℃\r\n内存 {_ramPct}%"
                : $"{cpuText}\r\n内存 {_ramPct}%");

            if (Alive) Render();
        }

        /// <summary>主窗收起/隐藏时把球的像素立刻重推一遍，避免任务栏重绘时球闪空。</summary>
        public void RefreshPixels()
        {
            if (Alive && IsHandleCreated && Visible) Render();
        }

        protected override float RadiusFor(Size size) => Math.Min(size.Width, size.Height) / 2f;

        protected override bool DrawDarkEdge => false;

        // ---------- 鼠标 ----------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) _menu.Show(this, e.Location);
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) ExpandRequested?.Invoke(this);
            base.OnMouseUp(e);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Render();
            _hoverExpand.Stop();
            _hoverExpand.Start();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            _hoverExpand.Stop();
            Render();
            base.OnMouseLeave(e);
        }

        // ---------- 画面 ----------

        protected override void PaintContent(Graphics g, Size size, float scale)
        {
            g.ScaleTransform(scale, scale);
            var w = size.Width / scale;
            var h = size.Height / scale;

            var pct = Num.Clamp(_ramPct < 0 ? 0 : _ramPct, 0, 100);
            var ringColor = pct >= 85 ? Color.FromArgb(210, 74, 60)
                : pct >= 65 ? Color.FromArgb(200, 128, 24)
                : Color.FromArgb(46, 122, 224);

            var inset = w * 0.055f;
            var ringRect = new RectangleF(inset, inset, w - inset * 2, h - inset * 2);
            using (var back = new Pen(Color.FromArgb(_hover ? 170 : 115, 255, 255, 255), w * 0.065f))
                g.DrawArc(back, ringRect, 0, 360);

            if (pct > 0)
            {
                using var pen = new Pen(ringColor, w * 0.075f);
                g.DrawArc(pen, ringRect, -90, 360f * pct / 100f);
            }

            var valueSize = (float)Math.Round(w * 0.34f, 1);
            if (Math.Abs(valueSize - _fontSize) > 0.6f)
            {
                _fValue.Dispose();
                _fValue = new Font("Noto Sans SC", valueSize, FontStyle.Bold);
                _fontSize = valueSize;
            }

            TextOut(g, _ramPct < 0 ? "--" : pct.ToString(), _fValue, Color.FromArgb(24, 34, 48),
                new RectangleF(0, 0, w, h * 0.94f), ContentAlignment.MiddleCenter);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _sync.Stop();
                _sync.Dispose();
                _topWatch.Stop();
                _topWatch.Dispose();
                _hoverExpand.Stop();
                _hoverExpand.Dispose();
                _tip.Dispose();
                _menu.Dispose();
                _fValue.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}




