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
        public bool ShowNetwork = true;
        public int StripWidth = 400;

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
                        case "show_net": s.ShowNetwork = value == "1"; break;
                        case "width": if (int.TryParse(value, out var w)) s.StripWidth = Math.Max(280, Math.Min(720, w)); break;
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
                sb.AppendLine("show_net=" + (ShowNetwork ? "1" : "0"));
                sb.AppendLine("width=" + StripWidth.ToString(CultureInfo.InvariantCulture));
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
                // 配置写不进去不影响运行
            }
        }
    }
}
