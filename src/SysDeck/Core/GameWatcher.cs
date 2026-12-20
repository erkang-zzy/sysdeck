using System;
using System.Diagnostics;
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
        private const long WsCaption = 0x00C00000L;

        private const uint MonitorDefaultToNearest = 2;

        private readonly Timer _timer;
        private readonly bool _ownsTimer;
        private int _busy;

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

                if (inGame == InGame && reason == Reason && process == ProcessName) return;

                InGame = inGame;
                Reason = reason;
                ProcessName = process;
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

        private static void Sample(out bool inGame, out string reason, out string process)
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
            if (fore == IntPtr.Zero) return;

            var own = Process.GetCurrentProcess();
            if (!string.IsNullOrEmpty(process) && string.Equals(process, own.ProcessName, StringComparison.OrdinalIgnoreCase))
                return;

            if (string.Equals(process, "explorer", StringComparison.OrdinalIgnoreCase)) return;

            var cls = new StringBuilder(64);
            GetClassName(fore, cls, cls.Capacity);
            var className = cls.ToString();
            if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return;

            if (!IsWindowVisible(fore)) return;

            var style = (long)GetWindowLongPtr(fore, GwlStyle);
            if ((style & WsCaption) != 0) return;

            if (!GetWindowRect(fore, out var win)) return;
            var w = win.Right - win.Left;
            var h = win.Bottom - win.Top;
            if (w < 320 || h < 240) return;

            var mon = MonitorFromWindow(fore, MonitorDefaultToNearest);
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(mon, ref info)) return;

            var monW = info.rcMonitor.Right - info.rcMonitor.Left;
            var monH = info.rcMonitor.Bottom - info.rcMonitor.Top;
            if (monW <= 0 || monH <= 0) return;

            // 面积比 ≥ 95% 就算盖满了（有的游戏旁边留一两像素，别为这个放过）
            var cover = (double)w * h / ((double)monW * monH);
            if (cover < 0.95) return;

            inGame = true;
            reason = "无边框全屏";
        }

        private static string ProcessNameOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return string.Empty;

            try
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == 0) return string.Empty;
                using var p = Process.GetProcessById((int)pid);
                return p.ProcessName;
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
