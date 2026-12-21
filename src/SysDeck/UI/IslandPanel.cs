using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>详情面板要显示的一组数（主窗每次采样后提供）。</summary>
    internal struct IslandData
    {
        public int Cpu;
        public int Ram;
        public int Gpu;
        public double RamUsedGb;
        public double RamTotalGb;
        public int UptimeHours;
    }

    /// <summary>
    /// 点小长条后展开的详情面板：上面一行三块主操作（清缓存 / 内存优化 / 退出），
    /// 中间是原来设置页里的全部设置（显示内容、置顶 / 开机自启 / 放至托盘 / 检查更新 两行两列、
    /// 主题、透明度），最底一行物理内存 / 运行时长。
    /// 一键加速不在这里：它是小长条右侧那颗火箭。底板跟着主题走，默认暖砂。
    /// </summary>
    public sealed class IslandPanel : GlassForm
    {
        // ---------- 布局（逻辑像素） ----------
        private const float WidthLogical = 352f;
        private const float HeightLogical = 602f;
        private const float PadX = 16f;

        // 右侧竖排栏：透明度竖滑条 + 竖写的说明字。内容区到 ContentRight 为止，别压上去
        private const float RailWidth = 44f;
        private const float ContentRight = WidthLogical - RailWidth;
        private const float RailTop = 94f;
        private const float RailBottom = 508f;

        private const float TitleTop = 4f;
        private const float ActionTop = 30f;
        private const float ActionCellH = 52f;
        private const float ActionInset = 14f;
        private const float ActionGapX = 8f;

        private const float Sep1Y = 90f;
        private const float Sec1Top = 94f;
        private const float ChipTop = 112f;
        private const float ChipH = 24f;
        private const float ChipGapY = 5f;
        private const float ChipGapX = 6f;

        // 置顶 / 开机自启 / 放至托盘 / 检查更新：两行两列
        private const float Sep2Y = 202f;
        private const float GridTop = 208f;
        private const float GridCellH = 28f;
        private const float GridGapX = 8f;
        private const float GridGapY = 6f;

        // 自动清理：标题 + 开关一行，阈值一行，间隔一行
        private const float Sep3Y = 278f;

        // 鼠标穿透：标题 + 三档（全程关闭 / 全程开启 / 智能穿透）
        private const float PtTitleTop = 282f;
        private const float PtSegTop = 300f;
        private const float PtSegH = 26f;

        private const float Sep3bY = 334f;
        private const float AutoTitleTop = 338f;
        private const float AutoPctTop = 362f;
        private const float AutoMinTop = 392f;
        private const float AutoChipH = 24f;
        private const float AutoLabelW = 46f;

        private const float Sep4Y = 424f;
        private const float Sec3Top = 428f;
        private const float SegTop = 444f;
        private const float SegH = 26f;

        // 任务栏外观：四个档位（关 / 全透明 / 模糊 / 亚克力）
        private const float Sep4bY = 476f;
        private const float TbTitleTop = 480f;
        private const float TbSegTop = 498f;
        private const float TbSegH = 26f;

        private const float Sep5Y = 532f;
        private const float InfoTop = 538f;
        private const float InfoH = 22f;
        // ---------- 热区编号 ----------
        private const int HitNone = -1;
        private const int HitClose = 6;
        private const int HitTopMost = 20;
        private const int HitAutoStart = 21;
        private const int HitToTray = 22;
        private const int HitCheckUpdate = 23;
        private const int HitThemeBase = 30;
        private const int HitSlider = 40;
        private const int HitChipBase = 50;
        private const int HitAutoClean = 24;
        private const int HitAutoPctBase = 60;
        private const int HitAutoMinBase = 70;
        private const int HitTaskbarBase = 80;
        private const int HitPenetrateBase = 90;

        private static readonly int[] PctSteps = { 85, 90, 95 };
        private static readonly int[] MinSteps = { 15, 30, 60 };

        private static readonly string[] ActionLabels = { "清缓存", "内存优化", "退出" };

        /// <summary>上面一行只有三块：0 清缓存(刷子) / 1 内存优化 / 2 退出(电源)。</summary>
        private const int ActionCount = 3;

        private static int GlyphFor(int slot) => slot switch
        {
            0 => 2,
            1 => 1,
            _ => 5
        };

        private sealed record Chip(string Key, string Text, Func<bool> Get, Action<bool> Set);

        private readonly MainForm _main;
        private readonly List<Chip> _chips = new();
        private readonly RectangleF[] _chipRects = new RectangleF[8];
        private readonly RectangleF[] _segRects = new RectangleF[3];
        private readonly RectangleF[] _tbSegRects = new RectangleF[4];

        private readonly Font _fTitle = new("Noto Sans SC Medium", 8.8f, FontStyle.Bold);
        private readonly Font _fSection = new("Noto Sans SC Medium", 8.2f);
        private readonly Font _fChip = new("Noto Sans SC Medium", 8.5f);
        private readonly Font _fRow = new("Noto Sans SC Medium", 8.8f);
        private readonly Font _fVersion = new("Noto Sans SC Light", 7.4f);

        /// <summary>说明小字（穿透档位的含义那类）：比 _fVersion 略粗一档，浅底上才看得清。</summary>
        private readonly Font _fHint = new("Noto Sans SC Medium", 7.6f);
        private readonly Font _fAction = new("Noto Sans SC", 8.6f, FontStyle.Bold);

        private readonly Timer _refresh;
        private readonly Timer _watch;

        private bool _closing;
        private bool _draggingSlider;
        private int _hover = HitNone;
        private int _press = HitNone;
        private int _outsideSince;
        private long _lastApply;

        // ---------- 点面板外面立刻收 ----------
        // 面板是 WS_EX_NOACTIVATE，压根不会被激活，所以收不到 Deactivate。
        // 一开始用的是 WH_MOUSE_LL 全局钩子：判定是对的，但每一次鼠标移动都要回一趟 UI 线程，
        // 鼠标划过面板就发粘、发卡。改成每 40ms 看一眼左键状态：没有任何全局钩子，
        // 开销可以忽略，慢于 40ms 的点击（人手极限也快不过这个）都抓得住。
        private const int VkLButton = 0x01;
        private const int VkRButton = 0x02;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vk);

        private bool _lastLeftDown;

        /// <summary>点面板自己、或者点回小长条，都不算"点外面"。</summary>
        private bool ClickIsInside(Point screen)
        {
            if (Bounds.Contains(screen)) return true;
            return _main.MiniBounds is Rectangle mini && mini.Contains(screen);
        }

        /// <summary>这一下按在别处了吗；是就把面板关掉。轮询和自检都走这一条。</summary>
        internal bool CloseIfPressedOutside()
        {
            if (ClickIsInside(Cursor.Position)) return false;
            ClosePanel();
            return true;
        }

        /// <summary>设计尺寸（物理像素）；首次显示时 WinForms 可能再放大一次，外面用它拉回来。</summary>
        public Size DesignSize { get; }

        public IslandPanel(MainForm main)
        {
            _main = main;

            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;              // 浮动面板：展开期间压在别的窗口上面
            Cursor = Cursors.Hand;
            Text = "系统状态";

            BuildChips();

            var s = main.ScaleFactor <= 0 ? 1f : main.ScaleFactor;
            DesignSize = new Size(
                (int)Math.Round(WidthLogical * s),
                (int)Math.Round(HeightLogical * s));
            ClientSize = DesignSize;
            Relayout();

            _refresh = new Timer { Interval = 900 };
            _refresh.Tick += (_, _) => Core.Probe.Run("PanelRefresh", () => { if (Alive) Render(); });

            // 鼠标离开面板一会儿就自己收；正在拖滑条、或者刚点了检查更新时不收
            _watch = new Timer { Interval = 40 };
            _watch.Tick += (_, _) =>
            {
                if (_closing || !Alive) return;

                // 点面板外面立刻收：左键或右键刚按下的这一拍，位置在面板和长条之外就直接关，
                // 不再等 1.1 秒的离开判定。只看"按下沿"，按住拖动不会误关。
                var down = (GetAsyncKeyState(VkLButton) & 0x8000) != 0
                           || (GetAsyncKeyState(VkRButton) & 0x8000) != 0;
                var pressedNow = down && !_lastLeftDown;
                _lastLeftDown = down;
                if (pressedNow && !_draggingSlider && CloseIfPressedOutside()) return;

                if (_draggingSlider) return;

                // 鼠标在面板上、或者回到小长条上都不算离开：两者之间来回移动不该把面板关掉
                var cursor = Cursor.Position;
                if (ClickIsInside(cursor)) { _outsideSince = 0; return; }
                if (_outsideSince == 0) { _outsideSince = Environment.TickCount; return; }
                if (unchecked(Environment.TickCount - _outsideSince) >= 1100) ClosePanel();
            };
        }

        private void BuildChips()
        {
            var st = _main.Settings;
            _chips.Clear();
            _chips.Add(new Chip("cpu", "CPU", () => st.ShowCpu, v => _main.SetDisplayOption("cpu", v)));
            _chips.Add(new Chip("gpu", "GPU", () => st.ShowGpu, v => _main.SetDisplayOption("gpu", v)));
            _chips.Add(new Chip("ram", "内存占用", () => st.ShowRam, v => _main.SetDisplayOption("ram", v)));
            _chips.Add(new Chip("vram", "显存占用", () => st.ShowVram, v => _main.SetDisplayOption("vram", v)));
            _chips.Add(new Chip("net", "网络流量", () => st.ShowNetwork, v => _main.SetDisplayOption("net", v)));
            _chips.Add(new Chip("disk", "磁盘占用", () => st.ShowDisk, v => _main.SetDisplayOption("disk", v)));
            _chips.Add(new Chip("fps", "FPS 帧率", () => st.ShowFps, v => _main.SetDisplayOption("fps", v)));
            _chips.Add(new Chip("latency", "网络延迟", () => st.ShowLatency, v => _main.SetDisplayOption("latency", v)));
        }

        protected override bool DrawPlate => true;

        protected override bool Themed => true;

        protected override float Zoom => 1f;

        protected override float RadiusFor(Size size) =>
            Math.Min(11f * DpiScale, Math.Min(size.Width, size.Height) / 2f);

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE：点按钮也不抢前台焦点
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW：不进 Alt+Tab
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _refresh.Start();
            _watch.Start();
        }

        /// <summary>主动收起（点右上角那一横、点了别的窗口、或外面要关它时用）。</summary>
        public void ClosePanel()
        {
            if (_closing || IsDisposed || Disposing) return;
            _closing = true;
            _refresh.Stop();
            _watch.Stop();
            Close();
        }

        /// <summary>换主题后由主窗叫一声，整块面板按新配色重画一遍。</summary>
        internal void Repaint() => Render();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _refresh.Dispose();
                _watch.Dispose();
                _fTitle.Dispose();
                _fSection.Dispose();
                _fChip.Dispose();
                _fRow.Dispose();
                _fVersion.Dispose();
            _fHint.Dispose();
                _fAction.Dispose();
            }

            base.Dispose(disposing);
        }

        // ---------- 布局 ----------

        private static RectangleF CloseRect(float w) => new(w - 38f, TitleTop, 24f, 18f);

        private static RectangleF ActionRect(int index)
        {
            const float cellW = (ContentRight - ActionInset * 2f - ActionGapX * (ActionCount - 1)) / ActionCount;
            return new RectangleF(
                ActionInset + index * (cellW + ActionGapX),
                ActionTop,
                cellW, ActionCellH);
        }

        /// <summary>设置四项：两行两列（0 置顶 / 1 开机自启 / 2 放至托盘 / 3 检查更新）。</summary>
        private static RectangleF SettingCellRect(int index)
        {
            const float cellW = (ContentRight - PadX * 2f - GridGapX) / 2f;
            var col = index % 2;
            var row = index / 2;
            return new RectangleF(
                PadX + col * (cellW + GridGapX),
                GridTop + row * (GridCellH + GridGapY),
                cellW, GridCellH);
        }

        /// <summary>自动清理的阈值 / 间隔小块（每行三块，文字标签占 AutoLabelW）。</summary>
        private static RectangleF AutoChipRect(float top, int index)
        {
            var left = PadX + AutoLabelW;
            var cellW = (ContentRight - PadX - left - ChipGapX * 2f) / 3f;
            return new RectangleF(left + index * (cellW + ChipGapX), top, cellW, AutoChipH);
        }

        private static RectangleF AutoSwitchRect =>
            new(ContentRight - PadX - 32f, AutoTitleTop + 3f, 32f, 17f);

        private static RectangleF ChipRect(int index)
        {
            const float colW = (ContentRight - PadX * 2f - ChipGapX * 2f) / 3f;
            var col = index % 3;
            var row = index / 3;
            return new RectangleF(
                PadX + col * (colW + ChipGapX),
                ChipTop + row * (ChipH + ChipGapY),
                colW, ChipH);
        }

        private static RectangleF SegRect(int index)
        {
            const float w = (ContentRight - PadX * 2f - 16f) / 3f;
            return new RectangleF(PadX + index * (w + 8f), SegTop, w, SegH);
        }

        private static RectangleF TbSegRect(int index)
        {
            const float gap = 6f;
            var w = (ContentRight - PadX * 2f - gap * 3f) / 4f;
            return new RectangleF(PadX + index * (w + gap), TbSegTop, w, TbSegH);
        }

        /// <summary>右侧竖滑条：低透明度在下、高在上。</summary>
        private static RectangleF RailTrack => new(WidthLogical - 34f, RailTop, 8f, RailBottom - RailTop);

        // ---------- 画面 ----------

        protected override void PaintContent(Graphics g, Size size, float scale)
        {
            if (size.Width <= 0 || size.Height <= 0) return;

            g.ScaleTransform(scale, scale);
            var w = size.Width / scale;
            var h = size.Height / scale;
            var pal = Theme.P;
            var data = _main.GetIslandData();

            // 标题 + 右上角的收起横线
            TextOut(g, "系统状态", _fTitle, pal.TextStrong,
                new RectangleF(PadX, TitleTop, 120f, 18f), ContentAlignment.MiddleLeft);

            var close = CloseRect(w);
            if (_hover == HitClose)
            {
                using var hoverPath = RoundedPath(close, 5f);
                using var hoverFill = new SolidBrush(Color.FromArgb(46, 255, 255, 255));
                g.FillPath(hoverFill, hoverPath);
            }
            using (var dash = new Pen(Color.FromArgb(_hover == HitClose ? 240 : 170, pal.TextBody), 1.6f))
                g.DrawLine(dash, close.Left + 7f, close.Top + close.Height / 2f, close.Right - 7f, close.Top + close.Height / 2f);

            // 三项主操作（一行三块，做大）
            for (var i = 0; i < ActionCount; i++) DrawAction(g, i, pal);

            DrawDivider(g, Sep1Y, pal);

            // 显示内容：8 个勾选块，三列
            TextOut(g, "显示内容", _fSection, pal.TextMuted, new RectangleF(PadX, Sec1Top, 200f, 14f));
            for (var i = 0; i < _chips.Count; i++) DrawChip(g, i, pal);

            DrawDivider(g, Sep2Y, pal);

            // 设置四项：两行两列（三个小开关 + 一个检查更新按钮）
            for (var i = 0; i < 4; i++) DrawSettingCell(g, i, pal);

            DrawDivider(g, Sep3Y, pal);

            // 鼠标穿透：全程关闭 / 全程开启 / 智能穿透
            TextOut(g, "鼠标穿透", _fSection, pal.TextMuted, new RectangleF(PadX, PtTitleTop, 200f, 14f));
            var ptHint = PtHint(AppSettings.PenetrateClamp(_main.Settings.PenetrateMode));
            if (ptHint.Length > 0)
                TextOut(g, ptHint, _fHint, pal.TextMuted,
                    new RectangleF(WidthLogical - PadX - RailWidth - 6f - 230f, PtTitleTop, 230f, 14f), ContentAlignment.TopRight);
            DrawPenetrateSegments(g, pal);

            DrawDivider(g, Sep3bY, pal);

            // 自动清理：阈值 + 间隔，和内存优化页那份设置是同一组键
            DrawAutoClean(g, pal);

            DrawDivider(g, Sep4Y, pal);

            // 外观：主题（透明度已经挪到右侧竖栏）
            TextOut(g, "外观", _fSection, pal.TextMuted, new RectangleF(PadX, Sec3Top, 200f, 14f));
            DrawSegments(g, pal);

            DrawDivider(g, Sep4bY, pal);

            // 任务栏：关 / 全透明 / 模糊 / 亚克力
            TextOut(g, "任务栏", _fSection, pal.TextMuted, new RectangleF(PadX, TbTitleTop, 200f, 14f));
            var tbHint = TaskbarGlass.Supported ? _main.TaskbarHint() : "仅 Win11 支持";
            if (tbHint.Length > 0)
                TextOut(g, tbHint, _fVersion, pal.TextFaint,
                    new RectangleF(WidthLogical - PadX - RailWidth - 6f - 190f, TbTitleTop, 190f, 14f), ContentAlignment.TopRight);
            DrawTaskbarSegments(g, pal);

            DrawDivider(g, Sep5Y, pal);

            var mem = data.RamTotalGb > 0.1
                ? $"物理内存 {data.RamUsedGb:0.0} / {data.RamTotalGb:0.0} GB"
                : "物理内存 --";
            TextOut(g, $"{mem}　·　运行 {data.UptimeHours} 小时", _fChip, pal.TextMuted,
                new RectangleF(PadX, InfoTop, ContentRight - PadX * 2f, InfoH), ContentAlignment.MiddleCenter);

            DrawOpacityRail(g, pal);

            // 版本号压在页脚正中：原来贴右下角会被圆角切掉半个字
            TextOut(g, "v" + Updater.VersionText, _fVersion, pal.TextFaint,
                new RectangleF(PadX, h - 17f, ContentRight - PadX * 2f, 12f), ContentAlignment.MiddleCenter);
        }

        /// <summary>
        /// 浮雕卡片：底下垫一层浅影、面上铺一道上亮下暗的渐变、顶边提一笔高光、底边压一道暗线。
        /// 一眼就能看出"这里是能点的"，又不至于像贴了块实心底色。
        /// </summary>
        internal static void DrawEmboss(Graphics g, RectangleF rect, float radius, Palette pal,
            bool lit, bool active = true, Color? accent = null)
        {
            // 布局没算完时热区还是 0 宽 0 高：渐变刷碰上零矩形会直接抛异常
            if (rect.Width <= 0.5f || rect.Height <= 0.5f) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 底影：往下错一点，卡片就"浮"起来了
            using (var shadowPath = RoundedPath(new RectangleF(rect.X, rect.Y + 1.4f, rect.Width, rect.Height), radius))
            using (var shadow = new SolidBrush(Color.FromArgb(active ? (pal.Light ? 26 : 64) : 12, pal.Edge)))
                g.FillPath(shadow, shadowPath);

            using var path = RoundedPath(rect, radius);

            var top = accent.HasValue
                ? Blend(accent.Value, Color.White, lit ? 0.20f : 0.12f)
                : Color.FromArgb(active ? (lit ? 152 : 108) : 48, 255, 255, 255);
            var bottom = accent.HasValue
                ? Blend(accent.Value, Color.Black, 0.16f)
                : Color.FromArgb(active ? (lit ? 8 : 18) : 0, 0, 0, 0);

            using (var fill = new LinearGradientBrush(
                       new RectangleF(rect.X, rect.Y - 0.5f, rect.Width, rect.Height + 1f), top, bottom, 90f))
                g.FillPath(fill, path);

            // 顶部高光 + 底部暗线：浮雕的成败就看这两笔
            using (var hi = new Pen(Color.FromArgb(pal.Light ? 205 : 54, 255, 255, 255), 1f))
                g.DrawLine(hi, rect.X + radius, rect.Y + 0.6f, rect.Right - radius, rect.Y + 0.6f);
            using (var lo = new Pen(Color.FromArgb(pal.Light ? 26 : 88, 0, 0, 0), 1f))
                g.DrawLine(lo, rect.X + radius, rect.Bottom - 0.6f, rect.Right - radius, rect.Bottom - 0.6f);

            using var border = new Pen(
                accent.HasValue
                    ? Color.FromArgb(210, accent.Value)
                    : Color.FromArgb(lit ? pal.LineHover : pal.LineIdle, pal.Light ? pal.Edge : Color.White), 1f);
            g.DrawPath(border, path);
        }

        private static Color Blend(Color a, Color b, float k)
        {
            k = Num.Clamp(k, 0f, 1f);
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * k),
                (int)Math.Round(a.R + (b.R - a.R) * k),
                (int)Math.Round(a.G + (b.G - a.G) * k),
                (int)Math.Round(a.B + (b.B - a.B) * k));
        }

        private static void DrawDivider(Graphics g, float y, Palette pal)
        {
            using var line = new Pen(pal.Divider, 1f);
            g.DrawLine(line, PadX, y, ContentRight - PadX, y);
        }

        private void DrawAction(Graphics g, int index, Palette pal)
        {
            var rect = ActionRect(index);
            var lit = index == _hover;

            DrawEmboss(g, rect, 9f, pal, lit, true);

            var iconColor = Color.FromArgb(lit ? 255 : 226, pal.CellIcon);
            var textColor = Color.FromArgb(lit ? 255 : 240, pal.CellText);

            const float iconSize = 24f;
            var icon = new RectangleF(rect.X + (rect.Width - iconSize) / 2f, rect.Y + 7f, iconSize, iconSize);
            Glyph.Draw(g, GlyphFor(index), icon, iconColor, 1.5f);

            TextOut(g, ActionLabels[index], _fAction, textColor,
                new RectangleF(rect.X, rect.Y + 33f, rect.Width, 15f), ContentAlignment.MiddleCenter);
        }

        /// <summary>
        /// 设置区的一格：0 置顶 / 1 开机自启 / 2 放至托盘 是小开关（整格可点，开关在右边），
        /// 3 检查更新是按钮（整格可点，文字居中）。
        /// </summary>
        private void DrawSettingCell(Graphics g, int index, Palette pal)
        {
            var rect = SettingCellRect(index);
            var lit = _hover == SettingHit(index);

            DrawEmboss(g, rect, 8f, pal, lit, true);

            if (index == 3)
            {
                TextOut(g, "检查更新", _fChip, lit ? pal.AccentText : pal.CellText,
                    new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), ContentAlignment.MiddleCenter);
                return;
            }

            var on = index switch
            {
                0 => _main.IsTopMost,
                1 => AutoStart.IsEnabled(),
                _ => _main.IsBallMode         // 只有真收成了托盘球才算"在托盘里"
            };

            var text = index switch
            {
                0 => "置顶",
                1 => "开机自启",
                _ => "放至托盘"
            };

            TextOut(g, text, _fChip, on ? pal.CellText : Color.FromArgb(205, pal.CellText),
                new RectangleF(rect.X + 10f, rect.Y, rect.Width - 56f, rect.Height), ContentAlignment.MiddleLeft);

            // 小开关：32×17，比设置页原来那条 38×20 收一号，好塞进两列
            const float swW = 32f, swH = 17f;
            var sw = new RectangleF(rect.Right - 9f - swW, rect.Y + (rect.Height - swH) / 2f, swW, swH);
            DrawSmallSwitch(g, sw, on, lit, pal);
        }

        private static int SettingHit(int index) => index switch
        {
            0 => HitTopMost,
            1 => HitAutoStart,
            2 => HitToTray,
            _ => HitCheckUpdate
        };

        private void DrawChip(Graphics g, int index, Palette pal)
        {
            var rect = _chipRects[index];
            var on = _chips[index].Get();
            var lit = _hover == HitChipBase + index;

            DrawEmboss(g, rect, 8f, pal, lit, true);

            // 左边一个小方块：勾上就填强调色
            var box = new RectangleF(rect.X + 7f, rect.Y + (rect.Height - 13f) / 2f, 13f, 13f);
            using (var path = RoundedPath(box, 4f))
            {
                using (var fill = new SolidBrush(on ? pal.Accent : Color.FromArgb(0, 0, 0, 0)))
                    g.FillPath(fill, path);
                using var border = new Pen(on ? pal.Accent : Color.FromArgb(150, pal.TextMuted), 1.1f);
                g.DrawPath(border, path);
            }

            if (on)
            {
                using var pen = new Pen(pal.AccentText, 1.5f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawLine(pen, box.X + 3.1f, box.Y + 6.9f, box.X + 5.7f, box.Y + 9.6f);
                g.DrawLine(pen, box.X + 5.7f, box.Y + 9.6f, box.X + 10f, box.Y + 3.5f);
            }

            TextOut(g, _chips[index].Text, _fChip, on ? pal.ChipText : Color.FromArgb(190, pal.ChipText),
                new RectangleF(rect.X + 24f, rect.Y, rect.Width - 28f, rect.Height), ContentAlignment.MiddleLeft);
        }

        private void DrawSegments(Graphics g, Palette pal)
        {
            for (var i = 0; i < 3; i++)
            {
                var rect = _segRects[i];
                var kind = (ThemeKind)i;
                var selected = Theme.Kind == kind;
                var lit = _hover == HitThemeBase + i;

                DrawEmboss(g, rect, 8f, pal, lit, true, selected ? pal.Accent : (Color?)null);

                // 文字整体（色点 + 名称）在格子里居中，别贴着左边
                var name = Theme.NameOf(kind);
                var textW = g.MeasureString(name, _fChip, PointF.Empty, StringFormat.GenericTypographic).Width;
                const float dotSize = 8f;
                const float gap = 6f;
                var startX = rect.X + (rect.Width - (dotSize + gap + textW)) / 2f;

                // 每个主题左边点一个小圆：直观看到这套主题的主色
                var dot = new RectangleF(startX, rect.Y + rect.Height / 2f - dotSize / 2f, dotSize, dotSize);
                var dotColor = i switch
                {
                    1 => Color.FromArgb(255, 168, 72),
                    2 => Color.FromArgb(198, 116, 74),
                    _ => Color.FromArgb(46, 122, 224)
                };
                using (var d = new SolidBrush(dotColor))
                    g.FillEllipse(d, dot);

                TextOut(g, name, _fChip, selected ? pal.AccentText : pal.ChipText,
                    new RectangleF(startX + dotSize + gap, rect.Y, textW + 2f, rect.Height), ContentAlignment.MiddleLeft);
            }
        }

        /// <summary>任务栏外观：四格分段（关 / 全透明 / 模糊 / 亚克力）。Win10 上整排灰掉不可点。</summary>
        private void DrawTaskbarSegments(Graphics g, Palette pal)
        {
            var supported = TaskbarGlass.Supported;
            var current = _main.Settings.TaskbarGlassMode;
            for (var i = 0; i < 4; i++)
            {
                var rect = _tbSegRects[i];
                var selected = supported && current == i;
                var lit = supported && _hover == HitTaskbarBase + i;

                DrawEmboss(g, rect, 8f, pal, lit, supported, selected ? pal.Accent : (Color?)null);

                var textColor = !supported ? pal.TextFaint : selected ? pal.AccentText : pal.ChipText;
                TextOut(g, TaskbarGlass.NameOf(i), _fChip, textColor, rect, ContentAlignment.MiddleCenter);
            }
        }

        /// <summary>鼠标穿透：三格分段（全程关闭 / 全程开启 / 智能穿透）。</summary>
        private void DrawPenetrateSegments(Graphics g, Palette pal)
        {
            var current = AppSettings.PenetrateClamp(_main.Settings.PenetrateMode);
            for (var i = 0; i < 3; i++)
            {
                var rect = PtSegRect(i);
                var selected = current == i;
                var lit = _hover == HitPenetrateBase + i;

                DrawEmboss(g, rect, 8f, pal, lit, true, selected ? pal.Accent : (Color?)null);
                TextOut(g, AppSettings.PenetrateName(i), _fChip,
                    selected ? pal.AccentText : pal.ChipText, rect, ContentAlignment.MiddleCenter);
            }
        }

        /// <summary>三格等宽，中间留 6px；直接算不缓存，改高改宽都不怕。</summary>
        private static RectangleF PtSegRect(int index)
        {
            const float gap = 6f;
            var w = (ContentRight - PadX * 2f - gap * 2f) / 3f;
            return new RectangleF(PadX + index * (w + gap), PtSegTop, w, PtSegH);
        }

        /// <summary>档位右边那句小字：让人一眼看出这档到底什么意思、要改去哪儿改。</summary>
        private static string PtHint(int mode) => mode switch
        {
            1 => "全程穿透，更改去托盘图标右键",
            2 => "悬停时智能判断",
            _ => "小长条鼠标穿透关闭"
        };

        /// <summary>右侧竖排栏：透明度滑条（低在下、高在上）+ 竖着写的说明字。</summary>
        private void DrawOpacityRail(Graphics g, Palette pal)
        {
            var track = RailTrack;

            using (var back = new SolidBrush(pal.Track))
            using (var path = RoundedPath(track, track.Width / 2f))
                g.FillPath(back, path);

            // 滑条只调底板：0% 全透（只剩文字和按钮）/ 100% 实心
            var ratio = Num.Clamp((float)_main.Settings.Opacity, 0f, 1f);
            var knobY = track.Bottom - track.Height * ratio;

            // 已选中的那一段：从圆钮铺到底
            if (track.Bottom - knobY > 0.6f)
            {
                using var accent = new SolidBrush(pal.Accent);
                using var path = RoundedPath(
                    new RectangleF(track.X, knobY, track.Width, track.Bottom - knobY), track.Width / 2f);
                g.FillPath(accent, path);
            }

            var cx = track.X + track.Width / 2f;
            using (var knob = new SolidBrush(pal.AccentText))
                g.FillEllipse(knob, cx - 5.2f, knobY - 5.2f, 10.4f, 10.4f);
            using (var ring = new Pen(pal.Accent, 1.6f))
                g.DrawEllipse(ring, cx - 5.2f, knobY - 5.2f, 10.4f, 10.4f);

            // 竖写的字：一个字一个字正着往下摞（不旋转），整体按滑条高度居中
            DrawVerticalCaption(g, $"底板 {(int)Math.Round(_main.Settings.Opacity * 100)}%",
                WidthLogical - 14f, pal);
        }

        /// <summary>
        /// 竖排说明字：逐字正着从上往下排（不是把整行旋转过去），
        /// 整摞按滑条上下中点垂直居中；空格只占一格位置不画。
        /// </summary>
        private void DrawVerticalCaption(Graphics g, string text, float cx, Palette pal)
        {
            const float step = 13f;
            const float cellH = 11f;

            var total = text.Length * step;
            var startY = (RailTop + RailBottom) / 2f - total / 2f;

            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == ' ') continue;

                TextOut(g, text[i].ToString(), _fSection, pal.TextMuted,
                    new RectangleF(cx - 8f, startY + i * step, 16f, cellH),
                    ContentAlignment.MiddleCenter);
            }
        }

        /// <summary>小胶囊开关（32×17），设置格子和自动清理标题行共用。</summary>
        private static void DrawSmallSwitch(Graphics g, RectangleF sw, bool on, bool lit, Palette pal)
        {
            if (lit)
            {
                using var ringPath = RoundedPath(RectangleF.Inflate(sw, 1.6f, 1.6f), sw.Height / 2f + 1.6f);
                using var ring = new Pen(Color.FromArgb(150, pal.Accent), 1.4f);
                g.DrawPath(ring, ringPath);
            }

            using (var path = RoundedPath(sw, sw.Height / 2f))
            {
                using (var fill = new SolidBrush(on ? pal.Accent : pal.SwitchOff))
                    g.FillPath(fill, path);
                using var border = new Pen(on ? Color.FromArgb(0, 0, 0, 0) : Color.FromArgb(120, pal.TextMuted), 1f);
                g.DrawPath(border, path);
            }

            var knobR = sw.Height / 2f - 2f;
            var knobX = on ? sw.Right - knobR - 2f : sw.Left + knobR + 2f;
            using var knob = new SolidBrush(on ? pal.AccentText : Color.FromArgb(245, 255, 255, 255));
            g.FillEllipse(knob, knobX - knobR, sw.Y + sw.Height / 2f - knobR, knobR * 2f, knobR * 2f);
        }

        /// <summary>自动清理区：标题 + 开关、阈值三选一、间隔三选一。</summary>
        private void DrawAutoClean(Graphics g, Palette pal)
        {
            var st = _main.Settings;

            TextOut(g, "自动清理", _fSection, pal.TextMuted, new RectangleF(PadX, AutoTitleTop, 120f, 14f));

            // 开关右边给一句当前策略，不用点开就知道现在是"90% / 每 30 分钟"
            var hint = st.AutoCleanEnabled ? $"{st.AutoCleanPercent}% · 每 {st.AutoCleanIntervalMin} 分" : "已关闭";
            TextOut(g, hint, _fSection, pal.TextFaint,
                new RectangleF(PadX + 64f, AutoTitleTop, ContentRight - PadX - 32f - PadX - 68f, 14f),
                ContentAlignment.MiddleRight);

            DrawSmallSwitch(g, AutoSwitchRect, st.AutoCleanEnabled, _hover == HitAutoClean, pal);

            TextOut(g, "内存 ≥", _fChip, pal.TextMuted, new RectangleF(PadX, AutoPctTop, AutoLabelW, AutoChipH));
            for (var i = 0; i < PctSteps.Length; i++)
                DrawPick(g, AutoChipRect(AutoPctTop, i), $"{PctSteps[i]}%",
                    st.AutoCleanPercent == PctSteps[i], _hover == HitAutoPctBase + i, pal);

            TextOut(g, "间隔", _fChip, pal.TextMuted, new RectangleF(PadX, AutoMinTop, AutoLabelW, AutoChipH));
            for (var i = 0; i < MinSteps.Length; i++)
                DrawPick(g, AutoChipRect(AutoMinTop, i), $"{MinSteps[i]} 分",
                    st.AutoCleanIntervalMin == MinSteps[i], _hover == HitAutoMinBase + i, pal);
        }

        /// <summary>单选小块：选中填强调色，和外观那三个主题块同一套画法。</summary>
        private void DrawPick(Graphics g, RectangleF rect, string text, bool selected, bool lit, Palette pal)
        {
            DrawEmboss(g, rect, 7f, pal, lit, true, selected ? pal.Accent : (Color?)null);
            TextOut(g, text, _fChip, selected ? pal.AccentText : pal.ChipText,
                new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), ContentAlignment.MiddleCenter);
        }

        // ---------- 鼠标 ----------

        private int HitTest(Point location)
        {
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var point = new PointF(location.X / s, location.Y / s);

            if (CloseRect(WidthLogical).Contains(point)) return HitClose;
            for (var i = 0; i < ActionCount; i++)
                if (ActionRect(i).Contains(point)) return i;
            for (var i = 0; i < _chips.Count; i++)
                if (_chipRects[i].Contains(point)) return HitChipBase + i;
            // 设置四项整格都是热区（小开关、检查更新按钮都在格子里）
            for (var i = 0; i < 4; i++)
                if (SettingCellRect(i).Contains(point)) return SettingHit(i);
            for (var i = 0; i < 3; i++)
                if (_segRects[i].Contains(point)) return HitThemeBase + i;
            // 任务栏四档：不支持的机器上直接不算热区（不亮、不出现手形、点了也没反应）
            if (TaskbarGlass.Supported)
                for (var i = 0; i < 4; i++)
                    if (_tbSegRects[i].Contains(point)) return HitTaskbarBase + i;

            // 鼠标穿透三档
            for (var i = 0; i < 3; i++)
                if (PtSegRect(i).Contains(point)) return HitPenetrateBase + i;

            // 自动清理：开关 + 阈值/间隔各三块
            if (AutoSwitchRect.Contains(point)) return HitAutoClean;
            for (var i = 0; i < PctSteps.Length; i++)
                if (AutoChipRect(AutoPctTop, i).Contains(point)) return HitAutoPctBase + i;
            for (var i = 0; i < MinSteps.Length; i++)
                if (AutoChipRect(AutoMinTop, i).Contains(point)) return HitAutoMinBase + i;

            // 竖滑条：热区左右各放宽 8px，好按
            var track = RailTrack;
            if (new RectangleF(track.X - 8f, track.Y - 8f, track.Width + 16f, track.Height + 16f).Contains(point))
                return HitSlider;

            return HitNone;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_draggingSlider)
            {
                UpdateSlider(e.Location);
                base.OnMouseMove(e);
                return;
            }

            var hit = HitTest(e.Location);
            if (hit != _hover)
            {
                _hover = hit;
                Render();
            }

            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hover != HitNone)
            {
                _hover = HitNone;
                Render();
            }

            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) _press = HitTest(e.Location);

            if (_press == HitSlider)
            {
                _draggingSlider = true;
                _lastApply = 0;
                UpdateSlider(e.Location);
            }

            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (_draggingSlider)
                {
                    _draggingSlider = false;
                    _main.SetOpacity(_main.Settings.Opacity, true);   // 松手落定并写盘
                    Render();
                }
                else
                {
                    var hit = HitTest(e.Location);

                    // 按下和松开必须在同一格：防手滑从「退出」划到「内存优化」松手
                    if (hit >= 0 && hit == _press) HandleClick(hit);
                }
            }

            _press = HitNone;
            base.OnMouseUp(e);
        }

        private void HandleClick(int hit)
        {
            if (hit == HitClose) { ClosePanel(); return; }

            if (hit >= HitChipBase && hit < HitChipBase + _chips.Count)
            {
                var chip = _chips[hit - HitChipBase];
                chip.Set(!chip.Get());
                Render();
                return;
            }

            switch (hit)
            {
                case HitTopMost:
                    _main.SetTopMost(!_main.IsTopMost);
                    Render();
                    return;
                case HitAutoStart:
                    _main.SetAutoStart(!AutoStart.IsEnabled());
                    Render();
                    return;
                case HitToTray:
                    ToggleToTray();
                    return;
                case HitCheckUpdate:
                    // 收起面板再弹，免得浮在最上面挡提示窗
                    ClosePanel();
                    _main.CheckUpdates(true);
                    return;
                case HitSlider:
                    return;
            }

            // 鼠标穿透：三档，写盘就生效（小长条每 30ms 现读一次档位，不用重启、不用重开面板）
            if (hit >= HitPenetrateBase && hit < HitPenetrateBase + 3)
            {
                var st = _main.Settings;
                st.PenetrateMode = hit - HitPenetrateBase;
                st.Save();
                Render();
                return;
            }

            // 自动清理：开关 + 阈值 + 间隔，和内存优化页写的是同一组设置键
            if (hit == HitAutoClean)
            {
                var st = _main.Settings;
                st.AutoCleanEnabled = !st.AutoCleanEnabled;
                st.Save();
                Render();
                return;
            }

            if (hit >= HitAutoPctBase && hit < HitAutoPctBase + PctSteps.Length)
            {
                var st = _main.Settings;
                st.AutoCleanPercent = PctSteps[hit - HitAutoPctBase];
                st.Save();
                Render();
                return;
            }

            if (hit >= HitAutoMinBase && hit < HitAutoMinBase + MinSteps.Length)
            {
                var st = _main.Settings;
                st.AutoCleanIntervalMin = MinSteps[hit - HitAutoMinBase];
                st.Save();
                Render();
                return;
            }

            if (hit >= HitThemeBase && hit < HitThemeBase + 3)
            {
                _main.SetTheme((ThemeKind)(hit - HitThemeBase));
                Render();
                return;
            }

            if (hit >= HitTaskbarBase && hit < HitTaskbarBase + 4)
            {
                if (!TaskbarGlass.Supported) return;   // 双保险：热区已经挡掉，这里再挡一次
                _main.SetTaskbarGlass(hit - HitTaskbarBase);
                Render();
                return;
            }

            if (hit >= 0 && hit < ActionCount)
            {
                // 0 清缓存 / 1 内存优化 / 2 退出（退出自带二次确认窗）
                ClosePanel();
                _main.RunMiniAction(hit == 2 ? 5 : hit);
            }
        }

        /// <summary>放至托盘：已经是托盘球就展开回来，否则收成球（长条状态点它就是"变成球"）。</summary>
        private void ToggleToTray()
        {
            if (_main.IsBallMode)
            {
                _main.ToggleVisible();
                return;
            }

            _main.CollapseToBall();
            ClosePanel();
        }

        private void UpdateSlider(Point location)
        {
            var track = RailTrack;
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var y = location.Y / s;

            // 竖滑条：往上拖变不透明，往下拖变透
            var ratio = Num.Clamp((track.Bottom - y) / track.Height, 0f, 1f);

            _main.ApplyOpacityValue(ratio);
            var now = Num.TickMs;

            // 滑块跟手：最多每 12ms 重画一次；主窗用 30ms 补一帧即可
            if (now - _lastApply >= 12)
            {
                _lastApply = now;
                Render();
                _main.RefreshOpacityFrame();
            }
        }

        /// <summary>重排所有热区（窗口尺寸变了或首次显示时调一次）。</summary>
        internal void Relayout()
        {
            for (var i = 0; i < _chips.Count; i++) _chipRects[i] = ChipRect(i);
            for (var i = 0; i < 3; i++) _segRects[i] = SegRect(i);
            for (var i = 0; i < 4; i++) _tbSegRects[i] = TbSegRect(i);
        }
    }
}
