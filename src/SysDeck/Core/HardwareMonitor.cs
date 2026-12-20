using System;
using System.Collections.Generic;
using System.Linq;
using LibreHardwareMonitor.Hardware;

namespace SysDeck.Core
{
    /// <summary>LibreHardwareMonitor 的薄封装，只暴露界面需要的读数。</summary>
    public sealed class HardwareMonitor : IDisposable
    {
        private readonly Computer _computer;
        private IHardware? _cpu;
        private IHardware? _gpu;
        private IHardware? _ram;
        private IHardware? _vram;

        // GPU 读数走驱动里的 NVML。笔记本双显卡空闲会进 RTD3 休眠、驱动也可能重载，
        // 旧的设备句柄一旦失效，再调 NVML 就返回 0xC0000005 访问违例。
        // 这种异常在 .NET 4.x 属于“损坏状态异常”，catch (Exception) 抓不到，进程会被直接带走，
        // 所以 GPU 单独包一层：出错就退避重试，其余读数照常跑。
        private DateTime _gpuCooldownUntil = DateTime.MinValue;
        private int _gpuFailures;

        private const int GpuCooldownMinSec = 30;    // 第一次出错歇 30 秒
        private const int GpuCooldownMaxSec = 300;   // 一路翻倍，最多歇 5 分钟

        /// <summary>GPU 读数是否处于保护期（界面显示 --）。</summary>
        public bool GpuStale { get; private set; }

        public string CpuName { get; private set; } = string.Empty;
        public string GpuName { get; private set; } = string.Empty;
        public bool IsReady { get; private set; }

        public float CpuLoad { get; private set; }
        public float CpuTemp { get; private set; }
        public float CpuClockMhz { get; private set; }
        public float CpuPowerW { get; private set; }
        public int[] ThreadLoads { get; private set; } = Array.Empty<int>();

        public float GpuLoad { get; private set; }
        public float GpuTemp { get; private set; }
        public float GpuHotspot { get; private set; }
        public float GpuPowerW { get; private set; }
        public float GpuClockMhz { get; private set; }
        public float VramUsedMb { get; private set; }
        public float VramTotalMb { get; private set; }

        public float RamUsedGb { get; private set; }
        public float RamTotalGb { get; private set; }
        public float RamLoadPct { get; private set; }

        /// <summary>风扇转速（RPM）。0 表示这台机器读不到（联想无 SuperIO 就是这样）。</summary>
        public float FanRpm { get; private set; }
        public string FanName { get; private set; } = string.Empty;

        public HardwareMonitor(bool fanSensors = false)
        {
            // 主板 + 控制器（EC/SuperIO）只为读风扇转速，实测占 8 MB 左右；
            // 笔记本基本读不到风扇，所以默认不开，需要看的机器在 settings.ini 里开 fan_sensors=1。
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                // 内存用量我们自己用 PDH/FastStats 读，LHM 的 Memory 硬件整棵子树纯属白占（WMI + 传感器对象）
                IsMemoryEnabled = false,
                IsMotherboardEnabled = fanSensors,
                IsStorageEnabled = false,
                IsControllerEnabled = fanSensors
            };

            // 开驱动、枚举硬件这一趟也会碰 NVML（NVIDIA 设备就是这样被认出来的），
            // 所以整段也要护住，不能让启动期的一次访问违例把程序带走。
            try
            {
                _computer.Open();
                CacheHardware();
            }
            catch (AccessViolationException)
            {
                // 驱动侧访问违例，退化运行：界面先只显示不依赖驱动的快速读数
            }
            catch (Exception)
            {
                // 同上，LHM 自己抛的异常也不该阻断启动
            }

            try { Refresh(); }
            catch (AccessViolationException) { }
            catch (Exception) { }

            IsReady = _cpu != null;
            _ = _vram; // 预留：后续版本用于显示虚拟内存
        }

