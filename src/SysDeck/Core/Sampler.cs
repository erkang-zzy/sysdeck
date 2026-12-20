using System;
using System.Threading;

namespace SysDeck.Core
{
    /// <summary>一帧采样快照，UI 只读这份数据，不直接碰驱动。</summary>
    public sealed class Metrics
    {
        public double CpuPercent = -1;
        public double CpuTemp;
        public double GpuLoad;
        public double GpuTemp;
        public double GpuPower;

        public double RamPercent;
        public double RamUsedGb;
        public double RamTotalGb;

        public double NetUp;
        public double NetDown;

        /// <summary>风扇转速，0 = 读不到。</summary>
        public double FanRpm;

        public bool SensorsReady;
    }

    /// <summary>
    /// 后台采样线程：快速读数（CPU/内存/网速）每 0.9 秒一次，LHM 传感器按 1.1 秒节流。
    /// 驱动调用放在后台，任务栏条的重绘永远不被它拖住。
    /// </summary>
    public sealed class Sampler : IDisposable
    {
        private readonly object _lock = new object();
        private readonly Metrics _metrics = new Metrics();
        private readonly NetworkMonitor _net = new NetworkMonitor();
        private HardwareMonitor? _hardware;
        private Thread? _thread;
        private volatile bool _running;

        public Sampler(bool fanSensors = false)
        {
            FastStats.Prime();

            // LHM 开驱动可能失败（非管理员/驱动被拦），失败就只跑快速读数。
            try { _hardware = new HardwareMonitor(fanSensors); }
            catch { _hardware = null; }

            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "SysDeck.Sampler" };
            _thread.Start();
        }

        public Metrics Snapshot()
        {
            lock (_lock)
            {
                return new Metrics
                {
                    CpuPercent = _metrics.CpuPercent,
                    CpuTemp = _metrics.CpuTemp,
                    GpuLoad = _metrics.GpuLoad,
                    GpuTemp = _metrics.GpuTemp,
                    GpuPower = _metrics.GpuPower,
                    RamPercent = _metrics.RamPercent,
                    RamUsedGb = _metrics.RamUsedGb,
                    RamTotalGb = _metrics.RamTotalGb,
                    NetUp = _metrics.NetUp,
                    NetDown = _metrics.NetDown,
                    FanRpm = _metrics.FanRpm,
                    SensorsReady = _metrics.SensorsReady
                };
            }
        }

        private void Loop()
        {
            while (_running)
            {
                try
                {
                    var cpu = FastStats.CpuPercent();
                    var ram = FastStats.Ram();
                    _net.Refresh();

                    if (_hardware != null) _hardware.RefreshIfDue(1100);

                    lock (_lock)
                    {
                        _metrics.CpuPercent = cpu;
                        _metrics.CpuTemp = _hardware?.CpuTemp ?? 0;
                        _metrics.GpuLoad = _hardware?.GpuLoad ?? 0;
                        _metrics.GpuTemp = _hardware?.GpuTemp ?? 0;
                        _metrics.GpuPower = _hardware?.GpuPowerW ?? 0;
                        _metrics.RamPercent = ram.Percent;
                        _metrics.RamUsedGb = ram.UsedGb;
                        _metrics.RamTotalGb = ram.TotalGb;
                        _metrics.NetUp = _net.UpBytesPerSec;
                        _metrics.NetDown = _net.DownBytesPerSec;
                        _metrics.FanRpm = _hardware?.FanRpm ?? 0;
                        _metrics.SensorsReady = _hardware != null && _hardware.IsReady;
                    }
                }
                catch
                {
                    // 单次采样失败不影响下一轮
                }

                Thread.Sleep(900);
            }
        }

        public void Dispose()
        {
            _running = false;
            try { _thread?.Join(1500); } catch { }
            try { _hardware?.Dispose(); } catch { }
        }
    }
}
