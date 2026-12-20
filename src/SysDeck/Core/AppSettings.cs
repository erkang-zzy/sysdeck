using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace SysDeck.Core
{
    /// <summary>极简 ini 配置，放在 %APPDATA%\SysDeck\settings.ini，不引入 JSON 依赖。</summary>
    public sealed class AppSettings
    {
        public bool AutoClean = true;
        public int AutoCleanThreshold = 80;
        /// <summary>自动清理最小间隔（分钟），照 SysPilot 的 AutoCleanIntervalMin。</summary>
        public int AutoCleanIntervalMin = 30;
        public bool ShowNetwork = true;
        public int StripWidth = 340;

        public bool DesktopWidget;
        public int WidgetX = -1;
        public int WidgetY = -1;
        public bool WidgetTopMost = true;
        /// <summary>RTSS 兼容写入（需要本机装 RTSS；自研 OSD 出来后退成可选项，默认关）。</summary>
        public bool RtssOsd;
        /// <summary>自研游戏内 OSD（自己画的覆盖层，不依赖 RTSS）。</summary>
        public bool OsdOverlay = true;

        /// <summary>空闲时把工作集交还系统（任务管理器里内存数字会变小，页面按需换回）。</summary>
        public bool TrimIdle = true;

        /// <summary>
        /// 是否启用主板 / EC 传感器链（只为读风扇转速，实测多占约 8 MB）。
        /// 笔记本基本读不到风扇，默认关；台式机或确认有 SuperIO 的机器可以开。
        /// </summary>
        public bool FanSensors;

        private static string Dir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SysDeck");

        private static string FilePath => Path.Combine(Dir, "settings.ini");

        public static AppSettings Load()
        {
            var s = new AppSettings();
            var hasOverlayKey = false;
            try
            {
                if (!File.Exists(FilePath)) return s;

                foreach (var raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;

                    var i = line.IndexOf('=');
                    if (i <= 0) continue;

                    var key = line.Substring(0, i).Trim();
                    var value = line.Substring(i + 1).Trim();

                    switch (key)
                    {
                        case "auto_clean": s.AutoClean = value == "1"; break;
                        case "threshold": if (int.TryParse(value, out var t)) s.AutoCleanThreshold = Math.Max(50, Math.Min(95, t)); break;
                        case "clean_interval": if (int.TryParse(value, out var ci)) s.AutoCleanIntervalMin = Math.Max(1, Math.Min(720, ci)); break;
                        case "show_net": s.ShowNetwork = value == "1"; break;
                        // 400 是 M1 的老默认值，统一收到单行的 300
                        case "width": if (int.TryParse(value, out var w)) s.StripWidth = Math.Max(240, Math.Min(520, w == 400 ? 340 : w)); break;
                        case "widget": s.DesktopWidget = value == "1"; break;
                        case "widget_x": if (int.TryParse(value, out var wx)) s.WidgetX = wx; break;
                        case "widget_y": if (int.TryParse(value, out var wy)) s.WidgetY = wy; break;
                        case "widget_top": s.WidgetTopMost = value != "0"; break;
                        case "rtss_osd": s.RtssOsd = value != "0"; break;
                        case "osd_overlay": s.OsdOverlay = value != "0"; hasOverlayKey = true; break;
                        case "trim_idle": s.TrimIdle = value != "0"; break;
                        case "fan_sensors": s.FanSensors = value == "1"; break;
                    }
                }

                // 老配置里只有 rtss_osd：说明是自研 OSD 之前存的，统一改走自绘，RTSS 退成可选
                if (!hasOverlayKey)
                {
                    s.OsdOverlay = true;
                    s.RtssOsd = false;
                }
            }
            catch
            {
                // 配置读坏了就用默认值，不阻断启动
            }

            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var sb = new StringBuilder();
                sb.AppendLine("# SysDeck settings");
                sb.AppendLine("auto_clean=" + (AutoClean ? "1" : "0"));
                sb.AppendLine("threshold=" + AutoCleanThreshold.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("clean_interval=" + AutoCleanIntervalMin.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("show_net=" + (ShowNetwork ? "1" : "0"));
                sb.AppendLine("width=" + StripWidth.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("widget=" + (DesktopWidget ? "1" : "0"));
                sb.AppendLine("widget_x=" + WidgetX.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("widget_y=" + WidgetY.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("widget_top=" + (WidgetTopMost ? "1" : "0"));
                sb.AppendLine("rtss_osd=" + (RtssOsd ? "1" : "0"));
                sb.AppendLine("osd_overlay=" + (OsdOverlay ? "1" : "0"));
                sb.AppendLine("trim_idle=" + (TrimIdle ? "1" : "0"));
                sb.AppendLine("fan_sensors=" + (FanSensors ? "1" : "0"));
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
                // 配置写不进去不影响运行
            }
        }
    }
}
