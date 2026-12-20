using System;
using System.Drawing;

namespace SysDeck.UI
{
    /// <summary>界面主题：A 白色毛玻璃（默认）、B 暗夜琥珀、C 暖砂陶土。</summary>
    internal enum ThemeKind
    {
        Frost = 0,
        Night = 1,
        Sand = 2
    }

    /// <summary>一套主题要用到的全部颜色，主页面和详情面板共用一份。</summary>
    internal sealed class Palette
    {
        public bool Light;                  // 浅底 → 深字
        public Color PlateTop;              // 玻璃底：上
        public Color PlateBottom;           // 玻璃底：下
        public int Sheen;                   // 顶部那层反光的 alpha
        public bool DarkEdge;               // 四周压深色框（浅底玻璃才需要）
        public Color Edge;                  // 深色框的颜色

        public Color TextStrong;            // 标题
        public Color TextBody;              // 正文
        public Color TextMuted;             // 次要信息
        public Color TextFaint;             // 版本号这类最淡的字
        public Color Hint;                  // 右上角那行小提示
        public Color CellText;              // 格子里的文字
        public Color CellIcon;              // 格子里的图标

        public int CellIdle;                // 格子底色（白 alpha）
        public int CellHover;
        public int CellPress;
        public int LineIdle;                // 格子描边（白 alpha）
        public int LineHover;

        public Color Accent;                // 选中态强调色（分段、开关、滑条、勾选框）
        public Color AccentText;            // 强调色上的字
        public Color Track;                 // 滑条底槽
        public Color SwitchOff;             // 开关关闭时的底色
        public Color Success;               // "加速完成"的绿勾
        public Color Temp;                  // 温度这类暖色附注

        public Color Cpu, Ram, Gpu;         // 三个环的强调色
        public Color RingTrack;             // 圆环轨道
        public Color RingText;              // 环心百分比

        public Color Divider;               // 分隔线（带 alpha）
        public Color ChipText;              // 勾选项文字
    }

    /// <summary>当前主题 + 切换通知。切主题只改这里，主页面和面板跟着重画。</summary>
    internal static class Theme
    {
        public static ThemeKind Kind { get; private set; } = ThemeKind.Frost;

        public static Palette P { get; private set; } = Frost();

        /// <summary>主题变了：各个窗口听过就重画。</summary>
        public static event Action? Changed;

        /// <summary>每次换主题 +1：菜单这类"重刷配色很贵"的地方靠它判断要不要重刷。</summary>
        public static int Version { get; private set; }

        public static string NameOf(ThemeKind kind) => kind switch
        {
            ThemeKind.Night => "暗夜",
            ThemeKind.Sand => "暖砂",
            _ => "毛玻璃"
        };

        public static Palette Of(ThemeKind kind) => kind switch
        {
            ThemeKind.Night => Night(),
            ThemeKind.Sand => Sand(),
            _ => Frost()
        };

        public static void Set(ThemeKind kind)
        {
            Kind = kind;
            P = Of(kind);
            Version++;
            Changed?.Invoke();
        }

        /// <summary>A 白色毛玻璃：和 0.2.1 主页面一个质感。</summary>
        private static Palette Frost() => new()
        {
            Light = true,
            PlateTop = Color.FromArgb(253, 254, 255),
            PlateBottom = Color.FromArgb(226, 236, 247),
            Sheen = 92,
            DarkEdge = true,
            Edge = Color.FromArgb(24, 34, 48),

            TextStrong = Color.FromArgb(26, 38, 54),
            TextBody = Color.FromArgb(52, 68, 92),
            TextMuted = Color.FromArgb(72, 88, 110),
            TextFaint = Color.FromArgb(126, 140, 160),
            Hint = Color.FromArgb(58, 78, 104),
            CellText = Color.FromArgb(34, 48, 70),
            CellIcon = Color.FromArgb(52, 72, 98),

            CellIdle = 70,
            CellHover = 120,
            CellPress = 150,
            LineIdle = 170,
            LineHover = 210,

            Accent = Color.FromArgb(46, 122, 224),
            AccentText = Color.FromArgb(255, 255, 255),
            Track = Color.FromArgb(120, 96, 118, 146),
            SwitchOff = Color.FromArgb(70, 120, 140, 165),
            Success = Color.FromArgb(22, 116, 88),
            Temp = Color.FromArgb(190, 122, 34),

            Cpu = Color.FromArgb(34, 142, 205),
            Ram = Color.FromArgb(214, 82, 132),
            Gpu = Color.FromArgb(122, 98, 180),
            RingTrack = Color.FromArgb(52, 72, 96, 126),
            RingText = Color.FromArgb(28, 40, 58),

            Divider = Color.FromArgb(38, 20, 34, 52),
            ChipText = Color.FromArgb(38, 52, 74)
        };

