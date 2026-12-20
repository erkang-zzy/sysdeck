using System;
using System.Runtime.InteropServices;

namespace SysDeck.Core
{
    /// <summary>
    /// 不依赖传感器驱动的快速读数：CPU 占用用 GetSystemTimes 差值，内存用 GlobalMemoryStatusEx。
    /// 传感器（LibreHardwareMonitor）开机后要 4~5 秒才能就绪，先用这套把数字填上，温度等就绪后再补。
    ///
    /// CPU 必须按整整一秒的窗口算：窗口太短时，一两个核的瞬时抖动就能让百分比跳几十个点，
    /// 看起来就是"乱显示"。所以窗口不足一秒一律返回 -1（界面显示读取中），
    /// 出数后再做一次低通平滑，保证数字稳、和任务管理器对得上。
    /// </summary>
    internal static class FastStats
    {
        /// <summary>算一次 CPU 占用所需的最短窗口，太短的窗口数值不可信。</summary>
        private const double MinWindowMs = 1000d;

        /// <summary>新值权重：越小越平滑，太大会显得迟钝。</summary>
        private const double NewWeight = 0.6d;

        [StructLayout(LayoutKind.Sequential)]
        private struct FileTime
        {
            public uint Low;
            public uint High;
            public ulong Value => ((ulong)High << 32) | Low;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

        private static ulong _baseIdle;
        private static ulong _baseKernel;
        private static ulong _baseUser;
        private static DateTime _baseAt = DateTime.MinValue;
        private static double _cpu = -1;
        private static int _ramPercent;
        private static DateTime _ramAt = DateTime.MinValue;

        /// <summary>进程刚起来时先取一次基线，窗口一画就能在 1 秒后出准确数。</summary>
        public static void Prime() => ResetBaseline();

        /// <summary>CPU 占用百分比；-1 表示当前窗口还不够长、不给出数值（界面别显示）。</summary>
        public static double CpuPercent()
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) return _cpu;

            if (_baseAt == DateTime.MinValue)
            {
                ResetBaseline(idle.Value, kernel.Value, user.Value);
                return _cpu;
            }

            var now = DateTime.Now;
            if ((now - _baseAt).TotalMilliseconds < MinWindowMs) return _cpu;

            var total = (kernel.Value - _baseKernel) + (user.Value - _baseUser);
            var idleDelta = idle.Value - _baseIdle;
            if (total > 0)
            {
                var raw = Num.Clamp((1d - idleDelta / (double)total) * 100d, 0d, 100d);
                _cpu = _cpu < 0 ? raw : _cpu * (1d - NewWeight) + raw * NewWeight;
            }

            ResetBaseline(idle.Value, kernel.Value, user.Value);
            return _cpu;
        }

        /// <summary>已用 GB / 总 GB / 占用百分比。</summary>
        public static (double UsedGb, double TotalGb, double Percent) Ram()
        {
            var now = DateTime.Now;
            if (_ramAt != DateTime.MinValue && (now - _ramAt).TotalMilliseconds < 250)
                return CachedRam();

            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0) return CachedRam();

            const double gb = 1024d * 1024d * 1024d;
            _ramUsedGb = status.TotalPhys / gb - status.AvailPhys / gb;
            _ramTotalGb = status.TotalPhys / gb;
            _ramPercent = (int)status.MemoryLoad;
            _ramAt = now;
            return CachedRam();
        }

        private static double _ramUsedGb;
        private static double _ramTotalGb;

        private static (double, double, double) CachedRam() => (_ramUsedGb, _ramTotalGb, _ramPercent);

        private static void ResetBaseline()
        {
            if (GetSystemTimes(out var idle, out var kernel, out var user))
                ResetBaseline(idle.Value, kernel.Value, user.Value);
        }

        private static void ResetBaseline(ulong idle, ulong kernel, ulong user)
        {
            _baseIdle = idle;
            _baseKernel = kernel;
            _baseUser = user;
            _baseAt = DateTime.Now;
        }
    }
}



