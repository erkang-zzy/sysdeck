using System.Drawing;

namespace SysDeck.UI
{
    /// <summary>
    /// 按钮文字字体：Windows 自带微软雅黑粗体。
    /// 小字号下比自带圆体更实、更清楚（雅黑做了屏幕 hinting，笔画的像素对齐更好），
    /// 又保留了一点圆润收笔，不用再外挂字体文件，exe 也不用带字库。
    /// </summary>
    internal static class ButtonFonts
    {
        private const string Family = "Microsoft YaHei";
        private const string Fallback = "Microsoft YaHei UI";

        public static Font Get(float size)
        {
            try
            {
                var font = new Font(Family, size, FontStyle.Bold);
                if (font.Name == Family) return font;
                font.Dispose();
            }
            catch
            {
                // 忽略，走回退
            }

            return new Font(Fallback, size, FontStyle.Bold);
        }
    }
}