        /// <summary>B 暗夜琥珀：近黑玻璃 + 琥珀橙强调，参考深色系统工具的观感。</summary>
        private static Palette Night() => new()
        {
            Light = false,
            PlateTop = Color.FromArgb(30, 32, 39),
            PlateBottom = Color.FromArgb(17, 19, 24),
            Sheen = 16,
            DarkEdge = false,
            Edge = Color.FromArgb(10, 12, 16),

            TextStrong = Color.FromArgb(240, 244, 250),
            TextBody = Color.FromArgb(210, 219, 232),
            TextMuted = Color.FromArgb(168, 181, 200),
            TextFaint = Color.FromArgb(136, 148, 168),
            Hint = Color.FromArgb(178, 190, 208),
            CellText = Color.FromArgb(236, 242, 250),
            CellIcon = Color.FromArgb(226, 236, 248),

            CellIdle = 24,
            CellHover = 52,
            CellPress = 74,
            LineIdle = 42,
            LineHover = 92,

            Accent = Color.FromArgb(255, 168, 72),
            AccentText = Color.FromArgb(40, 26, 8),
            Track = Color.FromArgb(60, 255, 255, 255),
            SwitchOff = Color.FromArgb(44, 255, 255, 255),
            Success = Color.FromArgb(120, 214, 158),
            Temp = Color.FromArgb(255, 200, 130),

            Cpu = Color.FromArgb(255, 176, 74),
            Ram = Color.FromArgb(255, 106, 138),
            Gpu = Color.FromArgb(150, 164, 255),
            RingTrack = Color.FromArgb(46, 255, 255, 255),
            RingText = Color.FromArgb(246, 249, 255),

            Divider = Color.FromArgb(34, 255, 255, 255),
            ChipText = Color.FromArgb(226, 234, 246)
        };

        /// <summary>C 暖砂：米色磨砂纸 + 陶土橙强调，白天看不刺眼。</summary>
        private static Palette Sand() => new()
        {
            Light = true,
            PlateTop = Color.FromArgb(252, 248, 241),
            PlateBottom = Color.FromArgb(238, 228, 213),
            Sheen = 74,
            DarkEdge = true,
            Edge = Color.FromArgb(96, 74, 54),

            TextStrong = Color.FromArgb(54, 42, 32),
            TextBody = Color.FromArgb(76, 60, 46),
            TextMuted = Color.FromArgb(104, 86, 68),
            TextFaint = Color.FromArgb(140, 120, 98),
            Hint = Color.FromArgb(92, 74, 56),
            CellText = Color.FromArgb(58, 44, 32),
            CellIcon = Color.FromArgb(88, 70, 52),

            CellIdle = 86,
            CellHover = 138,
            CellPress = 170,
            LineIdle = 190,
            LineHover = 230,

            Accent = Color.FromArgb(198, 116, 74),
            AccentText = Color.FromArgb(255, 252, 247),
            Track = Color.FromArgb(120, 120, 96, 76),
            SwitchOff = Color.FromArgb(66, 120, 96, 76),
            Success = Color.FromArgb(46, 130, 96),
            Temp = Color.FromArgb(168, 96, 56),

            Cpu = Color.FromArgb(202, 120, 62),
            Ram = Color.FromArgb(190, 86, 100),
            Gpu = Color.FromArgb(126, 106, 158),
            RingTrack = Color.FromArgb(66, 116, 92, 66),
            RingText = Color.FromArgb(58, 44, 32),

            Divider = Color.FromArgb(42, 92, 70, 50),
            ChipText = Color.FromArgb(66, 50, 38)
        };
    }
}
