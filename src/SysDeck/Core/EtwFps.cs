using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace SysDeck.Core
{
    /// <summary>
    /// 用系统自带的 ETW 事件数帧：订阅 DXGI 提供程序的 Present 事件（id 42），
    /// 按进程号累加，每秒换算出这个进程自己的帧率。相当于内置一个迷你 PresentMon。
    /// 不注入游戏、不碰反作弊，独占全屏的 Present 也走同一条路，所以游戏开起来就自动有数。
    /// 需要管理员权限（程序本来就是管理员启动），失败就顺手退回到别的方式。
    /// </summary>
    public sealed class EtwFps : IDisposable
    {
        private static readonly Guid DxgiProvider = new("ca11c036-0102-4a2d-a6ad-f03cfed5d3c9");
        private const int PresentStartId = 42;
        private const ulong PresentKeyword = 0x8000000000000002UL;
        private const int FreshMs = 3000;
        private const int PruneMs = 15000;   // 15 秒没再提交帧的 PID 直接从表里删掉

        private readonly struct Rate
        {
            public Rate(int fps, int at)
            {
                Fps = fps;
                At = at;
            }

            public int Fps { get; }
            public int At { get; }
        }

        private readonly ConcurrentDictionary<int, int> _hits = new();
        private readonly ConcurrentDictionary<int, Rate> _rates = new();
        private readonly Thread _thread;
        private int _events;      // 本次会话收到的事件数，用来判断会话是不是"建起来了但没数据"

        private TraceEventSession? _session;
        private volatile bool _stopping;
        private volatile bool _ready;

        public EtwFps()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "SysDeck.EtwFps" };
            _thread.Start();
        }

        /// <summary>自己的进程号，缓存起来——Present 事件每秒几十上百个，不能每次都开一个 Process。</summary>
        private static readonly int SelfPid = Process.GetCurrentProcess().Id;

        /// <summary>ETW 会话是否已经跑起来。</summary>
        public bool Ready => _ready;

        /// <summary>自检用：当前状态或失败原因。</summary>
        public string Diag { get; private set; } = "启动中";

        /// <summary>取某个进程最近一秒的帧率；超过 3 秒没更新就当没有。</summary>
        public bool TryGetFps(int pid, out int fps)
        {
            fps = -1;
            if (pid <= 0) return false;
            if (!_rates.TryGetValue(pid, out var rate)) return false;
            if (unchecked(Environment.TickCount - rate.At) > FreshMs) return false;

            fps = rate.Fps;
            return true;
        }

        /// <summary>自检用：当前帧率最高的几个进程。</summary>
        public List<KeyValuePair<int, int>> Top(int count)
        {
            var list = new List<KeyValuePair<int, int>>(_rates.Count);
            foreach (var kv in _rates)
            {
                if (unchecked(Environment.TickCount - kv.Value.At) > FreshMs) continue;
                list.Add(new KeyValuePair<int, int>(kv.Key, kv.Value.Fps));
            }

            list.Sort((a, b) => b.Value.CompareTo(a.Value));
            if (list.Count > count) list.RemoveRange(count, list.Count - count);
            return list;
        }

        private void Run()
        {
            // 连续建不起来（会话名被占、权限不够、提供程序缺失……）就逐级退避，
            // 别每 5 秒重开一次会话——每次都会带起新线程和句柄。
            var failures = 0;

            while (!_stopping)
            {
                var got = 0;
                try
                {
                    StallWatch.Phase("启动·帧率会话");
                    // 会话名固定：同一台机器上只允许一个实例在数帧
                    using var session = new TraceEventSession("SysDeckFps", null) { StopOnDispose = true };
                    _session = session;
                    session.EnableProvider(DxgiProvider, TraceEventLevel.Verbose, PresentKeyword);

                    var parser = new DynamicTraceEventParser(session.Source);
                    parser.All += OnEvent;

                    _ready = true;
                    StallWatch.Phase("运行中");
                    Diag = "ETW 运行中";
                    Interlocked.Exchange(ref _events, 0);

                    var sampler = new Thread(SampleLoop) { IsBackground = true, Name = "SysDeck.EtwFpsSample" };
                    sampler.Start();

                    session.Source.Process();   // 阻塞到会话结束
                    got = Volatile.Read(ref _events);
                }
                catch (Exception ex)
                {
                    Diag = "ETW 失败：" + ex.Message;
                }
                finally
                {
                    _ready = false;
                    _session = null;
                    _hits.Clear();
                }

                if (_stopping) break;

                if (got > 0) failures = 0;
                else failures++;
                Thread.Sleep(failures == 0 ? 5000 : RetryDelay(failures));
            }
        }

        /// <summary>ETW 重建间隔：5s → 15s → 60s → 5min。</summary>
        private static int RetryDelay(int failures)
        {
            if (failures <= 1) return 5000;
            if (failures == 2) return 15000;
            if (failures <= 4) return 60000;
            return 300000;
        }

        private void OnEvent(TraceEvent data)
        {
            Interlocked.Increment(ref _events);

            if ((int)data.ID != PresentStartId) return;

            var pid = data.ProcessID;
            if (pid <= 0) return;
            if (pid == SelfPid) return;   // 自己窗体的重绘不算游戏帧

            _hits.AddOrUpdate(pid, 1, (_, n) => n + 1);
        }

        private void SampleLoop()
        {
            var watch = Stopwatch.StartNew();

            while (!_stopping && _ready)
            {
                Thread.Sleep(1000);

                var elapsed = watch.ElapsedMilliseconds;
                watch.Restart();
                if (elapsed <= 0) continue;

                var now = Environment.TickCount;
                foreach (var kv in _hits)
                    _rates[kv.Key] = new Rate((int)Math.Round(kv.Value * 1000.0 / elapsed), now);

                _hits.Clear();

                // 已经退出的进程不该一直留着：按 PID 记账的字典否则只增不减
                foreach (var kv in _rates)
                    if (unchecked(now - kv.Value.At) > PruneMs)
                        _rates.TryRemove(kv.Key, out _);
            }
        }

        public void Dispose()
        {
            _stopping = true;

            try { _session?.Dispose(); } catch { /* 退出时关不掉就算了 */ }
            try { _thread.Join(1200); } catch { /* 同上 */ }
        }
    }
}