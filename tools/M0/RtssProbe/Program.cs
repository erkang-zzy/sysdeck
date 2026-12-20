using System.Runtime.InteropServices;
using System.Text;

namespace RtssProbe;

// RTSS 共享内存探针：按 RTSS 7.3.7 自带 SDK 的 RTSSSharedMemory.h 实现。
// 只抢 1 号及以后的 OSD 槽位（0 号留给 RTSS/Afterburner），写 szOSDEx 后 dwOSDFrame++。
internal static class Program
{
    private const string MapName = "RTSSSharedMemoryV2";
    private const uint FileMapAllAccess = 0x000F001F;
    private const uint FileMapWrite = 0x00000002;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenFileMapping(uint desiredAccess, bool inheritHandle, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(IntPtr fileMapping, uint desiredAccess, uint offsetHigh, uint offsetLow, UIntPtr bytesToMap);

    [DllImport("kernel32.dll")]
    private static extern bool UnmapViewOfFile(IntPtr baseAddress);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private static int RInt(IntPtr b, int off) => Marshal.ReadInt32(b, off);
    private static void WInt(IntPtr b, int off, int v) => Marshal.WriteInt32(b, off, v);

    private static string RStr(IntPtr b, int off, int max)
    {
        var bytes = new byte[max];
        Marshal.Copy(IntPtr.Add(b, off), bytes, 0, max);
        var len = Array.IndexOf(bytes, (byte)0);
        if (len < 0) len = max;
        return Encoding.Latin1.GetString(bytes, 0, len);
    }

    private static void WStr(IntPtr b, int off, int max, string s)
    {
        var bytes = new byte[max];
        var src = Encoding.Latin1.GetBytes(s ?? "");
        Array.Copy(src, bytes, Math.Min(src.Length, max - 1));
        Marshal.Copy(bytes, 0, IntPtr.Add(b, off), max);
    }

    private static void Dump(IntPtr p, int count)
    {
        var bytes = new byte[count];
        Marshal.Copy(p, bytes, 0, count);
        for (var row = 0; row < count; row += 16)
        {
            var hex = new StringBuilder();
            var asc = new StringBuilder();
            for (var i = row; i < Math.Min(row + 16, count); i++)
            {
                hex.Append(bytes[i].ToString("X2")).Append(' ');
                asc.Append(bytes[i] >= 32 && bytes[i] < 127 ? (char)bytes[i] : '.');
            }
            Console.WriteLine("  " + row.ToString("X4") + "  " + hex.ToString().PadRight(48) + " " + asc);
        }
    }

    private static int Main(string[] args)
    {
        var seconds = 20;
        var text = "SysDeck OSD link OK | CPU 23% 62C | GPU 41% 68C | RAM 58% | NET up 1.2M down 4.5M";
        var clear = false;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--seconds" && i + 1 < args.Length) seconds = int.Parse(args[++i]);
            else if (args[i] == "--text" && i + 1 < args.Length) text = args[++i];
            else if (args[i] == "--clear") clear = true;
        }

        var h = OpenFileMapping(FileMapAllAccess, false, MapName);
        if (h == IntPtr.Zero) h = OpenFileMapping(FileMapWrite, false, MapName);
        if (h == IntPtr.Zero)
        {
            Console.WriteLine("FAIL open mapping, win32=" + Marshal.GetLastWin32Error());
            return 2;
        }

        var p = MapViewOfFile(h, FileMapWrite, 0, 0, UIntPtr.Zero);
        if (p == IntPtr.Zero)
        {
            Console.WriteLine("FAIL map view, win32=" + Marshal.GetLastWin32Error());
            CloseHandle(h);
            return 3;
        }

        try
        {
            var sig = RInt(p, 0);
            var ver = RInt(p, 4);
            if (sig != 0x53535452 && sig != 0x52545353)
            {
                Dump(p, 64);
                Console.WriteLine("FAIL signature=0x" + sig.ToString("X8") + " version=0x" + ver.ToString("X8"));
                return 4;
            }
            if (sig == 0x52545353)
                Console.WriteLine("note: signature is byte-swapped 'SSTR' (compiler char order), continuing");

            var osdEntrySize = RInt(p, 20);
            var osdArrOffset = RInt(p, 24);
            var osdArrSize = RInt(p, 28);
            var osdFrame = RInt(p, 32);

            Console.WriteLine("signature=RTSS version=" + (ver >> 16) + "." + (ver & 0xFFFF));
            Console.WriteLine("osd: offset=" + osdArrOffset + " size=" + osdArrSize + " entry=" + osdEntrySize + " frame=" + osdFrame);

            for (var i = 0; i < osdArrSize; i++)
            {
                var e = osdArrOffset + i * osdEntrySize;
                var owner = RStr(p, e + 256, 256);
                var s = RStr(p, e + 512, 4096);
                Console.WriteLine("  slot[" + i + "] owner='" + owner + "' textLen=" + s.Length);
            }

            var slot = -1;
            for (var i = 1; i < osdArrSize; i++)
            {
                var e = osdArrOffset + i * osdEntrySize;
                var owner = RStr(p, e + 256, 256);
                if (owner.Length == 0 || owner == "SysDeck") { slot = i; break; }
            }

            if (slot < 0)
            {
                Console.WriteLine("FAIL no free slot");
                return 5;
            }

            var entry = osdArrOffset + slot * osdEntrySize;
            Console.WriteLine("using slot " + slot + " at " + entry);

            if (clear)
            {
                WStr(p, entry, osdEntrySize, "");
                WStr(p, entry + 256, 256, "");
                WInt(p, 32, RInt(p, 32) + 1);
                Console.WriteLine("cleared");
                return 0;
            }

            WStr(p, entry + 256, 256, "SysDeck");

            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            var tick = 0;
            while (DateTime.UtcNow < deadline)
            {
                tick++;
                var line = text + " | t" + tick;

                // v2.14+ 用 dwBusy 的 bit0 做 OSD 刷新锁；这里只做单写者保护，占用时间极短。
                var busyWait = 0;
                while ((RInt(p, 36) & 1) != 0 && busyWait < 100)
                {
                    Thread.Sleep(2);
                    busyWait++;
                }
                WInt(p, 36, 1);

                WStr(p, entry + 512, 4096, line);
                WStr(p, entry, 256, line.Length > 255 ? line[..255] : line);

                WInt(p, 36, 0);
                WInt(p, 32, RInt(p, 32) + 1);

                Console.WriteLine("write t" + tick + " frame=" + RInt(p, 32) + " len=" + line.Length);
                Thread.Sleep(500);
            }

            WStr(p, entry, osdEntrySize, "");
            WStr(p, entry + 256, 256, "");
            WInt(p, 32, RInt(p, 32) + 1);
            Console.WriteLine("done, slot released");
            return 0;
        }
        finally
        {
            UnmapViewOfFile(p);
            CloseHandle(h);
        }
    }
}
