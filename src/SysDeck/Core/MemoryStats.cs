using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SysDeck.Core
{
    /// <summary>
    /// 内存分项读数：用 PDH 读取系统性能计数器，得到待机列表 / 已修改页 / 文件缓存 / 真正空闲页。
    /// 这决定了「可释放」的数字是否是实的，而不是把备用的待机内存当成空闲来凑数。
    /// </summary>
    public sealed class MemoryStats : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PDH_FMT_COUNTERVALUE
        {
            public uint CStatus;
            public long LargeValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int PdhAddCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern int PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type,
            out PDH_FMT_COUNTERVALUE value);

        private const uint PdhFmtLarge = 0x00000400;

        private IntPtr _query = IntPtr.Zero;
        private readonly Dictionary<string, IntPtr> _counters = new();

        public long StandbyBytes { get; private set; }
        public long ModifiedBytes { get; private set; }
        public long FileCacheBytes { get; private set; }
        public long FreeBytes { get; private set; }
        public bool Ready { get; private set; }

        public MemoryStats()
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) return;

            Add("standbyNormal", @"\Memory\Standby Cache Normal Priority Bytes");
            Add("standbyReserve", @"\Memory\Standby Cache Reserve Bytes");
            Add("standbyCore", @"\Memory\Standby Cache Core Bytes");
            Add("modified", @"\Memory\Modified Page List Bytes");
            Add("fileCache", @"\Memory\Cache Bytes");
            Add("freeZero", @"\Memory\Free & Zero Page List Bytes");

            Ready = _counters.Count >= 3;
            Refresh();
        }

        private void Add(string key, string path)
        {
            if (PdhAddCounterW(_query, path, IntPtr.Zero, out var counter) == 0) _counters[key] = counter;
        }

        public void Refresh()
        {
            if (_query == IntPtr.Zero) return;
            if (PdhCollectQueryData(_query) != 0) return;

            StandbyBytes = Read("standbyNormal") + Read("standbyReserve") + Read("standbyCore");
            ModifiedBytes = Read("modified");
            FileCacheBytes = Read("fileCache");
            FreeBytes = Read("freeZero") > 0 ? Read("freeZero") : (long)MemoryOptimizer.FreeBytes();
        }

        private long Read(string key)
        {
            var counter = _counters.TryGetValue(key, out var value) ? value : IntPtr.Zero;
            if (counter == IntPtr.Zero) return 0;
            return PdhGetFormattedCounterValue(counter, PdhFmtLarge, out _, out var result) == 0
                ? result.LargeValue
                : 0;
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero) PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }

        [DllImport("pdh.dll")]
        private static extern int PdhCloseQuery(IntPtr query);
    }
}



