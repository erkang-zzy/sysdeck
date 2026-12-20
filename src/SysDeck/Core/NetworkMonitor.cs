using System;
using System.Net.NetworkInformation;

namespace SysDeck.Core
{
    /// <summary>网速采样：累加各活动网卡的收发字节数做差值，不依赖性能计数器语言环境。</summary>
    public sealed class NetworkMonitor
    {
        private long _lastReceived;
        private long _lastSent;
        private long _lastTicks;

        public double DownBytesPerSec { get; private set; }
        public double UpBytesPerSec { get; private set; }
        public bool HasData { get; private set; }

        public NetworkMonitor()
        {
            var (sent, received) = Totals();
            _lastSent = sent;
            _lastReceived = received;
            _lastTicks = Num.TickMs;
        }

        public void Refresh()
        {
            try
            {
                var (sent, received) = Totals();
                var ticks = Num.TickMs;
                var seconds = Math.Max(1, ticks - _lastTicks) / 1000d;

                DownBytesPerSec = Math.Max(0, (received - _lastReceived) / seconds);
                UpBytesPerSec = Math.Max(0, (sent - _lastSent) / seconds);

                _lastSent = sent;
                _lastReceived = received;
                _lastTicks = ticks;
                HasData = true;
            }
            catch
            {
                // 取不到统计值时保持上一次数值
            }
        }

        private static (long sent, long received) Totals()
        {
            long sent = 0;
            long received = 0;

            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                try
                {
                    var stats = nic.GetIPv4Statistics();
                    sent += stats.BytesSent;
                    received += stats.BytesReceived;
                }
                catch
                {
                    // 个别虚拟网卡不支持统计，跳过
                }
            }

            return (sent, received);
        }

        public static string FormatSpeed(double bytesPerSec)
        {
            if (bytesPerSec >= 1024 * 1024) return $"{bytesPerSec / 1024 / 1024:0.0} MB/s";
            if (bytesPerSec >= 1024) return $"{bytesPerSec / 1024:0} KB/s";
            return $"{bytesPerSec:0} B/s";
        }
    }
}



