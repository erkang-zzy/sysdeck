using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SysDeck.Core
{
    /// <summary>任务栏所处的「场景」，对应 TranslucentTB 那几个动态模式。</summary>
    internal enum TbState
    {
        Desktop,    // 在桌面时（前台是桌面 / 没有前台窗口）
        Window,     // 有普通窗口时
        Maximized,  // 窗口最大化时
        Start,      // 打开了开始菜单
        Search,     // 打开了搜索
        TaskView,   // 打开了任务视图
        Battery     // 开了节电模式（SystemStatusFlag=1）
    }

    /// <summary>
    /// 场景判定 + 按场景挑档位。前台窗口一变（含电池状态）就重新算一次有效档位，
    /// 变了才写档位文件，DLL 那边 250ms 内跟上。
    /// 优先级：节电 > 开始 / 搜索 / 任务视图 > 最大化 > 桌面 > 普通窗口；
    /// 命中场景里有单独设的档位就用它，没设（-1）就用全局档位。
    /// </summary>
    internal static class TaskbarState
    {
        private static readonly int OwnPid = Process.GetCurrentProcess().Id;
        private static Thread? _watch;
        private static volatile bool _run;
        private static AppSettings? _cfg;
        /// <summary>巡视线程算出的当前场景（TbState 的整型值），-1 = 还没算过。</summary>
        private static volatile int _cached = -1;

        /// <summary>上一次判定用的前台窗口（类名 / 进程 / 是否最大化），只在场景变化时进日志，排查"以为是最大化其实不是"用。</summary>
        private static volatile string _lastFg = "—";

        internal static string NameOf(TbState state) => state switch
        {
            TbState.Desktop => "在桌面时",
            TbState.Window => "有窗口时",
            TbState.Maximized => "窗口最大化时",
            TbState.Start => "打开开始菜单时",
            TbState.Search => "打开搜索时",
            TbState.TaskView => "打开任务视图时",
            _ => "节电模式时"
        };

        internal static TbState[] All => new[]
        {
            TbState.Desktop, TbState.Window, TbState.Maximized,
            TbState.Start, TbState.Search, TbState.TaskView, TbState.Battery
        };

        /// <summary>某个场景单独设的档位：-1 表示跟随全局。</summary>
        internal static int OverrideOf(AppSettings cfg, TbState state) => state switch
        {
            TbState.Desktop => cfg.TbOnDesktop,
            TbState.Window => cfg.TbOnWindow,
            TbState.Maximized => cfg.TbOnMax,
            TbState.Start => cfg.TbOnStart,
            TbState.Search => cfg.TbOnSearch,
            TbState.TaskView => cfg.TbOnTaskView,
            _ => cfg.TbOnBattery
        };

        internal static void SetOverride(AppSettings cfg, TbState state, int mode)
        {
            switch (state)
            {
                case TbState.Desktop: cfg.TbOnDesktop = mode; break;
                case TbState.Window: cfg.TbOnWindow = mode; break;
                case TbState.Maximized: cfg.TbOnMax = mode; break;
                case TbState.Start: cfg.TbOnStart = mode; break;
                case TbState.Search: cfg.TbOnSearch = mode; break;
                case TbState.TaskView: cfg.TbOnTaskView = mode; break;
                default: cfg.TbOnBattery = mode; break;
            }
        }

        internal static void Start(AppSettings cfg)
        {
            // 不支持任务栏透明的系统（Win10）就别起场景监视线程了：
            // 它唯一的作用是决定"什么时候切档"，没有档可切就是纯白耗。
            if (!TaskbarGlass.Supported) return;

            _cfg = cfg;
            if (_run) return;
            _run = true;
            _watch = new Thread(Loop) { IsBackground = true, Name = "SysDeck.TaskbarState" };
            _watch.Start();
        }

        internal static void Stop() => _run = false;

        /// <summary>当前应该用哪一档（0 关 / 1 全透明 / 2 模糊 / 3 亚克力）。</summary>
        internal static int EffectiveMode(AppSettings cfg, out TbState state)
        {
            state = Current();
            if (!cfg.TaskbarEnabled) return TaskbarGlass.ModeOff;
            var apply = OverrideOf(cfg, state);
            return apply >= 0 ? apply : cfg.TaskbarGlassMode;
        }

        /// <summary>手动改完设置后立刻算一次，不用等监视线程。</summary>
        internal static void ApplyNow(AppSettings cfg)
        {
            _cfg = cfg;
            if (!cfg.TaskbarEnabled)
            {
                TaskbarGlass.Apply(TaskbarGlass.ModeOff, cfg.TaskbarLine);
                return;
            }
            var mode = EffectiveMode(cfg, out var state);
            Diag.Write($"ApplyNow 场景={state} 档位={TaskbarGlass.NameOf(mode)}({mode}) 细线={cfg.TaskbarLine}");
            TaskbarGlass.Apply(mode, cfg.TaskbarLine);
        }

        private static void Loop()
        {
            var lastMode = -2;
            var lastLine = !(_cfg?.TaskbarLine ?? false);
            while (_run)
            {
                try
                {
                    var cfg = _cfg;
                    if (cfg != null)
                    {
                        // 巡视线程负责真算（枚举窗口、开进程句柄这些慢活都在这里），
                        // 界面和菜单只读缓存，别让 UI 线程跟着卡
                        var state = Detect();
                        var prev = _cached;
                        _cached = (int)state;
                        if (prev != (int)state)
                            Diag.Write("场景 " + (prev < 0 ? "?" : ((TbState)prev).ToString()) +
                                       " -> " + state + "｜前台 " + _lastFg);
                        var mode = !cfg.TaskbarEnabled
                            ? TaskbarGlass.ModeOff
                            : (OverrideOf(cfg, state) >= 0 ? OverrideOf(cfg, state) : cfg.TaskbarGlassMode);
                        var line = cfg.TaskbarLine;
                        if (mode != lastMode || line != lastLine)
                        {
                            lastMode = mode;
                            lastLine = line;
                            Diag.Write("下发档位 " + TaskbarGlass.NameOf(mode) + "(" + mode + ") 细线=" + (line ? 1 : 0) +
                                       " 场景=" + state);
                            TaskbarGlass.Apply(mode, line);
                        }
                    }
                }
                catch
                {
                    // 监视线程不能因为一次异常就退出
                }

                Thread.Sleep(400);
            }
        }

        // ---------------- 判定 ----------------

        /// <summary>
        /// 给界面用的当前场景：直接返回巡视线程算好的结果，绝不在 UI 线程里枚举窗口 / 开进程句柄。
        /// 巡视线程还没跑起来（刚启动）才现算一次。
        /// </summary>
        internal static TbState Current()
        {
            var cached = _cached;
            return cached >= 0 ? (TbState)cached : Detect();
        }

        /// <summary>自检用：连算几次，看第一次有多贵（枚举窗口 + 开进程句柄）。</summary>
        internal static long[] DetectCostProbe()
        {
            var list = new System.Collections.Generic.List<long>();
            for (var i = 0; i < 4; i++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Detect();
                list.Add(sw.ElapsedMilliseconds);
            }
            return list.ToArray();
        }

        private static TbState Detect()
        {
            if (BatterySaver()) return TbState.Battery;

            var hwnd = ForegroundForState();
            var cls = ClassOf(hwnd);
            var proc = ProcOf(hwnd);
            _lastFg = hwnd.ToString("X") + " " + (cls.Length == 0 ? "?" : cls) + " / " +
                      (proc.Length == 0 ? "?" : proc) + (IsZoomed(hwnd) ? " [最大化]" : string.Empty);

            if (IsShell("StartMenuExperienceHost.exe", proc) ||
                (IsShell("ShellExperienceHost.exe", proc) && cls == "Windows.UI.Core.CoreWindow"))
                return TbState.Start;
            if (IsShell("SearchHost.exe", proc) || IsShell("SearchApp.exe", proc))
                return TbState.Search;
            if (cls == "XamlExplorerHostIslandWindow" || cls == "MultitaskingViewFrame" || IsShell("MultitaskingView.exe", proc))
                return TbState.TaskView;

            if (hwnd == IntPtr.Zero) return TbState.Desktop;
            if (cls == "Progman" || cls == "WorkerW") return TbState.Desktop;

            // 全屏游戏 / 最大化窗口：占满工作区就当最大化
            if (IsZoomed(hwnd) || CoversWorkArea(hwnd)) return TbState.Maximized;
            return TbState.Window;
        }

        /// <summary>
        /// 真正用来判场景的前台窗口。
        /// 有两种情况不能直接用 GetForegroundWindow 的返回值：
        ///   1. 它就是我们自己的窗口（小长条/菜单，经常抢到前台）；
        ///   2. 它是那种"贴片"窗口——360 的悬浮球（类名 ATL:xxxx / 360tray.exe）、
        ///      各种 WS_EX_TOOLWINDOW 工具窗、0×0 的幽灵窗、收进托盘的窗。
        ///      这类窗口抢到前台时，如果照它判，场景会永远停在「有窗口时」，
        ///      用户把豆包最大化、选了"窗口最大化时＝关"看着没反应，就是这个原因。
        /// 碰到这两种就顺着 Z 序往下找第一个真正的应用窗口。
        /// </summary>
        private static IntPtr ForegroundForState()
        {
            var hwnd = GetForegroundWindow();
            if (hwnd != IntPtr.Zero)
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                // 前台是真窗口就直接用它（用户正在用的就是它）
                if (!IsDesktop(hwnd) && IsRealAppWindow(hwnd, pid)) return hwnd;
            }

            return TopRealWindow();
        }

        /// <summary>桌面（Progman / WorkerW）：它永远贴在最底下，不能当成"用户在看窗口"。</summary>
        private static bool IsDesktop(IntPtr h)
        {
            var cls = ClassOf(h);
            return cls == "Progman" || cls == "WorkerW";
        }

        /// <summary>
        /// 按 Z 序从上往下找第一个真正的应用窗口。
        /// 豆包这类 WS_EX_NOACTIVATE 的窗口永远拿不到"前台"，桌面（Progman）会一直挂在 GetForegroundWindow 上；
        /// 只看前台的话，"把豆包最大化"就会被判成"在桌面时"，按场景设的档位自然不生效。
        /// 一个真窗口都没有（都在最小化）时才退回桌面。
        /// </summary>
        private static IntPtr TopRealWindow()
        {
            var app = IntPtr.Zero;
            var desk = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (IsDesktop(h))
                {
                    if (desk == IntPtr.Zero) desk = h;
                    return true;
                }

                GetWindowThreadProcessId(h, out var pid);
                if (!IsRealAppWindow(h, pid)) return true;

                app = h;
                return false;   // 找到最上面那个真窗口就够了
            }, IntPtr.Zero);

            return app != IntPtr.Zero ? app : desk;
        }

        /// <summary>能代表"用户正在用的那个应用"的窗口：可见、有尺寸、不是贴片/工具窗/任务栏。</summary>
        private static bool IsRealAppWindow(IntPtr h, int pid)
        {
            if (pid == OwnPid) return false;
            if (!IsWindowVisible(h)) return false;

            var cls = ClassOf(h);

            // 开始菜单 / 搜索 / 任务视图 / 桌面：这几个场景要留着，交给 Detect 去认
            if (cls == "Progman" || cls == "WorkerW") return true;
            if (cls == "Windows.UI.Core.CoreWindow") return IsShellWindow(h);
            if (IsShellWindow(h)) return true;
            if (cls == "XamlExplorerHostIslandWindow" || cls == "MultitaskingViewFrame") return true;

            // 360 系悬浮球 / 桌面助手：ATL:xxxxxxxx 这种类名，永远是压在最上面的贴片
            if (cls.StartsWith("ATL:", StringComparison.Ordinal)) return false;
            if ((GetWindowLongW(h, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return false;
            if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" || cls == "ForegroundStaging") return false;

            GetWindowRect(h, out var rect);
            if (rect.Right - rect.Left < 2 || rect.Bottom - rect.Top < 2) return false;
            if (rect.Bottom < 0) return false;   // 收进托盘的小窗

            return true;
        }

        /// <summary>开始菜单 / 搜索这类壳窗口要留着，别在枚举时被当成无关窗口跳过。</summary>
        private static bool IsShellWindow(IntPtr hwnd)
        {
            var proc = ProcOf(hwnd);
            return IsShell("StartMenuExperienceHost.exe", proc) || IsShell("SearchHost.exe", proc) ||
                   IsShell("SearchApp.exe", proc) || IsShell("ShellExperienceHost.exe", proc);
        }

        private static bool IsShell(string exe, string proc) =>
            string.Equals(exe, proc, StringComparison.OrdinalIgnoreCase);

        private static bool BatterySaver()
        {
            try
            {
                if (!GetSystemPowerStatus(out var status)) return false;
                return status.SystemStatusFlag == 1;
            }
            catch
            {
                return false;
            }
        }

        private static string ClassOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return string.Empty;
            var buf = new StringBuilder(256);
            GetClassNameW(hwnd, buf, buf.Capacity);
            return buf.ToString();
        }

        private static string ProcOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return string.Empty;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return string.Empty;
            try
            {
                using var p = Process.GetProcessById(pid);
                return p.ProcessName + ".exe";
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>窗口矩形基本盖住所在显示器的工作区（全屏游戏、最大化都算）。</summary>
        private static bool CoversWorkArea(IntPtr hwnd)
        {
            if (!GetWindowRect(hwnd, out var rect)) return false;
            var monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (monitor == IntPtr.Zero) return false;
            var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfoW(monitor, ref info)) return false;

            var work = info.rcWork;
            var tol = 8;
            return rect.Left <= work.Left + tol && rect.Top <= work.Top + tol &&
                   rect.Right >= work.Right - tol && rect.Bottom >= work.Bottom - tol;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowLongW(IntPtr hWnd, int index);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder name, int count);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hWnd, int flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
    }
}
