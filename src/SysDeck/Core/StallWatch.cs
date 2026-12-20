using System;
using System.Diagnostics;
using System.Threading;

namespace SysDeck.Core
{
    /// <summary>
    /// 卡顿探针：用 1ms 定时器一直"数自己醒来的间隔"。
    /// 只要某一段路把整台机器按住（内核驱动装卸、注入进 explorer、CLR 收工…），
    /// 这个线程也会跟着晚醒 —— 空档有多长，用户手里的鼠标就卡了多久。
    /// 采集到的空档连同"当时在干什么"一起写进 ui.log，方便逐段对账。
    /// 默认关：1ms 采样线程本身也要一千次唤醒/秒，还会把系统定时器精度顶到 1ms。
    /// 平时不需要它，只在 --stalltrace / --boottrace / --exittest 这类复现时打开。
    /// </summary>
    internal static class StallWatch
    {
        // 15ms 以上的空档就记：60Hz 一帧是 16.7ms，超过一帧的停顿用户已经能感觉到
        private const int GapMs = 15;

        // 一次长卡顿会被连续采到好几条，一段路最多记 6 条
        private const int MaxPerPhase = 6;

        private static Thread? _thread;
        private static volatile bool _run;
        private static volatile string _phase = "启动";
        private static int _budget = MaxPerPhase;
        private static string _lastPhase = string.Empty;

        /// <summary>要不要开探针。默认关（只有 --stalltrace / 自检复现时才开）。</summary>
        internal static bool Enabled;

        [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static extern uint TimeBeginPeriod(uint ms);

        [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static extern uint TimeEndPeriod(uint ms);

        internal static void Start()
        {
            if (!Enabled) return;          // 平时不常开：1ms 采样线程 + 1ms 定时器精度都是白耗电
            if (_thread != null) return;
            _run = true;
            try { TimeBeginPeriod(1); } catch { }
            _thread = new Thread(Loop) { IsBackground = true, Name = "SysDeck.StallWatch" };
            _thread.Start();
        }

        internal static void Stop()
        {
            if (_thread == null) return;
            _run = false;
            try { _thread.Join(200); } catch { }
            _thread = null;
            try { TimeEndPeriod(1); } catch { }
            // 留一条收尾行：证明探针确实在采，顺带给出这一轮的最坏值
            Diag.Write($"[stall] 采样结束：{_count} 次，最大空档 {_max:0}ms");
        }

        private static int _count;
        private static double _max;

        private static System.Windows.Forms.Timer? _uiTimer;
        private static long _uiLast;

        /// <summary>
        /// 盯 UI 线程：100ms 的定时器，只要某一拍晚了 250ms 以上，就是界面被自己堵住了
        /// （提示光标停在我们窗口上时的"卡"，和整机级卡顿不是一回事，要分开看）。
        /// </summary>
        internal static void TrackUi()
        {
            if (!Enabled) return;
            if (_uiTimer != null) return;
            _uiLast = Num.TickMs;
            _uiTimer = new System.Windows.Forms.Timer { Interval = 100 };
            _uiTimer.Tick += (_, _) =>
            {
                var now = Num.TickMs;
                var gap = now - _uiLast;
                _uiLast = now;
                if (gap >= 250) Diag.Write($"[ui-stall] {gap}ms 阶段={_phase}");
            };
            _uiTimer.Start();
        }

        internal static void StopUi()
        {
            var t = _uiTimer;
            _uiTimer = null;
            if (t == null) return;
            try { t.Stop(); t.Dispose(); } catch { }
        }

        /// <summary>标注"接下来这段路在干什么"；换阶段就重新给一份记录额度。</summary>
        internal static void Phase(string phase)
        {
            if (phase == _lastPhase) return;
            _lastPhase = phase;
            _phase = phase;
            Interlocked.Exchange(ref _budget, MaxPerPhase);
        }

        private static void Loop()
        {
            var sw = Stopwatch.StartNew();
            var last = sw.ElapsedTicks;
            var freq = (double)Stopwatch.Frequency;

            while (_run)
            {
                try { Thread.Sleep(1); } catch { break; }

                var now = sw.ElapsedTicks;
                var gap = (now - last) * 1000.0 / freq;
                last = now;
                _count++;
                if (gap > _max) _max = gap;

                if (gap < GapMs) continue;
                if (Interlocked.Decrement(ref _budget) < 0) continue;
                Diag.Write($"[stall] {gap:0}ms 阶段={_phase}");
            }
        }
    }
}
