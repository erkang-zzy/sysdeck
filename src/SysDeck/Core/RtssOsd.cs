using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SysDeck.Core
{
    /// <summary>
    /// 往 RTSS 共享内存里写一行 OSD 文字（游戏内显示由 RTSS 自己绘制）。
    /// 按 RTSS 7.3.7 自带 SDK 的 RTSSSharedMemory.h 实现；只占 1 号及以后的槽，不碰 0 号。
    /// RTSS 没装 / 没启动时静默降级，不影响桌面功能。
    /// </summary>
    internal sealed class RtssOsd : IDisposable
    {
        private const string MapName = "RTSSSharedMemoryV2";
        private const uint FileMapAllAccess = 0x000F001F;
        private const uint FileMapWrite = 0x00000002;
        private const int EntrySize = 299520;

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
        private int _entrySize = EntrySize;
        private int _slot = -1;

        public bool Ready => _view != IntPtr.Zero && _slot >= 0;

        public RtssOsd()
        {
            try
            {
                _map = OpenFileMapping(FileMapAllAccess, false, MapName);
                if (_map == IntPtr.Zero) _map = OpenFileMapping(FileMapWrite, false, MapName);
                if (_map == IntPtr.Zero) return;

                _view = MapViewOfFile(_map, FileMapWrite, 0, 0, UIntPtr.Zero);
                if (_view == IntPtr.Zero) return;

                var sig = Marshal.ReadInt32(_view, 0);
                var version = Marshal.ReadInt32(_view, 4);
                if (sig != 0x53535452 && sig != 0x52545353) { Release(); return; }
                if (version < 0x00020000) { Release(); return; }

                _entrySize = Marshal.ReadInt32(_view, 20);
                var arrOffset = Marshal.ReadInt32(_view, 24);
                var arrSize = Marshal.ReadInt32(_view, 28);
                if (_entrySize <= 0 || _entrySize > 4_000_000 || arrOffset <= 0 || arrSize <= 0) { Release(); return; }

                for (var i = 1; i < arrSize; i++)
                {
                    var e = arrOffset + i * _entrySize;
                    var owner = ReadString(e + 256, 256);
                    if (owner.Length == 0 || owner == "SysDeck")
                    {
                        _slot = i;
                        _entryOffset = e;
                        break;
                    }
                }

                if (_slot >= 0) WriteString(_entryOffset + 256, 256, "SysDeck");
            }
            catch
            {
                Release();
            }
        }

        public void Update(string text)
        {
            if (!Ready || string.IsNullOrEmpty(text)) return;

            try
            {
                var busy = 0;
                while ((Marshal.ReadInt32(_view, 36) & 1) != 0 && busy < 60)
                {
                    System.Threading.Thread.Sleep(2);
                    busy++;
                }
                Marshal.WriteInt32(_view, 36, 1);

                WriteString(_entryOffset + 512, 4096, text);
                WriteString(_entryOffset, _entrySize, text);

                Marshal.WriteInt32(_view, 36, 0);
                Marshal.WriteInt32(_view, 32, Marshal.ReadInt32(_view, 32) + 1);
            }
            catch
            {
                // 写失败就当 RTSS 走了，不打断 UI
            }
        }

        public void Clear()
        {
            if (!Ready) return;
            try
            {
                WriteString(_entryOffset, _entrySize, "");
                WriteString(_entryOffset + 256, 256, "");
                Marshal.WriteInt32(_view, 32, Marshal.ReadInt32(_view, 32) + 1);
            }
            catch { }
            _slot = -1;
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
            var src = Ansi.GetBytes(text ?? "");
            Array.Copy(src, bytes, Math.Min(src.Length, max - 1));
            Marshal.Copy(bytes, 0, IntPtr.Add(_view, offset), max);
        }

        private void Release()
        {
            if (_view != IntPtr.Zero) { UnmapViewOfFile(_view); _view = IntPtr.Zero; }
            if (_map != IntPtr.Zero) { CloseHandle(_map); _map = IntPtr.Zero; }
            _slot = -1;
        }

        public void Dispose()
        {
            if (Ready) Clear();
            Release();
        }
    }
}
