using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SysDeck.Core
{
    /// <summary>
    /// 空闲时把自己的工作集交还系统（就是 Mem Reduct 那个 EmptyWorkingSet）。
    /// 注意这是"让号漂亮"的一步：页面被换到待机列表，任务管理器里的内存会明显变小，
    /// 真正占着的私有内存不变，下次点开面板会重新换页回来。所以只在界面全关、闲置时做。
    /// </summary>
    internal static class WorkingSetTrim
    {
        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EmptyWorkingSet(IntPtr process);

        public static bool Trim()
        {
            try
            {
                return EmptyWorkingSet(Process.GetCurrentProcess().Handle);
            }
            catch
            {
                return false;
            }
        }
    }
}
