using System;
using System.Net.NetworkInformation;
using System.Threading;

namespace SysDeck.Core
{
    /// <summary>
    /// 网络延迟：每秒 ICMP 探一次公网 DNS（223.5.5.5），取往返时间。
    /// 放到后台线程跑，界面线程只读结果，绝不会因为一次超时把窗口卡住。
    /// </summary>
    public sealed class LatencyMonitor : IDisposable
    {
        /// <summary>测试目标，写死一个稳定的公网 DNS，和游戏里"网络延迟"的感受最接近。</summary>
        public const string Target = "223.5.5.5";

        private const int TimeoutMs = 900;

        private readonly Thread _thread;
        private volatile bool _stopping;
        private int _lastMs = -1;

        public LatencyMonitor()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "SysDeck.Ping" };
            _thread.Start();
        }

        /// <summary>最近一次往返时间（毫秒）；-1 表示超时或还没测出来。</summary>
        public int Ms => _lastMs;

        private void Loop()
        {
            using var ping = new Ping();

            while (!_stopping)
            {
                var value = -1;
                try
                {
                    var reply = ping.Send(Target, TimeoutMs);
                    if (reply != null && reply.Status == IPStatus.Success)
                        value = (int)Math.Round((double)reply.RoundtripTime);
                }
                catch
                {
                    value = -1;
                }

                _lastMs = value;

                // 分几次睡，退出时不用干等满一秒
                for (var i = 0; i < 10 && !_stopping; i++) Thread.Sleep(100);
            }
        }

        public void Dispose()
        {
            _stopping = true;
            try { _thread.Join(400); } catch { /* 退出时等不到就算了 */ }
        }
    }
}