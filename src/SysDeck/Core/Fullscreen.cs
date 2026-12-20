using System;
using System.Runtime.InteropServices;

namespace SysDeck.Core
{
    /// <summary>前台是否全屏（游戏/视频）。自动清理遇到全屏一律让路，避免抢前台。</summary>
    internal static class Fullscreen
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect Monitor;
            public Rect Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        public static bool ForegroundIsFullscreen()
        {
            return TryGetForegroundFullscreenBounds(out _);
        }

        /// <summary>前台窗口是否全屏，是则给出所在显示器的物理矩形（自研 OSD 用它定位）。</summary>
        public static bool TryGetForegroundFullscreenBounds(out System.Drawing.Rectangle bounds)
        {
            bounds = System.Drawing.Rectangle.Empty;

            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;

            try
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false;   // 自己不算
            }
            catch { }

            if (!GetWindowRect(hwnd, out var wr)) return false;

            var monitor = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return false;

            var m = info.Monitor;
            if (!(wr.Left <= m.Left && wr.Top <= m.Top && wr.Right >= m.Right && wr.Bottom >= m.Bottom)) return false;

            bounds = new System.Drawing.Rectangle(m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top);
            return true;
        }
    }
}
