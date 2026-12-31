using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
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
    /// 下面按卡片分组放全部设置，最底一行物理内存 / 运行时长。
    ///
    /// 这一版改成"行式布局"：所有格子由 <see cref="BuildCells"/> 从高度常量顺序推出来，
    /// 位置、热区、绘制三者共用同一份 cell 清单。以前是 68 个 Sep/Top 常量各算各的，
    /// 想加一行得同时改坐标、热区、绘制三处，改一次错一次。
    ///
    /// 视觉上的取舍：只有"选中 / 悬停"的格子有存在感（强调色底或抬起的填充），
    /// 未选中一律是极淡的填充 + 一根细边，所以一屏看着是"几组设置"而不是"一堆按钮"。
    /// </summary>
    public sealed class IslandPanel : GlassForm
    {
        // ---------- 尺寸体系（逻辑像素） ----------
        // 左侧 tab 栏 + 右侧内容区：右侧保持原设置页 352 宽不变，总宽 = 352 + tab 栏
        private const float TabW = 100f;
        private const float TabGap = 10f;
        private const float WidthLogical = 352f + TabW + TabGap;
        private const float PadX = 14f;
        private const float ContentW = 352f - PadX * 2f;
        private const float ContentX = PadX + TabW + TabGap;
        private const float FullW = WidthLogical - PadX * 2f;
        private const float HTab = 42f;
        private const int TabCount = 4;

        private const float TopPad = 6f;
        private const float HTitle = 18f;
        private const float HAction = 36f;
        private const float HSection = 14f;
        private const float HRow = 26f;
        private const float HChip = 24f;
        private const float HInfo = 18f;
        private const float HVersion = 12f;

        private const float CardPad = 8f;          // 卡片内边距
        private const float CardGap = 6f;          // 卡片之间
        private const float InGap = 4f;            // 卡片内行与行之间
        private const float CellGap = 5f;          // 同一行里格子之间

        private const int ChipCols = 3;
        // 格子数量跟注册表走：以后加指标，设置页自己就多一格，不用回来改常量
        private static int DefaultChipCount => SysDeck.Core.Metrics.All.Length;

        private const float ActionGap = 8f;
        private const float LabelW = 54f;          // 行首标签占宽
        private const int ActionCount = 3;

        // ---------- 热区编号（自检靠这些常量做反射，别改值） ----------
        private const int HitNone = -1;
        private const int HitClose = 6;
        private const int HitTopMost = 20;
        private const int HitAutoStart = 21;
        private const int HitToTray = 22;
        private const int HitCheckUpdate = 23;
        private const int HitAutoClean = 24;
        private const int HitThemeBase = 30;
        private const int HitSlider = 40;
        private const int HitChipBase = 50;
        private const int HitSubMenuBase = 120;    // CPU/GPU 格子上的下拉箭头（120 + 格子序号）
        private const int HitSubMenuItemBase = 130; // 下拉里第 i 个细项
        private const int HitAutoPctBase = 60;
        private const int HitAutoMinBase = 70;
        private const int HitTaskbarBase = 80;
        private const int HitPenetrateBase = 90;
        private const int HitTabBase = 100;       // 左侧 tab（100 + tab 序号）
        private const int HitHealthBase = 110;    // 健康提醒：110 总开关 / 111 空闲重置 / 112+任务开关
        private const int HitHealthTaskBase = 112;
        private const int HitHealthPickBase = 140; // 任务间隔档位（140 + 任务*3 + 档位）
        private const int HitRestPickBase = 150;   // 休息时长档位（150 + 档位）
        private const int HitPrePickBase = 153;    // 预告倒计时档位（153 + 档位）

        private static readonly int[][] HealthSteps = { new[] { 15, 20, 30 }, new[] { 30, 45, 60 }, new[] { 30, 60, 90 } };
        private static readonly int[] RestSteps = { 30, 60, 120 };
        private static readonly int[] PreSteps = { 5, 10, 15 };
        private static readonly int[] PctSteps = { 85, 90, 95 };
        private static readonly int[] MinSteps = { 15, 30, 60 };
        private static readonly string[] ActionLabels = { "清缓存", "内存优化", "退出" };

        /// <summary>上面一行只有三块：0 清缓存(刷子) / 1 内存优化 / 2 退出(电源)。</summary>
        private static int GlyphFor(int slot) => slot switch
        {
            0 => 2,
            1 => 1,
            _ => 5
        };

        private sealed record Chip(string Key, string Text, Func<bool> Get, Action<bool> Set);

        /// <summary>一行里的一个格子：几何 + 种类 + 热区号，画和点都认它。</summary>
        private enum CellKind
        {
            Section,    // 卡片标题（可带右侧小字）
            Action,     // 顶部三个主操作
            Chip,       // 显示内容勾选
            Switch,     // 标签 + 小开关
            Seg,        // 分段选择（主题 / 穿透 / 任务栏）
            Pick,       // 小号分段（自动清理的阈值与间隔）
            Slider,     // 横向滑条（底板透明度）
            Info,       // 底部状态
            Version,    // 版本号
            Close,      // 右上角收起
            Tab         // 左侧 tab 项（名称 + 当前值小字）
        }

        /// <summary>分段格子的分组：同一行里的序号要能分清是哪一排。</summary>
        private const int GroupTheme = 0;
        private const int GroupPenetrate = 1;
        private const int GroupTaskbar = 2;

        private sealed class Cell
        {
            public CellKind Kind;
            public RectangleF Rect;
            public int Hit = HitNone;
            public int Index;
            public int Group = -1;
            public string Text = "";
            public string Sub = "";
            public string Label = "";
            public bool Enabled = true;
        }

        /// <summary>布局结果：格子清单 + 卡片底色范围 + 总高。</summary>
        private sealed class PanelLayout
        {
            public readonly List<Cell> Cells = new();
            public readonly List<RectangleF> Cards = new();
            public float Height;
        }

        private readonly MainForm _main;
        private readonly List<Chip> _chips = new();
        private readonly List<string> _menuKeys = new();
        private PanelLayout _layout = new();

        // 面板每次打开都是新建实例，上次停留的 tab 只能记静态字段
        private static int s_tab;
        private int _tab;
        private float _scale = 1f;

        private readonly Font _fTitle = new("Noto Sans SC Medium", 8.8f, FontStyle.Bold);
        private readonly Font _fSection = new("Noto Sans SC Medium", 8.2f);
        private readonly Font _fChip = new("Noto Sans SC Medium", 8.5f);
        private readonly Font _fRow = new("Noto Sans SC Medium", 8.8f);
        private readonly Font _fVersion = new("Noto Sans SC Light", 7.4f);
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

        /// <summary>滑条被拖出轨道时把手的额外位移（逻辑像素，可正可负），松手后弹回 0。</summary>
        private float _sliderOver;
        private float _sliderV;      // 回弹速度
        private bool _sliderHeld;    // 正按着拖动：这时 _sliderOver 直接跟随手指，不跑弹簧
        private float _sliderVal;    // 拖动中的即时值：把手按这个画，不等配置回写，才跟手

        // ---------- 点面板外面立刻收 ----------
        // 面板已改普通可激活窗；点外面收起仍用下面的轮询判据，不靠 Deactivate。
        // 一开始用的是 WH_MOUSE_LL 全局钩子：判定是对的，但每一次鼠标移动都要回一趟 UI 线程，
        // 鼠标划过面板就发粘、发卡。改成每 40ms 看一眼左键状态：没有任何全局钩子，
        // 开销可以忽略，慢于 40ms 的点击（人手极限也快不过这个）都抓得住。
        private const int VkLButton = 0x01;
        private const int VkRButton = 0x02;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vk);


        private bool _lastLeftDown;

        /// <summary>设计尺寸（物理像素）；首次显示时 WinForms 可能再放大一次，外面用它拉回来。</summary>
        public Size DesignSize { get; private set; }

        public IslandPanel(MainForm main)
        {
            _main = main;

            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Cursor = Cursors.Hand;
            Text = "系统状态";

            BuildChips();
            CpuRapl.WarmUp();   // CPU 功耗计数器后台预探，免得首次点下拉卡 UI

            var s = main.ScaleFactor <= 0 ? 1f : main.ScaleFactor;
            _scale = s;
            _tab = Math.Max(0, Math.Min(TabCount - 1, s_tab));
            DesignSize = new Size(
                (int)Math.Round(WidthLogical * s),
                (int)Math.Round(BuildLayout(_chips.Count, _tab).Height * s));
            ClientSize = DesignSize;
            Relayout();

            _refresh = new Timer { Interval = 900 };
            _refresh.Tick += (_, _) => Core.Probe.Run("PanelRefresh", () => { if (Alive) Redraw(); });

            // 悬停高亮的过渡：16ms 一帧、τ=14ms 约 42ms 到 95%，鼠标扫过去是连续的一条，不是一格一格跳
            _hoverAnim = new Timer { Interval = 16 };
            _hoverAnim.Tick += (_, _) => Core.Probe.Run("PanelHover", HoverAnimTick);

            // 合帧：鼠标 1000Hz 的时候，一次划过来就是几十个 WM_MOUSEMOVE。
            // 以前每个消息都同步整窗推一遍（440×742 的分层位图，一次 1.3MB），
            // UI 线程被喂满，悬停看着有半秒延迟。现在 11ms 内最多推一帧（约 90fps），
            // 跟手够了，也不至于为了悬停一直满带宽上传。
            _frame = new Timer { Interval = 11 };
            _frame.Tick += (_, _) =>
            {
                _frame.Stop();
                _frameQueued = false;
                if (Alive) Render();
            };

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

                // 拖滑条时左键已经松开却没收到 OnMouseUp（捕获被 Alt+Tab/锁屏抢走）：
                // 在这里兜底结束拖动，否则 _draggingSlider 永远 true，按钮全点不动、面板不收起
                if (_draggingSlider && !down) EndSliderDrag();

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
            // 格子也从注册表生成：加一项指标只改 Metrics.All，这里不用动
            foreach (var def in SysDeck.Core.Metrics.All)
            {
                var d = def;
                _chips.Add(new Chip(d.Key, d.Label, () => d.Get(st), v => _main.SetDisplayOption(d.Key, v)));
            }
        }

        protected override bool DrawPlate => true;

        protected override bool Themed => true;

        /// <summary>
        /// 设置页不吃「透明度」那张滑条：滑条只管小长条，设置页要一直是磨砂实底。
        /// 以前这里没覆盖，设置页跟着全局 alpha 一起透，壁纸的花纹钻上来，一行一行看着发花。
        /// </summary>
        protected override int Alpha => 255;

        protected override float Zoom => 1f;

        protected override float RadiusFor(Size size) =>
            Math.Min(11f * DpiScale, Math.Min(size.Width, size.Height) / 2f);

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW：不进 Alt+Tab
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _refresh.Start();
            _watch.Start();
            InvalidateContent();
        }

        /// <summary>主动收起（点右上角那一横、点了别的窗口、或外面要关它时用）。</summary>
        public void ClosePanel()
        {
            if (_closing || IsDisposed || Disposing) return;
            _closing = true;
            _refresh.Stop();
            _watch.Stop();
            _hoverAnim.Stop();
            _frame.Stop();
            Close();
        }

        /// <summary>换主题后由主窗叫一声，整块面板按新配色重画一遍。</summary>
        internal void Repaint()
        {
            InvalidatePlate();     // 底板缓存也一起作废，不然还是旧配色
            Redraw();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _contentG?.Dispose();
                _contentCache?.Dispose();
                _hoverAnim.Dispose();
                _frame.Dispose();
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

        /// <summary>逻辑高度：由布局推出来，加行会自动变高（自检按这个值反推 DPI 缩放）。</summary>
        private static readonly float HeightLogical = BuildLayout(DefaultChipCount, 0).Height;

        /// <summary>尺寸变了或者 chip 数量变了：重排一次，热区和绘制共用结果。</summary>
        internal void Relayout()
        {
            // 重排后锚点那一格可能已经不在原位置，菜单跟着作废，别留一个指向旧坐标的下拉
            if (_subMenuAnchor != HitNone) CloseSubMenu();
            _layout = BuildLayout(_chips.Count, _tab);
            _sliderCell = null;
            foreach (var c in _layout.Cells)
                if (c.Kind == CellKind.Slider) { _sliderCell = c; break; }
        }

        private Cell? _sliderCell;   // 滑条格缓存：DrawSliderLive 每帧画，别每帧遍历找

        /// <summary>切 tab：走 Relayout 既有路径（顺带关子菜单），高度自适应，
        /// 上边不动、向下长，越出工作区底边才整体上移。静态层必须显式失效：
        /// 两 tab 高度相同时位图尺寸不变，EnsureContent 不会自己重建。</summary>
        internal void SetTab(int tab)
        {
            tab = Math.Max(0, Math.Min(TabCount - 1, tab));
            if (tab == _tab && IsHandleCreated) return;
            _tab = tab;
            s_tab = tab;
            Relayout();
            var h = (int)Math.Round(_layout.Height * _scale);
            DesignSize = new Size(DesignSize.Width, h);
            if (IsHandleCreated)
            {
                var area = Screen.FromControl(this).WorkingArea;
                var top = Top;
                if (top + h > area.Bottom - 4) top = Math.Max(area.Top + 4, area.Bottom - 4 - h);
                Bounds = new Rectangle(Left, top, DesignSize.Width, h);
            }
            InvalidateContent();
            Render();
        }

        /// <summary>测试用：穿透三档里第 index 格的位置（逻辑像素）。</summary>
        internal static RectangleF PtSegRect(int index) => SegRectOf(GroupPenetrate, index, 2);

        /// <summary>测试用：任务栏四档里第 index 格的位置（逻辑像素）。</summary>
        internal static RectangleF TbSegRect(int index) => SegRectOf(GroupTaskbar, index, 0);

        /// <summary>测试用：常规卡里第 index 个开关行（0 置顶 / 1 自启 / 2 托盘 / 3 检查更新）。</summary>
        internal static RectangleF SettingCellRect(int index)
        {
            var layout = BuildLayout(DefaultChipCount, 0);
            foreach (var c in layout.Cells)
                if (c.Kind == CellKind.Switch && c.Index == index) return c.Rect;
            return RectangleF.Empty;
        }

        /// <summary>测试用：自动清理那一行的整条（左标签 + 右侧小开关）。</summary>
        internal static RectangleF AutoSwitchRect
        {
            get
            {
                var layout = BuildLayout(DefaultChipCount, 1);
                foreach (var c in layout.Cells)
                    if (c.Kind == CellKind.Switch && c.Index == -1) return c.Rect;
                return RectangleF.Empty;
            }
        }

        /// <summary>测试用：自动清理的阈值单选第 index 块。</summary>
        internal static RectangleF PctPickRect(int index) => PickRectOf(HitAutoPctBase, index);

        /// <summary>测试用：自动清理的间隔单选第 index 块。</summary>
        internal static RectangleF MinPickRect(int index) => PickRectOf(HitAutoMinBase, index);

        /// <summary>测试用：把 CPU/GPU 那一格的下拉摊开，并停在某个细项上，用来截图。</summary>
        internal void DebugShowSubMenu(int chipIndex, int hoverItem)
        {
            OpenSubMenu(chipIndex);
            SetHover(hoverItem >= 0 ? HitSubMenuItemBase + hoverItem : HitNone);
        }

        /// <summary>测试用：下拉里第 index 项的位置（逻辑像素）。</summary>
        internal RectangleF SubMenuItemRect(int index)
        {
            var menu = SubMenuRect();
            if (menu.Width <= 0f || index < 0 || index >= _menuKeys.Count) return RectangleF.Empty;
            return MenuItemRect(menu, _menuKeys.Count, index);
        }


        private static RectangleF PickRectOf(int hitBase, int index)
        {
            var layout = BuildLayout(DefaultChipCount, 1);
            foreach (var c in layout.Cells)
                if (c.Kind == CellKind.Pick && c.Hit == hitBase + index) return c.Rect;
            return RectangleF.Empty;
        }

        /// <summary>测试用：第 tab 页内容卡片底边（逻辑像素），验不压 footer。</summary>
        internal static float LayoutContentBottom(int tab)
        {
            var layout = BuildLayout(DefaultChipCount, tab);
            var bottom = 0f;
            foreach (var card in layout.Cards) bottom = Math.Max(bottom, card.Bottom);
            return bottom;
        }

        /// <summary>测试用：第 tab 页底部信息行顶边（逻辑像素）。</summary>
        internal static float LayoutFooterTop(int tab)
        {
            var layout = BuildLayout(DefaultChipCount, tab);
            foreach (var c in layout.Cells)
                if (c.Kind == CellKind.Info) return c.Rect.Y;
            return 0f;
        }

        /// <summary>测试用：健康提醒任务间隔档位格（task 0护眼/1久坐/2喝水）。</summary>
        internal static RectangleF HealthPickRect(int task, int index)
        {
            var layout = BuildLayout(DefaultChipCount, 3);
            foreach (var c in layout.Cells)
                if (c.Kind == CellKind.Pick && c.Hit == HitHealthPickBase + task * 3 + index) return c.Rect;
            return RectangleF.Empty;
        }

        /// <summary>内容区右边界（逻辑像素），自检拿来验"格子没出界"。</summary>
        internal const float ContentRight = ContentX + ContentW;

        private static RectangleF SegRectOf(int group, int index, int tab)
        {
            var layout = BuildLayout(DefaultChipCount, tab);
            foreach (var c in layout.Cells)
                if (c.Kind == CellKind.Seg && c.Group == group && c.Index == index) return c.Rect;
            return RectangleF.Empty;
        }

        /// <summary>
        /// 唯一的一份布局：从上往下按行高累加，卡片范围顺手记下来。
        /// 纯函数——只跟 chip 数量有关，谁画谁点都读这一个结果。
        /// </summary>
        private static PanelLayout BuildLayout(int chipCount, int tab)
        {
            var layout = new PanelLayout();
            var cells = layout.Cells;
            var y = TopPad;

            // ---- 标题行 ----
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(PadX, y, FullW - 40f, HTitle),
                Text = "系统状态"
            });
            cells.Add(new Cell
            {
                Kind = CellKind.Close,
                Rect = new RectangleF(PadX + FullW - 26f, y + 1f, 26f, HTitle - 2f),
                Hit = HitClose
            });
            y += HTitle + 6f;

            // ---- 三个主操作 ----
            var actionW = (FullW - ActionGap * (ActionCount - 1)) / ActionCount;
            for (var i = 0; i < ActionCount; i++)
            {
                cells.Add(new Cell
                {
                    Kind = CellKind.Action,
                    Rect = new RectangleF(PadX + i * (actionW + ActionGap), y, actionW, HAction),
                    Hit = i,
                    Index = i,
                    Text = ActionLabels[i]
                });
            }
            y += HAction + 8f;

            // ---- 左侧 tab 栏（名称 + 摘要小字在绘制时现算） ----
            var tabNames = new[] { "常驻显示", "自动清理", "鼠标穿透", "健康提醒" };
            for (var i = 0; i < TabCount; i++)
            {
                cells.Add(new Cell
                {
                    Kind = CellKind.Tab,
                    Rect = new RectangleF(PadX, y + i * (HTab + 4f), TabW, HTab),
                    Hit = HitTabBase + i,
                    Index = i,
                    Text = tabNames[i]
                });
            }
            var cardTop = 0f;
            var tabBottom = y + TabCount * HTab + (TabCount - 1) * 4f;
            var innerW = ContentW - CardPad * 2f;

            // ---- 卡片 1：常驻显示（tab 0，含常规 + 外观） ----
            if (tab == 0)
            {
            cardTop = y;
            y += CardPad;
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(ContentX + CardPad, y, ContentW - CardPad * 2f, HSection),
                Text = "常驻显示"
            });
            y += HSection + InGap;

            var chipW = (innerW - CellGap * (ChipCols - 1)) / ChipCols;
            var rows = Math.Max(1, (chipCount + ChipCols - 1) / ChipCols);
            for (var i = 0; i < chipCount; i++)
            {
                var col = i % ChipCols;
                var row = i / ChipCols;
                cells.Add(new Cell
                {
                    Kind = CellKind.Chip,
                    Rect = new RectangleF(
                        ContentX + CardPad + col * (chipW + CellGap),
                        y + row * (HChip + CellGap),
                        chipW, HChip),
                    Hit = HitChipBase + i,
                    Index = i
                });
            }
            y += rows * (HChip + CellGap) - CellGap + CardPad;
            layout.Cards.Add(new RectangleF(ContentX, cardTop, ContentW, y - cardTop));

            // ---- 卡片 2：常规（两行两列） ----
            y += CardGap;
            cardTop = y;
            y += CardPad;
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(ContentX + CardPad, y, innerW, HSection),
                Text = "常规"
            });
            y += HSection + InGap;

            var halfW = (innerW - CellGap) / 2f;
            var switches = new[]
            {
                (Hit: HitTopMost, Label: "置顶"),
                (Hit: HitAutoStart, Label: "开机自启"),
                (Hit: HitToTray, Label: "放至托盘"),
                (Hit: HitCheckUpdate, Label: "检查更新")
            };
            for (var i = 0; i < switches.Length; i++)
            {
                var col = i % 2;
                var row = i / 2;
                cells.Add(new Cell
                {
                    Kind = CellKind.Switch,
                    Rect = new RectangleF(
                        ContentX + CardPad + col * (halfW + CellGap),
                        y + row * (HRow + InGap),
                        halfW, HRow),
                    Hit = switches[i].Hit,
                    Index = i,
                    Label = switches[i].Label
                });
            }
            y += 2 * HRow + InGap + CardPad;
            layout.Cards.Add(new RectangleF(ContentX, cardTop, ContentW, y - cardTop));

            }

            // ---- 卡片 3：自动清理（tab 1） ----
            if (tab == 1)
            {
            cardTop = y;
            y += CardPad;
            cells.Add(new Cell
            {
                Kind = CellKind.Switch,
                Rect = new RectangleF(ContentX + CardPad, y, innerW, HRow),
                Hit = HitAutoClean,
                Index = -1,
                Label = "内存优化自动清理"
            });
            y += HRow + InGap;

            // 一行塞两组：≥ 85/90/95 与 每 15/30/60 分
            var pickLead = 16f;
            // 一行里两前导 + 六格，缝隙一共 8 个（前导后各 1、组内各 2、两组之间 2），
            // 之前按 5 个算，右边会顶出卡片 7px
            var pickW = (innerW - pickLead * 2f - CellGap * 8f) / 6f;
            var px = ContentX + CardPad;
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(px, y, pickLead, HChip),
                Text = "≥"
            });
            px += pickLead + CellGap;
            for (var i = 0; i < PctSteps.Length; i++)
            {
                cells.Add(new Cell
                {
                    Kind = CellKind.Pick,
                    Rect = new RectangleF(px + i * (pickW + CellGap), y, pickW, HChip),
                    Hit = HitAutoPctBase + i,
                    Index = i,
                    Text = $"{PctSteps[i]}%"
                });
            }
            px += PctSteps.Length * (pickW + CellGap) + CellGap;
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(px, y, pickLead, HChip),
                Text = "每"
            });
            px += pickLead + CellGap;
            for (var i = 0; i < MinSteps.Length; i++)
            {
                cells.Add(new Cell
                {
                    Kind = CellKind.Pick,
                    Rect = new RectangleF(px + i * (pickW + CellGap), y, pickW, HChip),
                    Hit = HitAutoMinBase + i,
                    Index = i,
                    Text = $"{MinSteps[i]}分"
                });
            }
            y += HChip + CardPad;
            layout.Cards.Add(new RectangleF(ContentX, cardTop, ContentW, y - cardTop));

            }

            // ---- 卡片 4：鼠标穿透（tab 2） ----
            if (tab == 2)
            {
            cardTop = y;
            y += CardPad;
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(ContentX + CardPad, y, innerW, HSection),
                Text = "鼠标穿透"
            });
            y += HSection + InGap;

            var ptW = (innerW - CellGap * 2f) / 3f;
            for (var i = 0; i < 3; i++)
            {
                cells.Add(new Cell
                {
                    Kind = CellKind.Seg,
                    Rect = new RectangleF(ContentX + CardPad + i * (ptW + CellGap), y, ptW, HRow),
                    Hit = HitPenetrateBase + i,
                    Index = i,
                    Group = GroupPenetrate,
                    Text = AppSettings.PenetrateName(i)
                });
            }
            y += HRow + CardPad;
            layout.Cards.Add(new RectangleF(ContentX, cardTop, ContentW, y - cardTop));

            }

            // ---- 卡片 5：外观（tab 0） ----
            if (tab == 0)
            {
            y += CardGap;
            cardTop = y;
            y += CardPad;
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(ContentX + CardPad, y, innerW, HSection),
                Text = "外观"
            });
            y += HSection + InGap;

            var segW = (innerW - LabelW - InGap - CellGap * 2f) / 3f;
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(ContentX + CardPad, y, LabelW, HRow),
                Text = "主题"
            });
            for (var i = 0; i < 3; i++)
            {
                cells.Add(new Cell
                {
                    Kind = CellKind.Seg,
                    Rect = new RectangleF(ContentX + CardPad + LabelW + InGap + i * (segW + CellGap), y, segW, HRow),
                    Hit = HitThemeBase + i,
                    Index = i,
                    Group = GroupTheme,
                    Text = Theme.NameOf((ThemeKind)i)
                });
            }
            y += HRow + InGap;

            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(ContentX + CardPad, y, LabelW, HChip),
                Text = "透明度"
            });
            cells.Add(new Cell
            {
                Kind = CellKind.Slider,
                Rect = new RectangleF(ContentX + CardPad + LabelW + InGap, y, innerW - LabelW - InGap, HChip),
                Hit = HitSlider
            });
            y += HChip + InGap;

            var tbW = (innerW - LabelW - InGap - CellGap * 3f) / 4f;
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(ContentX + CardPad, y, LabelW, HRow),
                Text = "任务栏"
            });
            for (var i = 0; i < 4; i++)
            {
                cells.Add(new Cell
                {
                    Kind = CellKind.Seg,
                    Rect = new RectangleF(ContentX + CardPad + LabelW + InGap + i * (tbW + CellGap), y, tbW, HRow),
                    Hit = HitTaskbarBase + i,
                    Index = i,
                    Group = GroupTaskbar,
                    Text = TaskbarGlass.NameOf(i)
                });
            }
            y += HRow + CardPad;
            layout.Cards.Add(new RectangleF(ContentX, cardTop, ContentW, y - cardTop));

            }

            // ---- 卡片 6：健康提醒（tab 3） ----
            if (tab == 3)
            {
            cardTop = y;
            y += CardPad;
            cells.Add(new Cell
            {
                Kind = CellKind.Switch,
                Rect = new RectangleF(ContentX + CardPad, y, innerW, HRow),
                Hit = HitHealthBase,
                Index = -2,
                Label = "健康提醒"
            });
            y += HRow + InGap;

            // 三行任务：左开关（标签+小开关），右三档间隔
            var taskNames = new[] { "护眼", "久坐", "喝水" };
            var swW = 126f;   // 任务名+mm:ss 倒计时+开关，110 会把秒挤成省略号
            var pickAreaX = ContentX + CardPad + swW + CellGap;
            var hpickW = (innerW - swW - CellGap * 3f) / 3f;
            for (var t = 0; t < 3; t++)
            {
                cells.Add(new Cell
                {
                    Kind = CellKind.Switch,
                    Rect = new RectangleF(ContentX + CardPad, y, swW, HRow),
                    Hit = HitHealthTaskBase + t,
                    Index = 10 + t,
                    Label = taskNames[t]
                });
                for (var j = 0; j < 3; j++)
                {
                    cells.Add(new Cell
                    {
                        Kind = CellKind.Pick,
                        Rect = new RectangleF(pickAreaX + j * (hpickW + CellGap), y + 1f, hpickW, HChip),
                        Hit = HitHealthPickBase + t * 3 + j,
                        Index = j,
                        Group = t,
                        Text = $"{HealthSteps[t][j]}分"
                    });
                }
                y += HRow + InGap;
            }

            // 休息时长档位（与任务档位同列对齐）
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(ContentX + CardPad, y, swW, HRow),
                Text = "休息时长"
            });
            for (var j = 0; j < 3; j++)
            {
                cells.Add(new Cell
                {
                    Kind = CellKind.Pick,
                    Rect = new RectangleF(pickAreaX + j * (hpickW + CellGap), y + 1f, hpickW, HChip),
                    Hit = HitRestPickBase + j,
                    Index = j,
                    Text = $"{RestSteps[j]}秒"
                });
            }
            y += HRow + InGap;

            // 预告倒计时档位：到期前几秒右下角气泡
            cells.Add(new Cell
            {
                Kind = CellKind.Section,
                Rect = new RectangleF(ContentX + CardPad, y, swW, HRow),
                Text = "预告倒计时"
            });
            for (var j = 0; j < 3; j++)
            {
                cells.Add(new Cell
                {
                    Kind = CellKind.Pick,
                    Rect = new RectangleF(pickAreaX + j * (hpickW + CellGap), y + 1f, hpickW, HChip),
                    Hit = HitPrePickBase + j,
                    Index = j,
                    Text = $"{PreSteps[j]}秒"
                });
            }
            y += HRow + InGap;

            cells.Add(new Cell
            {
                Kind = CellKind.Switch,
                Rect = new RectangleF(ContentX + CardPad, y, innerW, HRow),
                Hit = HitHealthBase + 1,
                Index = 13,
                Label = "离开回来自动重置计时"
            });
            y += HRow + CardPad;
            layout.Cards.Add(new RectangleF(ContentX, cardTop, ContentW, y - cardTop));

            }

            // ---- 底部信息 + 版本号 ----
            // 窗口高度定死按常驻显示 tab（内容最多的一页），切 tab 不变高矮
            if (tab != 0) y = BuildLayout(chipCount, 0).Height - (HInfo + HVersion + 10f);
            else y = Math.Max(y, tabBottom);
            cells.Add(new Cell
            {
                Kind = CellKind.Info,
                Rect = new RectangleF(PadX, y, FullW, HInfo)
            });
            y += HInfo;
            cells.Add(new Cell
            {
                Kind = CellKind.Version,
                Rect = new RectangleF(PadX, y, FullW, HVersion)
            });
            y += HVersion + 10f;

            layout.Height = tab == 0 ? y : BuildLayout(chipCount, 0).Height;
            return layout;
        }

        /// <summary>滑条的轨道区（去掉右侧的百分比字）。</summary>
        private static RectangleF TrackOf(RectangleF slider) =>
            new(slider.X, slider.Y + slider.Height / 2f - 2.5f, slider.Width - 38f, 5f);

        // ---------- 画面 ----------

        protected override void PaintContent(Graphics g, Size size, float scale)
        {
            if (size.Width <= 0 || size.Height <= 0) return;

            // 静态内容画进缓存位图：鼠标划过时只叠一块高亮，不再把整页的字重排一遍。
            // 以前每次 hover 变化都重画整页（渐变 + 二十来段文字），一帧十几毫秒，看着就是"发粘"。
            EnsureContent(size, scale);
            if (_contentCache != null) g.DrawImageUnscaled(_contentCache, 0, 0);

            g.ScaleTransform(scale, scale);
            var pal = Theme.P;

            // 每个格子各自有一个 0~1 的高亮量：鼠标划过去是一串连续过渡，
            // 不是"上块淡出 + 这块淡入"两层一起从 0 重跑（那样快速划过会闪）。
            for (var i = 0; i < _hoverLv.Length; i++)
            {
                var lv = _hoverLv[i];
                if (lv <= 0.004f) continue;
                DrawHoverBlock(g, i, lv, i == _press ? _pressLv : 0f);
            }

            // 穿透那句说明跟着鼠标停在哪一档走（一句话，每帧画也不心疼）
            DrawPenetrateHint(g, pal);

            // 滑条的填充/把手/百分比：每帧现画，拖动和回弹完全不碰静态层
            DrawSliderLive(g, pal);

            // 格子右边的下拉箭头：每帧现画，才能单独跟着鼠标亮
            DrawChipArrows(g, pal);

            // CPU / GPU 格子上点开的小菜单：叠在静态层上面画，开了就盖住下面几行
            DrawSubMenu(g, pal);

            g.ResetTransform();
        }

        private Bitmap? _contentCache;
        private Graphics? _contentG;
        private bool _contentDirty = true;
        private float _contentScale;   // 静态层是按哪个缩放画的：尺寸没变但 DPI/Zoom 变了也要重建

        /// <summary>数据/开关/主题变了要重画静态层；纯粹挪鼠标不碰它。</summary>
        private void InvalidateContent() => _contentDirty = true;

        /// <summary>重画整页（会重算静态层）。</summary>
        private void Redraw()
        {
            _contentDirty = true;
            Render();
        }

        private void EnsureContent(Size size, float scale)
        {
            if (_contentCache == null || _contentCache.Width != size.Width || _contentCache.Height != size.Height
                || Math.Abs(_contentScale - scale) > 0.001f)
            {
                _contentScale = scale;
                _contentG?.Dispose();
                _contentCache?.Dispose();
                _contentCache = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                _contentG = Graphics.FromImage(_contentCache);
                _contentG.SmoothingMode = SmoothingMode.AntiAlias;
                _contentG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                _contentG.PixelOffsetMode = PixelOffsetMode.HighQuality;
                _contentDirty = true;
            }

            if (!_contentDirty) return;

            _contentG!.Clear(Color.Transparent);
            _contentG.ScaleTransform(scale, scale);

            var saved = _hover;
            _hover = HitNone;          // 静态层永远不带 hover，悬停单独一层叠上去
            try { DrawCells(_contentG); }
            finally
            {
                _hover = saved;
                _contentG.ResetTransform();
            }

            _contentDirty = false;
        }

        /// <summary>
        /// 悬停高亮块：只是叠在静态层上的一块圆角亮底 + 强调色描边。
        /// press 是这个格子被按住的程度（0~1，45ms 内到位）：按住时底色再深一档、描边更实。
        /// </summary>
        private void DrawHoverBlock(Graphics g, int hit, float t, float press)
        {
            if (hit == HitNone || t <= 0.01f) return;

            Cell? target = null;
            foreach (var c in _layout.Cells)
                if (c.Hit == hit) { target = c; break; }
            if (target == null) return;

            // 标签行、底部信息、滑条轨道不给高亮块（滑条自己有把手）
            if (target.Kind is CellKind.Section or CellKind.Info or CellKind.Version or CellKind.Slider) return;
            if (target.Kind == CellKind.Seg && !SegEnabled(target)) return;

            var pal = Theme.P;
            var rect = target.Kind == CellKind.Close
                ? RectangleF.Inflate(target.Rect, -2.5f, -2.5f)
                : target.Rect;

            var radius = target.Kind switch
            {
                CellKind.Action => 9f,
                CellKind.Chip => 8f,
                CellKind.Close => 5f,
                CellKind.Switch => 7f,
                CellKind.Pick => 7f,
                _ => 8f
            };

            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundedPath(rect, radius);
            var fillA = (pal.Light ? 92 : 42) * t * (1f + 0.55f * press);
            var edgeA = 210f * t * (1f + 0.22f * press);
            using (var fill = new SolidBrush(Color.FromArgb((int)Math.Round(Math.Min(255f, fillA)), 255, 255, 255)))
                g.FillPath(fill, path);
            using var border = new Pen(Color.FromArgb((int)Math.Round(Math.Min(255f, edgeA)), pal.Accent), 1.3f);
            g.DrawPath(border, path);
        }

        /// <summary>穿透那句小字：鼠标停在哪一档就解释哪一档，移开立刻回到当前选中的那档。</summary>
        private void DrawPenetrateHint(Graphics g, Palette pal)
        {
            Cell? row = null;
            foreach (var c in _layout.Cells)
                if (c.Kind == CellKind.Section && c.Text == "鼠标穿透") { row = c; break; }
            if (row == null) return;

            var mode = AppSettings.PenetrateClamp(_main.Settings.PenetrateMode);
            foreach (var c in _layout.Cells)
                if (c.Kind == CellKind.Seg && c.Group == GroupPenetrate && c.Hit == _hover) mode = c.Index;

            var right = ContentRight - CardPad;
            TextOut(g, PtHint(mode), _fHint, pal.TextFaint,
                new RectangleF(right - 200f, row.Rect.Y, 200f, row.Rect.Height),
                ContentAlignment.MiddleRight);
        }

        private void DrawCells(Graphics g)
        {
            var pal = Theme.P;
            var data = _main.GetIslandData();
            var layout = _layout;

            // 卡片底：浅色一层柔光 + 一根细边，分组靠它，不靠分割线
            foreach (var card in layout.Cards)
            {
                using var path = RoundedPath(card, 10f);
                using (var fill = new SolidBrush(Color.FromArgb(pal.Light ? 64 : 26, 255, 255, 255)))
                    g.FillPath(fill, path);
                using var border = new Pen(
                    Color.FromArgb(pal.Light ? 46 : 20, pal.Edge), 1f);
                g.DrawPath(border, path);
            }

            foreach (var cell in layout.Cells)
            {
                switch (cell.Kind)
                {
                    case CellKind.Section:
                        DrawSection(g, cell, pal);
                        break;
                    case CellKind.Close:
                        DrawClose(g, cell, pal);
                        break;
                    case CellKind.Action:
                        DrawAction(g, cell, pal);
                        break;
                    case CellKind.Chip:
                        DrawChip(g, cell, pal);
                        break;
                    case CellKind.Switch:
                        DrawSwitch(g, cell, pal);
                        break;
                    case CellKind.Seg:
                        DrawSeg(g, cell, pal);
                        break;
                    case CellKind.Pick:
                        DrawPick(g, cell, pal);
                        break;
                    case CellKind.Slider:
                        DrawSlider(g, cell, pal);
                        break;
                    case CellKind.Info:
                        DrawInfo(g, cell, pal, data);
                        break;
                    case CellKind.Tab:
                        DrawTab(g, cell, pal);
                        break;
                    case CellKind.Version:
                        TextOut(g, "v" + Updater.VersionText, _fVersion, pal.TextFaint,
                            cell.Rect, ContentAlignment.MiddleCenter);
                        break;
                }
            }
        }

        /// <summary>左侧 tab 项：选中态浮雕小卡，未选中只留文字；摘要小字现算。</summary>
        private void DrawTab(Graphics g, Cell cell, Palette pal)
        {
            var selected = cell.Index == _tab;
            if (selected) DrawEmboss(g, cell.Rect, 9f, pal, lit: true);
            var nameRect = new RectangleF(cell.Rect.X + 10f, cell.Rect.Y + 5f, cell.Rect.Width - 16f, 16f);
            TextOut(g, cell.Text, selected ? _fSection : _fRow,
                selected ? pal.TextStrong : pal.TextBody, nameRect, ContentAlignment.MiddleLeft);
            var sub = cell.Index switch
            {
                0 => $"{_chips.FindAll(c => c.Get()).Count} 项",
                1 => _main.Settings.AutoCleanEnabled
                    ? $"{_main.Settings.AutoCleanPercent}%·{_main.Settings.AutoCleanIntervalMin}分"
                    : "已关",
                2 => AppSettings.PenetrateName(AppSettings.PenetrateClamp(_main.Settings.PenetrateMode)),
                _ => _main.Health.Summary()
            };
            var subRect = new RectangleF(cell.Rect.X + 10f, cell.Rect.Y + 22f, cell.Rect.Width - 16f, 14f);
            TextOut(g, sub, _fHint, pal.TextFaint, subRect, ContentAlignment.MiddleLeft);
        }

        /// <summary>卡片标题 / 行首标签。右侧那句小字按当前状态现算，不占布局。</summary>
        private void DrawSection(Graphics g, Cell cell, Palette pal)
        {
            var isTitle = cell.Text is "系统状态" or "常驻显示" or "常规" or "鼠标穿透" or "外观";
            var font = cell.Text == "系统状态" ? _fTitle : isTitle ? _fSection : _fRow;
            var color = cell.Text == "系统状态" ? pal.TextStrong : isTitle ? pal.TextMuted : pal.TextBody;
            TextOut(g, cell.Text, font, color, cell.Rect, ContentAlignment.MiddleLeft);

            var sub = cell.Text switch
            {
                // 穿透那句小字在悬停层里单独画（跟着鼠标走），静态层不画，免得两处互相覆盖
                "鼠标穿透" => string.Empty,
                "外观" => TaskbarGlass.Supported ? string.Empty : "任务栏仅 Win11 支持",
                _ => cell.Sub
            };
            if (sub.Length == 0) return;

            // 标题只占左半边时，小字就贴在整行右端；挤压到标签列也不重叠
            var right = ContentRight - CardPad;
            TextOut(g, sub, _fHint, pal.TextFaint,
                new RectangleF(right - 200f, cell.Rect.Y, 200f, cell.Rect.Height),
                ContentAlignment.MiddleRight);
        }

        /// <summary>穿透档位右边那句小字：让人一眼看出这档什么意思、要改去哪儿改。</summary>
        private static string PtHint(int mode) => mode switch
        {
            1 => "全程穿透 · 改档去托盘右键",
            2 => "悬停时智能判断",
            _ => "小长条不穿透"
        };

        private void DrawClose(Graphics g, Cell cell, Palette pal)
        {
            var rect = cell.Rect;
            if (_hover == HitClose)
            {
                using var hoverPath = RoundedPath(rect, 5f);
                using var hoverFill = new SolidBrush(Color.FromArgb(46, 255, 255, 255));
                g.FillPath(hoverFill, hoverPath);
            }

            using var dash = new Pen(Color.FromArgb(_hover == HitClose ? 240 : 170, pal.TextBody), 1.6f);
            g.DrawLine(dash, rect.Left + 7f, rect.Y + rect.Height / 2f, rect.Right - 7f, rect.Y + rect.Height / 2f);
        }

        /// <summary>顶部三块主操作：横排图标 + 文字，比原来那三张大卡轻一档。</summary>
        private void DrawAction(Graphics g, Cell cell, Palette pal)
        {
            var rect = cell.Rect;
            var lit = _hover == cell.Hit;

            DrawSurface(g, rect, 9f, pal, false, lit, true);

            const float iconSize = 17f;
            const float textW = 58f;
            var startX = rect.X + (rect.Width - (iconSize + 6f + textW)) / 2f;
            var icon = new RectangleF(startX, rect.Y + (rect.Height - iconSize) / 2f, iconSize, iconSize);
            Glyph.Draw(g, GlyphFor(cell.Index), icon, Color.FromArgb(lit ? 255 : 226, pal.CellIcon), 1.4f);

            TextOut(g, cell.Text, _fAction, lit ? pal.TextStrong : pal.CellText,
                new RectangleF(startX + iconSize + 6f, rect.Y, textW, rect.Height), ContentAlignment.MiddleLeft);
        }

        /// <summary>
        /// 显示内容：多选。开着的用强调色淡底 + 强调色字（不是实心块），关着的只剩一根细边。
        /// 实心块一多整张卡就发闷，淡底既看得出开了几项，又不抢视线。
        /// </summary>
        private void DrawChip(Graphics g, Cell cell, Palette pal)
        {
            var chip = _chips[cell.Index];
            var on = chip.Get();
            var lit = _subMenuAnchor == cell.Hit;

            DrawSurface(g, cell.Rect, 8f, pal, false, lit, true, on ? pal.Accent : (Color?)null);

            // CPU / GPU 这两格右边留一小截给下拉箭头。箭头本身不画在缓存里——
            // 它要跟着鼠标单独亮，画进静态层就没法变了，见 DrawChipArrows。
            var hasMenu = MenuKeys(cell.Index).Count > 0;
            var textRect = cell.Rect;
            if (hasMenu)
                textRect = new RectangleF(cell.Rect.X + 4f, cell.Rect.Y, cell.Rect.Width - 22f, cell.Rect.Height);

            TextOut(g, chip.Text, _fChip, on ? pal.Accent : pal.ChipText,
                textRect, ContentAlignment.MiddleCenter);
        }

        /// <summary>CPU / GPU 格子右侧那个小箭头：跟着鼠标单独亮，亮的时候自己带一小块底色。</summary>
        private void DrawChipArrows(Graphics g, Palette pal)
        {
            foreach (var cell in _layout.Cells)
            {
                if (cell.Kind != CellKind.Chip || MenuKeys(cell.Index).Count == 0) continue;

                var open = _subMenuAnchor == cell.Hit;
                var hot = _hover == HitSubMenuBase + cell.Index;
                var rect = ArrowZone(cell.Rect);

                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (hot || open)
                {
                    // 高亮块整个待在这一格的圆角里头：以前往上下各撑 3px，
                    // 实机上就是一小块淡橙糊在格子边缘外头，看着像脏了。
                    var box = new RectangleF(rect.X + 1.5f, cell.Rect.Y + 2.5f, rect.Width - 3f, cell.Rect.Height - 5f);
                    using var path = RoundedPath(box, 5f);
                    using var fill = new SolidBrush(Color.FromArgb(pal.Light ? 34 : 46, pal.Accent));
                    g.FillPath(fill, path);
                }

                var color = hot || open ? pal.Accent : pal.TextMuted;
                TextOut(g, open ? "▴" : "▾", _fHint, color, rect, ContentAlignment.MiddleCenter);
            }
        }

        /// <summary>箭头的热区和绘制区（右侧 18 宽那一小条）。</summary>
        private static RectangleF ArrowZone(RectangleF chip) =>
            new(chip.Right - 18f, chip.Y, 16f, chip.Height);

        // ---------- CPU / GPU 上的细项小菜单 ----------
        // 常驻显示里的 CPU、GPU 两个格子在右边留了一小截箭头，点开会落下一个小卡片，
        // 温度、频率、功耗、电压都摆在里头，多选，勾哪个长条上就多显示哪一个。
        // 不单独占一张卡：设置页本来就长，这几项只有点 CPU/GPU 时才想得起来去调。

        private int _subMenuAnchor = HitNone;

        private const float MenuCellW = 84f;   // 74 放不下"1%低帧"，字被截成"1%…"
        private const float MenuCellH = 26f;
        private const float MenuPad = 8f;
        private const float MenuGap = 5f;

        /// <summary>这一格有没有下拉：只要有细项就有（CPU / GPU 是温度频率功耗，FPS 是 1% 低帧）。</summary>
        private static List<string> MenuKeys(int chipIndex)
        {
            var keys = new List<string>(4);
            if (chipIndex < 0 || chipIndex >= SysDeck.Core.Metrics.All.Length) return keys;

            // 别再写死是哪几格：以后哪一项加了细项，下拉自动就有
            var kind = SysDeck.Core.Metrics.All[chipIndex].Kind;
            foreach (var def in SysDeck.Core.Metrics.SubsOf(kind)) keys.Add(def.Key);
            return keys;
        }

        private Cell? FindCell(int hit)
        {
            foreach (var c in _layout.Cells) if (c.Hit == hit) return c;
            return null;
        }

        /// <summary>菜单落在箭头下面；贴到底就翻到格子上方，别被窗口边缘切掉。</summary>
        private RectangleF SubMenuRect()
        {
            if (_subMenuAnchor == HitNone) return RectangleF.Empty;
            var anchor = FindCell(_subMenuAnchor);
            if (anchor == null) return RectangleF.Empty;

            var n = _menuKeys.Count;
            var cols = n > 1 ? 2 : 1;
            var rows = (n + cols - 1) / cols;
            if (rows < 1) rows = 1;

            var w = MenuCellW * cols + MenuGap * (cols - 1) + MenuPad * 2f;
            var h = MenuCellH * rows + MenuGap * (rows - 1) + MenuPad * 2f;

            var x = anchor.Rect.Right - w;
            if (x < PadX + CardPad) x = PadX + CardPad;
            if (x + w > ContentRight) x = ContentRight - w;

            var y = anchor.Rect.Bottom + 5f;
            if (y + h > _layout.Height - 10f) y = anchor.Rect.Top - 5f - h;

            return new RectangleF(x, y, w, h);
        }

        /// <summary>菜单里第 i 格的位置（两列，行优先）。</summary>
        private static RectangleF MenuItemRect(RectangleF menu, int count, int i)
        {
            var cols = count > 1 ? 2 : 1;
            var col = i % cols;
            var row = i / cols;
            return new RectangleF(
                menu.X + MenuPad + col * (MenuCellW + MenuGap),
                menu.Y + MenuPad + row * (MenuCellH + MenuGap),
                MenuCellW, MenuCellH);
        }

        private void OpenSubMenu(int chipIndex)
        {
            var keys = MenuKeys(chipIndex);
            if (keys.Count == 0) return;

            var hit = HitChipBase + chipIndex;
            if (_subMenuAnchor == hit)
            {
                CloseSubMenu();
                return;
            }

            _subMenuAnchor = hit;
            _menuKeys.Clear();
            _menuKeys.AddRange(keys);
            Redraw();
        }

        private void CloseSubMenu()
        {
            if (_subMenuAnchor == HitNone) return;
            _subMenuAnchor = HitNone;
            _menuKeys.Clear();
            Redraw();
        }

        private void DrawSubMenu(Graphics g, Palette pal)
        {
            var menu = SubMenuRect();
            if (menu.Width <= 0f) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 一圈很淡的投影：菜单压在下面几行字上，没影子就分不清谁在上面
            for (var k = 3; k >= 1; k--)
            {
                var sr = RectangleF.Inflate(menu, k * 1.5f, k * 1.5f);
                sr.Offset(0f, k * 0.9f);
                using var sp = RoundedPath(sr, 10f + k);
                using var sb = new SolidBrush(Color.FromArgb(pal.Light ? 10 : 16, 0, 0, 0));
                g.FillPath(sb, sp);
            }

            using (var path = RoundedPath(menu, 10f))
            {
                using (var fill = new SolidBrush(pal.Light
                           ? Color.FromArgb(253, 251, 247)
                           : Color.FromArgb(38, 46, 58)))
                    g.FillPath(fill, path);

                using (var pen = new Pen(pal.Light
                           ? Color.FromArgb(70, 120, 100, 80)
                           : Color.FromArgb(60, 0, 0, 0), 1f))
                    g.DrawPath(pen, path);
            }

            for (var i = 0; i < _menuKeys.Count; i++)
            {
                var def = SysDeck.Core.Metrics.SubByKey(_menuKeys[i]);
                if (def == null) continue;

                var rect = MenuItemRect(menu, _menuKeys.Count, i);
                var ok = def.Available();
                var on = ok && def.Get(_main.Settings);
                var lit = ok && _hover == HitSubMenuItemBase + i;

                if (lit)
                {
                    using var hl = RoundedPath(rect, 6f);
                    using var hb = new SolidBrush(pal.Light ? Color.FromArgb(26, 0, 0, 0) : Color.FromArgb(44, 255, 255, 255));
                    using var hp = new Pen(Color.FromArgb(pal.Light ? 18 : 30, 0, 0, 0), 1f);
                    g.FillPath(hb, hl);
                    g.DrawPath(hp, hl);
                }

                var box = new RectangleF(rect.X + 6f, rect.Y + (rect.Height - 11f) / 2f, 11f, 11f);
                using (var boxPath = RoundedPath(box, 3f))
                {
                    if (on)
                    {
                        using var fill = new SolidBrush(pal.Accent);
                        g.FillPath(fill, boxPath);
                        using var tick = new Pen(Color.White, 1.6f);
                        g.DrawLines(tick, new[]
                        {
                            new PointF(box.X + 2.6f, box.Y + 5.6f),
                            new PointF(box.X + 4.8f, box.Y + 8f),
                            new PointF(box.X + 8.6f, box.Y + 3.2f)
                        });
                    }
                    else
                    {
                        using var pen = new Pen(ok
                            ? Color.FromArgb(pal.Light ? 120 : 110, 255, 255, 255)
                            : Color.FromArgb(50, 128, 128, 128), 1.2f);
                        g.DrawPath(pen, boxPath);
                    }
                }

                var color = !ok ? pal.TextFaint : on ? pal.TextStrong : pal.ChipText;
                TextOut(g, def.Label, _fChip, color,
                    new RectangleF(box.Right + 6f, rect.Y, rect.Width - box.Width - 16f, rect.Height),
                    ContentAlignment.MiddleLeft);
            }
        }

        /// <summary>一行一个开关：左边标签，右边小胶囊。检查更新不是开关，整行就是个按钮。</summary>
        private void DrawSwitch(Graphics g, Cell cell, Palette pal)
        {
            var rect = cell.Rect;
            var lit = _hover == cell.Hit;

            if (lit)
            {
                using var path = RoundedPath(RectangleF.Inflate(rect, 0f, 1f), 7f);
                using var fill = new SolidBrush(Color.FromArgb(pal.Light ? 104 : 56, 255, 255, 255));
                g.FillPath(fill, path);
            }

            var isButton = cell.Index == 3;
            if (isButton)
            {
                TextOut(g, cell.Label, _fChip, lit ? pal.Accent : pal.CellText,
                    rect, ContentAlignment.MiddleLeft);
                // 右边一个箭头：不是开关，是个"点了就去做"的动作，别让人以为少画了个开关
                TextOut(g, "›", _fChip, lit ? pal.Accent : pal.TextFaint,
                    new RectangleF(rect.Right - 14f, rect.Y, 14f, rect.Height), ContentAlignment.MiddleRight);
                return;
            }

            var on = SwitchState(cell.Index);
            TextOut(g, cell.Label, _fChip, on ? pal.TextStrong : pal.TextBody,
                new RectangleF(rect.X + 2f, rect.Y, rect.Width - 44f, rect.Height), ContentAlignment.MiddleLeft);

            // 健康任务名后小字倒计时（Index 10/11/12 = 护眼/久坐/喝水）
            if (cell.Index >= 10 && cell.Index <= 12)
            {
                var cd = _main.Health.RemainingText(cell.Index - 10);
                if (cd.Length > 0)
                {
                    var labelW = g.MeasureString(cell.Label, _fChip).Width;
                    var cdX = rect.X + 2f + labelW + 3f;
                    TextOut(g, cd, _fHint, pal.TextFaint,
                        new RectangleF(cdX, rect.Y + 1f, rect.Right - 38f - cdX, rect.Height),
                        ContentAlignment.MiddleLeft);
                }
            }

            const float swW = 34f, swH = 18f;
            var sw = new RectangleF(rect.Right - swW - 2f, rect.Y + (rect.Height - swH) / 2f, swW, swH);
            DrawSmallSwitch(g, sw, on, lit, pal);
        }

        private bool SwitchState(int index) => index switch
        {
            0 => _main.IsTopMost,
            1 => AutoStart.IsEnabled(),
            2 => _main.IsBallMode,       // 只有真收成了托盘球才算"在托盘里"
            -2 => _main.Settings.HealthEnabled,
            10 => _main.Settings.EyeEnabled,
            11 => _main.Settings.SitEnabled,
            12 => _main.Settings.WaterEnabled,
            13 => _main.Settings.IdleResetEnabled,
            _ => _main.Settings.AutoCleanEnabled
        };

        /// <summary>分段格：主题 / 穿透 / 任务栏共用一套画法。</summary>
        private void DrawSeg(Graphics g, Cell cell, Palette pal)
        {
            var selected = SegSelected(cell);
            var enabled = SegEnabled(cell);
            var lit = enabled && _hover == cell.Hit;

            DrawSurface(g, cell.Rect, 8f, pal, enabled && selected, lit, enabled);

            var color = !enabled ? pal.TextFaint : selected ? pal.AccentText : pal.ChipText;
            TextOut(g, cell.Text, _fChip, color, cell.Rect, ContentAlignment.MiddleCenter);
        }

        private bool SegSelected(Cell cell) => cell.Group switch
        {
            GroupTheme => Theme.Kind == (ThemeKind)cell.Index,
            GroupPenetrate => AppSettings.PenetrateClamp(_main.Settings.PenetrateMode) == cell.Index,
            _ => _main.Settings.TaskbarGlassMode == cell.Index
        };

        private bool SegEnabled(Cell cell) => cell.Group != GroupTaskbar || TaskbarGlass.Supported;

        private void DrawPick(Graphics g, Cell cell, Palette pal)
        {
            var st = _main.Settings;
            var selected =
                cell.Hit >= HitPrePickBase ? st.PreNotifySeconds == PreSteps[cell.Index]
                : cell.Hit >= HitRestPickBase ? st.RestSeconds == RestSteps[cell.Index]
                : cell.Hit >= HitHealthPickBase ? HealthMinutesOf(cell.Group) == HealthSteps[cell.Group][cell.Index]
                : cell.Hit >= HitAutoMinBase ? st.AutoCleanIntervalMin == MinSteps[cell.Index]
                : st.AutoCleanPercent == PctSteps[cell.Index];
            var lit = _hover == cell.Hit;

            DrawSurface(g, cell.Rect, 7f, pal, selected, lit, true);
            TextOut(g, cell.Text, _fChip, selected ? pal.AccentText : pal.ChipText,
                cell.Rect, ContentAlignment.MiddleCenter);
        }

        private int HealthMinutesOf(int task) => task switch
        {
            0 => _main.Settings.EyeMinutes,
            1 => _main.Settings.SitMinutes,
            _ => _main.Settings.WaterMinutes
        };

        /// <summary>横向滑条：低透明度在左。右侧跟一个百分比，拖的时候不用猜。</summary>
        /// <summary>
        /// 滑条里"不动"的那层：只有一条灰色轨道底。填充段、把手、百分比都在 DrawSliderLive 里每帧现画，
        /// 这样拖动和回弹只需重推一帧叠加层，不必把整页文字重建一遍（以前就是每 12ms 重画整页，才不跟手）。
        /// </summary>
        private void DrawSlider(Graphics g, Cell cell, Palette pal)
        {
            var track = TrackOf(cell.Rect);

            using (var back = new SolidBrush(pal.Track))
            using (var path = RoundedPath(track, track.Height / 2f))
                g.FillPath(back, path);
        }

        /// <summary>滑条每帧现画的部分：填充、把手、右侧百分比。</summary>
        private void DrawSliderLive(Graphics g, Palette pal)
        {
            var cell = _sliderCell;
            if (cell == null) return;

            var track = TrackOf(cell.Rect);
            if (track.Width <= 1f) return;

            var ratio = (_draggingSlider || Math.Abs(_sliderOver) > 0.01f)
                ? Num.Clamp(_sliderVal, 0f, 1f)
                : Num.Clamp((float)_main.Settings.Opacity, 0f, 1f);

            // 把手位置 = 轨道上的位置 + 越界那点橡皮筋位移（逻辑像素）
            var knobX = track.X + track.Width * ratio + _sliderOver;

            // 已填充的那一段永远不画出轨道外
            var filled = Math.Min(knobX, track.Right) - track.X;
            if (filled > 0.6f)
            {
                using var accent = new SolidBrush(pal.Accent);
                using var path = RoundedPath(new RectangleF(track.X, track.Y, filled, track.Height), track.Height / 2f);
                g.FillPath(accent, path);
            }

            var cy = track.Y + track.Height / 2f;
            using (var knob = new SolidBrush(pal.AccentText))
                g.FillEllipse(knob, knobX - 5f, cy - 5f, 10f, 10f);
            using (var ring = new Pen(pal.Accent, 1.6f))
                g.DrawEllipse(ring, knobX - 5f, cy - 5f, 10f, 10f);

            TextOut(g, $"{(int)Math.Round(ratio * 100)}%", _fChip, pal.TextMuted,
                new RectangleF(cell.Rect.Right - 36f, cell.Rect.Y, 36f, cell.Rect.Height),
                ContentAlignment.MiddleRight);
        }

        private void DrawInfo(Graphics g, Cell cell, Palette pal, IslandData data)
        {
            var mem = data.RamTotalGb > 0.1
                ? $"物理内存 {data.RamUsedGb:0.0} / {data.RamTotalGb:0.0} GB"
                : "物理内存 --";
            TextOut(g, $"{mem}　·　运行 {data.UptimeHours} 小时", _fChip, pal.TextMuted,
                cell.Rect, ContentAlignment.MiddleCenter);
        }

        /// <summary>
        /// 统一的格子底：tint 有值就是"多选开着"的淡强调色；selected 是单选独占（实心强调色）；
        /// 都没有时只有极淡的白 + 一根细边，悬停把白提亮。
        /// 以前每个格子都是浮雕阴影，一屏十几个阴影互相打架，看着就是"按钮堆"。
        /// </summary>
        private static void DrawSurface(Graphics g, RectangleF rect, float radius, Palette pal,
            bool selected, bool lit, bool enabled, Color? tint = null)
        {
            if (rect.Width <= 0.5f || rect.Height <= 0.5f) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundedPath(rect, radius);

            if (selected)
            {
                using var fill = new SolidBrush(pal.Accent);
                g.FillPath(fill, path);
                if (lit)
                {
                    using var bright = new SolidBrush(Color.FromArgb(30, 255, 255, 255));
                    g.FillPath(bright, path);
                }
            }
            else if (tint.HasValue)
            {
                // 开着的那一格悬停也加深一档，不然多选格点了没反应的感觉
                var tintA = lit ? (pal.Light ? 56 : 68) : (pal.Light ? 26 : 40);
                using (var fill = new SolidBrush(Color.FromArgb(tintA, tint.Value)))
                    g.FillPath(fill, path);
            }
            else if (enabled || lit)
            {
                // 悬停要"一眼看得出压上去了"：以前 lit 只比常态亮一档，实机上几乎看不出来。
                // 现在常态更淡一档、悬停明显提亮，另外补一层更亮的描边
                var alpha = !enabled ? 14 : lit ? (pal.Light ? 208 : 82) : (pal.Light ? 64 : 20);
                using var fill = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255));
                g.FillPath(fill, path);
            }

            var borderColor = selected
                ? Color.FromArgb(70, pal.Accent)
                : tint.HasValue
                    ? Color.FromArgb(pal.Light ? 150 : 170, tint.Value)
                    : Color.FromArgb(enabled ? (lit ? 205 : 38) : 22, lit ? pal.Accent : pal.Edge);
            using var border = new Pen(borderColor, lit && !selected ? 1.4f : 1f);
            g.DrawPath(border, path);
        }

        /// <summary>小胶囊开关（34×18），所有开关行共用。</summary>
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
                using var border = new Pen(on ? Color.FromArgb(0, 0, 0, 0) : Color.FromArgb(110, pal.TextMuted), 1f);
                g.DrawPath(border, path);
            }

            var knobR = sw.Height / 2f - 2f;
            var knobX = on ? sw.Right - knobR - 2f : sw.Left + knobR + 2f;
            using var knob = new SolidBrush(on ? pal.AccentText : Color.FromArgb(245, 255, 255, 255));
            g.FillEllipse(knob, knobX - knobR, sw.Y + sw.Height / 2f - knobR, knobR * 2f, knobR * 2f);
        }

        // ---------- 鼠标 ----------

        private int HitTest(Point location)
        {
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var point = new PointF(location.X / s, location.Y / s);

            // 菜单开着的时候它压在最上面，先按它算
            if (_subMenuAnchor != HitNone)
            {
                var menu = SubMenuRect();

                // 锚点那一格没了（改布局、切主题重排）时 SubMenuRect 返回 Empty，
                // 而 MenuItemRect 是"从菜单左上角往里加 Pad"算的，空矩形会算出一块
                // 落在面板左上角 (8,8) 的隐形热区：看不见菜单，点一下却切了细项开关。
                if (menu.Width <= 0f || menu.Height <= 0f)
                {
                    CloseSubMenu();
                }
                else
                {
                    for (var i = 0; i < _menuKeys.Count; i++)
                    {
                        var def = SysDeck.Core.Metrics.SubByKey(_menuKeys[i]);
                        if (def == null || !def.Available()) continue;
                        if (MenuItemRect(menu, _menuKeys.Count, i).Contains(point)) return HitSubMenuItemBase + i;
                    }

                    if (menu.Contains(point)) return HitNone;   // 落在菜单的空白处：既不点穿，也不高亮底下
                }
            }

            foreach (var cell in _layout.Cells)
            {
                if (cell.Hit == HitNone) continue;
                if (cell.Kind == CellKind.Seg && !SegEnabled(cell)) continue;   // Win10 上任务栏那排不算热区
                if (cell.Kind == CellKind.Chip && !cell.Enabled) continue;     // 格子上标了不可用的（现在没有）不算热区

                // 格子里右侧那一小截是下拉箭头，单独算一个热区
                if (cell.Kind == CellKind.Chip && MenuKeys(cell.Index).Count > 0)
                {
                    var arrow = RectangleF.Inflate(ArrowZone(cell.Rect), 3f, 2f);
                    if (arrow.Contains(point)) return HitSubMenuBase + cell.Index;
                }

                // 滑条热区横向扩宽：左侧越界回弹时把手探出格子左边缘，
                // 不扩宽的话点把手命中不了，要等弹簧回正才能再拖（右侧有百分比区兜着没这问题）
                var rect = cell.Kind == CellKind.Slider
                    ? RectangleF.Inflate(cell.Rect, 14f, 4f)
                    : cell.Rect;
                if (rect.Contains(point)) return cell.Hit;
            }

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

            SetHover(HitTest(e.Location));
            base.OnMouseMove(e);
        }

        /// <summary>
        /// 悬停只记"目标是哪一格"，亮度靠 AnimTick 每帧朝目标逼近（不归零重跑）。
        /// 早期做法是"上块淡出 + 这块淡入"共用一个从 0 数到 1 的进度，
        /// 鼠标在几个格子间快速划过时会连打几次 0→1，观感就是"慢半拍"。
        /// </summary>
        private void SetHover(int hit)
        {
            if (hit == _hover) return;

            _hover = hit;
            StartHoverAnim();

            // 只重推这一帧，不把静态层置脏：以前这里调 Redraw() → 每次鼠标掠过都重建二十来段文字，
            // 半秒的"粘手"就是它。现在静态层原封不动，只叠高亮块，而且推图合并到下一帧。
            RequestFrame();
        }

        private readonly Timer _frame;
        private bool _frameQueued;

        /// <summary>要一帧新画面。多次请求合并成一次推图。</summary>
        private void RequestFrame()
        {
            // 悬停动画活跃时 16ms tick 已在直接出帧，鼠标消息不必再叠一层合帧
            if (_hoverAnim.Enabled) return;
            if (_frameQueued || IsDisposed || _closing) return;
            _frameQueued = true;
            _frame.Start();
        }

        /// <summary>格子索引的上限（Hit 最大到 130+，留一倍余量）。</summary>
        private const int HoverLvMax = 256;

        /// <summary>
        /// 启动悬停动画。_hoverAnimAt 是"上次 tick 的时间"，只能在这里（定时器从停到启）
        /// 和 HoverAnimTick 里写：入口处每次都重置它，鼠标高频划过时 dt 被压到几毫秒，
        /// 高亮推进慢几倍，观感就是划过去了高亮慢慢爬。
        /// </summary>
        private void StartHoverAnim()
        {
            if (_hoverAnim.Enabled) return;
            _hoverAnimAt = Environment.TickCount;
            _hoverAnim.Start();
        }

        private readonly float[] _hoverLv = new float[HoverLvMax];   // 每格自己的高亮量 0~1
        private float _pressLv;                                       // 按住的程度 0~1
        private int _hoverAnimAt;
        private readonly Timer _hoverAnim;

        /// <summary>
        /// 一帧 16ms 的连续量推进：所有格子的高亮、按住反馈、滑条越界回弹。
        /// 全部用指数逼近 —— 天然可打断（从当前值接着走）、没有状态机、掉帧也不会跳。
        /// τ 的取法：hover 14ms（约 70ms 到 95%，接近 cubic-bezier(.16,1,.3,1) 的观感），
        /// 按下 9ms（约 45ms 到位，按下去立刻有反应）。
        /// </summary>
        private void HoverAnimTick()
        {
            if (!Alive) { _hoverAnim.Stop(); return; }

            var now = Environment.TickCount;
            var dt = unchecked(now - _hoverAnimAt);
            if (dt <= 0) dt = 16;
            if (dt > 100) dt = 100;                     // 卡了一下不追帧，直接当一帧处理
            _hoverAnimAt = now;

            var kHover = 1f - (float)Math.Exp(-dt / 14.0);
            var kPress = 1f - (float)Math.Exp(-dt / 9.0);
            var busy = false;

            for (var i = 0; i < _hoverLv.Length; i++)
            {
                var want = i == _hover ? 1f : 0f;
                var v = _hoverLv[i];
                if (Math.Abs(want - v) < 0.004f)
                {
                    if (v != want) _hoverLv[i] = want;
                    continue;
                }

                _hoverLv[i] = v + (want - v) * kHover;
                busy = true;
            }

            var pressWant = _press != HitNone ? 1f : 0f;
            if (Math.Abs(pressWant - _pressLv) < 0.004f)
            {
                if (_pressLv != pressWant) _pressLv = pressWant;
            }
            else
            {
                _pressLv += (pressWant - _pressLv) * kPress;
                busy = true;
            }

            // 滑条越界回弹：松手后把 _sliderOver 用欠阻尼弹簧拉回 0（冲过头一点再停，比线性归零有"弹"感）
            if (!_sliderHeld && (_sliderOver != 0f || _sliderV != 0f))
            {
                // 显式积分对步长敏感：卡顿时 dt 可能到 100ms，omega*dt 会到 2.5 直接发散。
                // 这里把步长卡在 33ms（omega*dt≈0.83，稳），慢一帧也不会把把手甩飞。
                var t = Math.Min(dt, 33) / 1000f;
                const double omega = 25.0;
                var acc = -omega * omega * _sliderOver - 2 * 0.62 * omega * _sliderV;
                _sliderV += (float)(acc * t);
                _sliderOver += (float)(_sliderV * t);
                if (Math.Abs(_sliderOver) < 0.05f && Math.Abs(_sliderV) < 2f)
                {
                    _sliderOver = 0f;
                    _sliderV = 0f;
                }

                busy = true;
            }

            if (!busy) _hoverAnim.Stop();
            // 动画 tick 本身就是 16ms 节拍，直接推这一帧，不再叠一层 11ms 合帧定时器；
            // 鼠标消息那条路仍走 RequestFrame 合帧，防 1000Hz 喂满 UI 线程
            if (Alive) Render();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            SetHover(HitNone);

            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) _press = HitTest(e.Location);

            if (_press == HitSlider)
            {
                _draggingSlider = true;
                _sliderHeld = true;
                _sliderV = 0f;
                _sliderVal = (float)_main.Settings.Opacity;
                _lastApply = 0;
                UpdateSlider(e.Location);
            }

            // 按下去立刻有反馈：走 16ms 那套连续量，45ms 到位
            StartHoverAnim();
            RequestFrame();

            base.OnMouseDown(e);
        }

        /// <summary>
        /// 结束滑条拖动并落定透明度。正常松手、捕获丢失、窗体失活、_watch 兜底都走这里，
        /// 保证 _draggingSlider/_sliderHeld 不会卡在 true 把面板锁死。
        /// </summary>
        private void EndSliderDrag()
        {
            if (!_draggingSlider) return;
            _draggingSlider = false;
            _sliderHeld = false;                       // 交给弹簧，从当前越界处弹回去
            _press = HitNone;

            // 回弹要先起跑：先让弹簧跑起来、推一帧，落定写盘排在后面
            StartHoverAnim();
            RequestFrame();

            // 静态层里已经没有滑条的活动部分，落定不需要 Redraw
            _main.SetOpacity(_sliderVal, true);
        }

        // 拖动中 Alt+Tab / Win 键 / 系统弹窗 / 锁屏会抢走鼠标捕获，OnMouseUp 永远不来
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            ClearPressOnCaptureLoss();
            EndSliderDrag();
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            ClearPressOnCaptureLoss();
            EndSliderDrag();
            base.OnDeactivate(e);
        }

        /// <summary>非拖动场景捕获丢失（按住按钮时 Alt+Tab 等）：清掉按下态，
        /// 否则那一格长期显示"按下"高亮直到下次点击。拖动中不清，EndSliderDrag 会处理。</summary>
        private void ClearPressOnCaptureLoss()
        {
            if (_press == HitNone || _draggingSlider) return;
            _press = HitNone;
            StartHoverAnim();
            RequestFrame();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (_draggingSlider)
                {
                    EndSliderDrag();
                }
                else
                {
                    var hit = HitTest(e.Location);

                    // 按下和松开必须在同一格：防手滑从「退出」划到「内存优化」松手
                    if (hit >= 0 && hit == _press) HandleClick(hit);
                }
            }

            _press = HitNone;

            // 松手的回落也要动画走完，别一下抽掉
            StartHoverAnim();
            RequestFrame();

            base.OnMouseUp(e);
        }

        private void HandleClick(int hit)
        {
            if (hit == HitClose) { ClosePanel(); return; }
            if (hit >= HitTabBase && hit < HitTabBase + TabCount) { SetTab(hit - HitTabBase); return; }

            // 菜单开着：点里面对应项就勾掉/加上，点外面这一下就算"收起来"，不顺手触发底下的开关
            if (_subMenuAnchor != HitNone)
            {
                if (hit >= HitSubMenuItemBase && hit < HitSubMenuItemBase + _menuKeys.Count)
                {
                    var key = _menuKeys[hit - HitSubMenuItemBase];
                    var def = SysDeck.Core.Metrics.SubByKey(key);
                    if (def != null && def.Available())
                    {
                        _main.SetDisplayOption(key, !def.Get(_main.Settings));
                        Redraw();
                    }
                    return;
                }

                if (hit < HitSubMenuBase || hit >= HitSubMenuBase + _chips.Count)
                {
                    CloseSubMenu();
                    return;
                }
            }

            if (hit >= HitSubMenuBase && hit < HitSubMenuBase + _chips.Count)
            {
                OpenSubMenu(hit - HitSubMenuBase);
                return;
            }

            if (hit >= HitChipBase && hit < HitChipBase + _chips.Count)
            {
                var chip = _chips[hit - HitChipBase];
                chip.Set(!chip.Get());
                Redraw();
                return;
            }

            switch (hit)
            {
                case HitTopMost:
                    _main.SetTopMost(!_main.IsTopMost);
                    Redraw();
                    return;
                case HitAutoStart:
                    _main.SetAutoStart(!AutoStart.IsEnabled());
                    Redraw();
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
                Redraw();
                return;
            }

            // 自动清理：开关 + 阈值 + 间隔，和内存优化页写的是同一组设置键
            if (hit == HitAutoClean)
            {
                var st = _main.Settings;
                st.AutoCleanEnabled = !st.AutoCleanEnabled;
                st.Save();
                Redraw();
                return;
            }

            if (hit >= HitAutoPctBase && hit < HitAutoPctBase + PctSteps.Length)
            {
                var st = _main.Settings;
                st.AutoCleanPercent = PctSteps[hit - HitAutoPctBase];
                st.Save();
                Redraw();
                return;
            }

            if (hit >= HitAutoMinBase && hit < HitAutoMinBase + MinSteps.Length)
            {
                var st = _main.Settings;
                st.AutoCleanIntervalMin = MinSteps[hit - HitAutoMinBase];
                st.Save();
                Redraw();
                return;
            }

            // 健康提醒：总开关 / 空闲重置 / 任务开关 / 间隔档位 / 休息时长
            if (hit == HitHealthBase || hit == HitHealthBase + 1
                || (hit >= HitHealthTaskBase && hit < HitHealthTaskBase + 3)
                || (hit >= HitHealthPickBase && hit < HitHealthPickBase + 9)
                || (hit >= HitRestPickBase && hit < HitRestPickBase + 3)
                || (hit >= HitPrePickBase && hit < HitPrePickBase + 3))
            {
                var st = _main.Settings;
                if (hit == HitHealthBase) { st.HealthEnabled = !st.HealthEnabled; _main.Health.ResetAll(); }
                else if (hit == HitHealthBase + 1) st.IdleResetEnabled = !st.IdleResetEnabled;
                else if (hit >= HitPrePickBase) st.PreNotifySeconds = PreSteps[hit - HitPrePickBase];
                else if (hit >= HitRestPickBase) st.RestSeconds = RestSteps[hit - HitRestPickBase];
                else if (hit >= HitHealthPickBase)
                {
                    var task = (hit - HitHealthPickBase) / 3;
                    var minutes = HealthSteps[task][(hit - HitHealthPickBase) % 3];
                    if (task == 0) st.EyeMinutes = minutes;
                    else if (task == 1) st.SitMinutes = minutes;
                    else st.WaterMinutes = minutes;
                    _main.Health.ResetTask(task);
                }
                else
                {
                    var task = hit - HitHealthTaskBase;
                    if (task == 0) st.EyeEnabled = !st.EyeEnabled;
                    else if (task == 1) st.SitEnabled = !st.SitEnabled;
                    else st.WaterEnabled = !st.WaterEnabled;
                    _main.Health.ResetTask(task);
                }
                st.Save();
                Redraw();
                return;
            }

            if (hit >= HitThemeBase && hit < HitThemeBase + 3)
            {
                _main.SetTheme((ThemeKind)(hit - HitThemeBase));
                Redraw();
                return;
            }

            if (hit >= HitTaskbarBase && hit < HitTaskbarBase + 4)
            {
                if (!TaskbarGlass.Supported) return;   // 双保险：热区已经挡掉，这里再挡一次
                _main.SetTaskbarGlass(hit - HitTaskbarBase);
                Redraw();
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

        /// <summary>
        /// 越界橡皮筋：拉出轨道多少，把手只跟其中一小段，且越拉越沉、拉不到天边。
        /// 公式是 excess*0.35/(1+|excess|/limit)，limit 取轨道宽度的 4%（最少 12px），
        /// 这样 400px 宽的滑条最多能被拉出去十来像素，手感明确又不会失控。
        /// </summary>
        private static float RubberBand(float over, float trackWidth)
        {
            if (over == 0f || trackWidth <= 1f) return 0f;

            var px = over * trackWidth;
            var limit = Math.Max(12f, trackWidth * 0.04f);
            var excess = px * 0.35f;
            return excess / (1f + Math.Abs(excess) / limit);
        }

        private void UpdateSlider(Point location)
        {
            var track = RectangleF.Empty;
            foreach (var cell in _layout.Cells)
                if (cell.Kind == CellKind.Slider) { track = TrackOf(cell.Rect); break; }
            if (track.Width <= 1f) return;

            var s = DpiScale <= 0 ? 1f : DpiScale;
            var x = location.X / s;

            // 横向滑条：往右拖变不透明
            var raw = (x - track.X) / track.Width;
            var ratio = Num.Clamp(raw, 0f, 1f);

            // 拖出轨道的那一段用橡皮筋顶住：把手会跟着往外挪一点，越拉越沉，
            // 但数值仍然夹在 0~1，松手后由弹簧把它送回轨道尽头。
            _sliderOver = RubberBand(raw - ratio, track.Width);

            // 把手按这个本地值画：先把位置画对，配置和小长条稍后才跟上，中间不产生延迟感
            _sliderVal = ratio;

            // 拖动时只重推一帧叠加层（内部 11ms 合并）。以前这里 Redraw() 会把整页
            // 渐变 + 二十来段文字重建一遍，每 12ms 一次，鼠标事件全排在后面 —— 那就是"不跟手"。
            RequestFrame();

            // 配置回写和小长条重画都比较贵（小长条是整条重绘），压到 ~40ms 一次。
            // 25fps 足够看清透明度在变，而鼠标这一侧每帧都在跟。
            var now = Num.TickMs;
            if (now - _lastApply >= 40)
            {
                _lastApply = now;
                _main.ApplyOpacityValue(ratio);
            }
        }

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

        /// <summary>
        /// 浮雕卡片：底下垫一层浅影、面上铺一道上亮下暗的渐变、顶边提一笔高光、底边压一道暗线。
        /// 主窗那边还在用（设置页内部改成平面格子了，但主窗的按钮还是这个质感）。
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
    }
}
