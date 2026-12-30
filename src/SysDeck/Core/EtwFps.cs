using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace SysDeck.Core
{
    /// <summary>一条被我们认成"游戏提交了一帧"的事件，dump 模式用来落 CSV。</summary>
    public readonly struct PresentRecord
    {
        public PresentRecord(double tsMs, int pid, int eventId, string name, long swapChain)
        {
            TsMs = tsMs;
            Pid = pid;
            EventId = eventId;
            Name = name;
            SwapChain = swapChain;
        }

        public double TsMs { get; }
        public int Pid { get; }
        public int EventId { get; }
        public string Name { get; }
        public long SwapChain { get; }
    }

    /// <summary>
    /// 把逐帧时间戳折成整数帧率（最近 1 秒滑窗），和 ETW 完全解耦，
    /// 所以 --fpstest 可以直接喂人造时间戳验证算法，不用真的跑游戏。
    ///
    /// 帧率 = (窗口内帧数 - 1) * 1000 / (末帧 - 首帧)。
    /// 用 n-1 而不是 n：n 个时间点之间有 n-1 个间隔，用 n 会系统性偏高。
    /// </summary>
    internal sealed class FrameWindow
    {
        /// <summary>要不要维护 1% Low 的直方图（EtwFps.WantLow 转发到这里，Add 里直接看它）。
        /// 默认开：自检/对拍直接就是开着的，主程序每 100ms 按用户勾选改写。</summary>
        public bool WantLow { get; set; } = true;

        private sealed class Pid
        {
            public readonly Queue<double> Ts = new();
            public double Last;
            public double UpdatedAt = double.MinValue;
            public int Fps = -1;

            /// <summary>最近 8 个"已算作帧"的间隔，用来推断这对重复事件能差多远。</summary>
            public readonly double[] Intervals = new double[8];
            public int IntervalCount;
            public int IntervalAt;

            /// <summary>算中位数用的临时数组，避免每帧 new 一个（1773fps 时每秒就是 1773 次分配）。</summary>
            public readonly double[] Scratch = new double[8];

            /// <summary>当前这一"秒"从哪开始、已经收了多少帧（和 RTSS 一样按不重叠的整秒结算）。</summary>
            public double BucketStart = double.MinValue;
            public int BucketCount;
            public int StepFps = -1;

            // ---------- 1% Low ----------
            // 口径跟小飞机（MSI Afterburner）/ CapFrameX 的 "1% low integral" 一致：
            // 把窗口内的帧时间从最慢往快累加，累计时长凑够整段时长的 1% 为止，
            // 再用这几帧的 帧数/累计时长 折算帧率。
            // 均匀帧率下它和"最慢 1% 帧求平均"完全一样（300 帧 60fps → 取最慢 3 帧 = 50ms → 60）；
            // 真正的差别在偶发长卡顿：一帧 500ms 就吃掉整个 1% 额度，读数直接掉到 2fps，
            // 而"最慢 1% 帧平均"会把它跟普通帧一起平均，稀释成 6 左右——那是小飞机用户看不惯的偏乐观值。
            //
            // 存法用直方图而不是"把几千个帧时间存下来再排序"：5 秒 × 1600fps 就是 8000 个数，
            // 每 0.5 秒排一次纯属白烧；直方图是 O(1) 落桶，256 个桶 × 20 块 × 8 字节 = 40KB/进程。
            //
            // 每桶除了条数还记帧时间之和：桶是按对数分的，只取桶中点算，60fps 会读成 58~62。
            // 记了真实的和，桶内直接用实测均值，稳 60fps 就读 60。
            public readonly int[]?[] LowCount = NewBlocks<int>();
            public readonly float[]?[] LowSum = NewBlocks<float>();
            public int LowBlock = -1;
            public double LowBlockAt = double.MinValue;
            public int LowFps = -1;
            public double LowSettledAt = double.MinValue;

            /// <summary>记一帧的间隔（毫秒）进 1% Low 的直方图。调用方已持锁。</summary>
            public void LowAdd(double gapMs, double tsMs)
            {
                // 断了很久再回来（切场景、加载、切回桌面）时整组清空重开：
                // 这种空白不是"一帧用了多久"，记进来就是 3000ms 一帧 → 1% Low 直接读 1。
                // 阈值给到 2 秒：真正的卡顿（几百毫秒到一秒多）必须如实计入，
                // 不然小飞机上掉了的 1% Low，我们这边纹丝不动，反而更不像。
                if (LowBlock < 0 || tsMs - LowBlockAt > StallResetMs)
                {
                    for (var i = 0; i < LowBlocks; i++)
                    {
                        LowCount[i] = null;
                        LowSum[i] = null;
                    }

                    LowBlock = 0;
                    LowBlockAt = tsMs;

                    // 这一帧的"间隔"横跨了整段空白，不是帧时间，不记
                    return;
                }

                // 间隔超过一块就一次滚过几块：只滚一块的话，中间那些旧数据会一直留在窗口里，
                // 窗口就不是"最近 5 秒"了（卡 1.9 秒后 1% Low 会被旧数据稀释）。
                var steps = (int)((tsMs - LowBlockAt) / LowBlockMs);
                if (steps > 0)
                {
                    if (steps >= LowBlocks)
                    {
                        for (var i = 0; i < LowBlocks; i++)
                        {
                            LowCount[i] = null;
                            LowSum[i] = null;
                        }
                    }
                    else
                    {
                        for (var i = 0; i < steps; i++)
                        {
                            var k = (LowBlock + 1 + i) % LowBlocks;
                            LowCount[k] = null;
                            LowSum[k] = null;
                        }
                    }

                    LowBlock = (LowBlock + steps) % LowBlocks;
                    LowBlockAt = tsMs;
                }

                var counts = LowCount[LowBlock] ??= new int[LowBuckets];
                var sums = LowSum[LowBlock] ??= new float[LowBuckets];

                var b = BucketOf(gapMs);
                counts[b]++;
                sums[b] += (float)(gapMs > LowMaxMs * 4 ? LowMaxMs * 4 : gapMs);
            }

            /// <summary>每 500ms 结算一次（和主读数同一个刷新节奏，两个数一起翻牌）。</summary>
            public void LowSettleIfDue(double tsMs)
            {
                if (LowSettledAt != double.MinValue && tsMs - LowSettledAt < LowSettleMs) return;
                LowSettledAt = tsMs;
                LowFps = ComputeLow();
            }

            private int ComputeLow()
            {
                var total = 0;
                var totalMs = 0.0;
                for (var i = 0; i < LowBlocks; i++)
                {
                    var c = LowCount[i];
                    var s = LowSum[i];
                    if (c == null || s == null) continue;
                    for (var b = 0; b < LowBuckets; b++)
                    {
                        total += c[b];
                        totalMs += s[b];
                    }
                }

                // 40 帧以下不给数：1% 这时就是"最慢那一帧"，每秒乱跳，看着像坏了
                if (total < 40 || totalMs <= 0) return -1;

                // 小飞机口径：从最慢的桶往回扫，累加帧时间直到凑够整段时长的 1%，
                // 结果是 帧数/累计时长，不是 1/平均帧时间——两者数学等价，但取哪几帧差很多。
                var targetMs = totalMs * 0.01;

                var taken = 0.0;
                var sumMs = 0.0;
                for (var b = LowBuckets - 1; b >= 0 && sumMs < targetMs; b--)
                {
                    var c = 0;
                    double s = 0;
                    for (var i = 0; i < LowBlocks; i++)
                    {
                        var cnt = LowCount[i];
                        var sum = LowSum[i];
                        if (cnt == null || sum == null) continue;
                        c += cnt[b];
                        s += sum[b];
                    }

                    if (c == 0) continue;

                    var need = targetMs - sumMs;
                    if (s <= need)
                    {
                        taken += c;
                        sumMs += s;
                    }
                    else
                    {
                        // 边界桶只取够用的那部分帧，但至少一帧：
                        // 帧数很少时 1% 额度不足一帧，按比例截会退化成几十帧的假高值。
                        var k = need / (s / c);
                        if (k < 1) k = 1;
                        if (k > c) k = c;
                        taken += k;
                        sumMs += k * (s / c);
                    }
                }

                if (taken < 1 || sumMs <= 0) return -1;

                var fps = (int)Math.Round(taken * 1000.0 / sumMs);
                if (fps < 1) return 1;
                return fps > EtwFps.MaxFps ? EtwFps.MaxFps : fps;
            }

            private static T[]?[] NewBlocks<T>() => new T[]?[LowBlocks];
        }

        private readonly Dictionary<int, Pid> _pids = new();
        private readonly double _windowMs;

        // ---------- 1% Low 的窗口参数 ----------
        // 5 秒窗口：1 秒窗口里 1% 只有一两帧，读数会跟着单帧抖；5 秒 × 60fps = 300 帧，
        // 最慢 1% 就是 3 帧，既抓得住卡顿，又不会一秒变三次。
        private const int LowBuckets = 256;      // 帧时间按对数分桶，0.2ms ~ 2000ms
        private const double LowMinMs = 0.2;
        private const double LowMaxMs = 2000.0;
        private const int LowBlocks = 20;        // 20 × 250ms = 5 秒滚窗
        private const double LowBlockMs = 250.0;
        private const double LowSettleMs = 500.0;
        private const double StallResetMs = 2000.0;   // 断档超过 2 秒算换了上下文，整组重开

        /// <summary>帧时间 → 桶号（对数刻度：低帧率的区间也分得开）。</summary>
        private static int BucketOf(double ms)
        {
            if (ms <= LowMinMs) return 0;
            if (ms >= LowMaxMs) return LowBuckets - 1;

            var t = Math.Log(ms / LowMinMs) / Math.Log(LowMaxMs / LowMinMs);
            var b = (int)(t * (LowBuckets - 1));
            if (b < 0) b = 0;
            if (b >= LowBuckets) b = LowBuckets - 1;
            return b;
        }

        /// <summary>
        /// 按 PID 记账的字典会被三个线程碰：ETW 回调（Add）、采样线程（Prune）、
        /// UI 线程（TryGet/Top）。以前谁都不加锁——Prune 删条目时 UI 正在枚举，
        /// 轻则抛 InvalidOperationException（表现为长条偶尔不刷新），重则把字典搞坏。
        /// 每帧抢一次无竞争的锁只要几十纳秒，比修这个 bug 便宜。
        /// </summary>
        private readonly object _gate = new();

        public FrameWindow(double windowMs = 1000) => _windowMs = windowMs;

        /// <summary>
        /// 记一帧。返回 false 表示这条当重复事件吞掉了。
        ///
        /// 重复从哪来：同一次 Present 调用，DXGI 会发两条 Start（IDXGISwapChain_Present#178 与
        /// Present#42），两条的时间戳几乎一样（实测 0.000ms）。这里只按"同一个进程里两条事件挨得太近"
        /// 判断，不再看交换链句柄——payload 字段名跟着事件版本变，探错一次就会把成对的重复事件
        /// 判成两帧，读数直接翻倍（165 变 331）。时间戳是每条事件自带的，不会探错。
        ///
        /// "太近"的阈值跟着当前节奏走：取最近几个真实帧间隔的中位数 × 0.3，夹在 0.1~3ms 之间。
        /// 165fps（6ms 一帧）时阈值约 1.8ms，成对事件 0.000ms 稳吞；真上千帧也还有 0.1ms 兜着（够到 1 万帧）。
        /// </summary>
        public bool Add(int pid, long swapChain, double tsMs, out int fps)
        {
            lock (_gate)
            {
                return AddCore(pid, tsMs, out fps);
            }
        }

        /// <summary>真正的记账（调用方已持锁）。swapChain 参数只为兼容自检调用保留，判断不再看它。</summary>
        private bool AddCore(int pid, double tsMs, out int fps)
        {
            if (!_pids.TryGetValue(pid, out var p))
            {
                p = new Pid();
                _pids[pid] = p;
            }

            if (p.Ts.Count > 0)
            {
                var gap = tsMs - p.Last;
                if (gap < DedupeGap(p))
                {
                    fps = p.Fps;
                    return false;
                }

                p.Intervals[p.IntervalAt] = gap;
                p.IntervalAt = (p.IntervalAt + 1) % p.Intervals.Length;
                if (p.IntervalCount < p.Intervals.Length) p.IntervalCount++;

                // 1% Low 吃的是"帧间隔"，所以只喂真实帧（去重之后的那一条）
                if (WantLow) p.LowAdd(gap, tsMs);   // 用户没勾 1% Low 就别算（省每帧一次落桶 + 每 500ms 一次结算）
            }

            p.Last = tsMs;
            p.Ts.Enqueue(tsMs);
            while (p.Ts.Count > 0 && p.Ts.Peek() < tsMs - _windowMs) p.Ts.Dequeue();

            // 秒结算：小飞机（RTSS）报的"帧率"就是这一整秒里交了多少帧，满一秒翻一次牌。
            // 之前这里只有滑窗平均，数值像水面一样慢慢漂，观感上就"比小飞机迟钝"。
            // 现在两套都算：滑窗留给对拍/健壮性，上屏优先用这一整秒的结算值。
            //
            // 卡顿/加载导致中间空了一阵时不能接着上一秒的桶算，否则跨度被拉长、
            // 结算出来会是一个离谱的低值（空 1.2 秒只交 2 帧 → 显示 1）；这种情况直接从这一帧重新开桶。
            // 阈值别写死 2 秒：正常结算发生在 1000~1006ms，1.15 倍就足够把"真卡过"和"刚满一秒"分开。
            if (p.BucketStart == double.MinValue || tsMs - p.BucketStart >= _windowMs * 1.15)
            {
                p.BucketStart = tsMs;
                p.BucketCount = 1;
            }
            else
            {
                p.BucketCount++;
                if (tsMs - p.BucketStart >= _windowMs)
                {
                    p.StepFps = Settle(p.BucketStart, tsMs, p.BucketCount);
                    p.BucketStart = tsMs;
                    p.BucketCount = 1;
                }
            }

            p.Fps = Compute(p.Ts, tsMs);
            p.UpdatedAt = tsMs;

            // 1% Low 每 500ms 结算一次，和主读数一起翻牌
            if (WantLow) p.LowSettleIfDue(tsMs);

            fps = p.Fps;
            return true;
        }

        /// <summary>把一整秒（首帧到结算帧）折成整数帧率；只交过一帧就不给数。</summary>
        private static int Settle(double start, double end, int count)
        {
            var span = end - start;
            if (span <= 0 || count < 2) return -1;
            var fps = (int)Math.Round((count - 1) * 1000.0 / span);
            if (fps < 1) return -1;
            return fps > EtwFps.MaxFps ? EtwFps.MaxFps : fps;
        }

        /// <summary>成对重复事件的容忍间隔：0.3 × 中位帧间隔，夹在 0.1~3ms。</summary>
        private static double DedupeGap(Pid p)
        {
            if (p.IntervalCount < 4) return EtwFps.DedupeMs;

            // 最多 8 个数，插排比 Array.Sort 还快，而且不分配
            var buf = p.Scratch;
            var n = p.IntervalCount;
            Array.Copy(p.Intervals, buf, n);
            for (var i = 1; i < n; i++)
            {
                var v = buf[i];
                var j = i - 1;
                while (j >= 0 && buf[j] > v) { buf[j + 1] = buf[j]; j--; }
                buf[j + 1] = v;
            }

            var gap = buf[n / 2] * 0.3;
            if (gap < EtwFps.DedupeMs) gap = EtwFps.DedupeMs;
            return gap > 3.0 ? 3.0 : gap;
        }

        /// <summary>滑窗读数（调用方已持锁）。last 是刚记下的这一帧时间戳。</summary>
        private int Compute(Queue<double> ts, double last)
        {
            var n = ts.Count;
            if (n < 3) return -1;                       // 刚起来还不够一帧率，宁可显示 --

            // 以前这里 ts.ToArray() 再取首末：每帧都复制整个窗口（1773fps、窗口 1773 个 double，
            // 一秒就是二十多 MB 垃圾）。队列头就是最老的一帧，直接 Peek 拿，零分配。
            var span = last - ts.Peek();

            // 窗口还没攒满（刚开游戏 / 会话刚重连）时，拿几百毫秒的片段折算帧率会跳得很厉害，
            // 和小飞机对拍时最容易在这几百毫秒里差好几个数。宁可不给数，等窗口过 0.95 秒再说
            // ——这样第一次亮出来的数就已经是"完整一秒"的平均值，不会先闪一个很低的假数。
            if (span < 950) return -1;

            var fps = (int)Math.Round((n - 1) * 1000.0 / span);
            if (fps < 1) return -1;
            return fps > EtwFps.MaxFps ? EtwFps.MaxFps : fps;             // 上限兜一下，防异常事件把数吹上天
        }

        public bool TryGet(int pid, double nowMs, out int fps)
        {
            lock (_gate)
            {
                fps = -1;
                if (pid <= 0) return false;
                if (!_pids.TryGetValue(pid, out var p)) return false;
                if (nowMs - p.UpdatedAt > EtwFps.FreshMs) return false;

                // 有整秒结算值就用它（和小飞机同一个口径、同一档反应速度）；刚起头还没满一秒时
                // 先用滑窗值顶一下，免得切换窗口后要多等半秒才出数。
                if (p.StepFps >= 1)
                {
                    fps = p.StepFps;
                    return true;
                }

                if (p.Fps < 1) return false;

                fps = p.Fps;
                return true;
            }
        }

        /// <summary>取这个进程最近 5 秒的 1% Low；还没攒够帧、或早就不出帧了就返回 false。</summary>
        public bool TryGetLow(int pid, double nowMs, out int low)
        {
            lock (_gate)
            {
                low = -1;
                if (pid <= 0) return false;
                if (!_pids.TryGetValue(pid, out var p)) return false;
                if (nowMs - p.UpdatedAt > EtwFps.FreshMs) return false;
                if (p.LowFps < 1) return false;

                low = p.LowFps;
                return true;
            }
        }

        public List<KeyValuePair<int, int>> Top(double nowMs, int count)
        {
            var list = new List<KeyValuePair<int, int>>();
            lock (_gate)
            {
                foreach (var kv in _pids)
                {
                    if (nowMs - kv.Value.UpdatedAt > EtwFps.FreshMs) continue;
                    if (kv.Value.Fps < 1) continue;
                    list.Add(new KeyValuePair<int, int>(kv.Key, kv.Value.Fps));
                }
            }

            list.Sort((a, b) => b.Value.CompareTo(a.Value));
            if (list.Count > count) list.RemoveRange(count, list.Count - count);
            return list;
        }

        /// <summary>把 15 秒没再出帧的 PID 删掉，否则按 PID 记账的字典只增不减。</summary>
        public void Prune(double nowMs)
        {
            List<int>? dead = null;
            lock (_gate)
            {
                foreach (var kv in _pids)
                    if (nowMs - kv.Value.UpdatedAt > EtwFps.PruneMs) (dead ??= new List<int>()).Add(kv.Key);

                if (dead == null) return;
                foreach (var pid in dead) _pids.Remove(pid);
            }
        }

        public void Clear()
        {
            lock (_gate) _pids.Clear();
        }

        /// <summary>只清 1% Low 的直方图，主帧率窗口不动（用户关掉 1% Low 这一项时调）。</summary>
        public void ResetLow()
        {
            lock (_gate)
            {
                foreach (var p in _pids.Values)
                {
                    for (var i = 0; i < LowBlocks; i++)
                    {
                        p.LowCount[i] = null;
                        p.LowSum[i] = null;
                    }

                    p.LowBlock = -1;
                    p.LowBlockAt = double.MinValue;
                    p.LowFps = -1;
                    p.LowSettledAt = double.MinValue;
                }
            }
        }

        public int Count
        {
            get { lock (_gate) return _pids.Count; }
        }

        /// <summary>自检用：这个 pid 窗口里还剩几帧（验证去重有没有生效）。</summary>
        public int FramesOf(int pid)
        {
            lock (_gate) return _pids.TryGetValue(pid, out var p) ? p.Ts.Count : 0;
        }
    }

    /// <summary>
    /// 用系统自带的 ETW 事件数帧：订阅 DXGI 提供程序里所有 Present 族事件的 Start，
    /// 按进程号收逐帧时间戳，再折成"最近一秒多少帧"。相当于内置一个迷你 PresentMon。
    /// 不注入游戏、不碰反作弊，独占全屏的 Present 也走同一条路。
    ///
    /// 关键点和 MSI Afterburner / RTSS 是同一个位置：都是游戏调 Present 的那一刻，
    /// 所以读数天然可比；反过来若换成内核呈现事件（帧真正上屏那一刻），会差一两帧。
    ///
    /// 需要管理员权限（程序本来就是管理员启动），失败就顺手退回到别的方式。
    /// </summary>
    public sealed class EtwFps : IDisposable
    {
        private static readonly Guid DxgiProvider = new("ca11c036-0102-4a2d-a6ad-f03cfed5d3c9");
        private const int PresentStartId = 42;          // Present_Start，任务名解析不出来时的兜底
        /// <summary>
        /// 会话缓冲（MB）。原来 32MB 是按"万一事件洪水"的余量给的，实测 165fps×5 个进程
        /// 也就 165KB/s，16MB 够撑一分多钟，私有内存那边却能实打实少交一截。
        /// </summary>
        private const int BufferMb = 16;

        internal const double DedupeMs = 0.1;           // 成对重复事件的最小容忍间隔（0.1ms → 撑得住 1 万帧）
        internal const int MaxFps = 5000;               // 只是防事件洪水把数吹上天，正常游戏够不着
        internal const double FreshMs = 3000;
        internal const int PruneMs = 15000;

        /// <summary>
        /// ETW 会话名。默认固定，保证同一台机器只有一个实例在数帧；
        /// 对拍自检会临时改用别的名字，这样不必把用户正在跑的主程序关掉。
        /// </summary>
        internal static string SessionName = "SysDeckFps";

        /// <summary>
        /// 主动 Flush 的间隔。ETW 实时会话默认有个 1 秒的缓冲刷新定时器，
        /// 事件在缓冲区里躺到刷新才送到我们手上——这就是"数对了但比小飞机慢半拍"的根。
        /// 100ms 推一次，投递延迟压到百毫秒级。0 = 不主动刷（留给对拍做对照）。
        /// </summary>
        internal static int FlushEveryMs = 50;

        private readonly FrameWindow _window = new(1000);
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Thread? _thread;
        private readonly object _histGate = new();
        private readonly Dictionary<string, int> _hist = new();
        private int _events;
        private double _sessionStartMs;
        private double _tsOffsetMs;   // 本会话事件时间戳加这个偏移，才和首个会话同一纪元
        private volatile bool _stopping;
        private volatile bool _ready;

        /// <summary>
        /// 第几次会话。每重建一次 ETW 会话就 +1：采样/刷缓冲线程都是按会话起的，
        /// 旧线程醒来时如果发现代号变了就自己退出——否则每次重连都会多留一个线程，
        /// 跑一天下来就是一堆线程在同一个窗口上 Prune。
        /// </summary>
        private volatile int _gen;
        private long _lostLast;
        private long _lostTotal;
        private double _lostAtMs = double.MinValue;
        private double _lastEventMs = double.MinValue;
        private double _lastFrameMs = double.MinValue;

        /// <summary>直方图键的缓存：同一套事件名会连续来上千次，不必每帧拼字符串。</summary>
        private string _histKey = string.Empty;
        private string _histTask = string.Empty;
        private string _histOp = string.Empty;
        private int _histId = -1;
        private bool _histKeyHit;

        private TraceEventSession? _session;

        private bool _payloadProbed;
        private string? _swapField;

        /// <summary>自检/诊断用：连自己进程的帧也算进来（正常运行要排除，自己窗体重绘不是游戏帧）。</summary>
        public bool CountSelf { get; set; }

        private volatile bool _wantLow = true;   // UI 线程写、ETW 回调线程读   // 和 _window.WantLow 保持一致：默认开着，主程序按设置改写

        /// <summary>
        /// 要不要算 1% Low。用户没在 FPS 下拉里勾这一项时置 false：
        /// 逐帧落桶和 500ms 一次结算都省掉；关掉时顺手把旧直方图清空，
        /// 免得下次勾上之后先飘几秒上次留下的低值。
        /// </summary>
        public bool WantLow
        {
            get => _wantLow;
            set
            {
                if (_wantLow == value) return;
                _wantLow = value;
                _window.WantLow = value;
                if (!value) _window.ResetLow();
            }
        }

        /// <summary>dump 模式挂上去，每条被认成帧的事件喂一行出来。</summary>
        public Action<PresentRecord>? Raw { get; set; }

        public EtwFps()
        {
            // 排障开关：设了 SYSDeck_NO_ETW=1 就整个不挂 ETW 会话。
            // 用来量"ETW 到底占多少内存/CPU"，也是对拍时的对照项（换成 RTSS / 屏幕兜底）。
            if (Environment.GetEnvironmentVariable("SYSDeck_NO_ETW") == "1")
            {
                Diag = "ETW 已禁用（SYSDeck_NO_ETW=1）";
                return;
            }

            _thread = new Thread(Run) { IsBackground = true, Name = "SysDeck.EtwFps" };
            _thread.Start();
        }

        /// <summary>自己的进程号，缓存起来——Present 事件每秒几十上百个，不能每次都开一个 Process。</summary>
        private static readonly int SelfPid = Process.GetCurrentProcess().Id;

        public bool Ready => _ready;

        /// <summary>会话活着、而且最近 3 秒确实在收事件（说明这台机器上有人在通过 DXGI 出帧）。</summary>
        public bool Active => _ready && NowMs() - _lastEventMs < 3000;

        /// <summary>
        /// 最近一帧（Present 事件）离"现在"有多久，毫秒。这就是 ETW 把帧事件送到我们手上所花的延迟：
        /// 数再准，事件晚到多久观众就晚看多久，所以这个值要盯着。
        /// 只看帧事件——DXGI 还会发一堆资源类事件，用它们算会把这个数字美化得没有意义。
        /// </summary>
        public double LagMs
        {
            get
            {
                var last = _lastFrameMs;
                return last == double.MinValue ? -1 : NowMs() - last;
            }
        }

        /// <summary>ETW 会话是否已经跑起来 / 失败原因。</summary>
        public string Diag { get; private set; } = "启动中";

        /// <summary>这次运行里 ETW 丢过事件没有。丢了就说明读数偏小，不能装作没事。</summary>
        public bool Unreliable => Interlocked.Read(ref _lostTotal) > 0;

        public long EventsLost => Interlocked.Read(ref _lostTotal);

        /// <summary>
        /// 最近两秒内丢过事件。丢事件的那几秒读数是偏小的，宁可这秒显示 --，
        /// 也别把一个偏小的数当成"比小飞机准"报出去。
        /// </summary>
        public bool RecentlyLossy => NowMs() - _lostAtMs < 2000;

        /// <summary>事件直方图（任务名/操作名 → 条数），dump 时用来确认到底有哪些 Present 事件在发。</summary>
        public string HistogramText()
        {
            lock (_histGate)
            {
                var keys = new List<string>(_hist.Keys);
                keys.Sort(StringComparer.Ordinal);
                var sb = new System.Text.StringBuilder();
                foreach (var k in keys) sb.Append(k).Append('\t').Append(_hist[k]).AppendLine();
                return sb.ToString();
            }
        }

        /// <summary>取某个进程最近一秒的帧率；超过 3 秒没更新就当没有。</summary>
        public bool TryGetFps(int pid, out int fps) => _window.TryGet(pid, NowMs(), out fps);

        /// <summary>取某个进程最近 5 秒的 1% Low 帧率（最慢的帧累计占满 1% 时长，折算出来的帧率）。</summary>
        public bool TryGetLowFps(int pid, out int low) => _window.TryGetLow(pid, NowMs(), out low);

        /// <summary>当前帧率最高的几个进程。</summary>
        public List<KeyValuePair<int, int>> Top(int count) => _window.Top(NowMs(), count);

        private double NowMs() => _clock.Elapsed.TotalMilliseconds - _sessionStartMs;

        private void Run()
        {
            // 连续建不起来（会话名被占、权限不够、提供程序缺失……）就逐级退避，
            // 别每 5 秒重开一次会话——每次都会带起新线程和句柄。
            var failures = 0;
            var rebuilds = 0;

            while (!_stopping)
            {
                var got = 0;
                string? endReason = null;
                try
                {
                    StallWatch.Phase("启动·帧率会话");
                    // 会话名固定：同一台机器上只允许一个实例在数帧
                    using var session = new TraceEventSession(SessionName, null) { StopOnDispose = true, BufferSizeMB = BufferMb };
                    _session = session;

                    // 关键字给 0 = 这个提供程序的全量事件：Present 与 PresentMultiplaneOverlay
                    // 分属不同关键字，只挂 Present 那一个会漏掉 MPO/DirectFlip 的游戏（帧数偏低）。
                    session.EnableProvider(DxgiProvider, TraceEventLevel.Verbose, 0);

                    var parser = new DynamicTraceEventParser(session.Source);
                    parser.All += OnEvent;

                    // 不清窗口、不重置时间原点：会话重建期间保留上一秒读数，
                    // 新会话出帧后自然接上；过期进程由 FreshMs 判定淘汰。
                    // 以前每次重建都清窗口，DXGI 提供程序被抢占时 FPS 每 5 秒归零闪烁
                    if (_sessionStartMs == 0) _sessionStartMs = _clock.Elapsed.TotalMilliseconds;
                    // 事件时间戳相对本会话起点；加上偏移后与 NowMs() 同纪元，
                    // 重建前后的帧才能进同一个窗口
                    _tsOffsetMs = _clock.Elapsed.TotalMilliseconds - _sessionStartMs;
                    var gen = ++_gen;
                    _ready = true;
                    StallWatch.Phase("运行中");
                    Diag = "ETW 运行中";
                    Interlocked.Exchange(ref _events, 0);

                    var sampler = new Thread(() => SampleLoop(gen)) { IsBackground = true, Name = "SysDeck.EtwFpsSample" };
                    sampler.Start();

                    if (FlushEveryMs > 0)
                    {
                        var flusher = new Thread(() => FlushLoop(session, gen)) { IsBackground = true, Name = "SysDeck.EtwFpsFlush" };
                        flusher.Start();
                    }

                    session.Source.Process();   // 阻塞到会话结束
                    got = Volatile.Read(ref _events);
                }
                catch (Exception ex)
                {
                    endReason = ex.Message;
                    Diag = "ETW 失败：" + ex.Message;
                }
                finally
                {
                    _ready = false;
                    _session = null;
                    // 正常收到过帧就不清窗口（保留读数等重建接上）；一帧没收到才清，
                    // 免得把上个会话的陈旧读数一直挂着
                    if (Volatile.Read(ref _events) == 0) _window.Clear();
                }

                if (_stopping) break;

                rebuilds++;
                Diag = $"ETW 会话结束（第 {rebuilds} 次重建，收到 {got} 条事件"
                       + (endReason != null ? "，原因：" + endReason : "，正常返回") + "）";

                if (got > 0) failures = 0;
                else failures++;
                // 收到过帧的正常结束 1 秒就重建：赶在旧窗口 3 秒过期前接上，读数无缝；
                // 一帧没收到的失败路径才走逐级退避
                Thread.Sleep(failures == 0 ? 1000 : RetryDelay(failures));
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
            var tsMs = data.TimeStampRelativeMSec + _tsOffsetMs;   // 统一到首个会话纪元
            _lastEventMs = tsMs;

            var task = data.TaskName ?? string.Empty;
            var op = data.OpcodeName ?? string.Empty;

            // 认帧有两条路：任务名里带 Present 的 Start（正常情况），
            // 或者干脆是 Present_Start 这个 ID（提供程序清单没解析出来时任务名是空的，
            // 以前这种事件只喂给 dump、不进窗口，结果就是某些机器上帧率永远是 --）。
            var isFrame = (op == "Start" && task.IndexOf("Present", StringComparison.OrdinalIgnoreCase) >= 0)
                          || (int)data.ID == PresentStartId;
            if (!isFrame) return;

            var pid = data.ProcessID;
            if (pid <= 0) return;
            if (!CountSelf && pid == SelfPid) return;   // 自己窗体的重绘不算游戏帧

            _lastFrameMs = tsMs;  // 延迟只看"帧"事件，不被资源类事件带偏

            if (Raw != null)
            {
                var swap0 = SwapChainOf(data);
                Raw(new PresentRecord(data.TimeStampRelativeMSec, pid, (int)data.ID, task + "/" + op, swap0));

                // 直方图只有 dump/对拍要看：正常运行别为它每帧抢一次锁、写一次字典
                // （165fps × N 个进程，一天下来是几千万次没人读的计数）
                lock (_histGate)
                {
                    // 同一套事件名每秒上千次，键串缓存下来，别每帧拼一个新的（1773fps = 每秒 1773 次分配）
                    if (!_histKeyHit || !string.Equals(task, _histTask, StringComparison.Ordinal) ||
                        !string.Equals(op, _histOp, StringComparison.Ordinal) || (int)data.ID != _histId)
                    {
                        _histTask = task;
                        _histOp = op;
                        _histId = (int)data.ID;
                        _histKey = (task.Length == 0 ? "?" : task) + "/" + op + " #" + _histId;
                        _histKeyHit = true;
                    }

                    _hist.TryGetValue(_histKey, out var n);
                    _hist[_histKey] = n + 1;
                }
            }

            // swapChain 参数现在只给 dump 用，正常路径不必读 payload（省掉每帧一次字段查找）
            _window.Add(pid, 0, tsMs, out _);
        }

        /// <summary>
        /// 这条事件带的是哪个交换链。字段名和事件版本相关，第一次看到事件时探一次，
        /// 探不到就返回 0（退化成只按时间窗去重，不影响正常帧率）。
        /// </summary>
        private long SwapChainOf(TraceEvent data)
        {
            if (!_payloadProbed)
            {
                _payloadProbed = true;
                try
                {
                    foreach (var name in data.PayloadNames)
                    {
                        if (name.IndexOf("SwapChain", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        _swapField = name;
                        break;
                    }
                }
                catch
                {
                    // 拿不到 payload 名字就算了
                }
            }

            if (_swapField == null) return 0;
            try
            {
                var v = data.PayloadByName(_swapField);
                return v == null ? 0 : Convert.ToInt64(v);
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>定期把 ETW 缓冲区推给消费者：不清刷的话事件会在核里等到默认的 1 秒刷新点。</summary>
        private void FlushLoop(TraceEventSession session, int gen)
        {
            while (!_stopping && _ready && _gen == gen)
            {
                Thread.Sleep(FlushEveryMs);
                try { session.Flush(); } catch { /* 会话正在关，下一轮自然退出 */ }
            }
        }

        private void SampleLoop(int gen)
        {
            while (!_stopping && _ready && _gen == gen)
            {
                Thread.Sleep(1000);

                _window.Prune(NowMs());

                // 丢事件 = 每一秒都在少算帧，这种时候宁可承认不可靠，
                // 也不能安静地显示一个偏小的数（这是"没小飞机准"最常见的来源）
                try
                {
                    var lost = _session?.EventsLost ?? 0;
                    if (lost > _lostLast)
                    {
                        var delta = lost - _lostLast;
                        _lostLast = lost;
                        _lostAtMs = NowMs();
                        Interlocked.Add(ref _lostTotal, delta);
                        Diag = $"ETW 丢事件 {delta} 条（累计 {EventsLost}）";
                    }
                }
                catch
                {
                    // 会话正在重建时读不到，下一轮再说
                }
            }
        }

        public void Dispose()
        {
            _stopping = true;

            try { _session?.Dispose(); } catch { /* 退出时关不掉就算了 */ }
            try { _thread?.Join(1200); } catch { /* 同上 */ }
        }
    }
}
