using System;
using System.Threading.Tasks;

namespace SysDeck.Core
{
    /// <summary>
    /// 深度清理：全机工作集 → 文件缓存 → 已修改页 → 待机列表 → 注册表缓存。
    /// 自动档同样走深度（用户决策 D5），但只在非全屏、内存过阈值、距上次满 5 分钟时触发。
    /// </summary>
    public sealed class Cleaner
    {
        private readonly object _lock = new object();
        private DateTime _lastRun = DateTime.MinValue;

        public DateTime LastRun { get { lock (_lock) return _lastRun; } }
        public bool Running { get; private set; }

        public bool ShouldAutoRun(double ramPercent, int threshold)
        {
            if (Running) return false;
            if (ramPercent < threshold) return false;
            if ((DateTime.Now - LastRun).TotalMinutes < 5) return false;
            if (Fullscreen.ForegroundIsFullscreen()) return false;
            return true;
        }

        /// <summary>手动/自动共用：返回释放字节数（以真正空闲页差值计）。</summary>
        public long DeepClean()
        {
            lock (_lock)
            {
                if (Running) return 0;
                Running = true;
            }

            try
            {
                var before = MemoryOptimizer.FreeBytes();

                MemoryOptimizer.PurgeAllWorkingSets();
                MemoryOptimizer.PurgeSystemCaches(true, true, true);
                MemoryOptimizer.PurgeRegistryCache();

                System.Threading.Thread.Sleep(600);

                var after = MemoryOptimizer.FreeBytes();
                lock (_lock) _lastRun = DateTime.Now;

                return after > before ? (long)(after - before) : 0;
            }
            finally
            {
                lock (_lock) Running = false;
            }
        }

        public Task<long> DeepCleanAsync() => Task.Run(() => DeepClean());

        /// <summary>弹层里显示的"可释放"估算：待机 + 已修改 + 文件缓存。</summary>
        public static long ReleasableBytes(MemoryStats stats) =>
            stats.StandbyBytes + stats.ModifiedBytes + stats.FileCacheBytes;
    }
}
