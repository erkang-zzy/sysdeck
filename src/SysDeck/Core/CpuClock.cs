using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SysDeck.Core
{
    /// <summary>
    /// CPU 当前频率。
    ///
    /// 一开始走的是 NtPowerInformation(ProcessorInformation) 的 CurrentMhz，看着像是任务管理器同源，
    /// 实际在 11 代以后的 Intel 上它常年钉在标称主频（i7-11800H 满载也报 2304MHz），加多少压都不动。
    /// 现在改成任务管理器真正的算法：标称主频 × 「% Processor Performance」/ 100。
    /// 计数器走 PDH 的英文名接口，中文系统上也不会因为计数器名被翻译过而找不到。
    /// 全程用户态、不读 MSR、不装驱动。
    /// </summary>
    public static class CpuClock
    {
        private const string PerfPath = @"\Processor Information(_Total)\% Processor Performance";
        private const uint PdhFmtDouble = 0x00000200;

        [StructLayout(LayoutKind.Sequential)]
        private struct PdhFmtCounterValue
        {
            public uint CStatus;
            public double DoubleValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type,
            out PdhFmtCounterValue value);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);

        private static readonly object Gate = new();
        private static IntPtr _query;
        private static IntPtr _counter;
        private static bool _pdhTried;
        private static bool _pdhBad;
        private static bool _gotOnce;
        private static int _nominal;

        /// <summary>当前主频（MHz）。读不到返回 0，调用方自己决定显示空还是 "--"。</summary>
        public static int CurrentMhz()
        {
            lock (Gate)
            {
                var mhz = ReadPdh();
                if (mhz > 0) return mhz;

                // PDH 拿不到（极老的系统 / 计数器被禁）才退回旧接口，至少有个数
                return LegacyMhz();
            }
        }

        /// <summary>标称主频（MHz）。</summary>
        public static int NominalMhz
        {
            get
            {
                lock (Gate) return Nominal();
            }
        }

        private static int ReadPdh()
        {
            if (_pdhBad) return 0;

            if (!_pdhTried)
            {
                _pdhTried = true;
                try
                {
                    if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) { _pdhBad = true; return 0; }
                    if (PdhAddEnglishCounterW(_query, PerfPath, IntPtr.Zero, out _counter) != 0) { _pdhBad = true; return 0; }
                }
                catch
                {
                    _pdhBad = true;
                    return 0;
                }
            }

            try
            {
                if (PdhCollectQueryData(_query) != 0) { _pdhBad = true; return 0; }

                // 第一次采集只是把基准打进查询里，值要下一次才算得出来
                if (!_gotOnce)
                {
                    _gotOnce = true;
                    return 0;
                }

                if (PdhGetFormattedCounterValue(_counter, PdhFmtDouble, out _, out var v) != 0) return 0;
                if (v.CStatus != 0) return 0;

                // 正常区间 20%~600%（睿频能到 200% 上下），离谱的数当没读到
                if (v.DoubleValue < 1 || v.DoubleValue > 1000) return 0;

                var nominal = Nominal();
                if (nominal <= 0) return 0;

                return (int)Math.Round(nominal * v.DoubleValue / 100.0);
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>标称主频：注册表里那个 ~MHz，和任务管理器显示的基频是同一个数。</summary>
        private static int Nominal()
        {
            if (_nominal > 0) return _nominal;

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                if (key?.GetValue("~MHz") is int mhz && mhz > 0) _nominal = mhz;
            }
            catch
            {
                // 注册表读不到就算了，下面还有旧接口兜底
            }

            if (_nominal <= 0) _nominal = LegacyMax();
            return _nominal;
        }

        // ---------- 旧接口（只当兜底） ----------

        private const int ProcessorInformation = 11;

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessorPowerInformation
        {
            public uint Number;
            public uint MaxMhz;
            public uint CurrentMhz;
            public uint MhzLimit;
            public uint MaxIdleState;
            public uint CurrentIdleState;
        }

        [DllImport("powrprof.dll")]
        private static extern uint CallNtPowerInformation(int informationLevel, IntPtr inputBuffer, uint inputBufferSize,
            IntPtr outputBuffer, uint outputBufferSize);

        private static int LegacyMax()
        {
            var arr = LegacyRead();
            var max = 0;
            foreach (var item in arr) if (item.MaxMhz > max) max = (int)item.MaxMhz;
            return max;
        }

        private static int LegacyMhz()
        {
            var arr = LegacyRead();
            long sum = 0;
            var used = 0;
            foreach (var item in arr)
            {
                if (item.CurrentMhz == 0) continue;
                sum += item.CurrentMhz;
                used++;
            }

            return used == 0 ? 0 : (int)(sum / used);
        }

        private static ProcessorPowerInformation[] LegacyRead()
        {
            try
            {
                var count = Environment.ProcessorCount;
                var one = Marshal.SizeOf(typeof(ProcessorPowerInformation));
                var size = one * count;
                var buffer = Marshal.AllocCoTaskMem(size);
                try
                {
                    if (CallNtPowerInformation(ProcessorInformation, IntPtr.Zero, 0, buffer, (uint)size) != 0)
                        return Array.Empty<ProcessorPowerInformation>();

                    var result = new ProcessorPowerInformation[count];
                    for (var i = 0; i < count; i++)
                        result[i] = (ProcessorPowerInformation)Marshal.PtrToStructure(
                            new IntPtr(buffer.ToInt64() + i * one), typeof(ProcessorPowerInformation))!;

                    return result;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(buffer);
                }
            }
            catch
            {
                return Array.Empty<ProcessorPowerInformation>();
            }
        }
    }
}
