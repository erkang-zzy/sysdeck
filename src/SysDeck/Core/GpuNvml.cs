using System;
using System.Runtime.InteropServices;

namespace SysDeck.Core
{
    /// <summary>
    /// GPU 频率与功耗：直接问 NVML（NVIDIA 驱动自带的 nvml.dll），也就是 nvidia-smi 用的那套接口。
    /// 精度和"小飞机"同源——都是驱动报的实时值，不是估算。没有 NVML（A 卡 / 老驱动）就返回空，显示 "--"。
    /// </summary>
    public static class GpuNvml
    {
        private const string Dll = "nvml.dll";

        [DllImport(Dll)] private static extern int nvmlInit_v2();
        [DllImport(Dll)] private static extern int nvmlShutdown();
        [DllImport(Dll)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport(Dll)] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint clock);
        [DllImport(Dll)] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport(Dll)] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);

        private const int ClockGraphics = 0;
        private const int TempGpu = 0;

        private static bool _tried;
        private static bool _ready;
        private static IntPtr _device;

        private static bool Ready
        {
            get
            {
                if (_tried) return _ready;
                _tried = true;

                try
                {
                    if (nvmlInit_v2() != 0) return false;
                    if (nvmlDeviceGetHandleByIndex_v2(0, out var dev) != 0) return false;
                    _device = dev;
                    _ready = true;
                }
                catch (DllNotFoundException)
                {
                    _ready = false;
                }
                catch (EntryPointNotFoundException)
                {
                    _ready = false;
                }
                catch
                {
                    _ready = false;
                }

                return _ready;
            }
        }

        /// <summary>能不能拿到 GPU 的细项（频率/功耗/温度）。</summary>
        public static bool Available => Ready;

        /// <summary>核心频率（MHz），读不到返回 0。</summary>
        public static int ClockMhz()
        {
            if (!Ready) return 0;
            try { return nvmlDeviceGetClockInfo(_device, ClockGraphics, out var mhz) == 0 ? (int)mhz : 0; }
            catch { return 0; }
        }

        /// <summary>整卡功耗（W），读不到返回 0。</summary>
        public static int PowerWatt()
        {
            if (!Ready) return 0;
            try { return nvmlDeviceGetPowerUsage(_device, out var mw) == 0 ? (int)Math.Round(mw / 1000.0) : 0; }
            catch { return 0; }
        }

        /// <summary>核心温度（°C）。温度仍以 HardwareMonitor 的 PDH 那条为主，这里当备份。</summary>
        public static int TempC()
        {
            if (!Ready) return 0;
            try { return nvmlDeviceGetTemperature(_device, TempGpu, out var c) == 0 ? (int)c : 0; }
            catch { return 0; }
        }

        internal static void Shutdown()
        {
            if (!_ready) return;
            try { nvmlShutdown(); } catch { }
            _ready = false;
        }
    }
}
