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
            var mode = EffectiveMode(cfg, out _);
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
                        _cached = (int)state;
                        var mode = !cfg.TaskbarEnabled
                            ? TaskbarGlass.ModeOff
                            : (OverrideOf(cfg, state) >= 0 ? OverrideOf(cfg, state) : cfg.TaskbarGlassMode);
                        var line = cfg.TaskbarLine;
                        if (mode != lastMode || line != lastLine)
                        {
                            lastMode = mode;
                            lastLine = line;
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
        /// 前台窗口如果是我们自己的窗口（小长条经常抢到前台），就按 Z 序往下找一个真正的应用窗口，
        /// 不然「在桌面时」永远判定不出来。
        /// </summary>
        private static IntPtr ForegroundForState()
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return IntPtr.Zero;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != OwnPid) return hwnd;

            var found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                GetWindowThreadProcessId(h, out var childPid);
                if (childPid == OwnPid) return true;
                if ((GetWindowLongW(h, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return true;

                var cls = ClassOf(h);
                if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" ||
                    cls == "Windows.UI.Core.CoreWindow" && !IsShellWindow(h) ||
                    cls == "ForegroundStaging") return true;

                GetWindowRect(h, out var rect);
                if (rect.Right - rect.Left < 2 || rect.Bottom - rect.Top < 2) return true;
                if (rect.Bottom < 0) return true;   // 收进托盘的小窗

                found = h;
                return false;
            }, IntPtr.Zero);

            return found;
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
