using System;

namespace SysDeck.Core
{
    /// <summary>SysPilot 核心模块依赖的两个小工具，保持移植代码零改动。</summary>
    internal static class Num
    {
        public static double Clamp(double value, double min, double max) =>
            value < min ? min : value > max ? max : value;

        public static int TickMs => Environment.TickCount;
    }
}
