using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace SysDeck.Core
{
    /// <summary>
    /// 截图遮罩识别。
    ///
    /// 病根：截图工具（微信 Alt+A、系统 Win+Shift+S、Snipaste、PixPin…）会铺一层无标题的
    /// 分层全屏遮罩，长条每 800ms 重申置顶就会跑到遮罩上面——自己被拍进截图，遮罩还跟着闪。
    ///
    /// 这里只回答一个问题：长条身上现在压着遮罩吗？
    ///   · 按 Z 序自顶向下找第一个盖住长条自己的外来窗口，不看它占屏幕多大（截图区域大小无关）
    ///   · 有标题栏的不算遮罩（微信聊天窗、浏览器就是这样被排掉的）
    ///   · 命中已知截图进程/类名，或带 分层+工具窗 的遮罩形态才算
    /// 命中后由 MainForm 暂停置顶重申；遮罩消失后重申自动恢复。窗口本身不动。
    /// </summary>
    internal static class CaptureGuard
    {
        private const int GwlStyle = -16;
        private const int GwlExStyle = -20;
        private const long WsCaption = 0x00C00000L;
        private const long WsExTransparent = 0x00000020L;
        private const long WsExToolWindow = 0x00000080L;
        private const long WsExLayered = 0x00080000L;

        /// <summary>已知截图工具的进程名（小写、不含 .exe）。</summary>
        private static readonly HashSet<string> KnownProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "snipaste", "snippingtool", "screenclippinghost", "screensketch",
            "pixpin", "sharex", "fscapture", "fsviewer", "greenshot", "lightshot",
            "weixin", "wechat", "qq", "qqnt", "dingtalk", "feishu", "lark"
        };

        /// <summary>已知的遮罩窗口类名：进程名对不上时（比如系统截图挂在 explorer 上）兜底。</summary>
        private static readonly HashSet<string> KnownClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "ScreenClippingHost", "XamlExplorerHostIslandWindow",
            "SnippingToolOverlay", "SnipasteOverlay", "PixPinOverlay"
        };

        /// <summary>
        /// 自己的进程号：进程活一辈子不会变。
        /// 以前每 200ms 探一次都调 Process.GetCurrentProcess()，每次开一个 Process 句柄等 GC 收，
        /// 句柄数和 GC 压力白涨——这里缓存一份。
        /// </summary>
        private static readonly uint SelfPid = (uint)Process.GetCurrentProcess().Id;

        /// <summary>
        /// pid → 进程名。遮罩窗口一般会停在那儿好几秒，缓存 5 秒完全够，
        /// 省掉每秒几次 GetProcessById（对系统级进程还要多绕一圈权限判断）。
        /// </summary>
        private static readonly Dictionary<uint, (string Name, int At)> NameCache = new();
        private static readonly object NameGate = new();

        private static string ProcessNameOf(uint pid)
        {
            var now = Environment.TickCount;
            lock (NameGate)
            {
                if (NameCache.TryGetValue(pid, out var hit) && now - hit.At < 5000) return hit.Name;
            }

            var name = string.Empty;
            try
            {
                // 用 using 放掉：GetProcessById 每调一次都持一个进程句柄，攒着就是句柄泄漏
                using var proc = Process.GetProcessById((int)pid);
                name = proc.ProcessName;
            }
            catch { }

            lock (NameGate)
            {
                if (NameCache.Count > 256) NameCache.Clear();   // 挂一天也不会无限长
                NameCache[pid] = (name, now);
            }

            return name;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out WndRect rect);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int index);
        [DllImport("user32.dll", EntryPoint = "GetWindowLong")] private static extern IntPtr GetWindowLong32(IntPtr hWnd, int index);

        [StructLayout(LayoutKind.Sequential)]
        private struct WndRect { public int Left, Top, Right, Bottom; }

        private static long StyleOf(IntPtr hWnd, int index) =>
            (IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, index) : GetWindowLong32(hWnd, index)).ToInt64();

        /// <summary>
        /// 一个窗口压住某个探针够不够"四成"——长条只有十几像素高，蹭到一点边不算。
        /// 抽成纯函数，自检可以直接喂矩形验证。
        /// </summary>
        public static bool CoversProbe(Rectangle probe, Rectangle win)
        {
            if (probe.Width <= 0 || probe.Height <= 0) return false;
            if (!probe.IntersectsWith(win)) return false;
            var overlap = Rectangle.Intersect(probe, win);
            return (long)overlap.Width * overlap.Height >= (long)probe.Width * probe.Height * 0.4;
        }

        /// <summary>
        /// 一个窗口像不像截图遮罩。纯逻辑，自检直接喂参数：
        /// 有标题栏（正常窗口）、点击穿透层一律否；类名/进程名命中白名单是；否则只认 分层+工具窗 形态。
        /// </summary>
        public static bool LooksLikeOverlay(bool hasCaption, bool exTransparent, bool exLayered, bool exToolWindow,
                                            string? className, string? processName)
        {
            if (hasCaption) return false;
            if (exTransparent) return false;
            if (className is { Length: > 0 } && KnownClasses.Contains(className)) return true;
            if (processName is { Length: > 0 } && KnownProcesses.Contains(processName)) return true;
            return exLayered && exToolWindow;
        }

        /// <summary>
        /// 探针矩形（长条、面板这些"会被拍进去"的区域）任一被遮罩盖住四成以上，就算正在截图。
        /// </summary>
        public static bool IsOverlayCovering(IList<Rectangle> probes)
        {
            if (probes == null || probes.Count == 0) return false;

            var self = SelfPid;
            var hit = false;

            // EnumWindows 本身就是从 Z 序最上层往下走，第一个命中的就是压在上面的那个
            EnumWindows((hwnd, _) =>
            {
                if (hit) return false;
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                if (!GetWindowRect(hwnd, out var r)) return true;

                var win = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                if (win.Width <= 0 || win.Height <= 0) return true;

                var covered = false;
                foreach (var probe in probes)
                {
                    if (CoversProbe(probe, win)) { covered = true; break; }
                }
                if (!covered) return true;

                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == self) return true;                        // 自己的窗口不算遮罩

                var style = StyleOf(hwnd, GwlStyle);
                var ex = StyleOf(hwnd, GwlExStyle);

                var cls = new StringBuilder(256);
                GetClassName(hwnd, cls, cls.Capacity);

                var name = ProcessNameOf(pid);

                if (LooksLikeOverlay(
                        hasCaption: (style & WsCaption) != 0,
                        exTransparent: (ex & WsExTransparent) != 0,
                        exLayered: (ex & WsExLayered) != 0,
                        exToolWindow: (ex & WsExToolWindow) != 0,
                        className: cls.ToString(),
                        processName: name))
                {
                    hit = true;
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            return hit;
        }
    }
}