        private int _lastRefreshAt;
        private DateTime _cpuCooldownUntil = DateTime.MinValue;
        private int _cpuFailures;

        /// <summary>缓存 CPU/GPU/内存硬件句柄（开、关、重开驱动后都要重跑一遍）。</summary>
        private void CacheHardware()
        {
            _cpu = null;
            _gpu = null;
            _ram = null;
            _vram = null;

            foreach (var hw in _computer.Hardware)
            {
                switch (hw.HardwareType)
                {
                    case HardwareType.Cpu:
                        _cpu ??= hw;
                        if (_cpu == hw) CpuName = hw.Name;
                        break;
                    case HardwareType.GpuNvidia:
                    case HardwareType.GpuAmd:
                    case HardwareType.GpuIntel:
                        if (_gpu == null)
                        {
                            _gpu = hw;
                            GpuName = hw.Name;
                        }
                        break;
                    case HardwareType.Memory:
                        if (hw.Name.IndexOf("Total", StringComparison.OrdinalIgnoreCase) >= 0) _ram = hw;
                        else if (hw.Name.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0) _vram = hw;
                        break;
                }
            }
        }

        /// <summary>CPU/内存读数是否处于保护期（驱动侧出错后短暂停手）。</summary>
        public bool CpuStale { get; private set; }

        /// <summary>按最小间隔节流刷新：多个窗口各自定时器时，不会一轮里把驱动读两遍。</summary>
        public bool RefreshIfDue(int minIntervalMs = 900)
        {
            if (unchecked(Environment.TickCount - _lastRefreshAt) < minIntervalMs) return false;
            Refresh();
            return true;
        }

        public void Refresh()
        {
            _lastRefreshAt = Environment.TickCount;

            // CPU/内存这一段走内核驱动，同样可能抛访问违例（catch (Exception) 抓不到），
            // 出错就退避，GPU 读数照常跑。
            if (DateTime.UtcNow >= _cpuCooldownUntil)
            {
                try
                {
                    foreach (var hw in _computer.Hardware)
                    {
                        if (IsGpu(hw.HardwareType)) continue;
                        hw.Update();
                        foreach (var sub in hw.SubHardware) sub.Update();
                    }

                    ReadCpuAndRam();
                    ReadFans();
                    _cpuFailures = 0;
                    CpuStale = false;
                }
                catch (AccessViolationException)
                {
                    EnterCpuCooldown();
                }
                catch (Exception)
                {
                    EnterCpuCooldown();
                }
            }
            else
            {
                CpuStale = true;
            }

            foreach (var hw in _computer.Hardware)
                if (IsGpu(hw.HardwareType)) UpdateGpu(hw);

            ReadGpu();
        }

