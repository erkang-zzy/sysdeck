using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SysDeck.Core
{
    public sealed class AppSettings
    {
        /// <summary>
        /// 采样间隔固定在 3 秒：设置里不再开放，只留一个常量给计时器用。
        /// 老配置里的 SampleIntervalMs 照样能读，但值不采信——免得以前存下的怪值把刷新节奏带偏。
        /// </summary>
        public const int SampleIntervalMs = 3000;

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
        /// <summary>CPU / GPU 的细项：温度、频率、功耗，各自独立开关（默认只开温度）。</summary>
        public bool ShowCpuTemp { get; set; } = true;
        public bool ShowCpuFreq { get; set; }
        public bool ShowCpuPower { get; set; }
        public bool ShowGpuTemp { get; set; } = true;
        public bool ShowGpuFreq { get; set; }
        public bool ShowGpuPower { get; set; }
        public bool ShowFps { get; set; } = true;

        /// <summary>FPS 后面的 1% Low（最慢的帧占满 1% 时长折算的帧率，小飞机同口径）。默认不显示，自己去 FPS 的下拉里勾。</summary>
        public bool ShowFpsLow { get; set; }
        public bool ShowLatency { get; set; } = true;

        /// <summary>阈值自动清理：默认关闭，内存占用到 85% 才清，两次之间至少隔 30 分钟。</summary>
        public bool AutoCleanEnabled { get; set; } = false;
        public int AutoCleanPercent { get; set; } = 85;
        public int AutoCleanIntervalMin { get; set; } = 30;

        /// <summary>健康提醒：默认关，用户手动开（免得升级后突然弹全屏）。</summary>
        public bool HealthEnabled { get; set; } = false;
        public bool EyeEnabled { get; set; } = true;
        public bool SitEnabled { get; set; } = true;
        public bool WaterEnabled { get; set; } = true;
        public int EyeMinutes { get; set; } = 20;
        public int SitMinutes { get; set; } = 45;
        public int WaterMinutes { get; set; } = 60;
        public int RestSeconds { get; set; } = 60;
        public int PreNotifySeconds { get; set; } = 5;
        /// <summary>离开电脑回来自动重置健康计时（默认开）。</summary>
        public bool IdleResetEnabled { get; set; } = true;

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

        /// <summary>
        /// 自检期间把这台机器指到临时目录：所有读写都落到 %TEMP% 的沙盒里，
        /// 用户自己的 settings.json 一个字节都不碰（自检会真的去点开关，事后写回堵不住）。
        /// </summary>
        internal static string? OverridePath;

        /// <summary>
        /// 自检期间置 true：这时若 OverridePath 已被清空（还指向真实配置），Save 直接放弃。
        /// 成本只有一次布尔判断，却能彻底断掉"自检把开关写进用户配置"这条路。
        /// </summary>
        internal static bool LockToSandbox;

        private static string FilePath => OverridePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SysDeck", "settings.json");

        // ---------- 字段表 ----------
        // 以前 Load 里一段 switch、Save 里四十行 Append 手写，加一个显示项要同时改四五个地方
        // （属性 / Load / Save / Metrics），漏一处就是"开关点了不记住"这种玄学 bug。
        // 现在只有这一张表：加字段＝加一行，读写一起生效，JSON 名字只写一次。

        private sealed class FieldDef
        {
            public string Key = string.Empty;
            public Action<AppSettings, string> Set = (_, _) => { };
            public Func<AppSettings, string> Get = _ => "null";
            /// <summary>false＝只读不写（老版本字段，读来做迁移，往后不再输出）。</summary>
            public bool Save = true;
        }

        private static FieldDef Flag(string key, Func<AppSettings, bool> get, Action<AppSettings, bool> set) => new()
        {
            Key = key,
            Set = (s, raw) =>
            {
                if (raw == "true") set(s, true);
                else if (raw == "false") set(s, false);
            },
            Get = s => get(s) ? "true" : "false"
        };

        private static FieldDef Num(string key, Func<AppSettings, int> get, Action<AppSettings, int> set,
            int min = int.MinValue, int max = int.MaxValue) => new()
        {
            Key = key,
            Set = (s, raw) =>
            {
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                    set(s, v < min ? min : v > max ? max : v);
            },
            Get = s => get(s).ToString(CultureInfo.InvariantCulture)
        };

        private static FieldDef Real(string key, Func<AppSettings, double> get, Action<AppSettings, double> set,
            double min, double max) => new()
        {
            Key = key,
            Set = (s, raw) =>
            {
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    set(s, v < min ? min : v > max ? max : v);
            },
            Get = s => get(s).ToString("0.####", CultureInfo.InvariantCulture)
        };

        private static readonly FieldDef[] Schema =
        {
            // 老字段：只读不写。值不使用，留着是为了让老配置里的这一行不至于被当成坏数据。
            new() { Key = "SampleIntervalMs", Set = (_, _) => { }, Save = false },

            Flag("TopMost", s => s.TopMost, (s, v) => s.TopMost = v),
            Flag("PinDefaulted", s => s.PinDefaulted, (s, v) => s.PinDefaulted = v),
            Flag("MiniPinned", s => s.MiniPinned, (s, v) => s.MiniPinned = v),
            Flag("MiniPinnedSet", s => s.MiniPinnedSet, (s, v) => s.MiniPinnedSet = v),
            Num("Theme", s => s.Theme, (s, v) => s.Theme = v, 0, 2),

            Num("TaskbarGlassMode", s => s.TaskbarGlassMode, (s, v) => s.TaskbarGlassMode = v, 0, 3),
            Flag("TaskbarEnabled", s => s.TaskbarEnabled, (s, v) => s.TaskbarEnabled = v),
            Flag("TaskbarLine", s => s.TaskbarLine, (s, v) => s.TaskbarLine = v),
            Num("TbOnDesktop", s => s.TbOnDesktop, (s, v) => s.TbOnDesktop = v, -1, 3),
            Num("TbOnWindow", s => s.TbOnWindow, (s, v) => s.TbOnWindow = v, -1, 3),
            Num("TbOnMax", s => s.TbOnMax, (s, v) => s.TbOnMax = v, -1, 3),
            Num("TbOnStart", s => s.TbOnStart, (s, v) => s.TbOnStart = v, -1, 3),
            Num("TbOnSearch", s => s.TbOnSearch, (s, v) => s.TbOnSearch = v, -1, 3),
            Num("TbOnTaskView", s => s.TbOnTaskView, (s, v) => s.TbOnTaskView = v, -1, 3),
            Num("TbOnBattery", s => s.TbOnBattery, (s, v) => s.TbOnBattery = v, -1, 3),

            Real("Opacity", s => s.Opacity, (s, v) => s.Opacity = v, MinOpacity, 1.0),

            Flag("ShowCpu", s => s.ShowCpu, (s, v) => s.ShowCpu = v),
            Flag("ShowGpu", s => s.ShowGpu, (s, v) => s.ShowGpu = v),
            Flag("ShowRam", s => s.ShowRam, (s, v) => s.ShowRam = v),
            Flag("ShowVram", s => s.ShowVram, (s, v) => s.ShowVram = v),
            Flag("ShowNetwork", s => s.ShowNetwork, (s, v) => s.ShowNetwork = v),
            Flag("ShowDisk", s => s.ShowDisk, (s, v) => s.ShowDisk = v),
            Flag("ShowThreads", s => s.ShowThreads, (s, v) => s.ShowThreads = v),
            Flag("ShowCpuTemp", s => s.ShowCpuTemp, (s, v) => s.ShowCpuTemp = v),
            Flag("ShowCpuFreq", s => s.ShowCpuFreq, (s, v) => s.ShowCpuFreq = v),
            Flag("ShowCpuPower", s => s.ShowCpuPower, (s, v) => s.ShowCpuPower = v),
            Flag("ShowGpuTemp", s => s.ShowGpuTemp, (s, v) => s.ShowGpuTemp = v),
            Flag("ShowGpuFreq", s => s.ShowGpuFreq, (s, v) => s.ShowGpuFreq = v),
            Flag("ShowGpuPower", s => s.ShowGpuPower, (s, v) => s.ShowGpuPower = v),
            Flag("ShowFps", s => s.ShowFps, (s, v) => s.ShowFps = v),
            Flag("ShowFpsLow", s => s.ShowFpsLow, (s, v) => s.ShowFpsLow = v),
            Flag("ShowLatency", s => s.ShowLatency, (s, v) => s.ShowLatency = v),

            // 老配置只有开/关两档：开过的直接迁移成"智能穿透"，不追究历史值；往后只写 PenetrateMode
            new()
            {
                Key = "PenetrateEnabled",
                Save = false,
                Set = (s, raw) =>
                {
                    if (raw == "true") s.PenetrateMode = 2;
                    else if (raw == "false" && s.PenetrateMode == 0) s.PenetrateMode = 0;
                }
            },
            // 穿透档位自己收口：先判非法再钳，别让 7 这种垃圾值被"钳"成智能穿透
            new()
            {
                Key = "PenetrateMode",
                Set = (s, raw) =>
                {
                    if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                        s.PenetrateMode = PenetrateClamp(v);
                },
                Get = s => PenetrateClamp(s.PenetrateMode).ToString(CultureInfo.InvariantCulture)
            },

            Flag("AutoCleanEnabled", s => s.AutoCleanEnabled, (s, v) => s.AutoCleanEnabled = v),
            Num("AutoCleanPercent", s => s.AutoCleanPercent, (s, v) => s.AutoCleanPercent = v, 50, 99),
            Num("AutoCleanIntervalMin", s => s.AutoCleanIntervalMin, (s, v) => s.AutoCleanIntervalMin = v, 1, 720),

            // 健康提醒：手改任意间隔不吸附档位，但必须有安全下限（写 0 会每 3 秒弹一次全屏）
            Flag("HealthEnabled", s => s.HealthEnabled, (s, v) => s.HealthEnabled = v),
            Flag("EyeEnabled", s => s.EyeEnabled, (s, v) => s.EyeEnabled = v),
            Flag("SitEnabled", s => s.SitEnabled, (s, v) => s.SitEnabled = v),
            Flag("WaterEnabled", s => s.WaterEnabled, (s, v) => s.WaterEnabled = v),
            Num("EyeMinutes", s => s.EyeMinutes, (s, v) => s.EyeMinutes = v, 1, 480),
            Num("SitMinutes", s => s.SitMinutes, (s, v) => s.SitMinutes = v, 1, 480),
            Num("WaterMinutes", s => s.WaterMinutes, (s, v) => s.WaterMinutes = v, 1, 480),
            Num("RestSeconds", s => s.RestSeconds, (s, v) => s.RestSeconds = v, 5, 600),
            Num("PreNotifySeconds", s => s.PreNotifySeconds, (s, v) => s.PreNotifySeconds = v, 0, 60),
            Flag("IdleResetEnabled", s => s.IdleResetEnabled, (s, v) => s.IdleResetEnabled = v),

            Num("WindowX", s => s.WindowX, (s, v) => s.WindowX = v, -100000, 100000),
            Num("WindowY", s => s.WindowY, (s, v) => s.WindowY = v, -100000, 100000),
            Num("BallX", s => s.BallX, (s, v) => s.BallX = v, -100000, 100000),
            Num("BallY", s => s.BallY, (s, v) => s.BallY = v, -100000, 100000),
            Num("BallEdge", s => s.BallEdge, (s, v) => s.BallEdge = v, 0, 3),
            Num("MiniX", s => s.MiniX, (s, v) => s.MiniX = v, -100000, 100000),
            Num("MiniY", s => s.MiniY, (s, v) => s.MiniY = v, -100000, 100000)
        };

        /// <summary>底板透明度下限：再低就看不清字了，配置里写了 0 也拉回这里。</summary>
        public const double MinOpacity = 0.35;

        /// <summary>key → 字段，建一次就够；表里有重复 key 时后面的覆盖前面的。</summary>
        private static readonly Dictionary<string, FieldDef> ByKey = BuildIndex();

        private static Dictionary<string, FieldDef> BuildIndex()
        {
            var map = new Dictionary<string, FieldDef>(StringComparer.Ordinal);
            foreach (var def in Schema) map[def.Key] = def;
            return map;
        }

        private static readonly Regex Field = new Regex(
            "\"([A-Za-z]+)\"\\s*:\\s*(true|false|-?[0-9]+(?:\\.[0-9]+)?)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static AppSettings Load()
        {
            var settings = new AppSettings();
            var bad = 0;

            try
            {
                if (!File.Exists(FilePath))
                {
                    // 全新安装：不跑迁移，直接按默认值起（迁移只针对老配置里缺字段的情况）。
                    // 迁移标记必须直接置真：否则首次保存把 false 写盘，下次启动 Finish
                    // 会把用户刚设的置顶/图钉当老配置迁移清掉。
                    settings.PinDefaulted = true;
                    settings.MiniPinnedSet = true;
                    return settings;
                }

                // 逐字段容错：以前一个畸形数字会让 int.Parse 抛出去，外层一口吞掉，
                // 后面所有字段全部丢掉（位置、开关、主题一起回默认）。现在错一个只跳过一个。
                foreach (Match match in Field.Matches(File.ReadAllText(FilePath)))
                {
                    if (!ByKey.TryGetValue(match.Groups[1].Value, out var def)) continue;
                    try
                    {
                        def.Set(settings, match.Groups[2].Value);
                    }
                    catch
                    {
                        bad++;
                    }
                }
            }
            catch (Exception ex)
            {
                Diag.Write("配置读取失败，全部走默认：" + ex.Message);
                return Finish(settings);
            }

            if (bad > 0) Diag.Write($"配置里有 {bad} 个字段没读懂，其余照常加载");

            return Finish(settings);
        }

        /// <summary>老配置的两次一次性迁移，读完统一处理。</summary>
        private static AppSettings Finish(AppSettings settings)
        {
            // 先记住迁移前的置顶：下面清 TopMost 之后再拿它推导 MiniPinned 就永远是 false，
            // "沿用原来的置顶习惯"必须用清之前的原值。
            var wasTopMost = settings.TopMost;

            // 0.1.10 起默认不置顶：老配置里没有 PinDefaulted 就清一次置顶，只清这一次
            if (!settings.PinDefaulted)
            {
                settings.TopMost = false;
                settings.PinDefaulted = true;
            }

            // 0.2.2 起小长条和图钉独立：老配置没有 MiniPinned 就沿用原来的置顶习惯
            if (!settings.MiniPinnedSet)
            {
                settings.MiniPinned = wasTopMost;
                settings.MiniPinnedSet = true;
            }

            return settings;
        }

        public void Save()
        {
            // 自检硬防线：设了 LockToSandbox 之后，只要路径还落在真实配置上就一个字节都不写。
            // 起因是自检偶尔把 ShowFpsLow:true 写进了用户真实配置（调用栈没抓到，属时序问题），
            // 与其赌"清空 OverridePath 的时机"，不如在写盘这一步直接拒绝。
            if (LockToSandbox && OverridePath == null) return;

            try
            {
                var dir = Path.GetDirectoryName(FilePath)!;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                var json = new StringBuilder();
                json.Append("{\n");
                json.Append("  \"SampleIntervalMs\": ").Append(SampleIntervalMs);

                foreach (var def in Schema)
                {
                    if (!def.Save) continue;
                    json.Append(",\n  \"").Append(def.Key).Append("\": ").Append(def.Get(this));
                }

                json.Append("\n}\n");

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
            catch (Exception ex)
            {
                Diag.Write("配置保存失败：" + ex.Message);
            }
        }
    }
}
