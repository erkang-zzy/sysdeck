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
        public bool RtssOsd = true;

        private static string Dir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SysDeck");

        private static string FilePath => Path.Combine(Dir, "settings.ini");

        public static AppSettings Load()
        {
            var s = new AppSettings();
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
                    }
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
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
                // 配置写不进去不影响运行
            }
        }
    }
}
