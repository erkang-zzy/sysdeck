using System;

namespace SysDeck.Core
{
    /// <summary>小长条上一个格子的取数来源。加新指标时，这里加一项、值那段 switch 加一支。</summary>
    public enum MetricKind
    {
        Cpu,
        Gpu,
        Ram,
        Vram,
        Network,
        Disk,
        Fps,
        Latency
    }

    /// <summary>
    /// 一个可显示指标的全部描述：叫什么、最宽长什么样、开没开、开关落在设置哪一项。
    /// 设置页的格子、长条的顺序、写盘的字段全从这张表来，不用再在三个文件里各改一遍。
    /// </summary>
    public sealed class MetricDef
    {
        public MetricKind Kind;
        public string Key = "";
        public string Label = "";

        /// <summary>最宽的样子，用来算固定宽度：数值怎么跳，长条都不会忽宽忽窄。</summary>
        public string Sample = "888";

        /// <summary>设置字段的读写。老配置里本来就有这些字段，迁移不用做。</summary>
        public Func<AppSettings, bool> Get = _ => true;
        public Action<AppSettings, bool> Set = (_, _) => { };
    }

    /// <summary>
    /// 指标注册表。数组顺序 = 小长条从左到右的顺序 = 设置页「常驻显示」的格子顺序。
    /// </summary>
    public static class Metrics
    {
        public static readonly MetricDef[] All =
        {
            new MetricDef
            {
                Kind = MetricKind.Cpu, Key = "cpu", Label = "CPU", Sample = "CPU 888%",
                Get = s => s.ShowCpu, Set = (s, v) => s.ShowCpu = v
            },
            new MetricDef
            {
                Kind = MetricKind.Gpu, Key = "gpu", Label = "GPU", Sample = "GPU 888%",
                Get = s => s.ShowGpu, Set = (s, v) => s.ShowGpu = v
            },
            new MetricDef
            {
                Kind = MetricKind.Ram, Key = "ram", Label = "内存", Sample = "内存 888%",
                Get = s => s.ShowRam, Set = (s, v) => s.ShowRam = v
            },
            new MetricDef
            {
                Kind = MetricKind.Vram, Key = "vram", Label = "显存", Sample = "显存 88.8/88G",
                Get = s => s.ShowVram, Set = (s, v) => s.ShowVram = v
            },
            new MetricDef
            {
                Kind = MetricKind.Network, Key = "net", Label = "网速",
                Sample = "↓888.8 MB/s ↑888.8 MB/s",
                Get = s => s.ShowNetwork, Set = (s, v) => s.ShowNetwork = v
            },
            new MetricDef
            {
                Kind = MetricKind.Disk, Key = "disk", Label = "磁盘", Sample = "C: 888%",
                Get = s => s.ShowDisk, Set = (s, v) => s.ShowDisk = v
            },
            new MetricDef
            {
                Kind = MetricKind.Fps, Key = "fps", Label = "FPS", Sample = "FPS 8888",
                Get = s => s.ShowFps, Set = (s, v) => s.ShowFps = v
            },
            new MetricDef
            {
                Kind = MetricKind.Latency, Key = "latency", Label = "延迟", Sample = "延迟 888ms",
                Get = s => s.ShowLatency, Set = (s, v) => s.ShowLatency = v
            }
        };

        /// <summary>按设置页给的那个短键找指标；找不到返回 null（老配置里的未知键不该炸）。</summary>
        public static MetricDef? ByKey(string key)
        {
            foreach (var def in All)
                if (string.Equals(def.Key, key, StringComparison.Ordinal)) return def;

            return null;
        }

