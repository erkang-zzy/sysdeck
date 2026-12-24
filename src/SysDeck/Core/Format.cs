using System;
using System.Globalization;

namespace SysDeck.Core
{
    /// <summary>统一的大小格式化：按数量级自动选 KB / MB / GB，不出现「2045.7 MB」这种该进位却没进位的写法。</summary>
    public static class Format
    {
        // 全部走不变文化：以前直接用插值，德语/法语系统上小数点会变成逗号，
        // 长条上就出现「1,5 KB」这种和 UI 其它数字不一致的写法。
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Bytes(long bytes)
        {
            if (bytes <= 0) return "0 KB";

            var kb = bytes / 1024d;
            if (kb < 1024d) return (kb < 10d ? kb.ToString("0.0", Inv) : kb.ToString("0", Inv)) + " KB";

            var mb = kb / 1024d;
            if (mb < 1024d) return (mb < 10d ? mb.ToString("0.00", Inv) : mb.ToString("0.0", Inv)) + " MB";

            var gb = mb / 1024d;
            return gb.ToString("0.00", Inv) + " GB";
        }

        public static string Bytes(ulong bytes) => Bytes((long)bytes);

        public static string Percent(float pct) => pct.ToString("0", Inv) + "%";
    }
}
