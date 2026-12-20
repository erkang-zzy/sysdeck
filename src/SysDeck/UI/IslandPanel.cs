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
    /// 点小长条后展开的详情面板：上面两行三列的主操作，下面就是原来设置页里的全部设置
    /// （显示内容、置顶、开机自启、主题、透明度、检查更新），最底一行物理内存 / 运行时长。
    /// 底板跟着主题走，默认是和白面主页面一样的毛玻璃。
    /// </summary>
    public sealed class IslandPanel : GlassForm
    {
        // ---------- 布局（逻辑像素） ----------
        private const float WidthLogical = 320f;
        private const float HeightLogical = 478f;
        private const float PadX = 16f;

        private const float TitleTop = 4f;
        private const float ActionTop = 30f;
        private const float ActionCellH = 52f;
        private const float ActionRowGap = 8f;
        private const float ActionInset = 8f;
        private const float ActionGapX = 8f;

        private const float Sep1Y = 150f;
        private const float Sec1Top = 154f;
        private const float ChipTop = 172f;
        private const float ChipH = 24f;
        private const float ChipGapY = 5f;
        private const float ChipGapX = 6f;

        private const float Sep2Y = 262f;
        private const float Row1Top = 268f;
        private const float Row2Top = 296f;
        private const float RowH = 26f;

        private const float Sep3Y = 330f;
        private const float Sec3Top = 334f;
        private const float SegTop = 350f;
        private const float SegH = 26f;
        private const float OpacityTop = 384f;
        private const float TrackTop = 400f;

        private const float Sep4Y = 428f;
        private const float InfoTop = 434f;
        private const float InfoH = 22f;

        // ---------- 热区编号 ----------
        private const int HitNone = -1;
        private const int HitClose = 6;
        private const int HitBoost = 2;
        private const int HitTopMost = 20;
        private const int HitAutoStart = 21;
        private const int HitThemeBase = 30;
        private const int HitSlider = 40;
        private const int HitChipBase = 50;

        private static readonly string[] ActionLabels = { "清缓存", "内存优化", "一键加速", "检查更新", "放至托盘", "退出" };

        /// <summary>格子和图标的对应：0 清缓存(刷子) / 1 内存优化 / 2 一键加速(火箭) / 3 检查更新 / 4 托盘 / 5 退出。</summary>
        private static int GlyphFor(int slot) => slot switch
        {
            0 => 2,
            1 => 1,
            2 => 0,
            _ => slot
        };

        private sealed record Chip(string Key, string Text, Func<bool> Get, Action<bool> Set);

        private readonly MainForm _main;
        private readonly List<Chip> _chips = new();
        private readonly RectangleF[] _chipRects = new RectangleF[7];
        private readonly RectangleF[] _segRects = new RectangleF[3];

        private readonly Font _fTitle = new("Noto Sans SC Medium", 8.8f, FontStyle.Bold);
        private readonly Font _fSection = new("Noto Sans SC Medium", 8.2f);
        private readonly Font _fChip = new("Noto Sans SC Medium", 8.5f);
        private readonly Font _fRow = new("Noto Sans SC Medium", 8.8f);
        private readonly Font _fVersion = new("Noto Sans SC Light", 7.4f);
        private readonly Font _fAction = new("Noto Sans SC", 8.6f, FontStyle.Bold);

        private readonly Timer _refresh;
        private readonly Timer _watch;

        private bool _closing;
        private bool _busy;
        private bool _draggingSlider;
        private int _hover = HitNone;
        private int _press = HitNone;
        private int _outsideSince;
        private long _lastApply;
        private int _boostDoneAt;

        /// <summary>刚加速完的两秒内：动作格显示「✓ 加速完成」，这段时间面板不自动收。</summary>
        private bool BoostFlashing => _boostDoneAt != 0 && unchecked(Environment.TickCount - _boostDoneAt) < 2200;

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
            _refresh.Tick += (_, _) => { if (Alive) Render(); };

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

                if (_busy || _draggingSlider || BoostFlashing) return;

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
                _fAction.Dispose();
            }

            base.Dispose(disposing);
        }

        // ---------- 布局 ----------

        private static RectangleF CloseRect(float w) => new(w - 38f, TitleTop, 24f, 18f);

        private static RectangleF ActionRect(int index)
        {
            const float cellW = (WidthLogical - ActionInset * 2f - ActionGapX * 2f) / 3f;
            var col = index % 3;
            var row = index / 3;
            return new RectangleF(
                ActionInset + col * (cellW + ActionGapX),
                ActionTop + row * (ActionCellH + ActionRowGap),
                cellW, ActionCellH);
        }

        private static RectangleF ChipRect(int index)
        {
            const float colW = (WidthLogical - PadX * 2f - ChipGapX * 2f) / 3f;
            var col = index % 3;
            var row = index / 3;
            return new RectangleF(
                PadX + col * (colW + ChipGapX),
                ChipTop + row * (ChipH + ChipGapY),
                colW, ChipH);
        }

        private static RectangleF SegRect(int index)
        {
            const float w = (WidthLogical - PadX * 2f - 16f) / 3f;
            return new RectangleF(PadX + index * (w + 8f), SegTop, w, SegH);
        }

        private static RectangleF SwitchRect(float top) =>
            new(WidthLogical - PadX - 38f, top + 3f, 38f, 20f);

        private static RectangleF SliderTrack => new(PadX, TrackTop + 6f, WidthLogical - PadX * 2f, 8f);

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

            // 六项主操作（两行三列，做大）
            for (var i = 0; i < Glyph.Count; i++) DrawAction(g, i, pal);

            DrawDivider(g, w, Sep1Y, pal);

            // 显示内容：7 个勾选块，两列
            TextOut(g, "显示内容", _fSection, pal.TextMuted, new RectangleF(PadX, Sec1Top, 200f, 14f));
            for (var i = 0; i < _chips.Count; i++) DrawChip(g, i, pal);

            DrawDivider(g, w, Sep2Y, pal);

            // 开关两行
            DrawSwitchRow(g, w, Row1Top, "置顶（窗口与长条）", _main.IsTopMost, HitTopMost, pal);
            DrawSwitchRow(g, w, Row2Top, "开机自启", AutoStart.IsEnabled(), HitAutoStart, pal);

            DrawDivider(g, w, Sep3Y, pal);

            // 外观：主题 + 透明度
            TextOut(g, "外观", _fSection, pal.TextMuted, new RectangleF(PadX, Sec3Top, 200f, 14f));
            DrawSegments(g, pal);
            DrawOpacity(g, w, pal);

            DrawDivider(g, w, Sep4Y, pal);

            var mem = data.RamTotalGb > 0.1
                ? $"物理内存 {data.RamUsedGb:0.0} / {data.RamTotalGb:0.0} GB"
                : "物理内存 --";
            TextOut(g, $"{mem}　·　运行 {data.UptimeHours} 小时", _fChip, pal.TextMuted,
                new RectangleF(PadX, InfoTop, w - PadX * 2f, InfoH), ContentAlignment.MiddleCenter);

            // 版本号压在页脚正中：原来贴右下角会被圆角切掉半个字
            TextOut(g, "v" + Updater.VersionText, _fVersion, pal.TextFaint,
                new RectangleF(PadX, h - 17f, w - PadX * 2f, 12f), ContentAlignment.MiddleCenter);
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

        private static void DrawDivider(Graphics g, float w, float y, Palette pal)
        {
            using var line = new Pen(pal.Divider, 1f);
            g.DrawLine(line, PadX, y, w - PadX, y);
        }

        private void DrawAction(Graphics g, int index, Palette pal)
        {
            var rect = ActionRect(index);
            var active = !_busy || index == HitBoost;
            var lit = index == _hover && !_busy;

            DrawEmboss(g, rect, 9f, pal, lit, active);

            var iconAlpha = !active ? 90 : lit ? 255 : 226;
            var textAlpha = !active ? 90 : lit ? 255 : 240;
            var iconColor = Color.FromArgb(iconAlpha, pal.CellIcon);
            var textColor = Color.FromArgb(textAlpha, pal.CellText);

            // 跑完的这两秒用绿字点一下题，别再一闪就没了
            if (index == HitBoost && BoostFlashing && !_busy)
            {
                iconColor = pal.Success;
                textColor = pal.Success;
            }

            const float iconSize = 24f;
            var icon = new RectangleF(rect.X + (rect.Width - iconSize) / 2f, rect.Y + 7f, iconSize, iconSize);
            Glyph.Draw(g, GlyphFor(index), icon, iconColor, 1.5f);

                var text = index == HitBoost && _busy ? "加速中…"
                    : index == HitBoost && BoostFlashing ? "✓ 加速完成"
                    : ActionLabels[index];
            TextOut(g, text, _fAction, textColor,
                new RectangleF(rect.X, rect.Y + 33f, rect.Width, 15f), ContentAlignment.MiddleCenter);
        }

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

        private void DrawSwitchRow(Graphics g, float w, float top, string text, bool on, int hit, Palette pal)
        {
            var row = new RectangleF(PadX, top, w - PadX * 2f, RowH);

            TextOut(g, text, _fRow, pal.TextBody, new RectangleF(row.X + 2f, row.Y, row.Width - 50f, row.Height));

            var sw = SwitchRect(top);

            // 只有开关本体是热区，悬停反馈也只给开关，别让整行看着都能点
            if (_hover == hit)
            {
                using var ringPath = RoundedPath(RectangleF.Inflate(sw, 1.8f, 1.8f), sw.Height / 2f + 1.8f);
                using var ring = new Pen(Color.FromArgb(150, pal.Accent), 1.6f);
                g.DrawPath(ring, ringPath);
            }
            using (var path = RoundedPath(sw, sw.Height / 2f))
            {
                using (var fill = new SolidBrush(on ? pal.Accent : pal.SwitchOff))
                    g.FillPath(fill, path);
                using var border = new Pen(on ? Color.FromArgb(0, 0, 0, 0) : Color.FromArgb(120, pal.TextMuted), 1f);
                g.DrawPath(border, path);
            }

            var knobR = sw.Height / 2f - 2.2f;
            var knobX = on ? sw.Right - knobR - 2.2f : sw.Left + knobR + 2.2f;
            using (var knob = new SolidBrush(on ? pal.AccentText : Color.FromArgb(245, 255, 255, 255)))
                g.FillEllipse(knob, knobX - knobR, sw.Y + sw.Height / 2f - knobR, knobR * 2f, knobR * 2f);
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

        private void DrawOpacity(Graphics g, float w, Palette pal)
        {
            TextOut(g, "透明度", _fSection, pal.TextMuted, new RectangleF(PadX, OpacityTop, 120f, 14f));
            TextOut(g, $"{(int)Math.Round(_main.Settings.Opacity * 100)}%", _fSection, pal.TextMuted,
                new RectangleF(w - PadX - 80f, OpacityTop, 80f, 14f), ContentAlignment.MiddleRight);

            var track = SliderTrack;
            using (var back = new SolidBrush(pal.Track))
                g.FillRectangle(back, track);

            var ratio = (float)((_main.Settings.Opacity - 0.2) / 0.8);
            ratio = Num.Clamp(ratio, 0f, 1f);

            using (var accent = new SolidBrush(pal.Accent))
                g.FillRectangle(accent, new RectangleF(track.X, track.Y, track.Width * ratio, track.Height));

            var knobX = track.X + track.Width * ratio;
            using (var knob = new SolidBrush(pal.AccentText))
                g.FillEllipse(knob, knobX - 5.2f, track.Y + track.Height / 2f - 5.2f, 10.4f, 10.4f);
            using (var ring = new Pen(pal.Accent, 1.6f))
                g.DrawEllipse(ring, knobX - 5.2f, track.Y + track.Height / 2f - 5.2f, 10.4f, 10.4f);
        }

        // ---------- 鼠标 ----------

        private int HitTest(Point location)
        {
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var point = new PointF(location.X / s, location.Y / s);

            if (CloseRect(WidthLogical).Contains(point)) return HitClose;
            for (var i = 0; i < Glyph.Count; i++)
                if (ActionRect(i).Contains(point)) return i;
            for (var i = 0; i < _chips.Count; i++)
                if (_chipRects[i].Contains(point)) return HitChipBase + i;
            // 置顶 / 开机自启：只有开关本体能点，文字那一整行不再算热区
            if (SwitchRect(Row1Top).Contains(point)) return HitTopMost;
            if (SwitchRect(Row2Top).Contains(point)) return HitAutoStart;
            for (var i = 0; i < 3; i++)
                if (_segRects[i].Contains(point)) return HitThemeBase + i;
            if (new RectangleF(SliderTrack.X, SliderTrack.Y - 8f, SliderTrack.Width, SliderTrack.Height + 16f).Contains(point)) return HitSlider;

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

            var hit = _busy ? (HitTest(e.Location) == HitClose ? HitClose : HitNone) : HitTest(e.Location);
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

            if (_press == HitSlider && !_busy)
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

                    // 按下和松开必须在同一格：防手滑从「退出」划到「一键加速」松手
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
                case HitSlider:
                    return;
            }

            if (hit >= HitThemeBase && hit < HitThemeBase + 3)
            {
                _main.SetTheme((ThemeKind)(hit - HitThemeBase));
                Render();
                return;
            }

            if (_busy) return;

            switch (hit)
            {
                case HitBoost:
                    _ = SilentOptimizeAsync();
                    return;
                case 3:              // 检查更新：收起面板再弹，免得浮在最上面挡提示窗
                    ClosePanel();
                    _main.CheckUpdates(true);
                    return;
                case 4:
                case 5:
                case 0:
                case 1:
                    ClosePanel();
                    _main.RunMiniAction(hit);
                    return;
            }
        }

        private void UpdateSlider(Point location)
        {
            var track = SliderTrack;
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var x = location.X / s;
            var ratio = Num.Clamp((x - track.X) / track.Width, 0f, 1f);

            _main.ApplyOpacityValue(0.20 + ratio * 0.80);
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
        }

        /// <summary>一键加速：静默跑完，全程不弹窗；面板留在原地显示「加速中…」，跑完自己收。</summary>
        private async System.Threading.Tasks.Task SilentOptimizeAsync()
        {
            if (_busy) return;
            _busy = true;
            _hover = HitNone;
            Render();

            var started = Environment.TickCount;
            try
            {
                await _main.SilentOptimizeAsync();
            }
            catch
            {
                // 静默：失败也不弹
            }
            finally
            {
                // 清理本身往往几十毫秒就完了，留个最短展示时间，别让"加速中…"一闪而过像没反应
                var left = 380 - unchecked(Environment.TickCount - started);
                if (left > 0) await System.Threading.Tasks.Task.Delay(left);

                _busy = false;

                // 跑完不改面板状态：显示两秒「✓ 加速完成」，面板原地留着，想接着点别的不用重新打开
                _boostDoneAt = Environment.TickCount;
                if (Alive) Render();
            }
        }
    }
}
