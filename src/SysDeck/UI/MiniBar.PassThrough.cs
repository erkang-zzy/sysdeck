using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>
    /// 小长条的鼠标穿透：三档（0 全程关闭 / 1 全程开启 / 2 智能穿透），
    /// 档位存在设置里（AppSettings.PenetrateMode），设置页和托盘右键都能改，改完 30ms 内生效。
    ///
    /// 智能穿透（2 档）的规则：
    ///   1. 只在「置顶 + 展开」时生效。不置顶时要靠点细线展开、收起态点哪儿都是展开，
    ///      这两种情况一律不穿透，否则连"点细线展开"都点不到。
    ///   2. 生效期间整条加 WS_EX_TRANSPARENT：落在条上的点击直接落到下层窗口，我们收不到鼠标消息。
    ///   3. 光标压在某个按钮上、0.75 秒内位移小于 8px（以进入点为圆心），才把穿透摘掉（武装）。
    ///      武装后走原生鼠标消息，单击/双击/按住都正常，不自己判双击。
    ///   4. 收回只有一个条件：光标离开那个按钮（+4px 滞回）就立刻收回。
    ///      点完按钮手不动，武装保持（可以连点）；手一要移开就回穿透，不会漏掉下一击。
    ///   5. 武装后 8 秒一直没点，兜底收回，防"光标恰好停在按钮上"长时间吞点击。
    ///   6. 穿透态下不给任何视觉反馈：按钮不点亮、气泡不弹——亮了就意味着"现在能点"，
    ///      而这时其实点不到。点亮和气泡都只属于武装态。
    ///
    /// 全程开启（1 档）：任何状态都穿透、永不接管，条只当显示用，改档只能去托盘右键。
    /// 全程关闭（0 档）：样式清干净，条按老样子怎么点怎么有。
    ///
    /// 穿透期间没有 WM_MOUSEMOVE，所以命中靠这里轮询算；轮询用 GetCursorPos + GetWindowLong，
    /// 不用任何全局钩子（M22 的教训）。只有 2 档才用 30ms，0/1 档降到 250ms 看一眼档位就行。
    /// </summary>
    public sealed partial class MiniBar
    {
        // ---- 参数：先给一组保守值，实测手感再调 ----
        private const int PtTickMs = 30;              // 智能档下的轮询间隔（决定"离开即收回"的延迟）
        private const int PtIdleTickMs = 250;         // 0/1 档：没有驻留可算，只留一个"看一眼档位"的低频轮询
        private const int PtDwellMs = 750;            // 驻留多久算"我要点这里"（已有 8px 位移限制，不用等 1 秒）
        private const float PtSlackPx = 8f;           // 驻留期间允许的位移（逻辑像素，以进入点为圆心）
        private const float PtEnterPadPx = 2f;        // 进入判定外扩
        private const float PtLeavePadPx = 4f;        // 离开判定外扩（比进入大一圈，防边缘抖动）
        private const int PtArmedIdleMs = 8000;       // 武装后一直没点就兜底收回
        private const int PtLogMaxBytes = 200 * 1024; // penetrate.log 上限：超了删一次重来
        private const int PtLogCheckEvery = 200;      // 每写 200 行才去看一次文件大小（运行期也裁，不只启动时）

        private enum PtZone { None, Rocket, Pin, Arrow }

        /// <summary>自检用：非 null 时压过设置里的档位（true = 智能穿透，false = 全程关闭），自检要能脱离用户配置独立跑。</summary>
        internal static bool? PtForce;

        private Timer? _ptWatch;
        private int _ptTickNow;       // 定时器当前间隔，档位换了要跟着换
        private int _ptMode;          // 当前档位：0 关 / 1 全程 / 2 智能（每轮现读设置，改完立刻生效）
        private bool _ptActive;       // 当前这一刻真的在穿透（= 开了 && 置顶 && 展开）
        private bool _ptArmed;        // 已武装：窗口现在可点
        private bool _ptDwelling;         // 是否在驻留计时（不能用 TickCount 哨兵：开机 24.8 天后它为负，负哨兵会让驻留永远重置）
        private int _ptDwellStart;        // 驻留计时起点（TickCount，只在 _ptDwelling 时有效）
        private Point _ptEntry;       // 进入点：位移以它为圆心，不是累计路程
        private PtZone _ptZone = PtZone.None;   // 正在驻留 / 已武装的按钮
        private int _ptArmedAt;
        private static int _ptLogWrites;     // 本次进程写了多少行，用来定期看日志大小
        private static readonly bool _ptLogOn =          // 环境变量 SYSDeck_LOG=1 时所有档位都留痕
            string.Equals(Environment.GetEnvironmentVariable("SYSDeck_LOG"), "1", StringComparison.Ordinal);
        private static bool _ptLogSmart;                 // 当前档位是不是 2（智能档）：PtLog 是静态方法，借这个镜像看档位

        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x00000020;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpFrameChanged = 0x0020;

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        private static long GetExStyle(IntPtr hwnd) =>
            IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, GwlExStyle).ToInt64() : GetWindowLong32(hwnd, GwlExStyle);

        private static void SetExStyle(IntPtr hwnd, long style)
        {
            if (IntPtr.Size == 8) SetWindowLongPtr64(hwnd, GwlExStyle, new IntPtr(style));
            else SetWindowLong32(hwnd, GwlExStyle, (int)style);
        }

        private static string PtLogPath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysDeck", "penetrate.log");

        /// <summary>穿透的现场流水：只在切换时写一行，平时不产生日志。</summary>
        private static void PtLog(string msg)
        {
            // 只有智能档（2 档，唯一带"驻留 + 计时"逻辑的那档）才常态留痕，
            // 其余档位一次都不写；要排查任何档位就设环境变量 SYSDeck_LOG=1 全开。
            if (!_ptLogOn && !_ptLogSmart) return;

            try
            {
                var path = PtLogPath;
                var dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                    System.IO.Directory.CreateDirectory(dir);

                if (++_ptLogWrites % PtLogCheckEvery == 1)
                {
                    var f = new System.IO.FileInfo(path);
                    if (f.Exists && f.Length > PtLogMaxBytes) f.Delete();
                }

                System.IO.File.AppendAllText(path, $"{DateTime.Now:MM-dd HH:mm:ss.fff} {msg}\r\n");
            }
            catch
            {
                // 日志写不了不能影响主流程
            }
        }

        /// <summary>
        /// 构造函数末尾调用：轮询一直跑着，档位（0 关 / 1 全程 / 2 智能）每轮现读设置，改完立刻生效。
        /// 起点间隔按当前档位定，之后在 PtTick 里边跑边调（只有 2 档需要 30ms 的精度）。
        /// </summary>
        private void PtInit()
        {
            _ptMode = PtModeNow();
            _ptLogSmart = _ptMode == 2;   // 只有智能档常态留痕（PtLog 是静态的，用这个镜像判断）
            _ptTickNow = _ptMode == 2 ? PtTickMs : PtIdleTickMs;
            _ptWatch = new Timer { Interval = _ptTickNow };
            _ptWatch.Tick += (_, _) => Core.Probe.Run("PtTick", PtTick);
            _ptWatch.Start();

            PtLog($"启动 档位={AppSettings.PenetrateName(_ptMode)} tick={_ptTickNow}ms dwell={PtDwellMs}ms " +
                  $"slack={PtSlackPx:0}px enterPad={PtEnterPadPx:0}px leavePad={PtLeavePadPx:0}px " +
                  $"pinned={_main.Settings.MiniPinned}");
        }

        /// <summary>档位变了就换轮询节奏：2 档要 30ms 的手感，其他档 250ms 看一眼档位就够。</summary>
        private void PtTickInterval(int mode)
        {
            var want = mode == 2 ? PtTickMs : PtIdleTickMs;
            if (want == _ptTickNow || _ptWatch == null) return;
            _ptTickNow = want;
            try { _ptWatch.Interval = want; } catch { }
        }

        /// <summary>
        /// 客户区在屏幕上的真实矩形。小长条是用 SetWindowPos 直接挪的，Form.Left/Top/Bounds 都是过期值，
        /// 判"鼠标在不在条上"必须问 Win32（PointToScreen 内部走 ClientToScreen）。
        /// </summary>
        private Rectangle PtScreenRect()
        {
            if (!IsHandleCreated) return Rectangle.Empty;
            return new Rectangle(PointToScreen(Point.Empty), ClientSize);
        }

        /// <summary>
        /// 现在的档位。自检/诊断跑法（TestMode，任何 -- 开头的参数）一律按"关闭"走：
        /// 那些流程要用真鼠标去点长条，穿透着点会漏到下层，测出来的红绿全是假的。pttest 用 PtForce 打开。
        /// </summary>
        private int PtModeNow()
        {
            if (PtForce.HasValue) return PtForce.Value ? 2 : 0;
            if (MainForm.TestMode) return 0;
            return AppSettings.PenetrateClamp(_main.Settings.PenetrateMode);
        }

        /// <summary>窗口销毁时停掉轮询（不然句柄没了还在碰样式）。</summary>
        private void PtStop()
        {
            try { _ptWatch?.Stop(); } catch { }
            try { _ptWatch?.Dispose(); } catch { }
            _ptWatch = null;
        }

        private void PtTick()
        {
            if (!Alive || !Visible || !IsHandleCreated || !_placed) return;

            // 动画期间窗口尺寸在变、命中判定不可信，先不动（落定后 80ms 内就会有下一轮）
            if (_animating) return;

            var mode = PtModeNow();
            if (mode != _ptMode)
            {
                PtLog($"档位 {AppSettings.PenetrateName(_ptMode)} → {AppSettings.PenetrateName(mode)}");
                _ptMode = mode;
                _ptLogSmart = mode == 2;
            }

            PtTickInterval(mode);

            // 0 全程关闭：样式清干净、驻留清零，条按老样子怎么点怎么有
            if (mode == 0)
            {
                PtResetDwell("档位关闭");
                if (_ptArmed) _ptArmed = false;
                if (_ptActive)
                {
                    _ptActive = false;
                    PtLog("退出穿透（档位关闭）");
                }

                PtApplyStyle(false);
                return;
            }

            // 1 全程开启：任何状态都穿透、永不接管（收起态、不置顶也一样），条只当显示用
            if (mode == 1)
            {
                PtResetDwell("全程开启");
                if (_ptArmed) _ptArmed = false;
                if (_ptActive)
                {
                    _ptActive = false;
                    PtLog("退出穿透（档位=全程开启，不再区分置顶/展开）");
                }

                PtApplyStyle(true);
                ClearHover();
                return;
            }

            // 2 智能穿透：只在「置顶 + 展开」时生效。
            //    不置顶时要靠点细线展开、收起态点哪儿都是展开，穿透了就没法用。
            var active = _main.Settings.MiniPinned && !_collapsed;
            if (!active)
            {
                if (_ptArmed)
                {
                    _ptArmed = false;
                    _ptDwelling = false;
                    _ptZone = PtZone.None;
                }

                if (_ptActive)
                {
                    _ptActive = false;
                    PtLog($"退出穿透（pinned={_main.Settings.MiniPinned} collapsed={_collapsed}）");
                }

                PtApplyStyle(false);
                return;
            }

            if (!_ptActive)
            {
                _ptActive = true;
                PtLog("进入穿透");
            }

            // 注意：小长条是用 SetWindowPos 直接挪的，Form.Left/Top 是过期值，判命中必须问 Win32
            // （PointToScreen 走 ClientToScreen，拿到的是真实客户区原点）
            var cursor = Cursor.Position;
            var origin = PointToScreen(Point.Empty);
            var inside = PtScreenRect().Contains(cursor);
            var scale = DpiScale <= 0 ? 1f : DpiScale;
            var logical = new PointF((cursor.X - origin.X) / scale, (cursor.Y - origin.Y) / scale);

            // 已武装：收回只用"离开按钮"这一个条件，所以点完按钮手不动还能连点，
            // 手一移向下层就立刻回穿透，下一击不会漏。
            if (_ptArmed)
            {
                var still = inside ? PtZoneAt(logical, PtLeavePadPx) : PtZone.None;
                if (still == PtZone.None)
                {
                    // 带上矩形和落点：排查"手没动却掉了穿透"时，一眼能看出是条挪了还是真离开了
                    PtLog($"离开前 rect={PtScreenRect()} 光标={cursor} 逻辑={logical:0.0},{logical:0.0} " +
                          $"inside={inside} zone={_ptZone} 在按钮上={PtZoneAt(logical, PtLeavePadPx)}");
                    PtDisarm("光标离开按钮");
                    return;
                }

                if (unchecked(Environment.TickCount - _ptArmedAt) > PtArmedIdleMs)
                {
                    PtDisarm("武装后久未点击");
                    return;
                }

                // 武装期间有真实鼠标消息，悬停由 OnMouseMove 维护；这里只顺手同步一次，防漏
                SyncHover(logical, inside);
                return;
            }

            // 未武装：窗口收不到任何鼠标消息。这段时间不点亮按钮、不弹气泡——亮了反而骗人说"能点"。
            PtApplyStyle(true);
            ClearHover();

            var zone = inside ? PtZoneAt(logical, PtEnterPadPx) : PtZone.None;
            if (zone == PtZone.None)
            {
                PtResetDwell("不在按钮上");
                return;
            }

            var now = Environment.TickCount;
            if (!_ptDwelling || zone != _ptZone)
            {
                _ptDwelling = true;
                _ptDwellStart = now;
                _ptEntry = cursor;
                _ptZone = zone;
                return;
            }

            // 位移按"距进入点的直线距离"算，不是累计路程：手抖、光标微漂不会把计时清零
            var dx = cursor.X - _ptEntry.X;
            var dy = cursor.Y - _ptEntry.Y;
            var dist = Math.Sqrt(dx * dx + dy * dy) / scale;
            if (dist > PtSlackPx)
            {
                _ptDwellStart = now;
                _ptEntry = cursor;
                PtLog($"驻留重置 位移={dist:0.0}px zone={zone}");
                return;
            }

            var elapsed = unchecked(now - _ptDwellStart);
            if (elapsed >= PtDwellMs)
            {
                PtArm(zone, elapsed);
                SyncHover(logical, inside);   // 摘掉穿透的同时就点亮 + 弹气泡，别等下一轮 30ms
            }
        }

        /// <summary>命中哪块按钮。pad 是外扩量（进入用小、离开用大，形成滞回）。</summary>
        private PtZone PtZoneAt(PointF point, float pad)
        {
            if (_collapsed) return PtZone.None;

            var scale = DpiScale <= 0 ? 1f : DpiScale;
            var w = ClientSize.Width / scale;
            var h = ClientSize.Height / scale;

            var rocket = RocketRect(w, h);
            rocket.Inflate(pad, pad);
            if (rocket.Contains(point)) return PtZone.Rocket;

            if (_gameMode) return PtZone.None;   // 游戏态没有图钉和箭头

            var pin = PinRect(w, h);
            pin.Inflate(pad, pad);
            if (pin.Contains(point)) return PtZone.Pin;

            var arrow = ArrowRect(w, h);
            arrow.Inflate(pad, pad);
            if (arrow.Contains(point)) return PtZone.Arrow;

            return PtZone.None;
        }

        private void PtArm(PtZone zone, int dwellMs)
        {
            _ptArmed = true;
            _ptArmedAt = Environment.TickCount;
            PtApplyStyle(false);
            PtLog($"ARM zone={zone} 驻留={dwellMs}ms exstyle=0x{GetExStyle(Handle):X8}");
        }

        /// <summary>武装期间真点了按钮就刷新 8 秒兜底：兜底防的是"停在按钮上一直没点"，
        /// 连点超过 8 秒不该中途被收回、让下一次点击穿透到下层。</summary>
        private void PtNoteClick()
        {
            if (_ptArmed) _ptArmedAt = Environment.TickCount;
        }

        private void PtDisarm(string reason)
        {
            if (!_ptArmed) return;
            _ptArmed = false;
            _ptDwelling = false;
            _ptZone = PtZone.None;
            PtApplyStyle(true);
            ClearHover();
            PtLog($"DISARM reason={reason} exstyle=0x{GetExStyle(Handle):X8}");
        }

        private void PtResetDwell(string reason)
        {
            if (!_ptDwelling && _ptZone == PtZone.None) return;
            PtLog($"驻留清零 zone={_ptZone} reason={reason}");
            _ptDwelling = false;
            _ptZone = PtZone.None;
        }

        /// <summary>
        /// 把"该不该穿透"刷到窗口样式上。每次先读回真实样式，已经对了就什么都不做，
        /// 所以每 30ms 调一次也没有额外开销，还能自愈（句柄重建、外部改样式都能扳回来）。
        /// </summary>
        private void PtApplyStyle(bool wantTransparent)
        {
            if (!IsHandleCreated) return;

            var style = GetExStyle(Handle);
            var has = (style & WsExTransparent) != 0;
            if (has == wantTransparent) return;

            SetExStyle(Handle, wantTransparent ? style | WsExTransparent : style & ~(long)WsExTransparent);

            // 改扩展样式必须重新走一次命中测试计算，不然要等下一个窗口事件才生效
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);

            ForceRender();   // FRAMECHANGED 之后重推一帧，别让画面停在旧内容上
        }

        /// <summary>
        /// 按逻辑坐标刷新三块按钮的悬停态（点亮 + 气泡）。
        /// 鼠标消息和武装态轮询共用这一份判定，免得两边各写一套、行为慢慢跑偏。
        /// </summary>
        private void SyncHover(PointF point, bool inside)
        {
            var scale = DpiScale <= 0 ? 1f : DpiScale;
            var w = ClientSize.Width / scale;
            var h = ClientSize.Height / scale;
            var live = inside && !_collapsed;

            var rocket = live && RocketRect(w, h).Contains(point);
            var arrow = live && !_gameMode && ArrowRect(w, h).Contains(point);
            var pin = live && !_gameMode && PinRect(w, h).Contains(point);

            // 三个按钮一次算完、最多只重绘一帧：以前各判各的、各 Render 一次，
            // 手在按钮区一晃就是三帧整窗重绘（三层磨砂 + 描边），白烧。
            if (rocket == _hoverRocket && arrow == _hoverArrow && pin == _hoverPin) return;

            _hoverRocket = rocket;
            _hoverArrow = arrow;
            _hoverPin = pin;
            Render();

            // 气泡同一时刻只留一个，按从左到右的优先级给
            if (rocket) ShowRocketTip();
            else if (arrow) ShowArrowTip();
            else if (pin) ShowPinTip();
            else _tip.Hide(this);
        }

        /// <summary>把三块按钮的点亮和气泡一起收掉：穿透态下不该有任何"能点"的暗示。</summary>
        private void ClearHover()
        {
            if (!_hoverRocket && !_hoverPin && !_hoverArrow) return;
            _hoverRocket = false;
            _hoverPin = false;
            _hoverArrow = false;
            _tip.Hide(this);
            Render();
        }
    }
}
