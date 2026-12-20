using System.Diagnostics;
using System.Runtime.InteropServices;

// 系统级卡顿探针：1ms 采样，只报告"这一秒里我睡了多久才醒"。
// 用来看某个动作（启动/退出某个进程）期间，整台机器有没有被按住。
internal static class Program
{
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")] private static extern uint TimeBeginPeriod(uint ms);
    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")] private static extern uint TimeEndPeriod(uint ms);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    private static int Main(string[] args)
    {
        var seconds = args.Length > 0 && int.TryParse(args[0], out var s) ? s : 10;
        var tag = args.Length > 1 ? args[1] : "";

        TimeBeginPeriod(1);
        var sw = Stopwatch.StartNew();
        var freq = (double)Stopwatch.Frequency;

        // 第二个线程盯"合成器"：DwmFlush 每帧返回一次，它晚到就是我们看到的画面停顿
        // （鼠标卡住很多时候不是 CPU 卡，是显示这一侧卡）
        double dwmMax = 0;
        var dwmHits = 0;
        var dwmHist = new List<string>();
        var stop = false;
        var dwm = new Thread(() =>
        {
            var t0 = Stopwatch.StartNew();
            long l = t0.ElapsedTicks;
            var f = (double)Stopwatch.Frequency;
            while (!Volatile.Read(ref stop))
            {
                DwmFlush();
                var n = t0.ElapsedTicks;
                var g = (n - l) * 1000.0 / f;
                l = n;
                if (g > dwmMax) dwmMax = g;
                if (g >= 50)
                {
                    dwmHits++;
                    if (dwmHist.Count < 8) dwmHist.Add($"+{g:0}ms");
                }
            }
        })
        { IsBackground = true };
        dwm.Start();

        long last = 0;
        var count = 0;
        double max = 0;
        var over20 = 0;
        var over50 = 0;
        var over100 = 0;
        var hist = new List<string>();

        while (sw.ElapsedMilliseconds < seconds * 1000)
        {
            Thread.Sleep(1);
            var now = sw.ElapsedTicks;
            var gap = last == 0 ? 0 : (now - last) * 1000.0 / freq;
            last = now;
            count++;
            if (gap > max) max = gap;
            if (gap >= 20) { over20++; if (hist.Count < 12) hist.Add($"{sw.ElapsedMilliseconds}ms:+{gap:0}ms"); }
            if (gap >= 50) over50++;
            if (gap >= 100) over100++;
        }

        TimeEndPeriod(1);
        Volatile.Write(ref stop, true);
        Console.WriteLine($"{tag} 采样{count} 最大{max:0}ms ≥20ms:{over20} ≥50ms:{over50} ≥100ms:{over100}");
        if (hist.Count > 0) Console.WriteLine("  命中: " + string.Join(", ", hist));
        Console.WriteLine($"  合成器(DwmFlush) 最大{dwmMax:0}ms ≥50ms:{dwmHits}" +
                          (dwmHist.Count > 0 ? " 命中: " + string.Join(", ", dwmHist) : ""));
        return 0;
    }
}
