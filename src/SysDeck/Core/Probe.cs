using System;
using System.Diagnostics;
using System.IO;

namespace SysDeck.Core
{
    /// <summary>
    /// 定时回调耗时探针：界面上的"每隔几秒卡一下"几乎都是某个 UI 线程定时器干了重活。
    /// 这里把每个周期性回调包一层，超过阈值就写一行 ui.log（带上标签和毫秒数），
    /// 一眼就能看出是哪一路、隔多久来一次、一次堵多久。
    /// 平时不写（标记文件 / 环境变量 / 自检模式才开），不增加任何运行期负担。
    /// </summary>
    internal static class Probe
    {
        private static readonly string Marker = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysDeck", "probe.on");

        /// <summary>阈值：低于这个毫秒数人眼基本看不出来，不记，免得日志被淹。</summary>
        internal static int Limit = 12;

        internal static bool On = Environment.GetEnvironmentVariable("SYSDeck_PROBE") == "1" || File.Exists(Marker);

        internal static void Run(string tag, Action action)
        {
            if (!On)
            {
                action();
                return;
            }

            var sw = Stopwatch.StartNew();
            try
            {
                action();
            }
            finally
            {
                var ms = sw.ElapsedMilliseconds;
                if (ms >= Limit) Diag.Write("[probe] " + tag + " " + ms + "ms");
            }
        }
    }
}
