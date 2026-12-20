using System;
using System.Windows.Forms;

namespace SysDeck.Core
{
    /// <summary>
    /// 游戏内 OSD 的出口：把主窗给的一行行文字塞进 RTSS 共享内存，由 RTSS 在游戏自己那一帧里画。
    /// 我们这边不注入、不加钩子、不碰游戏进程——所以独占全屏也能显示，而风险就等于"装了个 RTSS"。
    ///
    /// 没装 RTSS / RTSS 没启动时：每秒试一次打开共享内存，打不开就静默不动，绝不打扰桌面功能。
    /// </summary>
    internal sealed class OsdService : IDisposable
    {
        private readonly RtssOsd _rtss = new();
        private readonly Func<string[]> _lines;
        private readonly Timer _timer;

        /// <summary>上次写进去的文字：内容没变就不重复写，少抢 RTSS 的 busy 锁。</summary>
        private string _last = string.Empty;

        public OsdService(Func<string[]> lines)
        {
            _lines = lines;

            _timer = new Timer { Interval = 1000 };
            _timer.Tick += (_, _) => Push();
        }

        /// <summary>OSD 总开关（设置里的那一项）。</summary>
        public bool Enabled { get; private set; }

        /// <summary>共享内存已经握在手里 = RTSS 在跑并且认了我们这块 OSD。</summary>
        public bool Connected => _rtss.Ready;

        public void SetEnabled(bool on)
        {
            if (Enabled == on) return;
            Enabled = on;
            _last = string.Empty;

            if (on)
            {
                _timer.Start();
                Push();
            }
            else
            {
                _timer.Stop();
                _rtss.Clear();
            }
        }

        /// <summary>每秒一拍：没连上就先试着连，连上再把当前这几行写进去。</summary>
        public void Push()
        {
            if (!Enabled) return;

            if (!_rtss.Ready) _rtss.EnsureOpen();
            if (!_rtss.Ready) return;

            string text;
            try
            {
                var lines = _lines();
                text = lines == null ? string.Empty : string.Join("\n", lines);
            }
            catch
            {
                return;
            }

            if (text == _last) return;
            _last = text;
            _rtss.Update(text);
        }

        /// <summary>设置页要显示一行状态时用：没开 / 没连上 / 正在写。</summary>
        public string Status => !Enabled ? "已关闭" : _rtss.Ready ? "已连上 RTSS，写入中" : "未检测到 RTSS";

        public void Dispose()
        {
            _timer.Stop();
            _timer.Dispose();
            _rtss.Dispose();
        }
    }
}
