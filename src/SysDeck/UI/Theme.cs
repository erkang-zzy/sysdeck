using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SysDeck.UI
{
    /// <summary>
    /// SysDeck 的视觉基调：照抄 SysPilot 的「暖砂」配色——米色磨砂纸底 + 陶土橙强调。
    /// 干净、明亮、克制，成年人那种可爱：细线、小圆角、低饱和暖色点缀。
    /// </summary>
    internal static class Theme
    {
        // 底色：米色纸感（源自 SysPilot Sand：252,248,241 → 238,228,213）
        public static readonly Color Canvas = Color.FromArgb(252, 248, 241);
        public static readonly Color CanvasWarm = Color.FromArgb(248, 241, 230);
        public static readonly Color CanvasDeep = Color.FromArgb(238, 228, 213);
        public static readonly Color Surface = Color.FromArgb(246, 238, 226);
        public static readonly Color SurfaceHover = Color.FromArgb(241, 230, 214);

        // 文字
        public static readonly Color Ink = Color.FromArgb(54, 42, 32);
        public static readonly Color Sub = Color.FromArgb(104, 86, 68);
        public static readonly Color Faint = Color.FromArgb(140, 120, 98);
        public static readonly Color Line = Color.FromArgb(228, 214, 195);

        // 点缀：陶土橙为主，配 CPU 橙 / RAM 玫红 / GPU 紫
        public static readonly Color Blue = Color.FromArgb(198, 116, 74);
        public static readonly Color BlueSoft = Color.FromArgb(244, 231, 216);
        public static readonly Color Teal = Color.FromArgb(46, 130, 96);
        public static readonly Color Amber = Color.FromArgb(168, 96, 56);
        public static readonly Color Rose = Color.FromArgb(190, 86, 100);
        public static readonly Color Violet = Color.FromArgb(126, 106, 158);
        public static readonly Color White = Color.White;

        public static readonly Font Display = new Font("Microsoft YaHei UI Light", 20f, FontStyle.Regular, GraphicsUnit.Point);
        public static readonly Font Title = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold, GraphicsUnit.Point);
        public static readonly Font Body = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Regular, GraphicsUnit.Point);
        public static readonly Font Label = new Font("Microsoft YaHei UI", 7.8f, FontStyle.Regular, GraphicsUnit.Point);
        public static readonly Font Value = new Font("Microsoft YaHei UI", 8.6f, FontStyle.Bold, GraphicsUnit.Point);
        public static readonly Font Metric = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold, GraphicsUnit.Point);
        public static readonly Font Small = new Font("Microsoft YaHei UI", 7.4f, FontStyle.Regular, GraphicsUnit.Point);
        public static readonly Font Button = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold, GraphicsUnit.Point);

        public static GraphicsPath Round(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            var d = radius * 2;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;

            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static GraphicsPath RoundF(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            var d = Math.Max(1f, Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height)));
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics g, Rectangle rect, int radius, Color color)        {
            using var path = Round(rect, radius);
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
        }

        public static void DrawRound(Graphics g, Rectangle rect, int radius, Color color, float width = 1f)
        {
            using var path = Round(rect, radius);
            using var pen = new Pen(color, width);
            g.DrawPath(pen, path);
        }

        public static void Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        /// <summary>
        /// 品牌标记：圆角方框 + 一条负载波形，右上一点状态灯。
        /// 比卡通风更克制，但保留「小管家」的亲切感。
        /// </summary>
        public static void DrawMark(Graphics g, RectangleF r, Color color, Color? dot = null)
        {
            var stroke = Math.Max(1.2f, r.Width / 15f);
            using var pen = new Pen(color, stroke)
            {
                LineJoin = LineJoin.Round,
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };

            var box = new RectangleF(r.Left + r.Width * 0.10f, r.Top + r.Height * 0.14f,
                r.Width * 0.78f, r.Height * 0.72f);
            using (var path = Round(Rectangle.Round(box), (int)Math.Max(4f, box.Height * 0.30f)))
                g.DrawPath(pen, path);

            var midY = box.Top + box.Height * 0.54f;
            g.DrawLines(pen, new[]
            {
                new PointF(box.Left + box.Width * 0.16f, midY),
                new PointF(box.Left + box.Width * 0.33f, midY - box.Height * 0.22f),
                new PointF(box.Left + box.Width * 0.50f, midY + box.Height * 0.20f),
                new PointF(box.Left + box.Width * 0.67f, midY - box.Height * 0.12f),
                new PointF(box.Left + box.Width * 0.84f, midY)
            });

            if (dot.HasValue)
            {
                using var brush = new SolidBrush(dot.Value);
                var d = Math.Max(2.6f, r.Width * 0.16f);
                g.FillEllipse(brush, r.Right - d - 1f, r.Top, d, d);
            }
        }

        public static string Bytes(long bytes)
        {
            const double kb = 1024d, mb = kb * 1024d, gb = mb * 1024d;
            if (bytes >= gb) return (bytes / gb).ToString("0.0") + "G";
            if (bytes >= mb) return (bytes / mb).ToString("0") + "M";
            if (bytes >= kb) return (bytes / kb).ToString("0") + "K";
            return bytes + "B";
        }

        public static string Speed(double bytesPerSec)
        {
            const double kb = 1024d, mb = kb * 1024d;
            if (bytesPerSec >= mb) return (bytesPerSec / mb).ToString("0.0") + "M";
            if (bytesPerSec >= kb) return (bytesPerSec / kb).ToString("0") + "K";
            return bytesPerSec.ToString("0") + "B";
        }

        /// <summary>逐段画文字，返回结束时的 x。</summary>
        public static float Run(Graphics g, string text, Font font, Color color, float x, float y)
        {
            using var brush = new SolidBrush(color);
            g.DrawString(text, font, brush, x, y);
            return x + g.MeasureString(text, font).Width;
        }
    }
}