        /// <summary>
        /// 跟在 CPU / GPU 后面那一行小字：温度、频率、功耗、电压，各自一个开关。
        /// 数组顺序 = 设置页细项那一行的顺序 = 长条上小字的先后。
        /// </summary>
        public static readonly SubMetricDef[] Subs =
        {
            new SubMetricDef
            {
                Chip = MetricKind.Cpu, Key = "cpu.temp", Label = "温度", Unit = "°", Sample = "88°",
                Get = s => s.ShowCpuTemp, Set = (s, v) => s.ShowCpuTemp = v,
                Available = () => true
            },
            new SubMetricDef
            {
                Chip = MetricKind.Cpu, Key = "cpu.freq", Label = "频率", Unit = "G", Sample = "8.8G",
                Get = s => s.ShowCpuFreq, Set = (s, v) => s.ShowCpuFreq = v,
                Available = () => true
            },
            new SubMetricDef
            {
                Chip = MetricKind.Cpu, Key = "cpu.power", Label = "功耗", Unit = "W", Sample = "888W",
                Get = s => s.ShowCpuPower, Set = (s, v) => s.ShowCpuPower = v,
                // 走系统自带的 Energy Meter（RAPL 包域的用户态投影），不需要驱动、不需要管理员。
                // 机器没暴露这组计数器时才灰显，绝不报估算值。
                Available = () => CpuRapl.Available
            },
            new SubMetricDef
            {
                Chip = MetricKind.Gpu, Key = "gpu.temp", Label = "温度", Unit = "°", Sample = "88°",
                Get = s => s.ShowGpuTemp, Set = (s, v) => s.ShowGpuTemp = v,
                Available = () => true
            },
            new SubMetricDef
            {
                Chip = MetricKind.Gpu, Key = "gpu.freq", Label = "频率", Unit = "G", Sample = "8.8G",
                Get = s => s.ShowGpuFreq, Set = (s, v) => s.ShowGpuFreq = v,
                // N 卡走 NVML（快、跟手），其余卡走 LibreHardwareMonitor 自己的后端
                Available = () => GpuNvml.Available || HardwareMonitor.GpuDetected
            },
            new SubMetricDef
            {
                Chip = MetricKind.Gpu, Key = "gpu.power", Label = "功耗", Unit = "W", Sample = "888W",
                Get = s => s.ShowGpuPower, Set = (s, v) => s.ShowGpuPower = v,
                Available = () => GpuNvml.Available || HardwareMonitor.GpuDetected
            },
            new SubMetricDef
            {
                // 1% Low：最慢的帧累计占满 1% 时长，折算成多少帧（小飞机同口径）。
                // 长条上写 L142（L = Low，跟小飞机里的 "1% Low" 同一个词），下拉里写全称。
                // 别写中文"低"——主流工具都叫 1% Low，用户对不上号。
                Chip = MetricKind.Fps, Key = "fps.low", Label = "1% Low", Unit = "", Sample = "L8888",
                Get = s => s.ShowFpsLow, Set = (s, v) => s.ShowFpsLow = v,
                Available = () => true
            }
        };

        /// <summary>某个芯片（CPU / GPU）的细项。</summary>
        public static SubMetricDef[] SubsOf(MetricKind chip)
        {
            var list = new System.Collections.Generic.List<SubMetricDef>(4);
            foreach (var s in Subs)
                if (s.Chip == chip) list.Add(s);

            return list.ToArray();
        }

        public static SubMetricDef? SubByKey(string key)
        {
            foreach (var s in Subs)
                if (string.Equals(s.Key, key, StringComparison.Ordinal)) return s;

            return null;
        }
    }

    /// <summary>细项：跟着 CPU / GPU 走的那几项小字。</summary>
    public sealed class SubMetricDef
    {
        public MetricKind Chip;
        public string Key = "";
        public string Label = "";
        public string Unit = "";

        /// <summary>最宽的样子，用来算长条宽度。</summary>
        public string Sample = "888";

        public Func<AppSettings, bool> Get = _ => false;
        public Action<AppSettings, bool> Set = (_, _) => { };

        /// <summary>这台机器上拿不拿得到这个数（电压要读 MSR，暂时统一当拿不到）。</summary>
        public Func<bool> Available = () => true;
    }
}
