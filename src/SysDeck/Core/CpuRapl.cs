using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace SysDeck.Core
{
    /// <summary>
    /// CPU 功耗。走 Windows 自带的 Energy Meter 计数器集（Win10 起随系统提供，
    /// 是 EMI 的 PDH 投影）：处理器驱动把 RAPL 的包域能量计数器直接摆到用户态，
    /// 所以这里不需要任何内核驱动、不需要管理员，游戏反作弊也看不到。
    ///
    /// 计数器本身是"上电以来累计消耗的能量"（皮瓦时），两次采样求差再除以时间就是平均功率。
    /// 第一次采样没有上一个点，必然算不出来，直接丢掉。
    /// </summary>
    internal static class CpuRapl
    {
        /// <summary>1 皮瓦时 = 3.6e-9 焦耳。</summary>
        private const double JoulePerPwh = 3.6e-9;

        private static readonly object Gate = new object();
        private static bool _probed;
        private static volatile bool _probeDone;
        private static volatile bool _available;
        private static PerformanceCounter[]? _counters;
        private static double[]? _lastPwh;
        private static long _lastTicks;
        private static bool _primed;
        private static double _watts = -1;

        /// <summary>这台机器有没有暴露 RAPL 包域计数器（没暴露就灰显，不报估算值）。</summary>
        public static bool Available
        {
            get
            {
                // 首次枚举 Energy Meter 计数器集能卡几秒，绝不能在 UI 线程同步探：
                // 没探完先按可用画（探完发现没有，下一次重绘自然灰掉）
                if (!_probeDone) { WarmUp(); return true; }
                return _available;   // 快照读，不等探测锁
            }
        }

        /// <summary>后台预探：设置页打开时就喊一声，用户点下拉时多半已经探完了。</summary>
        public static void WarmUp()
        {
            if (_probed) return;
            System.Threading.Tasks.Task.Run(() => Probe());
        }

        /// <summary>当前包域功耗（瓦）。还没算出数时返回 -1。</summary>
        public static double Watts
        {
            get
            {
                if (!_probeDone) { WarmUp(); return _watts; }
                // 探测/采样持锁时不等：UI 线程拿不到锁就用上一次的值
                if (!Monitor.TryEnter(Gate, 0)) return _watts;
                try
                {
                    if (_counters == null || _counters.Length == 0) return -1;

                    var pwh = new double[_counters.Length];
                    for (var i = 0; i < _counters.Length; i++)
                    {
                        try { pwh[i] = _counters[i].NextValue(); }
                        catch (Exception ex)
                        {
                            Diag.Write("CPU 功耗读取失败：" + ex.Message);
                            return _watts;      // 偶发失败就先给上一次的值，下轮再试
                        }
                    }

                    var now = Stopwatch.GetTimestamp();
                    if (!_primed)
                    {
                        _lastPwh = pwh;
                        _lastTicks = now;
                        _primed = true;
                        return -1;
                    }

                    var dt = (now - _lastTicks) / (double)Stopwatch.Frequency;
                    if (dt < 0.25) return _watts;      // 太密的调用没有新能量可言，等下一轮

                    double delta = 0;
                    var last = _lastPwh;
                    if (last != null)
                        for (var i = 0; i < pwh.Length && i < last.Length; i++) delta += pwh[i] - last[i];

                    _lastPwh = pwh;
                    _lastTicks = now;
                    if (delta <= 0) return _watts;

                    var watt = delta * JoulePerPwh / dt;
                    // 轻平滑：否则 0.9 秒一次的刷新会让数字在 20/23/26 之间乱蹦
                    _watts = _watts < 0 ? watt : _watts * 0.55 + watt * 0.45;
                    return _watts;
                }
                finally { Monitor.Exit(Gate); }
            }
        }

        /// <summary>只探一次：没有计数器集的机器（老 Win10 / 部分 A 卡平台）直接认命。</summary>
        private static void Probe()
        {
            if (_probed) return;
            lock (Gate)
            {
                if (_probed) return;
                _probed = true;
                try
                {
                    var category = new PerformanceCounterCategory("Energy Meter");
                    var names = category.GetInstanceNames();
                    var list = new List<PerformanceCounter>();
                    foreach (var name in names)
                    {
                        if (!IsPackage(name)) continue;
                        list.Add(new PerformanceCounter("Energy Meter", "Energy", name, true));
                    }

                    if (list.Count > 0)
                    {
                        _counters = list.ToArray();
                        Diag.Write("CPU 功耗可用：" + string.Join(", ", names));
                    }
                    else
                    {
                        Diag.Write("Energy Meter 里没有 RAPL 包域：" + string.Join(", ", names));
                    }
                }
                catch (Exception ex)
                {
                    // 计数器集不存在（老系统 / 平台不发布 RAPL）时这里抛，属于预期，不是错误
                    Diag.Write("CPU 功耗不可用：" + ex.Message);
                }
                finally
                {
                    _available = _counters != null && _counters.Length > 0;
                    _probeDone = true;
                }
            }
        }

        /// <summary>rapl_package0_pkg 这种包域；多路服务器就全加起来。_total 是所有域之和，不能用。</summary>
        private static bool IsPackage(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name.IndexOf("rapl_package", StringComparison.OrdinalIgnoreCase) < 0) return false;
            return name.EndsWith("_pkg", StringComparison.OrdinalIgnoreCase);
        }
    }
}
