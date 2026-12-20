using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SysDeck.Core
{
    /// <summary>
    /// 往 RTSS 共享内存里写 OSD 文字（游戏内显示由 RTSS 自己绘制）。
    /// 按 RTSS 自带 SDK 的 RTSSSharedMemory.h（v2.x）实现：
    ///   头部 dwOSDEntrySize@20 / dwOSDArrOffset@24 / dwOSDArrSize@28 / dwOSDFrame@32 / dwBusy@36
    ///   槽内 szOSD@0(256) / szOSDOwner@256(256) / szOSDEx@512(4096)
    /// 只占 1 号及以后的槽，不碰 0 号（0 号留给 RTSS 自己的 OSD）。
    /// RTSS 没装 / 没启动时静默降级；只写共享内存、不碰游戏进程。
    /// </summary>
    internal sealed class RtssOsd : IDisposable
    {
        private const string MapName = "RTSSSharedMemoryV2";
        private const uint FileMapAllAccess = 0x000F001F;
        private const uint FileMapWrite = 0x00000002;
        private const string OwnerName = "SysDeck";

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenFileMapping(uint desiredAccess, bool inheritHandle, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr MapViewOfFile(IntPtr fileMapping, uint desiredAccess, uint offsetHigh, uint offsetLow, UIntPtr bytesToMap);

        [DllImport("kernel32.dll")]
        private static extern bool UnmapViewOfFile(IntPtr baseAddress);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        private static readonly Encoding Ansi = Encoding.GetEncoding(28591);

        private IntPtr _map = IntPtr.Zero;
        private IntPtr _view = IntPtr.Zero;
        private int _entryOffset;
        private int _entrySize;
        private int _slot = -1;

        /// <summary>共享内存已经握在手里，可以写了。</summary>
        public bool Ready => _view != IntPtr.Zero && _slot >= 0;

        /// <summary>没连上就试着连一次：RTSS 后启动也能自己接上。</summary>
        public bool EnsureOpen()
        {
            if (Ready) return true;
            if (_view != IntPtr.Zero) return false;   // 映射开着但没抢到槽，下一秒再试

            try
            {
                _map = OpenFileMapping(FileMapAllAccess, false, MapName);
                if (_map == IntPtr.Zero) _map = OpenFileMapping(FileMapWrite, false, MapName);
                if (_map == IntPtr.Zero) return false;

                _view = MapViewOfFile(_map, FileMapWrite, 0, 0, UIntPtr.Zero);
                if (_view == IntPtr.Zero) { ReleaseMapping(); return false; }

                var sig = Marshal.ReadInt32(_view, 0);
                var version = Marshal.ReadInt32(_view, 4);
                if (sig != 0x53535452 && sig != 0x52545353) { ReleaseMapping(); return false; }
                if (version < 0x00020000) { ReleaseMapping(); return false; }

                _entrySize = Marshal.ReadInt32(_view, 20);
                var arrOffset = Marshal.ReadInt32(_view, 24);
                var arrSize = Marshal.ReadInt32(_view, 28);
                if (_entrySize <= 0 || _entrySize > 4_000_000 || arrOffset <= 0 || arrSize <= 1)
                {
                    ReleaseMapping();
                    return false;
                }

                // 从 1 号槽开始找空位（0 号留给 RTSS 自己）
                for (var i = 1; i < arrSize; i++)
                {
                    var e = arrOffset + i * _entrySize;
                    var owner = ReadString(e + 256, 256);
                    if (owner.Length == 0 || owner == OwnerName)
                    {
                        _slot = i;
                        _entryOffset = e;
                        break;
                    }
                }

                if (_slot < 0) { ReleaseMapping(); return false; }

                WriteString(_entryOffset + 256, 256, OwnerName);
                return true;
            }
            catch
            {
                ReleaseMapping();
                return false;
            }
        }

        public void Update(string text)
        {
            if (!EnsureOpen() || string.IsNullOrEmpty(text)) return;

            try
            {
                var busy = 0;
                while ((Marshal.ReadInt32(_view, 36) & 1) != 0 && busy < 60)
                {
                    System.Threading.Thread.Sleep(2);
                    busy++;
                }

                Marshal.WriteInt32(_view, 36, 1);

                // szOSD 只有 256 字节，装多行会截断；szOSDEx 有 4KB，RTSS 7 认这个
                WriteString(_entryOffset + 512, 4096, text);
                WriteString(_entryOffset, 256, text);
                WriteString(_entryOffset + 256, 256, OwnerName);

                Marshal.WriteInt32(_view, 36, 0);

                // OSD 帧号 +1：叫 RTSS 立刻重画，不用等它自己的节拍
                Marshal.WriteInt32(_view, 32, Marshal.ReadInt32(_view, 32) + 1);
            }
            catch
            {
                // 写失败就当 RTSS 走了：松开映射，下一秒重连
                _slot = -1;
                _entryOffset = 0;
                ReleaseMapping();
            }
        }

        public void Clear()
        {
            if (!Ready) return;

            try
            {
                Marshal.WriteInt32(_view, 36, 1);
                WriteString(_entryOffset, 256, "");
                WriteString(_entryOffset + 512, 4096, "");
                WriteString(_entryOffset + 256, 256, "");
                Marshal.WriteInt32(_view, 36, 0);
                Marshal.WriteInt32(_view, 32, Marshal.ReadInt32(_view, 32) + 1);
            }
            catch
            {
                // 清不掉也无所谓
            }

            _slot = -1;
        }

        private void ReleaseMapping()
        {
            if (_view != IntPtr.Zero) { UnmapViewOfFile(_view); _view = IntPtr.Zero; }
            if (_map != IntPtr.Zero) { CloseHandle(_map); _map = IntPtr.Zero; }
        }

        private string ReadString(int offset, int max)
        {
            var bytes = new byte[max];
            Marshal.Copy(IntPtr.Add(_view, offset), bytes, 0, max);
            var len = Array.IndexOf(bytes, (byte)0);
            if (len < 0) len = max;
            return Ansi.GetString(bytes, 0, len);
        }

        private void WriteString(int offset, int max, string text)
        {
            var bytes = new byte[max];
            var src = Ansi.GetBytes(text ?? string.Empty);
            Array.Copy(src, bytes, Math.Min(src.Length, max - 1));
            Marshal.Copy(bytes, 0, IntPtr.Add(_view, offset), max);
        }

        public void Dispose()
        {
            if (Ready) Clear();
            ReleaseMapping();
        }
    }
}
