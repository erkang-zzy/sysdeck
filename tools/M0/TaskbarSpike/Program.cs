using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace TaskbarSpike;

internal static class Program
{
    private const int GWL_EXSTYLE = -20;
    private const int GWL_STYLE = -16;

    private const long WS_CHILD = 0x40000000;
    private const long WS_POPUP = unchecked((long)0x80000000);
    private const long WS_EX_TOPMOST = 0x00000008;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_LAYERED = 0x00080000;
    private const long WS_EX_TRANSPARENT = 0x00000020;
    private const long WS_EX_NOACTIVATE = 0x08000000;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? cls, string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr h, out RECT r);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr child, IntPtr parent);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr val);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT p);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr h);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr h, StringBuilder sb, int n);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT p);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetProcessWindowStation();

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(uint threadId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder sb, int len, out int needed);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc cb, IntPtr l);

    private delegate bool EnumProc(IntPtr h, IntPtr l);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    private static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string ObjectName(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetUserObjectInformation(h, 2, sb, sb.Capacity * 2, out _);
        return sb.ToString();
    }

    private static string WindowStationAndDesktop()
        => $"{ObjectName(GetProcessWindowStation())}\\{ObjectName(GetThreadDesktop(GetCurrentThreadId()))}";

    private static int DwmIsCloaked(IntPtr h)
    {
        try
        {
            return DwmGetWindowAttribute(h, 14, out var v, sizeof(int)) == 0 ? v : -1;
        }
        catch
        {
            return -2;
        }
    }

    private static List<string> WindowsAt(POINT p)
    {
        var list = new List<string>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            if (!GetWindowRect(h, out var r)) return true;
            if (p.X < r.Left || p.X >= r.Right || p.Y < r.Top || p.Y >= r.Bottom) return true;
            var ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            list.Add($"0x{h.ToInt64():X} {ClassOf(h)} rect={r.Left},{r.Top},{r.Right},{r.Bottom} ex=0x{ex:X} topmost={(ex & WS_EX_TOPMOST) != 0}");
            return true;
        }, IntPtr.Zero);
        return list;
    }

    [STAThread]
    private static void Main(string[] args)
    {
        try
        {
            Run(args);
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "taskbarspike-error.log"), ex.ToString());
        }
    }

    private static void Run(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var mode = "a";
        var seconds = 12;
        var outDir = Path.Combine(AppContext.BaseDirectory, "out");
        var plain = false;
        var full = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--mode" && i + 1 < args.Length) mode = args[++i].ToLowerInvariant();
            else if (args[i] == "--seconds" && i + 1 < args.Length) seconds = int.Parse(args[++i]);
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--plain") plain = true;
            else if (args[i] == "--full") full = true;
        }
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "run.log"), $"start {DateTime.Now:O} mode={mode} seconds={seconds}\n");

        var bar = FindWindow("Shell_TrayWnd", null);
        if (bar == IntPtr.Zero) { Console.Error.WriteLine("no taskbar"); return; }

        GetWindowRect(bar, out var barRect);
        var tray = FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
        var trayLeft = barRect.Right;
        if (tray != IntPtr.Zero && GetWindowRect(tray, out var trayRect)) trayLeft = trayRect.Left;

        const int width = 420;
        var height = Math.Max(24, barRect.Bottom - barRect.Top - 4);
        var x = Math.Max(barRect.Left + 4, trayLeft - width - 8);
        var y = barRect.Top + 2;

        var windowRect = plain ? new Rectangle(200, 200, 420, 100) : new Rectangle(x, y, width, height);

        using var form = new SpikeForm(mode, seconds,
            new Rectangle(barRect.Left, barRect.Top, barRect.Right - barRect.Left, barRect.Bottom - barRect.Top));
        form.StartPosition = FormStartPosition.Manual;
        form.Bounds = windowRect;
        form.ShowInTaskbar = false;
        form.FormBorderStyle = FormBorderStyle.None;
        form.BackColor = plain ? Color.Red : Color.FromArgb(30, 32, 38);

        var ex = (long)GetWindowLongPtr(form.Handle, GWL_EXSTYLE);
        ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        if (plain)
        {
            ex |= WS_EX_TOPMOST;
        }
        else if (mode == "a")
        {
            // 交给 WinForms 处理 WS_EX_LAYERED + SetLayeredWindowAttributes，
            // 自己只补 TOPMOST / TRANSPARENT，避免手动置 LAYERED 后窗口不渲染。
            form.Opacity = 0.92;
            ex |= WS_EX_TOPMOST | WS_EX_TRANSPARENT;
        }
        SetWindowLongPtr(form.Handle, GWL_EXSTYLE, (IntPtr)ex);

        form.Show();
        if (plain || mode == "a") form.TopMost = true;

        if (plain)
        {
            SetWindowPos(form.Handle, HWND_TOPMOST, windowRect.X, windowRect.Y, windowRect.Width, windowRect.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        else if (mode == "b")
        {
            var style = (long)GetWindowLongPtr(form.Handle, GWL_STYLE);
            style = (style & ~WS_POPUP) | WS_CHILD;
            SetWindowLongPtr(form.Handle, GWL_STYLE, (IntPtr)style);
            SetParent(form.Handle, bar);
            SetWindowPos(form.Handle, IntPtr.Zero, x - barRect.Left, y - barRect.Top, width, height, SWP_SHOWWINDOW);
        }
        else
        {
            SetWindowPos(form.Handle, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        // 每秒重申一次置顶，模拟产品里的 800ms 重申
        var timer = new System.Windows.Forms.Timer { Interval = 500 };
        timer.Tick += (_, _) =>
        {
            if (mode != "a") return;
            SetWindowPos(form.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        };
        timer.Start();

        var shotAt = Math.Max(3, seconds - 3);
        var shotTimer = new System.Windows.Forms.Timer { Interval = shotAt * 1000 };
        shotTimer.Tick += (_, _) =>
        {
            shotTimer.Stop();
            var name = plain ? "plain" : $"mode{mode}";
            var png = Path.Combine(outDir, $"{name}.png");
            var cap = full
                ? SystemInformation.VirtualScreen
                : new Rectangle(barRect.Left, barRect.Top, barRect.Right - barRect.Left, barRect.Bottom - barRect.Top);
            using (var bmp = new Bitmap(cap.Width, cap.Height))
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(cap.Left, cap.Top, 0, 0, bmp.Size);
                bmp.Save(png, ImageFormat.Png);
            }

            GetWindowRect(form.Handle, out var actual);
            var center = new POINT { X = windowRect.X + windowRect.Width / 2, Y = windowRect.Y + windowRect.Height / 2 };
            var hit = WindowFromPoint(center);
            var log = new StringBuilder();
            log.AppendLine($"mode={mode} plain={plain} full={full}");
            log.AppendLine($"taskbar={barRect.Left},{barRect.Top},{barRect.Right},{barRect.Bottom} trayLeft={trayLeft}");
            log.AppendLine($"bounds={windowRect.X},{windowRect.Y},{windowRect.Width},{windowRect.Height}");
            log.AppendLine($"actual={actual.Left},{actual.Top},{actual.Right},{actual.Bottom}");
            log.AppendLine($"formHwnd=0x{form.Handle.ToInt64():X} visible={IsWindowVisible(form.Handle)}");
            log.AppendLine($"exstyle=0x{GetWindowLongPtr(form.Handle, GWL_EXSTYLE).ToInt64():X} topmost={((GetWindowLongPtr(form.Handle, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0)}");
            log.AppendLine($"cloaked={DwmIsCloaked(form.Handle)}");
            log.AppendLine($"winsta={WindowStationAndDesktop()}");
            log.AppendLine($"windowFromPoint=0x{hit.ToInt64():X} class={ClassOf(hit)} isSelf={(hit == form.Handle)}");
            log.AppendLine("--- z-order at probe point ---");
            foreach (var w in WindowsAt(center)) log.AppendLine(w);
            log.AppendLine($"screenshot={png}");
            File.WriteAllText(Path.Combine(outDir, $"{name}.log"), log.ToString());
        };
        shotTimer.Start();

        var exitTimer = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
        exitTimer.Tick += (_, _) => { exitTimer.Stop(); form.Close(); };
        exitTimer.Start();

        Application.Run(form);
    }

    private sealed class SpikeForm : Form
    {
        private readonly string _mode;
        private readonly int _seconds;
        private readonly Rectangle _taskbar;
        private readonly System.Windows.Forms.Timer _clock;
        private readonly DateTime _start = DateTime.Now;
        private readonly Label _label;

        protected override bool ShowWithoutActivation => true;

        public SpikeForm(string mode, int seconds, Rectangle taskbar)
        {
            _mode = mode;
            _seconds = seconds;
            _taskbar = taskbar;

            _label = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular),
            };
            Controls.Add(_label);

            _clock = new System.Windows.Forms.Timer { Interval = 500 };
            _clock.Tick += (_, _) => UpdateText();
            _clock.Start();
            UpdateText();
        }

        private void UpdateText()
        {
            var elapsed = (int)(DateTime.Now - _start).TotalSeconds;
            var left = Math.Max(0, _seconds - elapsed);
            _label.Text = $"SysDeck M0 · {_mode.ToUpperInvariant()} · {left}s   " +
                          $"CPU 23% 62°  GPU 41% 68°  RAM 58%  ↑1.2M ↓4.5M";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _clock.Dispose();
            base.Dispose(disposing);
        }
    }
}
