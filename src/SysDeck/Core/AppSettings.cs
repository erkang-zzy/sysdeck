using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SysDeck.Core
{
    public sealed class AppSettings
    {
        // 采样间隔固定在 3 秒（设置里不再开放，保留字段只为兼容老配置）
        public int SampleIntervalMs { get; set; } = 3000;

        public bool TopMost { get; set; } = false;   // 默认不置顶：小长条上的图钉也在同一个开关上

        /// <summary>「默认不置顶」这条迁移只做一次：老配置文件里的 TopMost 会清掉，之后用户自己点图钉就照旧记住。</summary>
        public bool PinDefaulted { get; set; } = false;

        /// <summary>小长条自己的图钉：true=常驻显示并置顶；false=不置顶，鼠标一离开就收成一条线。
        /// 和主窗的 TopMost 分开存，两边互不影响。</summary>
        public bool MiniPinned { get; set; } = true;

        /// <summary>MiniPinned 的迁移标记：老配置里没有这个字段时，沿用原来的置顶习惯。</summary>
        public bool MiniPinnedSet { get; set; } = false;

        /// <summary>界面主题：0 毛玻璃 / 1 暗夜琥珀 / 2 暖砂陶土。</summary>
        public int Theme { get; set; } = 2;   // SysDeck 默认暖砂

        /// <summary>
        /// 鼠标穿透（设置页里叫「鼠标穿透」）：0 全程关闭 / 1 全程开启 / 2 智能穿透。
        /// 全程关闭＝条平时怎么点怎么有；全程开启＝条永远穿透、永不接管，纯粹当显示用（只能从托盘/设置页操作）；
        /// 智能穿透＝置顶展开时整条穿透，光标在按钮上停 0.75 秒且几乎没动才临时接管成可点。
        /// </summary>
        public int PenetrateMode { get; set; }

        /// <summary>档位名：设置页按钮和日志共用一份，改文案只改这里。</summary>
        public static string PenetrateName(int mode) => mode switch
        {
            1 => "全程开启",
            2 => "智能穿透",
            _ => "全程关闭"
        };

        /// <summary>把任何来路不明的数压回 0/1/2，读配置和写配置都走这里。</summary>
        public static int PenetrateClamp(int mode) => mode == 1 || mode == 2 ? mode : 0;

        public bool ShowCpu { get; set; } = true;
        public bool ShowGpu { get; set; } = true;
        public bool ShowRam { get; set; } = true;
        /// <summary>显存占用：小长条和游戏内 OSD 共用这一个开关。</summary>
        public bool ShowVram { get; set; } = true;
        public bool ShowNetwork { get; set; } = true;
        public bool ShowDisk { get; set; } = true;
        public bool ShowThreads { get; set; } = true;
        public bool ShowFps { get; set; } = true;
        public bool ShowLatency { get; set; } = true;

        /// <summary>阈值自动清理：默认关闭，内存占用到 85% 才清，两次之间至少隔 30 分钟。</summary>
        public bool AutoCleanEnabled { get; set; } = false;
        public int AutoCleanPercent { get; set; } = 85;
        public int AutoCleanIntervalMin { get; set; } = 30;

        public int WindowX { get; set; } = -1;
        public int WindowY { get; set; } = -1;

        /// <summary>任务栏外观：0 关 / 1 全透明 / 2 模糊 / 3 亚克力（默认关，用户自己开）。</summary>
        public int TaskbarGlassMode { get; set; } = 0;

        /// <summary>任务栏总开关：关掉等于完全不碰任务栏。</summary>
        public bool TaskbarEnabled { get; set; } = true;

        /// <summary>任务栏顶部那条细线要不要留着（默认隐藏，看起来更干净）。</summary>
        public bool TaskbarLine { get; set; } = false;

        /// <summary>按场景单独设的档位：-1 跟随全局，0 关 / 1 全透明 / 2 模糊 / 3 亚克力。</summary>
        public int TbOnDesktop { get; set; } = -1;
        public int TbOnWindow { get; set; } = -1;
        public int TbOnMax { get; set; } = -1;
        public int TbOnStart { get; set; } = -1;
        public int TbOnSearch { get; set; } = -1;
        public int TbOnTaskView { get; set; } = -1;
        public int TbOnBattery { get; set; } = -1;

        /// <summary>底板透明度：0.4 明显透，1.0 完全实心。</summary>
        public double Opacity { get; set; } = 0.92;

        /// <summary>收起成小圆球后记住的位置（-1 表示还没拖过）。</summary>
        public int BallX { get; set; } = -1;
        public int BallY { get; set; } = -1;
        public int BallEdge { get; set; } = 3;

        /// <summary>小长条最后停在的位置（-1 表示还没拖过，用默认的贴任务栏上方居中）。</summary>
        public int MiniX { get; set; } = -1;
        public int MiniY { get; set; } = -1;

        private static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SysDeck", "settings.json");

        private static readonly Regex Field = new Regex(
            "\"([A-Za-z]+)\"\\s*:\\s*(true|false|-?[0-9]+(?:\\.[0-9]+)?)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static AppSettings Load()
        {
            var settings = new AppSettings();
            try
            {
                if (!File.Exists(FilePath)) return settings;

                foreach (Match match in Field.Matches(File.ReadAllText(FilePath)))
                {
                    var key = match.Groups[1].Value;
                    var raw = match.Groups[2].Value;
                    var isBool = raw == "true" || raw == "false";
                    var isInt = !isBool && raw.IndexOf('.') < 0;

                    switch (key)
                    {
                        case "SampleIntervalMs": if (isInt) settings.SampleIntervalMs = int.Parse(raw); break;
                        case "TopMost": if (isBool) settings.TopMost = raw == "true"; break;
                        case "PinDefaulted": if (isBool) settings.PinDefaulted = raw == "true"; break;
                        case "MiniPinned": if (isBool) settings.MiniPinned = raw == "true"; break;
                        case "MiniPinnedSet": if (isBool) settings.MiniPinnedSet = raw == "true"; break;
                        case "Theme": if (isInt) settings.Theme = int.Parse(raw); break;
                        case "TaskbarGlassMode": if (isInt) settings.TaskbarGlassMode = int.Parse(raw); break;
                        case "TaskbarEnabled": if (isBool) settings.TaskbarEnabled = raw == "true"; break;
                        case "TaskbarLine": if (isBool) settings.TaskbarLine = raw == "true"; break;
                        case "TbOnDesktop": if (isInt) settings.TbOnDesktop = int.Parse(raw); break;
                        case "TbOnWindow": if (isInt) settings.TbOnWindow = int.Parse(raw); break;
                        case "TbOnMax": if (isInt) settings.TbOnMax = int.Parse(raw); break;
                        case "TbOnStart": if (isInt) settings.TbOnStart = int.Parse(raw); break;
                        case "TbOnSearch": if (isInt) settings.TbOnSearch = int.Parse(raw); break;
                        case "TbOnTaskView": if (isInt) settings.TbOnTaskView = int.Parse(raw); break;
                        case "TbOnBattery": if (isInt) settings.TbOnBattery = int.Parse(raw); break;
                        case "ShowCpu": if (isBool) settings.ShowCpu = raw == "true"; break;
                        // 老配置只有开/关两档：开过的直接迁移成"智能穿透"，不追究历史值
                        case "PenetrateEnabled": if (isBool) settings.PenetrateMode = raw == "true" ? 2 : 0; break;
                        case "PenetrateMode": if (isInt) settings.PenetrateMode = PenetrateClamp(int.Parse(raw)); break;
                        case "ShowGpu": if (isBool) settings.ShowGpu = raw == "true"; break;
                        case "ShowRam": if (isBool) settings.ShowRam = raw == "true"; break;
                        case "ShowVram": if (isBool) settings.ShowVram = raw == "true"; break;
                        case "ShowNetwork": if (isBool) settings.ShowNetwork = raw == "true"; break;
                        case "ShowDisk": if (isBool) settings.ShowDisk = raw == "true"; break;
                        case "ShowThreads": if (isBool) settings.ShowThreads = raw == "true"; break;
                        case "ShowFps": if (isBool) settings.ShowFps = raw == "true"; break;
                        case "ShowLatency": if (isBool) settings.ShowLatency = raw == "true"; break;
                        case "AutoCleanEnabled": if (isBool) settings.AutoCleanEnabled = raw == "true"; break;
                        case "AutoCleanPercent": if (isInt) settings.AutoCleanPercent = int.Parse(raw); break;
                        case "AutoCleanIntervalMin": if (isInt) settings.AutoCleanIntervalMin = int.Parse(raw); break;
                        case "WindowX": if (isInt) settings.WindowX = int.Parse(raw); break;
                        case "WindowY": if (isInt) settings.WindowY = int.Parse(raw); break;
                        case "Opacity": if (!isBool && !isInt) settings.Opacity = double.Parse(raw, CultureInfo.InvariantCulture); break;
                        case "BallX": if (isInt) settings.BallX = int.Parse(raw); break;
                        case "BallY": if (isInt) settings.BallY = int.Parse(raw); break;
                        case "BallEdge": if (isInt) settings.BallEdge = int.Parse(raw); break;
                        case "MiniX": if (isInt) settings.MiniX = int.Parse(raw); break;
                        case "MiniY": if (isInt) settings.MiniY = int.Parse(raw); break;
                    }
                }
            }
            catch
            {
                // 配置损坏时回落到默认值
            }

            // 0.1.10 起默认不置顶：老配置里没有 PinDefaulted 就清一次置顶，只清这一次
            if (!settings.PinDefaulted)
            {
                settings.TopMost = false;
                settings.PinDefaulted = true;
            }

            // 0.2.2 起小长条和图钉独立：老配置没有 MiniPinned 就沿用原来的置顶习惯
            if (!settings.MiniPinnedSet)
            {
                settings.MiniPinned = settings.TopMost;
                settings.MiniPinnedSet = true;
            }

            return settings;
        }

        public void Save()
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath)!;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                var json = new StringBuilder();
                json.Append("{\n");
                json.Append("  \"SampleIntervalMs\": ").Append(3000).Append(",\n");
                json.Append("  \"TopMost\": ").Append(TopMost ? "true" : "false").Append(",\n");
                json.Append("  \"PinDefaulted\": ").Append(PinDefaulted ? "true" : "false").Append(",\n");
                json.Append("  \"MiniPinned\": ").Append(MiniPinned ? "true" : "false").Append(",\n");
                json.Append("  \"MiniPinnedSet\": ").Append(MiniPinnedSet ? "true" : "false").Append(",\n");
                json.Append("  \"Theme\": ").Append(Theme).Append(",\n");
                json.Append("  \"TaskbarGlassMode\": ").Append(TaskbarGlassMode).Append(",\n");
                json.Append("  \"TaskbarEnabled\": ").Append(TaskbarEnabled ? "true" : "false").Append(",\n");
                json.Append("  \"TaskbarLine\": ").Append(TaskbarLine ? "true" : "false").Append(",\n");
                json.Append("  \"TbOnDesktop\": ").Append(TbOnDesktop).Append(",\n");
                json.Append("  \"TbOnWindow\": ").Append(TbOnWindow).Append(",\n");
                json.Append("  \"TbOnMax\": ").Append(TbOnMax).Append(",\n");
                json.Append("  \"TbOnStart\": ").Append(TbOnStart).Append(",\n");
                json.Append("  \"TbOnSearch\": ").Append(TbOnSearch).Append(",\n");
                json.Append("  \"TbOnTaskView\": ").Append(TbOnTaskView).Append(",\n");
                json.Append("  \"TbOnBattery\": ").Append(TbOnBattery).Append(",\n");
                json.Append("  \"Opacity\": ").Append(Opacity.ToString("0.####", CultureInfo.InvariantCulture)).Append(",\n");
                json.Append("  \"ShowCpu\": ").Append(ShowCpu ? "true" : "false").Append(",\n");
                json.Append("  \"PenetrateMode\": ").Append(PenetrateClamp(PenetrateMode)).Append(",\n");
                json.Append("  \"ShowGpu\": ").Append(ShowGpu ? "true" : "false").Append(",\n");
                json.Append("  \"ShowRam\": ").Append(ShowRam ? "true" : "false").Append(",\n");
            json.Append("  \"ShowVram\": ").Append(ShowVram ? "true" : "false").Append(",\n");
                json.Append("  \"ShowNetwork\": ").Append(ShowNetwork ? "true" : "false").Append(",\n");
                json.Append("  \"ShowDisk\": ").Append(ShowDisk ? "true" : "false").Append(",\n");
                json.Append("  \"ShowThreads\": ").Append(ShowThreads ? "true" : "false").Append(",\n");
                json.Append("  \"ShowFps\": ").Append(ShowFps ? "true" : "false").Append(",\n");
                json.Append("  \"ShowLatency\": ").Append(ShowLatency ? "true" : "false").Append(",\n");
                json.Append("  \"AutoCleanEnabled\": ").Append(AutoCleanEnabled ? "true" : "false").Append(",\n");
                json.Append("  \"AutoCleanPercent\": ").Append(AutoCleanPercent).Append(",\n");
                json.Append("  \"AutoCleanIntervalMin\": ").Append(AutoCleanIntervalMin).Append(",\n");
                json.Append("  \"WindowX\": ").Append(WindowX).Append(",\n");
                json.Append("  \"WindowY\": ").Append(WindowY).Append(",\n");
                json.Append("  \"BallX\": ").Append(BallX).Append(",\n");
                json.Append("  \"BallY\": ").Append(BallY).Append(",\n");
                json.Append("  \"BallEdge\": ").Append(BallEdge).Append(",\n");
                json.Append("  \"MiniX\": ").Append(MiniX).Append(",\n");
                json.Append("  \"MiniY\": ").Append(MiniY).Append("\n");
                json.Append("}\n");

                // 先写临时文件再原子替换：直接覆盖的话，写到一半被结束（关机 / 任务管理器结束进程）
                // 就留下半截 JSON，下次启动解析失败会静默回到默认配置，用户的位置和开关全丢。
                var temp = FilePath + ".tmp";
                File.WriteAllText(temp, json.ToString(), new UTF8Encoding(false));
                try
                {
                    if (File.Exists(FilePath)) File.Replace(temp, FilePath, null, true);
                    else File.Move(temp, FilePath);
                }
                catch
                {
                    // 极端情况（目录不支持原子替换）退回直接写，至少别把配置丢掉
                    File.WriteAllText(FilePath, json.ToString(), new UTF8Encoding(false));
                    try { File.Delete(temp); } catch { }
                }
            }
            catch
            {
                // 保存失败不影响主流程
            }
        }
    }
}