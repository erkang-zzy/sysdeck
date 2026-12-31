using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SysDeck.UI
{
    /// <summary>
    /// 玻璃对话框基类：标题栏 + 自绘按钮 + 拖动 + 滚轮。
    /// 分层窗口里放不了子控件，列表、勾选、按钮全部手绘，命中测试自己做。
    /// </summary>
    public abstract class GlassDialog : GlassForm
    {
        protected const float HeaderHeight = 38f;
        protected const float FooterHeight = 48f;
        protected const float RowHeight = 26f;
        private const float ButtonHeight = 28f;

        // 字体整进程共用一套：每个对话框都 new 一遍会白白堆 GDI 句柄，等 GC 才回收
        protected static readonly Font FTitle = new("Noto Serif SC Medium", 11f);
        protected static readonly Font FBody = new("Noto Sans SC", 8.8f);
        protected static readonly Font FBold = new("Noto Sans SC", 8.8f, FontStyle.Bold);
        protected static readonly Font FSemi = new("Noto Sans SC Medium", 8.6f);
        protected static readonly Font FSmall = new("Noto Sans SC", 8.4f);
        protected static readonly Font FTiny = new("Noto Sans SC", 7.8f);
        protected static readonly Font FButton = ButtonFonts.Get(8.6f);

        protected static readonly Color Ink = Color.FromArgb(24, 34, 48);
        protected static readonly Color InkSoft = Color.FromArgb(66, 80, 100);
        protected static readonly Color InkMuted = Color.FromArgb(96, 110, 130);
        protected static readonly Color Accent = Color.FromArgb(46, 122, 224);
        protected static readonly Color AccentSoft = Color.FromArgb(226, 238, 255);

        private sealed class Hot
        {
            public string Key = string.Empty;
            public string Text = string.Empty;
            public RectangleF Rect;
            public bool Primary;
            public bool Enabled = true;
            public float Width = 78f;
        }

        private readonly List<Hot> _buttons = new();
        private readonly RectangleF _closeRect;
        private string _hoverKey = string.Empty;
        private bool _dragging;
        private Point _dragCursor;
        private Point _dragOrigin;

        /// <summary>模态弹窗开着时为 true：置顶重申必须让路，否则 owner 被推成 topmost
        /// 会盖住非 topmost 的模态弹窗——弹窗看不见但模态循环吃掉所有输入，像卡死。</summary>
        private static int _modalCount;   // 只允许 UI 线程增减，Interlocked 是防以后后台弹窗踩坑
        internal static bool ModalOpen => System.Threading.Volatile.Read(ref _modalCount) > 0;
        internal static void PushModal() => System.Threading.Interlocked.Increment(ref _modalCount);
        internal static void PopModal() => System.Threading.Interlocked.Decrement(ref _modalCount);

        /// <summary>唤出本页的窗口（只作多屏居中基准，不建立 Owner 关系）。每次打开时由唤出方更新。</summary>
        internal Control? Invoker;

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);

        /// <summary>
        /// 自动弹页抢前台（P5）：尝试 + 读回 + 日志，不承诺 100%。
        /// 禁钩子/注入/无限重试/TopMost 伪装焦点；失败页面照常显示，不关不藏不重试。
        /// </summary>
        internal static void TryActivateAutomatically(Form page, string entry)
        {
            if (page.IsDisposed || !page.Visible || page.Handle == IntPtr.Zero)
            {
                Core.Diag.Write($"[activate] entry={entry} page={page.GetType().Name} result=条件不满足（无效/未显示）");
                return;
            }
            var fg = GetForegroundWindow();
            uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
            uint curThread = GetCurrentThreadId();
            bool attached = false, attachOk = false, setOk;
            if (fgThread != 0 && fgThread != curThread)
            {
                attached = true;
                attachOk = AttachThreadInput(curThread, fgThread, true);
                try { setOk = SetForegroundWindow(page.Handle); }
                finally { if (attachOk) AttachThreadInput(curThread, fgThread, false); }
            }
            else setOk = SetForegroundWindow(page.Handle);
            var readback = GetForegroundWindow();
            string verdict = !setOk ? "API失败" : readback == page.Handle ? "激活成功" : "未确认";
            int exStyle = GetWindowLong(page.Handle, -20);   // GWL_EXSTYLE，留证 NOACTIVATE 已清除
            Core.Diag.Write($"[activate] entry={entry} page={page.GetType().Name} fg=0x{fg.ToInt64():X} fgThread={fgThread} curThread={curThread} attached={attached} attachOk={attachOk} setOk={setOk} readback=0x{readback.ToInt64():X} exStyle=0x{exStyle:X8} result={verdict}");
        }



        protected string TitleText { get; }
        protected string StatusText { get; set; } = string.Empty;
        protected float LogicalWidth { get; }
        protected float LogicalHeight { get; }
        protected bool Ready { get; private set; }

        protected GlassDialog(string title, float width, float height)
        {
            TitleText = title;
            LogicalWidth = width;
            LogicalHeight = height;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            // 次级弹窗统一在屏幕中央出现；设置面板是独立窗口，仍贴着齿轮定位。
            StartPosition = FormStartPosition.Manual;
            Font = FBody;

            var s = Math.Max(DeviceDpi, Num.WindowDpi(Handle)) / 96f;
            ClientSize = new Size((int)Math.Round(width * s), (int)Math.Round(height * s));

            _closeRect = new RectangleF(width - 32f, 9f, 20f, 20f);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // 以宿主窗口所在屏幕为准居中，避免主窗贴边时弹窗被 CenterParent 顶到角落。
            var screen = Invoker != null ? Screen.FromControl(Invoker) : Owner != null ? Screen.FromControl(Owner) : Screen.FromControl(this);
            var area = screen.WorkingArea;
            Location = new Point(
                area.Left + (area.Width - Width) / 2,
                area.Top + (area.Height - Height) / 2);
        }

        /// <summary>子类布局完成后调用：允许绘制并设置玻璃底透明度。</summary>
        protected void FinishInit(int tint = 248)
        {
            Ready = true;
            TintAlpha = tint;
        }

        protected float UiScale => DpiScale * Zoom;

        /// <summary>当前鼠标悬停的命中键（子类画 hover 用）。</summary>
        protected string HoverKey => _hoverKey;

        protected RectangleF ListArea => new(14f, HeaderHeight, LogicalWidth - 28f,
            LogicalHeight - HeaderHeight - FooterHeight);

        // ---------- 按钮 ----------

        protected void AddButton(string key, string text, bool primary = false, float width = 78f, bool enabled = true)
        {
            _buttons.Add(new Hot { Key = key, Text = text, Primary = primary, Width = width, Enabled = enabled });
        }

        protected void SetButtonEnabled(string key, bool enabled)
        {
            foreach (var button in _buttons)
                if (button.Key == key) button.Enabled = enabled;
        }

        protected void SetButtonText(string key, string text)
        {
            foreach (var button in _buttons)
                if (button.Key == key) button.Text = text;
        }

        private void LayoutButtons()
        {
            var x = LogicalWidth - 14f;
            for (var i = _buttons.Count - 1; i >= 0; i--)
            {
                var button = _buttons[i];
                x -= button.Width;
                button.Rect = new RectangleF(x, LogicalHeight - 14f - ButtonHeight, button.Width, ButtonHeight);
                x -= 8f;
            }
        }

        // ---------- 绘制 ----------

        protected override void PaintContent(Graphics g, Size size, float scale)
        {
            if (!Ready) return;

            g.ScaleTransform(scale, scale);

            DrawHeader(g);
            DrawBody(g);
            DrawFooter(g);
        }

        private void DrawHeader(Graphics g)
        {
            TextOut(g, TitleText, FTitle, Ink, new RectangleF(16f, 6f, LogicalWidth - 60f, 26f));

            using (var path = RoundedPath(RectangleF.Inflate(_closeRect, -0.5f, -0.5f), 6f))
            {
                using (var fill = new SolidBrush(Color.FromArgb(_hoverKey == "close" ? 150 : 90, 40, 60, 86)))
                    g.FillPath(fill, path);
            }

            // 关闭叉
            var c = new PointF(_closeRect.X + _closeRect.Width / 2f, _closeRect.Y + _closeRect.Height / 2f);
            using (var pen = new Pen(Color.FromArgb(220, 44, 60, 82), 1.6f))
            {
                g.DrawLine(pen, c.X - 4.5f, c.Y - 4.5f, c.X + 4.5f, c.Y + 4.5f);
                g.DrawLine(pen, c.X + 4.5f, c.Y - 4.5f, c.X - 4.5f, c.Y + 4.5f);
            }

            using var hair = new Pen(Color.FromArgb(70, 120, 140, 168), 1f);
            g.DrawLine(hair, 14f, HeaderHeight - 2f, LogicalWidth - 14f, HeaderHeight - 2f);
        }

        private void DrawFooter(Graphics g)
        {
            using (var hair = new Pen(Color.FromArgb(70, 120, 140, 168), 1f))
                g.DrawLine(hair, 14f, LogicalHeight - FooterHeight + 2f, LogicalWidth - 14f, LogicalHeight - FooterHeight + 2f);

            if (StatusText.Length > 0)
            {
                var statusRect = new RectangleF(16f, LogicalHeight - 14f - ButtonHeight, LogicalWidth - 120f, ButtonHeight);
                TextOut(g, StatusText, FSmall, InkSoft, statusRect);
            }

            LayoutButtons();

            foreach (var button in _buttons)
            {
                var hover = _hoverKey == button.Key;
                using var path = RoundedPath(RectangleF.Inflate(button.Rect, -0.5f, -0.5f), 9f);
                using (var fill = new SolidBrush(Fill(button, hover)))
                    g.FillPath(fill, path);
                using (var border = new Pen(button.Primary
                            ? Color.FromArgb(255, 120, 176, 246)
                            : Color.FromArgb(180, 255, 255, 255), 1f))
                    g.DrawPath(border, path);

                var color = !button.Enabled
                    ? InkMuted
                    : button.Primary ? Accent : Ink;
                TextOut(g, button.Text, FButton, color, button.Rect, ContentAlignment.MiddleCenter);
            }
        }

        private Color Fill(Hot button, bool hover)
        {
            if (!button.Enabled) return Color.FromArgb(90, 255, 255, 255);
            if (button.Primary) return Color.FromArgb(hover ? 255 : 226, AccentSoft);
            return Color.FromArgb(hover ? 232 : 186, 255, 255, 255);
        }

        protected abstract void DrawBody(Graphics g);

        // ---------- 列表辅助 ----------

        protected void FillRow(Graphics g, RectangleF rect, bool hover, bool selected)
        {
            if (!hover && !selected) return;

            using var path = RoundedPath(RectangleF.Inflate(rect, 0f, -1f), 6f);
            using var fill = new SolidBrush(selected
                ? Color.FromArgb(70, Accent)
                : Color.FromArgb(52, 60, 84, 112));
            g.FillPath(fill, path);
        }

        protected void DrawCheck(Graphics g, RectangleF box, bool on)
        {
            using var path = RoundedPath(box, 4f);
            using (var fill = new SolidBrush(on ? Accent : Color.FromArgb(80, 255, 255, 255)))
                g.FillPath(fill, path);

            if (!on)
            {
                using var border = new Pen(Color.FromArgb(120, 96, 118, 146), 1f);
                g.DrawPath(border, path);
            }
            else
            {
                using var pen = new Pen(Color.FromArgb(255, 255, 255, 250), 1.6f);
                g.DrawLine(pen, box.X + 3.1f, box.Y + 7.2f, box.X + 6f, box.Y + 10.1f);
                g.DrawLine(pen, box.X + 6f, box.Y + 10.1f, box.X + 10.6f, box.Y + 3.7f);
            }
        }

        protected void DrawScrollbar(Graphics g, RectangleF track, int total, int visible, int offset)
        {
            if (total <= visible || total <= 0) return;

            var ratio = Math.Max(0.12f, visible / (float)total);
            var thumbHeight = Math.Max(24f, track.Height * ratio);
            var maxOffset = Math.Max(1, total - visible);
            var y = track.Y + (track.Height - thumbHeight) * (offset / (float)maxOffset);

            using (var back = new SolidBrush(Color.FromArgb(60, 96, 118, 146)))
                g.FillRectangle(back, track.X, track.Y, track.Width, track.Height);

            using var thumb = RoundedPath(new RectangleF(track.X, y, track.Width, thumbHeight), track.Width / 2f);
            using var brush = new SolidBrush(Color.FromArgb(150, 60, 84, 112));
            g.FillPath(brush, thumb);
        }

        protected static int WheelStep(int delta) => delta > 0 ? -3 : 3;

        // ---------- 交互 ----------

        private PointF ToLogical(Point p) => new(p.X / UiScale, p.Y / UiScale);

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && BeginResize(e.Location)) return;

            if (e.Button != MouseButtons.Left || !Ready)
            {
                base.OnMouseDown(e);
                return;
            }

            var p = ToLogical(e.Location);
            _hoverKey = HitKey(p);

            if (_closeRect.Contains(p))
            {
                Render();
                Close();
                return;
            }

            foreach (var button in _buttons)
            {
                if (!button.Rect.Contains(p)) continue;

                _hoverKey = button.Key;
                Render();

                if (button.Enabled) Execute(button.Key);
                return;
            }

            if (p.Y > HeaderHeight)
            {
                OnBodyClick(p);
                return;
            }

            _dragging = true;
            _dragCursor = Cursor.Position;
            _dragOrigin = Location;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (Resizing)
            {
                ResizeToCursor();
                return;
            }

            if (_dragging)
            {
                var delta = Cursor.Position;
                Location = new Point(_dragOrigin.X + (delta.X - _dragCursor.X), _dragOrigin.Y + (delta.Y - _dragCursor.Y));
                base.OnMouseMove(e);
                return;
            }

            if (!Ready)
            {
                base.OnMouseMove(e);
                return;
            }

            UpdateResizeCursor(e.Location);

            var key = HitKey(ToLogical(e.Location));
            if (key != _hoverKey)
            {
                _hoverKey = key;
                Cursor = key.Length > 0 ? Cursors.Hand : Cursors.Default;
                Render();
            }

            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (Resizing)
            {
                EndResize();
                base.OnMouseUp(e);
                return;
            }

            _dragging = false;
            if (_hoverKey.Length > 0 && HitKey(ToLogical(e.Location)) != _hoverKey)
            {
                _hoverKey = string.Empty;
                Render();
            }

            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoverKey.Length > 0)
            {
                _hoverKey = string.Empty;
                Cursor = Cursors.Default;
                Render();
            }

            base.OnMouseLeave(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (Ready) OnScroll(WheelStep(e.Delta));
            base.OnMouseWheel(e);
        }

        /// <summary>滚轮：正数向下。</summary>
        protected virtual void OnScroll(int step) { }

        /// <summary>内容区点击（逻辑坐标）。</summary>
        protected virtual void OnBodyClick(PointF p) { }

        protected virtual void Execute(string key) { }

        private string HitKey(PointF p)
        {
            if (_closeRect.Contains(p)) return "close";

            foreach (var button in _buttons)
                if (button.Rect.Contains(p)) return button.Key;

            return HitArea(p);
        }

        protected virtual string HitArea(PointF p) => string.Empty;
    }
}




