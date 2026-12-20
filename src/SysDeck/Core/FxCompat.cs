using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SysDeck
{
    /// <summary>.NET Framework 4.8 兼容层：取代 .NET Core 专属 API。</summary>
    internal static class AppInit
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        public static void Init()
        {
            // Win10 1703+：PerMonitorV2，保证 DeviceDpi 拿到真实缩放（125% 屏 → 120）
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }
    }

    internal static class Num
    {
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        /// <summary>直接向窗口要 DPI；有些环境 DeviceDpi 会停在 96，这里更可靠。</summary>
        public static int WindowDpi(IntPtr hwnd)
        {
            try
            {
                var dpi = GetDpiForWindow(hwnd);
                if (dpi >= 96 && dpi <= 480) return (int)dpi;
            }
            catch
            {
            }
            return 96;
        }
        public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

        public static long Clamp(long value, long min, long max) => value < min ? min : value > max ? max : value;

        public static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;

        public static double Clamp(double value, double min, double max) => value < min ? min : value > max ? max : value;

        /// <summary>单调递增的毫秒计数，替代 .NET Core 的 Environment.TickCount64。</summary>
        public static long TickMs => (long)(System.Diagnostics.Stopwatch.GetTimestamp() * 1000L / System.Diagnostics.Stopwatch.Frequency);
    }
}

namespace System.Runtime.CompilerServices
{
    /// <summary>让 C# 9 的 init 访问器 / record 能在 .NET Framework 上编译。</summary>
    internal static class IsExternalInit
    {
    }
}

