using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SysDeck.UI
{
    /// <summary>任务栏几何：整体、任务列表右缘、托盘左缘、360 球左缘。</summary>
    internal static class TaskbarGeometry
    {
        private const string TrayClass = "Shell_TrayWnd";
        private const int GwOwner = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        private delegate bool EnumWindowProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string windowName);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, int command);

        public static Rectangle? Query()
        {
            var handle = FindWindow(TrayClass, null);
            if (handle == IntPtr.Zero || !IsWindow(handle) || !IsWindowVisible(handle)) return null;
            if (!GetWindowRect(handle, out var rect)) return null;

            var result = new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            if (result.Width <= 0 || result.Height <= 0) return null;

            var screen = Screen.PrimaryScreen.Bounds;
            if (result.Bottom <= screen.Top || result.Top >= screen.Bottom ||
                result.Right <= screen.Left || result.Left >= screen.Right)
                return null;

            return result;
        }

        public static Rectangle? TrayNotifyRect()
        {
            var bar = FindWindow(TrayClass, null);
            if (bar == IntPtr.Zero) return null;

            var tray = FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (tray == IntPtr.Zero || !GetWindowRect(tray, out var rect)) return null;

            var result = new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            return result.Width > 0 && result.Height > 0 ? result : (Rectangle?)null;
        }

        /// <summary>任务列表（应用图标区）的完整矩形；拿不到返回 null。</summary>
        public static Rectangle? TaskListRect()
        {
            var bar = FindWindow(TrayClass, null);
            if (bar == IntPtr.Zero) return null;

            var rebar = FindWindowEx(bar, IntPtr.Zero, "ReBarWindow32", null);
            if (rebar == IntPtr.Zero) return null;

            var list = FindWindowEx(rebar, IntPtr.Zero, "MSTaskListWClass", null);
            if (list == IntPtr.Zero || !GetWindowRect(list, out var rect)) return null;
            if (rect.Right <= rect.Left || rect.Bottom <= rect.Top) return null;

            return new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        }

        /// <summary>
        /// 图标是居中还是居左：Win11 居中读注册表 TaskbarAl=1；读不到就拿任务列表的位置反推
        /// （列表中心贴着任务栏中心 → 居中，贴着左边 → 居左）。
        /// </summary>
        public static bool IconsCentered(Rectangle taskbar)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
                if (key?.GetValue("TaskbarAl") is int al) return al == 1;
            }
            catch
            {
                // 注册表读不到就走几何判断
            }

            var list = TaskListRect();
            if (!list.HasValue) return true;

            var listCenter = list.Value.Left + list.Value.Width / 2;
            var barCenter = taskbar.Left + taskbar.Width / 2;
            var centerTolerance = Math.Max(60, taskbar.Width / 12);
            if (Math.Abs(listCenter - barCenter) <= centerTolerance) return true;
            if (list.Value.Left - taskbar.Left < taskbar.Width * 0.2) return false;
            return Math.Abs(listCenter - barCenter) < taskbar.Width * 0.1;
        }

        /// <summary>任务列表（应用图标区）的右边缘；拿不到时返回任务栏左侧 55% 处。</summary>
        public static int TaskListRight(Rectangle taskbar)
        {
            var bar = FindWindow(TrayClass, null);
            if (bar != IntPtr.Zero)
            {
                var rebar = FindWindowEx(bar, IntPtr.Zero, "ReBarWindow32", null);
                if (rebar != IntPtr.Zero)
                {
                    var list = FindWindowEx(rebar, IntPtr.Zero, "MSTaskListWClass", null);
                    if (list != IntPtr.Zero && GetWindowRect(list, out var rect) && rect.Right > rect.Left)
                        return rect.Right;
                }
            }

            return taskbar.Left + (int)(taskbar.Width * 0.55);
        }

        /// <summary>紧贴托盘左侧、属于任务栏的第三方小窗（360 球等）左缘。</summary>
        public static int? BallLeftNearTray(Rectangle taskbar, Rectangle tray)
        {
            var bar = FindWindow(TrayClass, null);
            if (bar == IntPtr.Zero) return null;

            var best = int.MaxValue;
            EnumWindows((h, _) =>
            {
                if (h == bar || !IsWindowVisible(h)) return true;
                if (GetWindow(h, GwOwner) != bar) return true;
                if (!GetWindowRect(h, out var r)) return true;

                var width = r.Right - r.Left;
                var height = r.Bottom - r.Top;
                if (width < 16 || width > 64 || height < 16 || height > 64) return true;
                if (r.Top < taskbar.Top - 8 || r.Bottom > taskbar.Bottom + 8) return true;
                if (Math.Abs(r.Right - tray.Left) > 16) return true;
                if (r.Left < taskbar.Left || r.Left >= tray.Left) return true;

                if (r.Left < best) best = r.Left;
                return true;
            }, IntPtr.Zero);

            return best == int.MaxValue ? (int?)null : best;
        }
    }
}
