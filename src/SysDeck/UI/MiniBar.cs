using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace SysDeck.UI
{
    /// <summary>
    /// 小长条：主窗最小化后贴在屏幕顶部正中，只显示设置里勾选项目的主要数值。
    /// 位置固定（每次启动按鼠标所在那块屏重新居中，不能拖动）；点一下条身就在下面弹详情面板。
    /// 图钉决定两种状态：
    ///   置顶   —— 常驻显示、压在其他窗口上面；
    ///   不置顶 —— 鼠标一离开就收成屏幕顶边的一条细线，鼠标碰上去再展开。
    /// 不抢焦点（WS_EX_NOACTIVATE），压在游戏上点了也不会把游戏切出去。
    /// </summary>
    public sealed class MiniBar : GlassForm
    {
        private const float HeightLogical = 26f;
        private const float CollapsedLogical = 10f;   // 收起时窗口留的高度：线只有 3px，热区留 10px 才好碰
        private const float LineHeight = 2.6f;
        private const float PadLeft = 10f;
        private const float PadRight = 6f;
        private const float PinWidth = 20f;
        private const float ButtonGap = 4f;

        // 最左边的竖火箭（一键加速）：离图钉最远，点加速不会误碰置顶
        private const float RocketWidth = 20f;
        private const float RocketGap = 2f;
        // 游戏内 OSD 样式：一行一项竖着排，行高 17，最多四项（CPU / GPU / 内存 / FPS）
        private const float OsdRowLogical = 17f;
        private const float OsdPadY = 7f;
        private const float OsdRightPad = 10f;
        private const int OsdMaxRows = 5;
        private const float SeparatorWidth = 11f;   // 段间竖线的占位：从 15 收窄，给温度腾地方
        private const float ExtraGap = 2f;          // 负载和温度之间的空隙（贴着一点，别把段撑宽）

        // 展开箭头：底边正中一块很淡的四边形浮板，只看这一块能点
        // 高度压到 10：整条 26 高，文字到 17 就结束了，浮板贴着底下那条空档放，不压字
        private const float ArrowPlateW = 32f;
        private const float ArrowPlateH = 10f;
        private const float ArrowHitW = 36f;    // 热区比浮板略大一圈，好在浮板边沿上点中
        private const float ArrowHitH = 15f;

        // ---- 状态流水：只记"变状态"的时刻，出问题能直接看现场 ----
        // 默认不写盘；带 --diag 启动才开（Program.Main 里置位），平时一行日志都不落地。
        private static readonly string DiagPath =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sysdeck_minibar.log");

        /// <summary>是否记录状态流水（--diag 启动时为 true）。</summary>
        internal static bool DiagEnabled;

        private static bool _diagTrimmed;

        private static void Diag(string msg)
        {
            if (!DiagEnabled) return;

            try
            {
                if (!_diagTrimmed)
                {
                    _diagTrimmed = true;
                    var f = new System.IO.FileInfo(DiagPath);
                    if (f.Exists && f.Length > 200 * 1024) f.Delete();
                }
                System.IO.File.AppendAllText(DiagPath, $"{DateTime.Now:MM-dd HH:mm:ss.fff} {msg}\r\n");
            }
            catch { }
        }

        private const int CollapseDelayMs = 70;     // 鼠标离开多久后收起：要的就是"一走就收"，别拖
        private const int RevealGraceMs = 2600;     // 刚启动先完整露几秒，别一上来只剩一条线
        private const int AnimMs = 190;             // 收起/展开的动画时长

        private readonly MainForm _main;
        private readonly Font _fText = new("Noto Sans SC", 8.8f, FontStyle.Bold);
        private readonly Font _fTemp = new("Noto Sans SC", 7.2f, FontStyle.Bold);   // 温度小一号，和负载区分开
        private readonly Timer _hoverWatch;
        private readonly ToolTip _tip = new()
        {
            InitialDelay = 300,
            ReshowDelay = 60,
            AutoPopDelay = 2500,
            ShowAlways = true,
            OwnerDraw = true
        };
        private readonly Font _fTip = new("Microsoft YaHei UI", 9f);
        private string _tipText = "";

        private string[] _items = Array.Empty<string>();
        private string[] _templates = Array.Empty<string>();
        private string[] _extras = Array.Empty<string>();        // 每段右侧的次要信息（CPU/GPU 温度）
        private string[] _extraTemplates = Array.Empty<string>(); // 次要信息的固定宽度样子
        private float _dpi = 1f;
        private bool _placed;           // 本次运行是否已经落过位
        private bool _collapsed;        // 是否收成了那条线
        private bool _detailOpen;       // 详情面板开着：长条保持展开，别跟着收起
        private bool _hoverPin;
        private bool _hoverRocket;      // 鼠标停在右侧火箭上
        private bool _rocketDown;       // 按下落在火箭上，松手还在同一块才算一次点击
        private bool _hoverArrow;       // 鼠标停在展开箭头的浮板上
        private bool _pinDown;          // 按下时落在图钉上，等松手才算一次点击
        private bool _arrowDown;        // 按下时落在箭头浮板上，松手还在同一块才展开详情

        private int _pinLastTick;       // 连点去抖
        private int _rocketLastTick;    // 火箭连点去抖
        private int _expandLastTick;
        private int _leftAt;            // 鼠标离开的时刻（0 = 还在里面）
        private bool _gameMode;         // 游戏里：切成竖排 OSD 样式，只留火箭（图钉入口和下拉箭头都不给）
        private bool _inside;           // 鼠标这一会儿是不是停在长条上（决定展开时压不压在最前面）
        private int _revealUntil;       // 这段时间内不收起

        // 一键加速：火箭在跑的那几百毫秒里转起来，跑完亮一枚绿勾再收回常态
        private readonly Timer _rocketTimer;
        private bool _rocketBusy;
        private int _rocketDoneAt;

        // 收起/展开动画：逐帧改尺寸，同时交叉淡化「长条」和「细线」，不硬切
        private bool _animating;
        private bool _diagInside;       // 诊断日志用：上一次记下的"鼠标在不在条上"
        private int _animGen;           // 动画代号：新开一轮就让上一轮的 Tick 立刻失效，别两轮打架
        private int _animStart;
        private int _animTickAt;   // 最近一帧动画的时刻，用来发现"链断在半路"
        private int _fromH, _toH, _fromW, _toW, _fromTop, _toTop;
        private float _collapseT;       // 0 = 完整长条，1 = 只剩一条线
        private float _tFrom, _tTo;     // 这一轮淡入淡出的起止值（半路反向时从当前值接着走）
        private int _animTookMs;        // 最近一次动画实际用了多久（自检用）
        private int _animPhysW, _animPhysH, _animTopNow;   // 当前帧"画面"应有的尺寸和顶边（物理像素）
        private int _animFrames, _animFrameMs;              // 这一轮动画画了几帧、每帧耗时累计（自检用）
        private bool _hiResTimer;                            // 动画期间是否已经把系统定时器精度提到 1ms
        private const int ClickGuardMs = 350;   // 快速双击/连点的最小间隔，防连点把状态来回翻

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        // 动画期间把系统定时器精度提到 1ms，不然 16ms 的 Timer 实际要 30~40ms 才响一次，动画只有五六帧
        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static extern uint TimeBeginPeriod(uint ms);

        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static extern uint TimeEndPeriod(uint ms);

        private static readonly IntPtr HwndTopMost = new(-1);
        private static readonly IntPtr HwndNotTopMost = new(-2);
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        public MiniBar(MainForm main)
        {
            _main = main;

            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Cursor = Cursors.Hand;
            Text = "SysDeck";

            // 双击不当特殊事件：Windows 默认会把第二次按下翻成 WM_LBUTTONDBLCLK，动作条上就会莫名多点一次
            SetStyle(ControlStyles.StandardDoubleClick, false);

            ClientSize = new Size((int)Math.Round(160 * DpiScale), (int)Math.Round(HeightLogical * DpiScale));

            // 火箭加速时的转动：只在那几百毫秒里开，跑完多亮一会儿绿勾再停
            _rocketTimer = new Timer { Interval = 30 };
            _rocketTimer.Tick += (_, _) =>
            {
                if (!_rocketBusy && _rocketDoneAt != 0
                    && unchecked(Environment.TickCount - _rocketDoneAt) > 900)
                {
                    _rocketDoneAt = 0;
                    _rocketTimer.Stop();
                }

                Render();
            };

            // 气泡自己画：深色底 + 浅色字，和长条一个调子
            _tip.Popup += (_, e) =>
            {
                var size = TextRenderer.MeasureText(_tipText, _fTip);
                e.ToolTipSize = new Size(size.Width + 18, size.Height + 12);
            };
            _tip.Draw += (_, e) =>
            {
                var rect = e.Bounds;
                using (var path = RoundedPath(new RectangleF(0.5f, 0.5f, rect.Width - 1f, rect.Height - 1f), 6f))
                {
                    using var fill = new SolidBrush(Color.FromArgb(240, 20, 26, 36));
                    e.Graphics.FillPath(fill, path);
                    using var border = new Pen(Color.FromArgb(90, 255, 255, 255), 1f);
                    e.Graphics.DrawPath(border, path);
                }

                TextRenderer.DrawText(e.Graphics, e.ToolTipText, _fTip, rect,
                    Color.FromArgb(240, 246, 252), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            };

            // 鼠标离开就收起：不能靠 MouseLeave（快速划过会误判），用定时器看真实光标位置
            _hoverWatch = new Timer { Interval = 80 };
            _hoverWatch.Tick += (_, _) => WatchHover();

            ApplyPinState();
        }

        /// <summary>点条身时请求展开详情面板。</summary>
        public event EventHandler? ExpandRequested;

        /// <summary>点图钉时请求切换「常驻置顶」。</summary>
        public event EventHandler? PinRequested;

        protected override bool DrawPlate => false;

        /// <summary>长条是横向伸缩的，宽度变化不能被当成等比放大，永远按 1 倍画。</summary>
        protected override float Zoom => 1f;

        /// <summary>长条是唯一跟随「透明度」滑块的窗口，其他页面不受影响。</summary>
        protected override int Alpha => MainForm.OpacityToAlpha(_main.Settings.Opacity);

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE：点了也不抢游戏焦点
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW：不进 Alt+Tab
                return cp;
            }
        }

        protected override float RadiusFor(Size size) =>
            Math.Min(7f * DpiScale, Math.Min(size.Width, size.Height) / 2f);

        // ---------- 数据 ----------

        /// <summary>主窗每次采样后把要显示的几段文字推过来；templates 是同一段内容的"最宽样子"，用来定固定宽度。
        /// extras 是跟在某段后面的次要信息（CPU/GPU 温度），extraTemplates 是它的固定宽度样子。</summary>
        public void UpdateItems(string[] items, string[]? templates = null,
            string[]? extras = null, string[]? extraTemplates = null)
        {
            _items = items ?? Array.Empty<string>();
            _templates = templates != null && templates.Length == _items.Length
                ? templates
                : Array.Empty<string>();
            _extras = extras != null && extras.Length == _items.Length
                ? extras
                : Array.Empty<string>();
            _extraTemplates = extraTemplates != null && extraTemplates.Length == _items.Length
                ? extraTemplates
                : Array.Empty<string>();
            if (!Alive) return;

            FitToItems();
            Render();
        }

        private string ExtraText(int index) => index < _extras.Length ? _extras[index] : string.Empty;

        /// <summary>宽度只按模板算：温度从 60° 跳到 100° 也不会把整条撑长或缩回去。</summary>
        private string ExtraSample(int index)
        {
            var sample = index < _extraTemplates.Length ? _extraTemplates[index] : string.Empty;
            return sample.Length > 0 ? sample : ExtraText(index);
        }

        /// <summary>外面改了图钉状态，让画面重画一遍。</summary>
        public void Repaint()
        {
            if (Alive) Render();
        }

        /// <summary>自检用：固定宽度算出来多少、当前几段内容。</summary>
        internal string DebugWidth => $"{DesiredWidth():0.#}/{_items.Length}/{_dpi:0.##}";

        internal bool Collapsed => _collapsed;

        /// <summary>展开时的高度（物理像素）：不管此刻收没收起，都按完整那一档算。</summary>
        internal int ExpandedHeight => (int)Math.Round(HeightLogical * _dpi);

        /// <summary>自检用：动画内部状态。</summary>
        internal bool Animating => _animating;

        internal string DebugAnim =>
            $"dpi={_dpi:0.###} anim={_animating} t={_collapseT:0.##} from={_fromW} to={_toW} w={Width} " +
            $"collapsed={_collapsed} took={_animTookMs}ms frames={_animFrames} lastFrame={_animFrameMs}ms";

        /// <summary>详情面板开关：开着的时候长条不许自己收起来。</summary>
        public void SetDetailOpen(bool open)
        {
            _detailOpen = open;
            if (open) _leftAt = 0;
            if (_hoverArrow) ShowArrowTip();     // 面板开着时气泡要改成"收起详情"
        }

        /// <summary>自检用：强制收起 / 展开，不用真的去挪鼠标。</summary>
        internal void ForceCollapse() => ApplyCollapsed(true);

        internal void ForceExpand()
        {
            _revealUntil = Environment.TickCount + RevealGraceMs;
            ApplyCollapsed(false);
        }

        /// <summary>
        /// 自检用：把长条提到普通窗口层最上面再测悬停。
        /// 自检进程是普通权限、跑的又是个新窗口，被别的窗口盖住时鼠标根本到不了它身上，
        /// 那样测出来的"悬停没高亮 / 没展开"全是假失败。
        /// </summary>
        internal void RaiseForTest()
        {
            RaiseAboveOthers();
        }

        /// <summary>
        /// 进出游戏时切样式：游戏里改成竖排 OSD（只留火箭），退出后恢复成横条。
        /// 只换画法和尺寸，位置不动（长条本来就贴着屏幕顶边，往下长）。
        /// </summary>
        internal void SetGameMode(bool on)
        {
            if (_gameMode == on) return;
            _gameMode = on;

            if (on && _collapsed) ApplyCollapsed(false);

            ApplyPinState();
            FitToItems();
            if (_placed) PlaceOsdIfGame();
            Render();
        }

        /// <summary>进/出游戏态后把窗口挪到对应位置（OSD 在右上角；退出游戏回顶部正中）。</summary>
        private void PlaceOsdIfGame()
        {
            var area = Screen.FromRectangle(new Rectangle(Left + Width / 2, Top, 1, 1)).WorkingArea;
            var p = _gameMode ? OsdLocation(Size, area) : new Point(area.Left + (area.Width - Width) / 2, area.Top + TargetTop());
            Location = ClampToArea(p, area);
        }

        internal bool GameMode => _gameMode;

        /// <summary>显示并立刻推一次像素，避免还没画就先露一帧空白。</summary>
        public void ShowOnly()
        {
            if (!Alive) return;
            if (!Visible) Show();

            _dpi = DpiScale;
            if (!_placed)
            {
                _placed = true;
                PlaceOnCursorScreen();
                _revealUntil = Environment.TickCount + RevealGraceMs;
            }

            FitToItems();
            ApplyPinState();
            Render();

            _leftAt = Environment.TickCount;
            _hoverWatch.Start();
            Diag($"ShowOnly dpi={_dpi:0.##} bounds={Bounds} collapsed={_collapsed} grace={_revealUntil - Environment.TickCount}ms");
        }

        /// <summary>
        /// 落在鼠标所在那块屏的顶部正中。位置固定，不记忆、也不能拖动：
        /// 多屏时以启动那一刻鼠标在哪块屏为准。
        /// </summary>
        private void PlaceOnCursorScreen()
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            var width = FitWidthLogical();
            var w = (int)Math.Round(width * _dpi);
            var h = (int)Math.Round(CurrentHeightLogical() * _dpi);

            SuspendRender = true;
            try { ClientSize = new Size(w, h); }
            finally { SuspendRender = false; }

            Location = new Point(
                area.Left + (area.Width - w) / 2,
                area.Top + TargetTop());
        }

        private float CurrentHeightLogical() => _gameMode
            ? OsdPadY * 2f + OsdRowIndices().Count * OsdRowLogical
            : (_collapsed ? CollapsedLogical : HeightLogical);

        /// <summary>收起成线时窗口只留线那么宽，不占整条屏幕顶边（不然会挡住别的窗口点标题栏）。</summary>
        private const float CollapsedLineLogical = 168f;
        private const float CollapsedPadLogical = 30f;
        private float CollapsedWidthLogical() => CollapsedLineLogical + CollapsedPadLogical;

        /// <summary>窗口当前的置顶状态：收起成线时永远置顶（不然被最大化窗口一盖就找不到了）。</summary>
        public void ApplyPinState()
        {
            // 收起成线、动画在跑、鼠标停在上面、或者正等着自己收起，都压在最前面：
            // 不然取消置顶后一展开就被别的窗口盖掉一半，看着像卡住了。
            TopMost = _collapsed || _animating || _inside || _leftAt != 0 ||
                      _main.Settings.MiniPinned || _detailOpen || _gameMode;

            // 置顶／取消置顶顺带把"离顶边的缝"调过来：置顶贴着屏幕，不置顶浮下来一点
            if (_placed && !_animating && _dpi > 0 && Top != TargetTop())
            {
                var area = Screen.FromRectangle(new Rectangle(Left + Width / 2, Top, 1, 1)).WorkingArea;
                Location = ClampToArea(new Point(Left, area.Top + TargetTop()), area);
            }
        }

        /// <summary>按当前文字长度算出的窗口宽度（6px 一档，数字每秒变也不会抖）。</summary>
        private float FitWidthLogical()
        {
            var width = _gameMode ? OsdDesiredWidth() : DesiredWidth();
            return Math.Max(96, ((int)Math.Ceiling(width) + 5) / 6 * 6);
        }

        /// <summary>按当前文字长度改宽度，改的时候保持中心不动，看着不会左右乱跳。</summary>
        private void FitToItems()
        {
            if (_dpi <= 0) _dpi = DpiScale;

            // 收起/展开动画在跑就别插队改尺寸
            if (_animating) return;

            var width = _collapsed ? CollapsedWidthLogical() : FitWidthLogical();
            var physical = (int)Math.Round(width * _dpi);
            var height = (int)Math.Round(CurrentHeightLogical() * _dpi);

            if (Width == physical && Height == height) return;

            var centerX = Left + Width / 2;
            var top = Top;

            SuspendRender = true;
            try { ClientSize = new Size(physical, height); }
            finally { SuspendRender = false; }

            if (_placed)
            {
                var area = Screen.FromRectangle(new Rectangle(centerX, top, 1, 1)).WorkingArea;
                Location = ClampToArea(
                    _gameMode
                        ? OsdLocation(new Size(physical, height), area)
                        : new Point(centerX - physical / 2, top),
                    area);
            }

            // 改完尺寸必须自己推一帧：分层窗口的像素不是系统画的，
            // 窗口变大变小而画面还留在旧尺寸上，屏幕上就是"半截长条""线忽长忽短""看着有线却点不到"。
            Diag($"FitToItems 改尺寸 -> {physical}x{height} at ({Left},{Top}) collapsed={_collapsed}");
            ForceRender();
        }

        /// <summary>
        /// OSD 卡片的落点：屏幕右上角，离顶边和右边各留 12px。
        /// 顶部正中是最差的位置——很多游戏把 boss 血条、任务提示摆在那儿，正中央又正好压视线。
        /// </summary>
        private Point OsdLocation(Size size, Rectangle area)
        {
            var margin = (int)Math.Round(OsdMarginLogical * _dpi);
            return new Point(area.Right - size.Width - margin, area.Top + margin);
        }

        private const float OsdMarginLogical = 12f;

        private Point ClampToArea(Point p, Rectangle area) => new(
            Num.Clamp(p.X, area.Left, Math.Max(area.Left, area.Right - Width)),
            Num.Clamp(p.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));

        // 量字用的画布：1×1 的位图就能量，别每次刷新都新建一张（每秒都在变长度）
        private static readonly Bitmap MeasureSurface = new(1, 1);
        private static readonly Graphics MeasureGraphics = CreateMeasureGraphics();

        private static Graphics CreateMeasureGraphics()
        {
            var g = Graphics.FromImage(MeasureSurface);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            return g;
        }

        // ---------- 游戏内 OSD 样式 ----------

        /// <summary>
        /// 游戏里只上四项：CPU、GPU、内存、FPS（按这个优先级挑，挑不满就按原顺序补）。
        /// 网络/磁盘/延迟这些在游戏里没什么用，竖排一长串反而糊住画面。
        /// </summary>
        private System.Collections.Generic.List<int> OsdRowIndices()
        {
            var rows = new System.Collections.Generic.List<int>(OsdMaxRows);
            string[] priority = { "CPU", "GPU", "显存", "内存", "FPS" };

            foreach (var key in priority)
            {
                for (var i = 0; i < _items.Length; i++)
                {
                    if (!_items[i].StartsWith(key, StringComparison.Ordinal)) continue;
                    if (rows.Contains(i)) continue;
                    rows.Add(i);
                    break;
                }
            }

            if (rows.Count == 0)
                for (var i = 0; i < Math.Min(OsdMaxRows, _items.Length); i++) rows.Add(i);

            return rows;
        }

        /// <summary>OSD 卡片的宽度：最宽那一行 + 右边那枚火箭。</summary>
        private float OsdDesiredWidth()
        {
            var g = MeasureGraphics;
            var text = 0f;
            var rows = OsdRowIndices();

            foreach (var i in rows)
            {
                var extra = ExtraSample(i);
                var mainW = Math.Max(Measure(g, _items[i]),
                                     Measure(g, i < _templates.Length ? _templates[i] : _items[i]));
                var row = mainW + (extra.Length > 0 ? ExtraGap + Measure(g, extra, _fTemp) : 0f);
                text = Math.Max(text, row);
            }

            return PadLeft + text + 6f + RocketWidth + OsdRightPad;
        }

        /// <summary>
        /// OSD 卡片：深色圆角底 + 一列"项名 数值"，右边竖着一枚火箭（点一下就是个一键加速）。
        /// 底色比横条更透一点，压在游戏画面上不至于糊成一块黑。
        /// </summary>
        private void DrawOsdCard(Graphics g, float w, float h, float k, int textA)
        {
            using (var path = RoundedPath(new RectangleF(0.5f, 0.5f, w - 1f, h - 1f), 8f))
            {
                using (var fill = new SolidBrush(Color.FromArgb(Num.Clamp((int)Math.Round(Alpha * 0.8f), 60, 220), 12, 17, 26)))
                    g.FillPath(fill, path);
                using (var border = new Pen(Color.FromArgb((int)Math.Round(78 * k), 255, 255, 255), 1f))
                    g.DrawPath(border, path);
            }

            var rows = OsdRowIndices();
            var rocket = RocketRect(w, h);
            var left = PadLeft;
            var right = rocket.Left - 6f;
            var y = OsdPadY;
            var textColor = Color.FromArgb(textA, 255, 255, 255);

            foreach (var i in rows)
            {
                var extra = ExtraText(i);
                var extraSample = ExtraSample(i);

                // 温度紧跟在数值后面（不再推到右边），宽度按模板算，60°→100° 不会让后面的字乱跑
                var mainW = Math.Max(Measure(g, _items[i]),
                                     Measure(g, i < _templates.Length ? _templates[i] : _items[i]));

                TextOut(g, _items[i], _fText, textColor,
                    new RectangleF(left, y, Math.Max(mainW, 1f), OsdRowLogical), ContentAlignment.MiddleLeft);

                if (extra.Length > 0 && extraSample.Length > 0)
                {
                    var tempW = Math.Max(Measure(g, extra, _fTemp), Measure(g, extraSample, _fTemp));
                    TextOut(g, extra, _fTemp, Color.FromArgb(Math.Min(255, textA + 4), 250, 214, 152),
                        new RectangleF(left + mainW + ExtraGap, y, tempW + 4f, OsdRowLogical), ContentAlignment.MiddleLeft);
                }

                y += OsdRowLogical;
            }

            DrawRocketButton(g, w, h, k, textA);
        }

        private float DesiredWidth()
        {
            var g = MeasureGraphics;

            var width = PadLeft + RocketWidth + RocketGap + PadRight + PinWidth;
            for (var i = 0; i < _items.Length; i++)
            {
                if (i > 0) width += SeparatorWidth;

                // 宽度只看"最宽样子"：模板优先，没有模板就把数字统一放宽成三位，
                // 这样数值每秒在变也不会挪动图钉的位置
                var sample = i < _templates.Length ? _templates[i] : WidenNumbers(_items[i]);
                width += Measure(g, sample);

                var extra = ExtraSample(i);
                if (extra.Length > 0)
                {
                    // 平时只按两位数的模板留宽（不让整条常年多占一个数字）；
                    // 真上到 100° 这种三位数时按实际宽度临时加宽，免得最后一段被挤到图钉上
                    width += ExtraGap + Math.Max(Measure(g, extra, _fTemp), Measure(g, ExtraText(i), _fTemp));
                }
            }

            return width;
        }

        /// <summary>把文本里的数字（含 --）统一放宽成三位，用来算固定宽度。</summary>
        private static string WidenNumbers(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            var sb = new StringBuilder(text.Length + 4);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (char.IsDigit(c))
                {
                    while (i + 1 < text.Length && char.IsDigit(text[i + 1])) i++;
                    sb.Append("888");
                }
                else if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
                {
                    sb.Append("888");
                    i++;
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        private float Measure(Graphics g, string text) => Measure(g, text, _fText);

        private static float Measure(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            return g.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic).Width;
        }

        // ---------- 收起 / 展开 ----------

        private void WatchHover()
        {
            if (!Alive || !Visible || !_placed) return;

            var inside = Bounds.Contains(Cursor.Position);
            if (inside != _diagInside || _animating)
            {
                _diagInside = inside;
                Diag($"看鼠标 inside={inside} cursor={Cursor.Position} bounds={Bounds} " +
                     $"collapsed={_collapsed} anim={_animating} detail={_detailOpen} pinned={_main.Settings.MiniPinned}");
            }

            // 动画跑太久的兜底：不管鼠标在条里面还是外面、有没有鼠标消息，都自己收尾。
            // 以前这条写在"鼠标在外面"的分支里，鼠标停在条上时链一断就永远停住：窗口还是 608x32，
            // 画面里只剩一条线，状态又已经是"展开"，于是怎么碰都不展开、线也不恢复。
            if (_animating && unchecked(Environment.TickCount - _animStart) > AnimMs * 3) SettleAnim();

            // 掉帧兜底：某一帧真的没排上（消息挤爆/句柄抖动），150ms 后自己把这轮再接上，
            // 免得动画停在半路等超时才收尾。
            if (_animating && Alive && IsHandleCreated &&
                unchecked(Environment.TickCount - _animTickAt) > 150)
            {
                _animTickAt = Environment.TickCount;
                Diag($"动画掉帧补一帧 t={_collapseT:0.00}");
                try { BeginInvoke(new Action(() => AnimTick(_animGen))); }
                catch (InvalidOperationException) { SettleAnim(); }
            }

            // 尺寸兜底：稳定态下窗口必须正好是"该有的那一档"。任何一帧没落定（半截长条、
            // 线长短不对、屏幕上留残影），80ms 内自己扳回来，不用等下一次数据刷新。
            if (!_animating) { EnsureSettledSize(); EnsureSettledState(); EnsurePushed(); }
            if (inside)
            {
                _leftAt = 0;
                if (!_inside) { _inside = true; ApplyPinState(); }
                // 半路反向也行：动画会从当前这一帧接着展开，不会跳回去重来
                if (_collapsed) ApplyCollapsed(false);
                return;
            }

            // 动画没跑完就先不管"该不该收"：等落定再说，免得两轮动画互相追
            if (_animating)
            {
                if (_inside) { _inside = false; ApplyPinState(); }
                return;
            }

            // 详情面板开着（或置顶常驻）就不收
            if (_collapsed || _detailOpen || _main.Settings.MiniPinned || _gameMode)
            {
                _leftAt = 0;
                if (_inside) { _inside = false; ApplyPinState(); }
                return;
            }
            if (unchecked(Environment.TickCount - _revealUntil) < 0) return;

            // 先记时刻再刷置顶：收起前这段也压在最前面，半路不会突然被窗口盖住
            if (_leftAt == 0)
            {
                _leftAt = Environment.TickCount;
                if (_inside) { _inside = false; ApplyPinState(); }
                return;
            }
            if (unchecked(Environment.TickCount - _leftAt) < CollapseDelayMs) return;

            _leftAt = 0;
            ApplyCollapsed(true);
        }

        /// <summary>长条永远贴着屏幕顶边：置不置顶都不留缝，置顶只影响"鼠标移开会不会收起"。</summary>
        private int TargetTop() => 0;

        /// <summary>稳定态尺寸校验：不对就按当前状态重排一次（FitToItems 内部会重推一帧）。</summary>
        private void EnsureSettledSize()
        {
            if (_dpi <= 0 || !_placed) return;

            var wantW = (int)Math.Round((_collapsed ? CollapsedWidthLogical() : FitWidthLogical()) * _dpi);
            var wantH = (int)Math.Round(CurrentHeightLogical() * _dpi);
            if (Width == wantW && Height == wantH) return;

            Diag($"尺寸兜底 {Width}x{Height} -> {wantW}x{wantH} collapsed={_collapsed}");
            FitToItems();
        }

        /// <summary>
        /// 稳定态画面校验：不在动画里，画出来的就该是"收起=一条线 / 展开=整条"。
        /// 万一某一轮动画的链断在半路、进度停在 1 而状态已经是展开（窗口是 608x32、画面里只有一条线），
        /// 80ms 内扳回来——不然就是"线怎么碰都不变整条"。
        /// </summary>
        private void EnsureSettledState()
        {
            if (!_placed) return;

            var want = _collapsed ? 1f : 0f;
            if (Math.Abs(_collapseT - want) < 0.001f) return;

            Diag($"状态兜底 进度={_collapseT:0.00} -> {want:0.00} collapsed={_collapsed} 窗口={Width}x{Height}");
            _collapseT = want;
            ForceRender();
        }

        private void ApplyCollapsed(bool collapsed)
        {
            Diag($"ApplyCollapsed({collapsed}) cur={_collapsed} anim={_animating} dpi={_dpi:0.##} " +
                 $"window={Width}x{Height} at ({Left},{Top})");

            // 目标就是这个状态：没在动画就直接返回；正在跑同方向的动画也别重启，不然会一直追不上目标值
            if (_collapsed == collapsed) return;

            _collapsed = collapsed;
            _animGen++;            // 上一轮（半路反向）还没跑完的 Tick 从这一行起全部作废

            var toH = (int)Math.Round(CurrentHeightLogical() * _dpi);
            var toW = _dpi <= 0
                ? Width
                : (int)Math.Round((collapsed ? CollapsedWidthLogical() : FitWidthLogical()) * _dpi);
            var toTop = TargetTop();

            ApplyPinState();      // 收起成线时置顶，展开时按图钉
            _tip.Hide(this);

            if (!_placed)
            {
                _collapseT = collapsed ? 1f : 0f;
                SuspendRender = true;
                try { ClientSize = new Size(toW, toH); }
                finally { SuspendRender = false; }
                Render();
                return;
            }

            // 半路反向：从当前这一帧的画面接着走，不要跳回起点
            _tFrom = _animating ? _collapseT : (collapsed ? 0f : 1f);
            _tTo = collapsed ? 1f : 0f;
            _collapseT = _tFrom;

            _fromH = _animating ? _animPhysH : Height;
            _fromW = _animating ? _animPhysW : Width;
            _fromTop = _animating ? _animTopNow : Top;
            _toH = toH;
            _toW = toW;
            _toTop = toTop;

            // 动画期间窗口先撑到两边最大的那个尺寸，画面在里面缩放 + 淡入淡出：
            // 每帧不改窗口尺寸（改尺寸要重建圆角/模糊，一帧几十毫秒，动画会一顿一顿）
            var holdW = Math.Max(Math.Max(_fromW, _toW), Width);
            var holdH = Math.Max(Math.Max(_fromH, _toH), Height);
            var holdTop = Math.Min(_fromTop, _toTop);
            var centerX = Left + Width / 2;

            SuspendRender = true;
            try
            {
                ClientSize = new Size(holdW, holdH);
                Location = new Point(centerX - holdW / 2, holdTop);
            }
            finally
            {
                SuspendRender = false;
            }

            // 窗口刚变大那一瞬间，多出来的区域还没有任何一帧覆盖，会把上一帧的残影留在屏幕上。
            // 摆好尺寸先同步推一帧“起点画面”，四周是透明的，看着就是干净的长条/细线。
            _animPhysW = _fromW;
            _animPhysH = _fromH;
            _animTopNow = _fromTop;
            Render();

            _animFrames = 0;
            _animFrameMs = 0;
            if (!_hiResTimer) { TimeBeginPeriod(1); _hiResTimer = true; }
            _animStart = Environment.TickCount;
            _animTickAt = _animStart;
            _animating = true;
            // 不用 WM_TIMER 推帧：它被系统合并得只剩三四帧，一收一展就一顿一顿的。
            // 自己往消息队列里排下一帧，基本能跑到 60 帧以上。
            if (Alive && IsHandleCreated) BeginInvoke(new Action(() => AnimTick(_animGen)));
        }

        /// <summary>动画一帧：缓出曲线推进进度，只改画面不改窗口，落定那一帧再切到目标尺寸。</summary>
        private async void AnimTick(int gen)
        {
            if (gen != _animGen) return;            // 已经被新一轮动画接管，这一轮闭嘴

            _animTickAt = Environment.TickCount;
            if (!Alive)
            {
                SettleAnim();
                return;
            }

            var x = Num.Clamp((Environment.TickCount - _animStart) / (float)AnimMs, 0f, 1f);
            var e = 1f - (float)Math.Pow(1d - x, 3d);          // ease-out cubic：起步快、收尾软

            _collapseT = _tFrom + (_tTo - _tFrom) * e;
            _animPhysW = (int)Math.Round(_fromW + (_toW - _fromW) * e);
            _animPhysH = (int)Math.Round(_fromH + (_toH - _fromH) * e);
            _animTopNow = (int)Math.Round(_fromTop + (_toTop - _fromTop) * e);

            var tickAt = Environment.TickCount;
            Render();
            _animFrames++;
            _animFrameMs = unchecked(Environment.TickCount - tickAt);

            if (x < 1f)
            {
                // 定个 ~8ms 的节拍再排下一帧：空转排消息会在一瞬间渲染几百帧，白烧 CPU
                await System.Threading.Tasks.Task.Delay(8);
                if (gen == _animGen && Alive && IsHandleCreated && _animating)
                {
                    try { BeginInvoke(new Action(() => AnimTick(gen))); }
                    catch (InvalidOperationException) { SettleAnim(); }   // 句柄没了：收尾，别把 _animating 卡在 true
                }

                return;
            }

            SettleAnim();
        }

        /// <summary>动画收尾：把窗口落到目标尺寸、清掉中间态、再推一帧干净的画面。</summary>
        private void SettleAnim()
        {
            _animGen++;                 // 收尾后，任何还在路上的 Tick 一律作废
            _animating = false;
            _collapseT = _collapsed ? 1f : 0f;
            _animTookMs = unchecked(Environment.TickCount - _animStart);
            EndHiRes();
            if (!Alive) return;         // 窗口都没了就别去动它的尺寸

            var toW = _dpi > 0
                ? (int)Math.Round((_collapsed ? CollapsedWidthLogical() : FitWidthLogical()) * _dpi)
                : _toW;
            var toH = (int)Math.Round(CurrentHeightLogical() * _dpi);
            var toTop = TargetTop();
            var centerX = Left + Width / 2;
            Diag($"SettleAnim -> {toW}x{toH} top={toTop} (当前 {Width}x{Height} at {Left},{Top}) t={_collapseT:0.00}");

            if (Width != toW || Height != toH || Top != toTop)
            {
                SuspendRender = true;
                try
                {
                    ClientSize = new Size(toW, toH);
                    Location = new Point(centerX - toW / 2, toTop);
                }
                finally
                {
                    SuspendRender = false;
                }
            }

            // 尺寸刚落定必须真的推一帧（SuspendRender 期间 OnResize/OnLocationChanged 都被压住了）：
            // 少了这一推，Windows 就把上一张更大的图按新窗口裁一刀留在屏幕上。
            ForceRender();
            FitToItems();      // 动画期间被压住的重排，落定后按最新文字补一次
            ApplyPinState();
            EnsurePushed();    // 上面两步还可能改尺寸/位置，最后再对一次账
        }

        private void EndHiRes()
        {
            if (!_hiResTimer) return;
            TimeEndPeriod(1);
            _hiResTimer = false;
        }

        // ---------- 画面 ----------

        protected override void PaintContent(Graphics g, Size size, float scale)
        {
            if (size.Width <= 0 || size.Height <= 0) return;

            g.ScaleTransform(scale, scale);
            var w = size.Width / scale;
            var h = size.Height / scale;

            // 动画期间窗口是"托盘"尺寸，真正的长条按进度在里面缩放、居中、贴着应有的顶边走
            if (_animating)
            {
                if (size.Width < _animPhysW || size.Height < _animPhysH)
                    Diag($"画面被裁! 位图={size.Width}x{size.Height} 目标画面={_animPhysW}x{_animPhysH} t={_collapseT:0.00} 窗口={Width}x{Height}");
                var vw = Math.Max(1f, _animPhysW / scale);
                var vh = Math.Max(1f, _animPhysH / scale);
                var offX = (w - vw) / 2f;
                var offY = (_animTopNow - Top) / scale;
                g.TranslateTransform(offX, offY);
                g.SetClip(new RectangleF(0f, 0f, vw, vh));
                w = vw;
                h = vh;
            }

            var alpha = Num.Clamp(Alpha, 60, 250);

            // 底板和文字一起淡：只淡底板的话，透明度拉到最低时白字还死死挡着，看着就不透。
            // 文字比底板稍实一点，低透明度下也还认得出。
            var k = alpha / 250f;
            var textA = Num.Clamp((int)Math.Round(255 * k) + 40, 0, 255);

            // 游戏里换一套画法：竖排 OSD 卡片，只留火箭，不画图钉和下拉箭头
            if (_gameMode)
            {
                DrawOsdCard(g, w, h, k, textA);
                return;
            }

            // 收起/展开动画：长条一边缩小一边淡出，细线同时淡入，中间不会硬切
            var t = Num.Clamp(_collapseT, 0f, 1f);
            if (t >= 0.999f)
            {
                DrawCollapsedLine(g, w, h, textA);
                return;
            }

            var lineAlpha = (int)Math.Round(textA * t);
            var fade = 1f - t;
            alpha = (int)Math.Round(alpha * fade);
            textA = (int)Math.Round(textA * fade);
            k *= fade;

            using (var path = RoundedPath(new RectangleF(0.5f, 0.5f, w - 1f, h - 1f), 7f))
            {
                using (var fill = new SolidBrush(Color.FromArgb(alpha, 18, 24, 34)))
                    g.FillPath(fill, path);
                using (var border = new Pen(Color.FromArgb((int)Math.Round(90 * k), 255, 255, 255), 1f))
                    g.DrawPath(border, path);
            }

            // 文字区：左边让开火箭、右边让开图钉；各段按模板宽度的比例把余量摊开
            var areaRight = PinRect(w, h).Left - ButtonGap;
            var textLeft = RocketRect(w, h).Right + ButtonGap;
            var available = Math.Max(0f, areaRight - textLeft);

            var widths = new float[_items.Length];
            var natural = 0f;
            for (var i = 0; i < _items.Length; i++)
            {
                var sample = i < _templates.Length ? _templates[i] : _items[i];
                var mainW = Math.Max(Measure(g, sample), Measure(g, _items[i]));
                var extra = ExtraSample(i);
                widths[i] = mainW + (extra.Length > 0 ? ExtraGap + Math.Max(Measure(g, extra, _fTemp), Measure(g, ExtraText(i), _fTemp)) : 0f);
                natural += widths[i];
            }
            if (_items.Length > 1) natural += SeparatorWidth * (_items.Length - 1);

            var scaleUp = natural > 0 ? Math.Max(1f, available / natural) : 1f;

            var x = textLeft;
            for (var i = 0; i < _items.Length; i++)
            {
                if (i > 0)
                {
                    TextOut(g, "｜", _fText, Color.FromArgb((int)Math.Round(70 * k), 255, 255, 255),
                        new RectangleF(x, 0, SeparatorWidth, h - 4.5f), ContentAlignment.MiddleCenter);
                    x += SeparatorWidth;
                }

                var slot = widths[i] * scaleUp;
                var extraSample = ExtraSample(i);
                var extraText = ExtraText(i);

                if (extraText.Length > 0 && extraSample.Length > 0)
                {
                    // 温度按"实际文字宽度"贴着负载画，不按三位数模板留空：
                    // 模板宽度只用来定整条的位置，1 位数（5%）时右边才不会空出一大截。
                    // 整组在格子里居中，数字从 9% 跳到 100% 最多挪几个像素，不会动到图钉。
                    var mainW = Measure(g, _items[i]);
                    var tempW = Measure(g, extraText, _fTemp);
                    var group = mainW + ExtraGap + tempW;
                    var x0 = x + Math.Max(0f, (slot - group) / 2f);

TextOut(g, _items[i], _fText, Color.FromArgb(textA, 255, 255, 255),
                        new RectangleF(x0, 0, mainW + 2f, h - 4.5f), ContentAlignment.MiddleCenter);
                    TextOut(g, extraText, _fTemp,Color.FromArgb(Math.Min(255, textA + 4), 250, 214, 152),
                        new RectangleF(x0 + mainW + ExtraGap, 0f, tempW + 6f, h - 4.5f), ContentAlignment.MiddleLeft);
                }
                else if (extraSample.Length > 0)
                {
                    // 温度这一拍没读到：位置仍按"有温度时"算，数值不许横跳
                    var mainW = Measure(g, _items[i]);
                    var tempW = Measure(g, extraSample, _fTemp);
                    var x0 = x + Math.Max(0f, (slot - (mainW + ExtraGap + tempW)) / 2f);

                    TextOut(g, _items[i], _fText, Color.FromArgb(textA, 255, 255, 255),
                        new RectangleF(x0, 0, mainW + 2f, h - 4.5f), ContentAlignment.MiddleCenter);
                }
                else
                {
                    TextOut(g, _items[i], _fText, Color.FromArgb(textA, 255, 255, 255),
                        new RectangleF(x, 0, Math.Max(slot, 1f), h - 4.5f), ContentAlignment.MiddleCenter);
                }

                x += slot;
            }

            DrawRocketButton(g, w, h, k, textA);
            DrawPinButton(g, w, h, k, textA);

            // 底边正中的小三角：告诉用户"点这里/往下拉能展开"，整条仍然都能点
            DrawDownHint(g, w, h, k, textA);

            // 动画后半程把细线叠上来，视觉上就是"长条化成一条线"
            if (t > 0.001f) DrawCollapsedLine(g, w, h, lineAlpha);
        }

        /// <summary>展开箭头：底边正中一块淡的四边浮板，箭头压在浮板中间。整条里只有这一块能点开详情。</summary>
        private void DrawDownHint(Graphics g, float w, float h, float k, int textA)
        {
            var plate = ArrowPlateRect(w, h);
            var cx = plate.X + plate.Width / 2f;
            var cy = plate.Y + plate.Height / 2f;

            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 浮板：常态几乎只是"提亮一点的底"，鼠标压上去才明显起来，不抢数字的视线
            var fade = Math.Min(1f, textA / 180f);
            var plateA = (int)Math.Round((_hoverArrow ? 44 : 13) * fade);
            var edgeA = (int)Math.Round((_hoverArrow ? 118 : 30) * fade);
            using (var path = RoundedPath(plate, 4.2f))
            {
                if (plateA > 0)
                {
                    using var fill = new SolidBrush(Color.FromArgb(plateA, 255, 255, 255));
                    g.FillPath(fill, path);
                }

                var edgeColor = _hoverArrow
                    ? Color.FromArgb(edgeA, 255, 205, 110)
                    : Color.FromArgb(edgeA, 255, 255, 255);
                using var edge = new Pen(edgeColor, 1f);
                g.DrawPath(edge, path);
            }

            var alpha = Num.Clamp(textA + 20, 140, 235);
            var pts = new[]
            {
                new PointF(cx - 4.4f, cy - 1.7f),
                new PointF(cx, cy + 1.7f),
                new PointF(cx + 4.4f, cy - 1.7f)
            };

            // 垫一层很淡的深色：浅色壁纸上也看得见，又不至于把底下的字糊掉
            using (var shadow = new Pen(Color.FromArgb((int)Math.Round(alpha * 0.38f), 8, 12, 20), 3.2f)
                   {
                       StartCap = LineCap.Round,
                       EndCap = LineCap.Round,
                       LineJoin = LineJoin.Round
                   })
            {
                var m = g.Transform;
                g.TranslateTransform(0f, 0.6f);
                g.DrawLines(shadow, pts);
                g.Transform = m;
            }

            using var pen = new Pen(Color.FromArgb(alpha, 255, 205, 110), 2.1f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(pen, pts);
        }

        /// <summary>箭头浮板（画出来的那一块）。</summary>
        private static RectangleF ArrowPlateRect(float w, float h) =>
            new(w / 2f - ArrowPlateW / 2f, h - ArrowPlateH - 0.4f, ArrowPlateW, ArrowPlateH);

        /// <summary>箭头热区（判定用的那一块，比浮板略大）。</summary>
        private static RectangleF ArrowRect(float w, float h) =>
            new(w / 2f - ArrowHitW / 2f, h - ArrowHitH, ArrowHitW, ArrowHitH);
        /// <summary>收起状态：屏幕顶边一条细线（外面一圈深色垫底，浅色壁纸上也看得见）。</summary>
        private void DrawCollapsedLine(Graphics g, float w, float h, int textA)
        {
            var cx = w / 2f;
            // 线贴着屏幕顶边放：收起态窗口本来就在 Top=0，居中话会凭空多出几像素的缝
            var cy = LineHeight / 2f + 0.3f;
            // 长度固定 168 逻辑像素，只有窗口比线还窄的时候才被迫跟着缩：
            // 以前按"当前帧宽度 - 30"算，动画中窗口一缩线就跟着缩，收完还停在半路，就是"线忽长忽短"。
            var len = Math.Min(CollapsedLineLogical, Math.Max(12f, w - 8f));

            using (var shadow = RoundedPath(
                       new RectangleF(cx - len / 2f - 1.4f, cy - LineHeight / 2f - 1.4f, len + 2.8f, LineHeight + 2.8f), 2.2f))
            {
                using var dark = new SolidBrush(Color.FromArgb(110, 8, 12, 20));
                g.FillPath(dark, shadow);
            }

            using (var line = RoundedPath(new RectangleF(cx - len / 2f, cy - LineHeight / 2f, len, LineHeight), 1.4f))
            {
                using var fill = new SolidBrush(Color.FromArgb(Num.Clamp(textA - 20, 60, 220), 246, 250, 255));
                g.FillPath(fill, line);
            }
        }

        private RectangleF PinRect(float w, float h) =>
            new(w - PadRight - PinWidth, 2f, PinWidth, h - 4f);

        /// <summary>最左边的竖火箭（一键加速）。</summary>
        private RectangleF RocketRect(float w, float h) => _gameMode
            ? new RectangleF(w - PadRight - RocketWidth, (h - 20f) / 2f, RocketWidth, 20f)
            : new RectangleF(PadLeft, 2f, RocketWidth, h - 4f);

        /// <summary>
        /// 竖火箭 = 一键加速。常态暖白细描边；悬停亮一块底；跑的时候转橙并轻轻摆；
        /// 跑完亮一枚绿勾（900ms）再回常态。点一下就是静默加速，全程不弹窗。
        /// </summary>
        private void DrawRocketButton(Graphics g, float w, float h, float k, int textA)
        {
            var rect = RocketRect(w, h);

            if (_hoverRocket && !_rocketBusy)
            {
                using var path = RoundedPath(rect, 5f);
                using var fill = new SolidBrush(Color.FromArgb((int)Math.Round(52 * k), 255, 255, 255));
                g.FillPath(fill, path);
            }

            var cx = rect.X + rect.Width / 2f;
            var cy = rect.Y + rect.Height / 2f;

            var done = !_rocketBusy && _rocketDoneAt != 0;
            var color = _rocketBusy
                ? Color.FromArgb(textA, 255, 205, 110)
                : done
                    ? Color.FromArgb(textA, 150, 232, 176)
                    : Color.FromArgb((int)Math.Round(textA * (_hoverRocket ? 0.95f : 0.78f)), 226, 235, 246);

            if (done)
            {
                // 绿勾：两笔直线，干净利落
                using var pen = new Pen(color, 1.9f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - 4.2f, cy + 0.2f),
                    new PointF(cx - 1.2f, cy + 3.2f),
                    new PointF(cx + 4.6f, cy - 3.4f)
                });
                return;
            }

            // 跑的时候绕中心来回摆一点：26px 高的小图标做整圈转会糊成一团
            var angle = _rocketBusy ? (float)Math.Sin(Environment.TickCount / 90.0) * 9f : 0f;

            var state = g.Save();
            if (angle != 0f)
            {
                using var m = new Matrix();
                m.RotateAt(angle, new PointF(cx, cy));
                g.MultiplyTransform(m);
            }

            DrawRocketShape(g, cx, cy, color);
            g.Restore(state);
        }

        /// <summary>
        /// 竖火箭的实心剪影：15px 见方的线框图标在这个尺寸下笔画会糊成一团，
        /// 所以这里单独画一枚小的——尖头、尾翼、火焰、舷窗，一眼就是个火箭。
        /// </summary>
        private static void DrawRocketShape(Graphics g, float cx, float cy, Color color)
        {
            const float half = 3.4f;
            var noseY = cy - 8.2f;
            var tailY = cy + 4.6f;

            g.SmoothingMode = SmoothingMode.AntiAlias;

            using var fill = new SolidBrush(color);

            using (var body = new GraphicsPath())
            {
                body.AddBezier(new PointF(cx, noseY),
                    new PointF(cx + half, noseY + 3.4f),
                    new PointF(cx + half, tailY - 3.2f),
                    new PointF(cx + half, tailY));
                body.AddLine(new PointF(cx + half, tailY), new PointF(cx - half, tailY));
                body.AddBezier(new PointF(cx - half, tailY),
                    new PointF(cx - half, tailY - 3.2f),
                    new PointF(cx - half, noseY + 3.4f),
                    new PointF(cx, noseY));
                body.CloseFigure();
                g.FillPath(fill, body);
            }

            // 两侧尾翼
            using (var fins = new GraphicsPath())
            {
                fins.AddPolygon(new[]
                {
                    new PointF(cx - half, cy + 1.4f),
                    new PointF(cx - 6.6f, cy + 6.2f),
                    new PointF(cx - half, cy + 4.6f)
                });
                fins.AddPolygon(new[]
                {
                    new PointF(cx + half, cy + 1.4f),
                    new PointF(cx + 6.6f, cy + 6.2f),
                    new PointF(cx + half, cy + 4.6f)
                });
                g.FillPath(fill, fins);
            }

            // 火焰：比箭体淡一点，别跟尾翼糊成一块
            using (var flame = new SolidBrush(Color.FromArgb((int)Math.Round(color.A * 0.75f), color)))
            using (var path = new GraphicsPath())
            {
                path.AddPolygon(new[]
                {
                    new PointF(cx - 1.9f, cy + 5.2f),
                    new PointF(cx, cy + 9.6f),
                    new PointF(cx + 1.9f, cy + 5.2f)
                });
                g.FillPath(flame, path);
            }

            // 舷窗：挖一个深色小圆，火箭才不像一根铅笔
            using var window = new SolidBrush(Color.FromArgb(215, 16, 22, 32));
            g.FillEllipse(window, cx - 1.75f, cy - 3.6f, 3.5f, 3.5f);
        }

        /// <summary>点火箭：静默加速，不弹窗；跑的那几百毫秒里图标摆起来，跑完亮绿勾。</summary>
        private async void RunRocketBoost()
        {
            if (_rocketBusy) return;

            _rocketBusy = true;
            _rocketDoneAt = 0;
            _rocketTimer.Start();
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

            // 清理往往几十毫秒就完了，留个最短展示时间，别让"加速中"一闪而过像没反应
            var left = 420 - unchecked(Environment.TickCount - started);
            if (left > 0) await System.Threading.Tasks.Task.Delay(left);

            _rocketBusy = false;
            _rocketDoneAt = Environment.TickCount;
            if (Alive) Render();
        }

        /// <summary>火箭的悬停气泡。</summary>
        private void ShowRocketTip()
        {
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var w = ClientSize.Width / s;
            var h = ClientSize.Height / s;
            var rect = RocketRect(w, h);

            _tipText = "一键加速";
            var x = (int)Math.Round((rect.X + rect.Width / 2f) * s) - (int)Math.Round(28 * s);

            // 长条贴着屏幕顶边时气泡放下面，别顶到屏幕外看不见
            var y = ClientSize.Height + 4;
            _tip.Show("一键加速", this, new Point(Math.Max(0, x), y), 2500);
        }

        /// <summary>图钉：实心浅蓝=常驻置顶，斜着的灰白描边=不置顶（鼠标移开就收线）。</summary>
        private void DrawPinButton(Graphics g, float w, float h, float k, int textA)
        {
            var rect = PinRect(w, h);

            if (_hoverPin)
            {
                using var path = RoundedPath(rect, 5f);
                using var fill = new SolidBrush(Color.FromArgb((int)Math.Round(52 * k), 255, 255, 255));
                g.FillPath(fill, path);
            }

            var pinned = _main.Settings.MiniPinned;
            var color = pinned
                ? Color.FromArgb(textA, 150, 198, 255)
                : Color.FromArgb((int)Math.Round(textA * 0.7f), 222, 231, 242);

            var cx = rect.X + rect.Width / 2f;
            var cy = rect.Y + rect.Height / 2f;

            // 置顶：竖直、实心浅蓝；不置顶：整体斜过去、细线描边。两种状态一眼能分开。
            // 形状先按绝对坐标建好，再用 Matrix 绕中心转（直接改 Graphics 的变换会跟缩放叠加，位置会偏）
            using var cap = RoundedPath(new RectangleF(cx - 3.6f, cy - 6.2f, 7.2f, 2.6f), 1.3f);
            var body = new[]
            {
                new PointF(cx - 2.6f, cy - 3.3f),
                new PointF(cx + 2.6f, cy - 3.3f),
                new PointF(cx + 1.1f, cy + 2.2f),
                new PointF(cx - 1.1f, cy + 2.2f)
            };
            cap.AddPolygon(body);
            cap.CloseFigure();

            using var needle = new GraphicsPath();
            needle.AddLine(cx, cy + 2.2f, cx, cy + 6.2f);

            if (!pinned)
            {
                using var rotate = new Matrix();
                rotate.RotateAt(-38f, new PointF(cx, cy));
                cap.Transform(rotate);
                needle.Transform(rotate);
            }

            using var pen = new Pen(color, 1.15f);
            using var brush = new SolidBrush(color);

            if (pinned)
            {
                g.FillPath(brush, cap);
                g.DrawPath(pen, needle);
            }
            else
            {
                g.DrawPath(pen, cap);
                g.DrawPath(pen, needle);
            }
        }


        // ---------- 鼠标 ----------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _tip.Hide(this);             // 点下去就先收气泡，别挡着

                // 收起成线时，点哪儿都是"展开"，不弹面板；
                // 这里也不加"露几秒"的宽限——点开看完，手一走就该收回去
                if (_collapsed)
                {
                    ApplyCollapsed(false);
                    return;
                }

                var s = DpiScale <= 0 ? 1f : DpiScale;
                var w = ClientSize.Width / s;
                var h = ClientSize.Height / s;
                var logical = new PointF(e.X / s, e.Y / s);

                if (RocketRect(w, h).Contains(logical))
                {
                    _rocketDown = true;      // 火箭等松手才算一次点击
                    return;
                }

                if (!_gameMode && PinRect(w, h).Contains(logical))
                {
                    _pinDown = true;         // 图钉等松手才切换，按下就切会被连点翻来翻去
                    return;
                }

                if (!_gameMode && ArrowRect(w, h).Contains(logical))
                {
                    _arrowDown = true;       // 箭头浮板：只有这一块能开详情
                    RaiseAboveOthers();
                    return;
                }

                // 条身其他位置：完全静默，点下去什么都不做（省得滑一下就误开面板）
            }

            base.OnMouseDown(e);
        }

        /// <summary>连点去抖：同一处 ClickGuardMs 内只放行一次，返回 false 表示这次忽略。</summary>
        private static bool Guarded(ref int stamp)
        {
            var now = Environment.TickCount;
            if (stamp != 0 && unchecked(now - stamp) < ClickGuardMs) return false;
            stamp = now;
            return true;
        }

        /// <summary>
        /// 把长条提到 z 序最上层：不抢焦点、不改置顶开关，只解一时被压住的尴尬。
        /// 注意不能用 HWND_TOP——本窗是 WS_EX_NOACTIVATE，点击不夺前台权，
        /// Windows 会把这种后台进程的普通 z 序调整吞掉（SetWindowPos 照样返回成功）。
        /// 可靠做法是先临时置顶、再立刻撤回置顶：撤回后它落在普通窗口那一层的最上面，
        /// 既压住了刚才挡它的窗口，又没有留下"永远置顶"的状态。
        /// </summary>
        private void RaiseAboveOthers()
        {
            if (!IsHandleCreated || _main.Settings.MiniPinned) return;   // 已经是置顶窗口就不用了
            try
            {
                const uint flags = SwpNoSize | SwpNoMove | SwpNoActivate;
                SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0, flags);
                SetWindowPos(Handle, HwndNotTopMost, 0, 0, 0, 0, flags);
            }
            catch
            {
                // 提不起来就算了，不影响点击本身
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var w = ClientSize.Width / s;
            var h = ClientSize.Height / s;
            var point = new PointF(e.X / s, e.Y / s);

            var pin = !_collapsed && !_gameMode && PinRect(w, h).Contains(point);

            var rocket = !_collapsed && RocketRect(w, h).Contains(point);
            if (rocket != _hoverRocket)
            {
                var wasRocket = _hoverRocket;
                _hoverRocket = rocket;
                Render();

                if (rocket && !wasRocket) ShowRocketTip();
                else if (!rocket && wasRocket) _tip.Hide(this);
            }

            var arrow = !_collapsed && !_gameMode && ArrowRect(w, h).Contains(point);
            if (arrow != _hoverArrow)
            {
                var wasArrow = _hoverArrow;
                _hoverArrow = arrow;
                Render();                    // 浮板压上去才亮起来，平时只是一块很淡的底

                if (arrow && !wasArrow) ShowArrowTip();
                else if (!arrow && wasArrow) _tip.Hide(this);
            }

            if (pin != _hoverPin)
            {
                var wasPin = _hoverPin;
                _hoverPin = pin;
                Render();

                if (pin && !wasPin) ShowPinTip();
                else if (!pin && wasPin) _tip.Hide(this);
            }

            base.OnMouseMove(e);
        }

        /// <summary>图钉的悬停提示跟着当前状态走：常驻时提示"取消置顶（收起时变一条线）"，否则提示"置顶"。</summary>
        private void ShowPinTip()
        {
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var w = ClientSize.Width / s;
            var h = ClientSize.Height / s;
            var rect = PinRect(w, h);

            var text = _main.Settings.MiniPinned ? "取消置顶" : "置顶";
            _tipText = text;
            var x = (int)Math.Round((rect.X + rect.Width / 2f) * s) - (int)Math.Round(30 * s);

            // 长条贴着屏幕顶边时气泡放下面，别顶到屏幕外看不见
            var y = ClientSize.Height + 4;
            _tip.Show(text, this, new Point(Math.Max(0, x), y), 2500);
        }

        /// <summary>箭头气泡：面板没开时说"展开详情"，开着时说"收起详情"，跟图钉一样贴着条下沿弹。</summary>
        private void ShowArrowTip()
        {
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var w = ClientSize.Width / s;
            var h = ClientSize.Height / s;
            var rect = ArrowPlateRect(w, h);

            var text = _detailOpen ? "收起详情" : "展开详情";
            _tipText = text;
            var x = (int)Math.Round((rect.X + rect.Width / 2f) * s) - (int)Math.Round(30 * s);

            // 长条贴着屏幕顶边时气泡放下面，别顶到屏幕外看不见
            var y = ClientSize.Height + 4;
            _tip.Show(text, this, new Point(Math.Max(0, x), y), 2500);
        }

        /// <summary>自检用：图钉中心的屏幕坐标。</summary>
        internal Point PinCenterScreen()
        {
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var rect = PinRect(ClientSize.Width / s, ClientSize.Height / s);
            return PointToScreen(new Point(
                (int)Math.Round((rect.X + rect.Width / 2f) * s),
                (int)Math.Round((rect.Y + rect.Height / 2f) * s)));
        }

        /// <summary>自检用：条身中央偏左的文字区（避开图钉和箭头浮板）屏幕坐标。</summary>
        internal Point BodyCenterScreen()
        {
            var s = DpiScale <= 0 ? 1f : DpiScale;
            return PointToScreen(new Point(
                (int)Math.Round(ClientSize.Width / 2f * 0.6f),
                (int)Math.Round(ClientSize.Height / 2f)));
        }

        /// <summary>自检用：底边中央箭头浮板的屏幕坐标。</summary>
        internal Point ArrowCenterScreen()
        {
            var s = DpiScale <= 0 ? 1f : DpiScale;
            var rect = ArrowRect(ClientSize.Width / s, ClientSize.Height / s);
            return PointToScreen(new Point(
                (int)Math.Round((rect.X + rect.Width / 2f) * s),
                (int)Math.Round((rect.Y + rect.Height / 2f) * s)));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_rocketDown)
            {
                _rocketDown = false;

                var s = DpiScale <= 0 ? 1f : DpiScale;
                var logical = new PointF(e.X / s, e.Y / s);

                // 按下和松开都在火箭上才算一次；连点只放行第一次
                if (RocketRect(ClientSize.Width / s, ClientSize.Height / s).Contains(logical)
                    && Guarded(ref _rocketLastTick))
                    RunRocketBoost();

                base.OnMouseUp(e);
                return;
            }

            if (_pinDown)
            {
                _pinDown = false;

                var s = DpiScale <= 0 ? 1f : DpiScale;
                var logical = new PointF(e.X / s, e.Y / s);
                if (PinRect(ClientSize.Width / s, ClientSize.Height / s).Contains(logical)
                    && Guarded(ref _pinLastTick))
                {
                    PinRequested?.Invoke(this, EventArgs.Empty);

                    // 状态刚变，气泡文案跟着换，别留一句过时的
                    if (_hoverPin)
                    {
                        _tip.Hide(this);
                        ShowPinTip();
                    }
                }

                base.OnMouseUp(e);
                return;
            }

            if (_arrowDown)
            {
                _arrowDown = false;

                var s = DpiScale <= 0 ? 1f : DpiScale;
                var logical = new PointF(e.X / s, e.Y / s);

                // 按下和松开都在箭头浮板上才算一次点击；连点只放行第一次，别把面板开了又关
                if (ArrowRect(ClientSize.Width / s, ClientSize.Height / s).Contains(logical)
                    && Guarded(ref _expandLastTick))
                    ExpandRequested?.Invoke(this, EventArgs.Empty);

                base.OnMouseUp(e);
                return;
            }

            base.OnMouseUp(e);
        }

        /// <summary>鼠标一碰上来就展开，不等 120ms 的轮询：取消置顶时才不会慢半拍。</summary>
        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);

            if (!Alive || !_placed) return;

            Diag($"OnMouseEnter cursor={Cursor.Position} bounds={Bounds} collapsed={_collapsed} anim={_animating}");
            if (!_inside) { _inside = true; ApplyPinState(); }
            _leftAt = 0;

            // 这里不能再给"刚展开先露几秒"的宽限：那会让每次移开都被延后 2.6 秒才收，
            // 反复进出时就变成"有时候收、有时候不收"。宽限只在启动那一刻用。
            // 收起动画还没跑完也照样能反向展开（ApplyCollapsed 会从当前这一帧接着走）。
            if (_collapsed) ApplyCollapsed(false);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _tip.Hide(this);             // 鼠标离开就收掉提示气泡

            if (_hoverPin)
            {
                _hoverPin = false;
                Render();
            }

            if (_hoverArrow)
            {
                _hoverArrow = false;
                Render();
            }

            if (_hoverRocket)
            {
                _hoverRocket = false;
                Render();
            }

            base.OnMouseLeave(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hoverWatch.Stop();
                _hoverWatch.Dispose();
                _rocketTimer.Stop();
                _rocketTimer.Dispose();
                EndHiRes();
                _tip.Dispose();
                _fTip.Dispose();
                _fText.Dispose();
                _fTemp.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