        private void ReadCpuAndRam()
        {
            CpuLoad = Read(_cpu, SensorType.Load, "CPU Total");
            CpuTemp = FirstNonZero(
                Read(_cpu, SensorType.Temperature, "CPU Package"),
                Read(_cpu, SensorType.Temperature, "Core Max"),
                Read(_cpu, SensorType.Temperature, "Core Average"));
            CpuClockMhz = Read(_cpu, SensorType.Clock, "CPU Core #1");
            CpuPowerW = Read(_cpu, SensorType.Power, "CPU Package");

            ThreadLoads = _cpu == null
                ? Array.Empty<int>()
                : _cpu.Sensors
                    .Where(s => s.SensorType == SensorType.Load &&
                                s.Name.IndexOf("Thread", StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(s => s.Index)
                    .Select(s => (int)Math.Round(s.Value ?? 0f))
                    .ToArray();

            RamUsedGb = Read(_ram, SensorType.Data, "Memory Used");
            RamTotalGb = RamUsedGb + Read(_ram, SensorType.Data, "Memory Available");
            RamLoadPct = Read(_ram, SensorType.Load, "Memory");
        }

        /// <summary>
        /// 风扇转速：主板 SuperIO / 控制器下的 Fan 传感器，取第一个有值的。
        /// 笔记本（联想 LNVNB161216）没有可读的 EC，这里自然是 0，界面显示 --。
        /// </summary>
        private void ReadFans()
        {
            var best = 0f;
            var name = string.Empty;

            void Scan(IHardware hw)
            {
                foreach (var sensor in hw.Sensors)
                {
                    if (sensor.SensorType != SensorType.Fan) continue;
                    var value = sensor.Value ?? 0f;
                    if (value > best)
                    {
                        best = value;
                        name = sensor.Name;
                    }
                }
            }

            try
            {
                foreach (var hw in _computer.Hardware)
                {
                    Scan(hw);
                    foreach (var sub in hw.SubHardware) Scan(sub);
                }
            }
            catch (AccessViolationException) { }
            catch (Exception) { }

            FanRpm = best;
            FanName = name;
        }

        private void ReadGpu()
        {
            GpuLoad = Read(_gpu, SensorType.Load, "GPU Core");
            GpuTemp = Read(_gpu, SensorType.Temperature, "GPU Core");
            GpuHotspot = Read(_gpu, SensorType.Temperature, "GPU Hot Spot");
            GpuPowerW = Read(_gpu, SensorType.Power, "GPU Package");
            GpuClockMhz = Read(_gpu, SensorType.Clock, "GPU Core");
            VramUsedMb = Read(_gpu, SensorType.SmallData, "GPU Memory Used");
            VramTotalMb = Read(_gpu, SensorType.SmallData, "GPU Memory Total");
        }

        private void EnterCpuCooldown()
        {
            if (_cpuFailures < 8) _cpuFailures++;

            var seconds = GpuCooldownMinSec * (1 << Math.Min(_cpuFailures - 1, 4));
            if (seconds > GpuCooldownMaxSec) seconds = GpuCooldownMaxSec;

            _cpuCooldownUntil = DateTime.UtcNow.AddSeconds(seconds);
            CpuStale = true;
        }

        private static bool IsGpu(HardwareType type) =>
            type == HardwareType.GpuNvidia || type == HardwareType.GpuAmd || type == HardwareType.GpuIntel;

        /// <summary>GPU 刷新：冷却期内直接跳过，出错按 30→60→120→240→300 秒退避。</summary>
        private void UpdateGpu(IHardware gpu)
        {
            if (DateTime.UtcNow < _gpuCooldownUntil)
            {
                GpuStale = true;
                return;
            }

            try
            {
                gpu.Update();
                foreach (var sub in gpu.SubHardware) sub.Update();
                _gpuFailures = 0;
                GpuStale = false;
            }
            catch (AccessViolationException)
            {
                EnterGpuCooldown();
            }
            catch (Exception)
            {
                EnterGpuCooldown();
            }
        }

        private void EnterGpuCooldown()
        {
            if (_gpuFailures < 8) _gpuFailures++;

            var seconds = GpuCooldownMinSec * (1 << Math.Min(_gpuFailures - 1, 4)); // 30/60/120/240/480
            if (seconds > GpuCooldownMaxSec) seconds = GpuCooldownMaxSec;

            _gpuCooldownUntil = DateTime.UtcNow.AddSeconds(seconds);
            GpuStale = true;
        }

        private static float Read(IHardware? hardware, SensorType type, string name)
        {
            if (hardware == null) return 0f;
            foreach (var sensor in hardware.Sensors)
            {
                if (sensor.SensorType == type && sensor.Name == name && sensor.Value.HasValue)
                    return sensor.Value.Value;
            }
            return 0f;
        }

        private static float FirstNonZero(params float[] values)
        {
            foreach (var v in values)
                if (v > 0f) return v;
            return 0f;
        }

        public void Dispose()
        {
            try { _computer.Close(); }
            catch (AccessViolationException) { /* 驱动在退出瞬间被卸载，忽略 */ }
            catch { /* 关闭失败不影响退出 */ }
        }
    }
}

