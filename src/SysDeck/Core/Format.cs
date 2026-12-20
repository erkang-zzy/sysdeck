using System;

namespace SysDeck.Core
{
    /// <summary>统一的大小格式化：按数量级自动选 KB / MB / GB，不出现「2045.7 MB」这种该进位却没进位的写法。</summary>
    public static class Format
    {
        public static string Bytes(long bytes)
        {
            if (bytes <= 0) return "0 KB";

            var kb = bytes / 1024d;
            if (kb < 1024d) return kb < 10d ? $"{kb:0.0} KB" : $"{kb:0} KB";

            var mb = kb / 1024d;
            if (mb < 1024d) return mb < 10d ? $"{mb:0.00} MB" : $"{mb:0.0} MB";

            var gb = mb / 1024d;
            return $"{gb:0.00} GB";
        }

        public static string Bytes(ulong bytes) => Bytes((long)bytes);

        public static string Percent(float pct) => $"{pct:0}%";
    }
}


