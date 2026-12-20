using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SysDeck.UI
{
    /// <summary>读主任务栏（Shell_TrayWnd）的位置，用来把小圆球嵌进任务栏里。</summary>
    internal static class Taskbar
    {
        private const string WindowClass = "Shell_TrayWnd";

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindow(string? className, string? windowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? windowName);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        /// <summary>任务栏矩形（屏幕物理像素）；任务栏不存在、隐藏或自动隐藏到屏幕外时返回 null。</summary>
        public static Rectangle? Query()
        {
            var handle = FindWindow(WindowClass, null);
            if (handle == IntPtr.Zero || !IsWindow(handle) || !IsWindowVisible(handle)) return null;

            if (!GetWindowRect(handle, out var rect)) return null;

            var result = new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            if (result.Width <= 0 || result.Height <= 0) return null;

            // 自动隐藏时任务栏会跑到屏幕外，这时不显示球，等它回来
            var screen = Screen.PrimaryScreen!.Bounds;
            if (result.Bottom <= screen.Top || result.Top >= screen.Bottom ||
                result.Right <= screen.Left || result.Left >= screen.Right)
                return null;

            return result;
        }

        /// <summary>任务栏是否贴在屏幕下方（Windows 默认，球的常规位置）。</summary>
        public static bool DockedBottom(Rectangle taskbar)
        {
            var screen = Screen.PrimaryScreen!.Bounds;
            return taskbar.Bottom >= screen.Bottom - 2;
        }

        /// <summary>通知区域（托盘图标 + 时钟）的矩形，球的默认落点贴它左边；找不到时返回 null。</summary>
        public static Rectangle? TrayNotifyRect()
        {
            var bar = FindWindow(WindowClass, null);
            if (bar == IntPtr.Zero) return null;

            var tray = FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (tray == IntPtr.Zero || !GetWindowRect(tray, out var rect)) return null;

            var result = new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            return result.Width > 0 && result.Height > 0 ? result : (Rectangle?)null;
        }

        private const int GwOwner = 4;
        private delegate bool EnumWindowProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, int command);

        /// <summary>
        /// 紧贴通知区域左侧、属于任务栏的第三方小窗（典型是 360 加速球）的左边缘。
        /// 360 退出后这个窗口会隐藏，这里返回 null，球就能往右让出空位。
        /// </summary>
        public static int? BallLeftNearTray(Rectangle taskbar, Rectangle tray)
        {
            var bar = FindWindow(WindowClass, null);
            if (bar == IntPtr.Zero) return null;

            var best = int.MaxValue;
            EnumWindows((h, _) =>
            {
                if (h == bar || !IsWindowVisible(h)) return true;
                if (GetWindow(h, GwOwner) != bar) return true;          // 只要任务栏拥有的顶层小窗
                if (!GetWindowRect(h, out var r)) return true;

                var width = r.Right - r.Left;
                var height = r.Bottom - r.Top;
                if (width < 16 || width > 64 || height < 16 || height > 64) return true;
                if (r.Top < taskbar.Top - 8 || r.Bottom > taskbar.Bottom + 8) return true;
                if (Math.Abs(r.Right - tray.Left) > 16) return true;      // 必须紧贴托盘左边
                if (r.Left < taskbar.Left || r.Left >= tray.Left) return true;

                if (r.Left < best) best = r.Left;
                return true;
            }, IntPtr.Zero);

            return best == int.MaxValue ? (int?)null : best;
        }
    }
}



