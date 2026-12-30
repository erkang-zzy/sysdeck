using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace SysDeck.Core
{
    /// <summary>
    /// 判断"现在是不是在游戏里"。两条判据叠着用，命中任意一条就算：
    ///
    /// 1. <b>系统级判据</b>：<c>SHQueryUserNotificationState</c> 返回
    ///    <c>QUNS_RUNNING_D3D_FULL_SCREEN</c>。这是 Windows 自己用来"有全屏 D3D 程序在跑就压掉通知"的接口，
    ///    独占全屏、以及被系统转成"全屏优化（flip 模型无边框）"的游戏都会命中，最省事也最准。
    /// 2. <b>窗口级兜底</b>：前台窗口不是桌面/任务栏/我们自己，没有标题栏（无 WS_CAPTION），
    ///    并且几乎盖满它所在的那块屏（≥95% 面积）。有些游戏只做成无边框全屏、不设 D3D 全屏标记，
    ///    这时靠这条也能认出来。
    ///
    /// 认错了的代价很小：只是把小长条换成 OSD 那种竖排样式，退出后自动还原。
    /// </summary>
    public sealed class GameWatcher : IDisposable
    {
        private const int QunsRunningD3dFullScreen = 3;

        private const int GwlStyle = -16;
        private const int GwlExStyle = -20;
        private const long WsCaption = 0x00C00000L;
        // 桌面助手、悬浮球、壁纸层这类东西几乎都是"分层 + 工具窗 + 不激活"，游戏主画面不会带这些
        private const long WsExLayered = 0x00080000L;
        private const long WsExTransparent = 0x00000020L;
        private const long WsExToolWindow = 0x00000080L;
        private const long WsExNoActivate = 0x08000000L;

        private const uint MonitorDefaultToNearest = 2;
        private const uint GaRoot = 2;
        /// <summary>同一个窗口要连续站住这么久才认成游戏，滤掉铺屏的瞬时动画。</summary>
        private const int DwellMs = 1500;

        private readonly Timer _timer;
        private readonly bool _ownsTimer;
        private int _busy;
        private IntPtr _candidate;
        private int _candidateSince;

        private void ResetCandidate() => _candidate = IntPtr.Zero;

        /// <summary>自己的进程名：进程活一辈子不会变。以前每秒 GetCurrentProcess() 开一个句柄等 GC 收，纯浪费。</summary>
        private static readonly string SelfName = Process.GetCurrentProcess().ProcessName;

        public GameWatcher()
        {
            _timer = new Timer { Interval = 1000 };
            _timer.Tick += (_, _) => Poll();
            _ownsTimer = true;
        }

        /// <summary>当前是否处于游戏（全屏）状态。</summary>
        public bool InGame { get; private set; }

        /// <summary>判定理由，给自检和界面提示用："独占全屏" / "无边框全屏" / 空。</summary>
        public string Reason { get; private set; } = string.Empty;

        /// <summary>命中的进程名（不带扩展名），拿不到就是空串。</summary>
        public string ProcessName { get; private set; } = string.Empty;

        /// <summary>状态翻转时回调（参数：是否在游戏里）。在 UI 线程上抛。</summary>
        public event Action<bool>? Changed;

        /// <summary>诊断用：立刻判一次，不等定时器。</summary>
        internal void SampleNow() => Poll();

        public void Start()
        {
            if (_ownsTimer) _timer.Start();
            Poll();
        }

        private void Poll()
        {
            if (System.Threading.Interlocked.Exchange(ref _busy, 1) == 1) return;
            try
            {
                Sample(out var inGame, out var reason, out var process);

                // 只在"是不是游戏"真的翻转时记一笔；进程标题变了不算一次翻转
                var flipped = inGame != InGame;
                if (!flipped && reason == Reason && process == ProcessName) return;

                InGame = inGame;
                Reason = reason;
                ProcessName = process;
                if (flipped) AppendLog(inGame, reason, process);
                Changed?.Invoke(inGame);
            }
            catch
            {
                // 探测失败就当没在游戏里，别让小长条卡在 OSD 样式上
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _busy, 0);
            }
        }

        private void Sample(out bool inGame, out string reason, out string process)
        {
            inGame = false;
            reason = string.Empty;
            process = string.Empty;

            var fore = GetForegroundWindow();
            process = ProcessNameOf(fore);

            // 1. 系统自己的判据：全屏 D3D 程序在跑
            try
            {
                if (SHQueryUserNotificationState(out var state) == 0 && state == QunsRunningD3dFullScreen)
                {
                    inGame = true;
                    reason = "独占全屏";
                    return;
                }
            }
            catch
            {
                // 老系统没有这个接口，走窗口判据
            }

            // 2. 窗口判据：无标题栏 + 几乎盖满整块屏 + 不是桌面/任务栏/自己
            if (fore == IntPtr.Zero) { ResetCandidate(); return; }

            if (!string.IsNullOrEmpty(process) && string.Equals(process, SelfName, StringComparison.OrdinalIgnoreCase))
                { ResetCandidate(); return; }

            // 桌面壳、桌面助手、壁纸层一律排除：光凭"无边框 + 铺满屏"它们全都符合
            if (IsShellLike(process)) { ResetCandidate(); return; }

            var cls = new StringBuilder(64);
            GetClassName(fore, cls, cls.Capacity);
            var className = cls.ToString();
            if (IsShellLikeClass(className)) { ResetCandidate(); return; }

            if (!IsWindowVisible(fore)) { ResetCandidate(); return; }

            // 前台必须就是根窗口（桌面助手常常是挂在 WorkerW 下面的子窗口）
            if (GetAncestor(fore, GaRoot) != fore) { ResetCandidate(); return; }

            var style = (long)GetWindowLongPtr(fore, GwlStyle);
            if ((style & WsCaption) != 0) { ResetCandidate(); return; }

            // 分层 / 点击穿透 / 工具窗 / 不抢激活：出现任意一个就不是游戏主画面。
            // 360 桌面助手、各类壁纸和悬浮层全靠这套属性铺满整块屏，只看"无标题栏 + 铺满"必然误判。
            var exStyle = (long)GetWindowLongPtr(fore, GwlExStyle);
            if ((exStyle & (WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate)) != 0) { ResetCandidate(); return; }

            if (!GetWindowRect(fore, out var win)) { ResetCandidate(); return; }
            var w = win.Right - win.Left;
            var h = win.Bottom - win.Top;
            if (w < 320 || h < 240) { ResetCandidate(); return; }

            var mon = MonitorFromWindow(fore, MonitorDefaultToNearest);
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(mon, ref info)) { ResetCandidate(); return; }

            var monW = info.rcMonitor.Right - info.rcMonitor.Left;
            var monH = info.rcMonitor.Bottom - info.rcMonitor.Top;
            if (monW <= 0 || monH <= 0) { ResetCandidate(); return; }

            // 面积比 ≥ 95% 就算盖满了（有的游戏旁边留一两像素，别为这个放过）
            var cover = (double)w * h / ((double)monW * monH);
            if (cover < 0.95) { ResetCandidate(); return; }

            // 同一个窗口得连续站稳一会儿才算：桌面助手切换壁纸、加号面板弹出这类瞬间铺屏不算。
            // 上面所有 early return 都清候选：切走再切回同一窗口必须重新驻留满 DwellMs，
            // 不能拿上次的 _candidateSince 直接判游戏
            if (_candidate != fore)
            {
                _candidate = fore;
                _candidateSince = Environment.TickCount;
                return;
            }

            if (unchecked(Environment.TickCount - _candidateSince) < DwellMs) return;

            inGame = true;
            reason = "无边框全屏";
        }

        /// <summary>
        /// 状态翻转时往 %APPDATA%\SysDeck\gamedetect.log 追加一行：谁让它切过去的、当时那个窗口长什么样。
        /// 误判（比如桌面助手被当成游戏）时，这个文件就是现场记录，不用靠猜。
        /// </summary>
        private void AppendLog(bool inGame, string reason, string process)
        {
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SysDeck");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                var path = Path.Combine(dir, "gamedetect.log");
                var head = $"[{DateTime.Now:MM-dd HH:mm:ss}] {(inGame ? "进入" : "退出")}游戏 理由={reason} 进程={process}";
                var body = Describe().Replace("\r\n", " / ").TrimEnd(' ', '/');

                if (File.Exists(path) && new FileInfo(path).Length > 300 * 1024)
                    File.WriteAllText(path, string.Empty, new UTF8Encoding(false));

                File.AppendAllText(path, head + "\r\n    " + body + "\r\n", new UTF8Encoding(false));
            }
            catch
            {
                // 记日志失败不影响判定
            }
        }
        /// <summary>进程名像桌面壳/桌面助手/壁纸工具的，一律不当游戏（360 桌面助手就在这一类）。</summary>
        private static bool IsShellLike(string process)
        {
            if (string.IsNullOrEmpty(process)) return false;

            var name = process.ToLowerInvariant();
            if (name == "explorer" || name == "dwm" || name == "textinputhost") return true;

            foreach (var key in ShellLikeKeys)
                if (name.Contains(key)) return true;

            return false;
        }

        /// <summary>窗口类名像桌面/任务栏/桌面助手的，同上。</summary>
        private static bool IsShellLikeClass(string className)
        {
            if (string.IsNullOrEmpty(className)) return false;

            if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;

            var name = className.ToLowerInvariant();
            foreach (var key in ShellLikeKeys)
                if (name.Contains(key)) return true;

            return false;
        }

        private static readonly string[] ShellLikeKeys =
        {
            "360", "desktop", "zhuomian", "wallpaper", "rainmeter", "taskbar", "tray"
        };

        /// <summary>
        /// 诊断用：把当前前台窗口的判定依据全摊开（进程、类名、样式位、覆盖比例、系统状态、结论）。
        /// 排查"桌面助手被当成游戏"这类误判时，一眼就能看出是哪一条放过了它。
        /// </summary>
        public string Describe()
        {
            var sb = new StringBuilder();
            try
            {
                var fore = GetForegroundWindow();
                var pid = 0u;
                if (fore != IntPtr.Zero) GetWindowThreadProcessId(fore, out pid);

                var cls = new StringBuilder(64);
                if (fore != IntPtr.Zero) GetClassName(fore, cls, cls.Capacity);

                var style = fore == IntPtr.Zero ? 0L : (long)GetWindowLongPtr(fore, GwlStyle);
                var exStyle = fore == IntPtr.Zero ? 0L : (long)GetWindowLongPtr(fore, GwlExStyle);

                var cover = 0.0;
                var size = "0x0";
                if (fore != IntPtr.Zero && GetWindowRect(fore, out var win))
                {
                    var w = win.Right - win.Left;
                    var h = win.Bottom - win.Top;
                    size = $"{w}x{h}";
                    var mon = MonitorFromWindow(fore, MonitorDefaultToNearest);
                    var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                    if (GetMonitorInfo(mon, ref info))
                    {
                        var mw = info.rcMonitor.Right - info.rcMonitor.Left;
                        var mh = info.rcMonitor.Bottom - info.rcMonitor.Top;
                        if (mw > 0 && mh > 0) cover = (double)w * h / ((double)mw * mh);
                    }
                }

                var quns = -1;
                try { SHQueryUserNotificationState(out quns); } catch { }

                sb.AppendLine($"hwnd=0x{fore.ToInt64():X} pid={pid} 进程={(pid == 0 ? "?" : ProcessNameOf(fore))} 类名={cls}");
                sb.AppendLine($"样式=0x{style:X8} 扩展=0x{exStyle:X8} 覆盖={cover * 100:0.#}% 尺寸={size} 系统状态={quns}");
                sb.AppendLine($"结论={(InGame ? "游戏" : "非游戏")} 理由={(string.IsNullOrEmpty(Reason) ? "-" : Reason)}");
            }
            catch (Exception ex)
            {
                sb.AppendLine("探测异常: " + ex.Message);
            }

            return sb.ToString();
        }
        // 进程名缓存 5 秒（与 CaptureGuard 同口径）：Poll 每秒数次，别每次新建 Process 对象
        private static readonly Dictionary<uint, (string Name, int At)> NameCache = new();
        private static readonly object NameCacheGate = new();

        private static string ProcessNameOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return string.Empty;

            try
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == 0) return string.Empty;

                var now = Environment.TickCount;
                lock (NameCacheGate)
                {
                    if (NameCache.TryGetValue(pid, out var hit)
                        && unchecked(now - hit.At) >= 0 && unchecked(now - hit.At) < 5000)
                        return hit.Name;
                }

                string name;
                using (var p = Process.GetProcessById((int)pid)) name = p.ProcessName;

                lock (NameCacheGate)
                {
                    if (NameCache.Count > 256) NameCache.Clear();   // 挂一天也不会无限长
                    NameCache[pid] = (name, now);
                }
                return name;
            }
            catch
            {
                return string.Empty;
            }
        }

        public void Dispose()
        {
            if (_ownsTimer)
            {
                _timer.Stop();
                _timer.Dispose();
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int cbSize;
            public Rect rcMonitor;
            public Rect rcWork;
            public uint dwFlags;
        }

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int count);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    }
}
