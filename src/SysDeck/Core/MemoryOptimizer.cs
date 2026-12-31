using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SysDeck.Core
{
    /// <summary>
    /// 内存优化：系统缓存页（待机 / 已修改 / 文件缓存）+ 单个进程工作集。
    /// 全部走 Windows 原生接口；释放量用「真正空闲页」前后差值衡量，不拿待机内存冒充空闲。
    /// </summary>
    public static class MemoryOptimizer
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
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

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES
        {
            public LUID Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID_AND_ATTRIBUTES Privilege;
        }

        private const int SePrivilegeEnabled = 0x00000002;
        private const int TokenAdjustPrivileges = 0x0020;
        private const int TokenQuery = 0x0008;

        private const int SystemMemoryListInformation = 0x50;
        private const int MemoryEmptyWorkingSets = 2;       // 一条命令清掉所有进程的工作集
        private const int MemoryFlushModifiedList = 3;
        private const int MemoryPurgeStandbyList = 4;
        private const int MemoryPurgeLowPriorityStandbyList = 5;   // 枚举值 5；6 是 MemoryCommandMax 哨兵

        /// <summary>注册表缓存回收（Win8.1 起支持，老系统返回非 0，调用方直接忽略）。</summary>
        private const int SystemRegistryReconciliationInformation = 155;

        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const uint ProcessSetQuota = 0x0100;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

        [DllImport("ntdll.dll")]
        private static extern int NtSetSystemInformation(int infoClass, IntPtr info, int length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetSystemFileCacheSize(IntPtr minimum, IntPtr maximum, int flags);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EmptyWorkingSet(IntPtr process);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string? system, string name, out LUID luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll,
            ref TOKEN_PRIVILEGES newState, int bufferLength, IntPtr previousState, IntPtr returnLength);

        public static ulong FreeBytes()
        {
            var status = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref status) ? status.AvailPhys : 0;
        }

        /// <summary>启用清理需要的三个特权：性能计数、配额、调试（用于打开其它进程）。</summary>
        public static void PreparePrivileges()
        {
            EnablePrivilege("SeProfileSingleProcessPrivilege");
            EnablePrivilege("SeIncreaseQuotaPrivilege");
            EnablePrivilege("SeDebugPrivilege");
        }

        /// <summary>
        /// 一条命令清掉全机所有进程（含系统进程）的工作集，闲置页先进待机列表，
        /// 之后清待机列表才算真正回到空闲。比逐个 EmptyWorkingSet 省事也更彻底。
        /// </summary>
        public static bool PurgeAllWorkingSets()
        {
            PreparePrivileges();
            return Purge(MemoryEmptyWorkingSets) == 0;
        }

        /// <summary>回收注册表缓存（Win8.1+）。失败就当系统不支持，不算错误。</summary>
        public static bool PurgeRegistryCache()
        {
            PreparePrivileges();
            try { return NtSetSystemInformation(SystemRegistryReconciliationInformation, IntPtr.Zero, 0) == 0; }
            catch { return false; }
        }

        /// <summary>把系统级缓存页交还给空闲列表。返回是否全部命令下发成功。</summary>
        public static bool PurgeSystemCaches(bool standby, bool modified, bool fileCache)
        {
            PreparePrivileges();
            var ok = true;

            // 顺序照 Mem Reduct：先缩文件缓存（系统工作集），再写回脏页，最后清待机列表。
            // 先把页推到待机、再清待机，这些页才真的回到空闲列表。
            if (fileCache)
            {
                try { SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0); }
                catch { ok = false; }
            }

            if (modified) ok &= Purge(MemoryFlushModifiedList) == 0;
            if (standby)
            {
                // 低优先待机列表老系统/精简系统可能没有，失败不计入 ok；
                // 真正决定成败的是下面的 MemoryPurgeStandbyList
                Purge(MemoryPurgeLowPriorityStandbyList);
                ok &= Purge(MemoryPurgeStandbyList) == 0;
            }

            return ok;
        }

        /// <summary>修剪单个进程的工作集（EmptyWorkingSet）。</summary>
        public static bool TrimProcess(int processId, out long workingSetBefore)
        {
            workingSetBefore = 0;
            var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessSetQuota, false, processId);
            if (handle == IntPtr.Zero) return false;

            try
            {
                using var process = Process.GetProcessById(processId);
                workingSetBefore = process.WorkingSet64;
            }
            catch
            {
                // 拿不到工作集不影响修剪
            }

            try
            {
                return EmptyWorkingSet(handle);
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        /// <summary>
        /// 自检用开关：为 true 时两个优化入口都只走流程、不真动手。
        /// 自检不该真清用户的工作集和系统缓存（会让别的程序重新从磁盘读），
        /// 但界面上的"加速中→加速完成"流程仍然照常走完，断言照样能测。
        /// </summary>
        internal static bool DryRun;

        /// <summary>旧接口：清全机工作集 + 系统缓存，返回（优化前空闲, 优化后空闲）字节。</summary>
        public static (ulong before, ulong after) Optimize()
        {
            var before = FreeBytes();
            if (DryRun)
            {
                System.Threading.Thread.Sleep(200);   // 保留一点耗时，别让"加速中"一闪而过
                return (before, before);
            }

            // 先把各进程的闲置页推出来，再清系统缓存和待机列表，回收量才明显
            PurgeAllWorkingSets();
            PurgeSystemCaches(true, true, true);
            PurgeRegistryCache();
            System.Threading.Thread.Sleep(500);
            var after = FreeBytes();
            return (before, after);
        }

        /// <summary>
        /// 阈值自动清理用，口径照 Mem Reduct 默认勾选：全机进程工作集 + 系统文件缓存 +
        /// 低优先待机列表 + 注册表缓存。不清完整待机列表、不 flush 修改页（Mem Reduct 自动清理
        /// 默认也排除这两项，怕短暂卡顿）。旧版只清待机+文件缓存，待机不计入占用率，清完百分比不动。
        /// </summary>
        public static (ulong before, ulong after) AutoClean()
        {
            var before = FreeBytes();
            if (DryRun) return (before, before);

            PurgeAllWorkingSets();
            PurgeSystemCaches(false, false, true);
            Purge(MemoryPurgeLowPriorityStandbyList);
            PurgeRegistryCache();
            System.Threading.Thread.Sleep(400);
            return (before, FreeBytes());
        }

        /// <summary>
        /// 小火箭深度加速专用：全机工作集修剪 + 三项系统缓存 + 注册表缓存。
        /// 内存优化页勾系统缓存不该连带修剪没勾选的进程，
        /// 后台自动清理走 AutoClean（Mem Reduct 默认口径）。
        /// </summary>
        /// <param name="light">游戏模式：只走轻口径（同 AutoClean 范围），
        /// 不清完整待机、不 flush 修改页，免得游戏里卡一下。非游戏保持重口径。</param>
        public static void DeepBoost(bool light = false)
        {
            if (DryRun) { System.Threading.Thread.Sleep(300); return; }
            PreparePrivileges();
            PurgeAllWorkingSets();
            if (light)
            {
                PurgeSystemCaches(false, false, true);
                Purge(MemoryPurgeLowPriorityStandbyList);
            }
            else
            {
                PurgeSystemCaches(true, true, true);
            }
            PurgeRegistryCache();
        }

        /// <summary>
        /// 内存优化页：只修剪勾选的进程（页面进入待机列表），再按勾选清空待机/已修改/文件缓存，
        /// 这样这些页面才是真正回到空闲列表。没勾选的进程一律不动，
        /// 所以释放量会比小火箭深度加速小，这是预期行为。
        /// </summary>
        public static TrimResult OptimizeAll(IEnumerable<int> processIds, bool standby, bool modified, bool fileCache)
        {
            if (DryRun)
            {
                System.Threading.Thread.Sleep(300);
                var dry = FreeBytes();
                return new TrimResult { FreeBefore = dry, FreeAfter = dry };
            }

            PreparePrivileges();

            var result = new TrimResult { FreeBefore = FreeBytes() };
            var trimmedWorkingSet = 0L;

            foreach (var id in processIds)
            {
                long before;
                if (TrimProcess(id, out before))
                {
                    result.TrimmedCount++;
                    trimmedWorkingSet += before;
                }
                else
                {
                    result.FailedCount++;
                }
            }

            if (standby || modified || fileCache)
            {
                PurgeSystemCaches(standby, modified, fileCache);
                PurgeRegistryCache();
            }

            System.Threading.Thread.Sleep(700);
            result.FreeAfter = FreeBytes();
            result.TrimmedWorkingSet = trimmedWorkingSet;
            result.FreedBytes = result.FreeAfter > result.FreeBefore
                ? (long)(result.FreeAfter - result.FreeBefore)
                : 0;
            return result;
        }

        private static int Purge(int command)
        {
            var ptr = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                Marshal.WriteInt32(ptr, command);
                return NtSetSystemInformation(SystemMemoryListInformation, ptr, sizeof(int));
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        private static void EnablePrivilege(string name)
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
                return;

            try
            {
                if (!LookupPrivilegeValue(null, name, out var luid)) return;

                var privileges = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Privilege = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = SePrivilegeEnabled }
                };

                AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                CloseHandle(token);
            }
        }
    }

    public sealed class TrimResult
    {
        public int TrimmedCount { get; set; }
        public int FailedCount { get; set; }
        public long TrimmedWorkingSet { get; set; }
        public ulong FreeBefore { get; set; }
        public ulong FreeAfter { get; set; }
        public long FreedBytes { get; set; }
    }
}


