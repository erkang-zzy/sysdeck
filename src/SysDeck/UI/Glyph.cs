using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace SysDeck.UI
{
    /// <summary>
    /// 面板上的矢量图标：全部用 GDI+ 线稿现画，不引外部图片资源。
    /// 统一在 24×24 的设计坐标里画，再按目标尺寸整体缩放。
    /// 0 一键加速(火箭) / 1 内存优化(内存条) / 2 清缓存(刷子) / 3 设置(齿轮) / 4 放至托盘 / 5 退出
    /// </summary>
    internal static class Glyph
    {
        public const int Count = 6;

        public static void Draw(Graphics g, int index, RectangleF box, Color color, float width = 1.7f)
        {
            var state = g.Save();
            g.TranslateTransform(box.X, box.Y);
            var k = box.Width / 24f;
            g.ScaleTransform(k, k);

            using var pen = new Pen(color, width)
            {
                LineJoin = LineJoin.Round,
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };

            switch (index)
            {
                case 0: // 一键加速：火箭
                {
                    using var body = new GraphicsPath();
                    body.StartFigure();
                    body.AddBezier(12f, 2.6f, 15.4f, 6.2f, 17f, 9.8f, 17f, 13.8f);
                    body.AddLine(17f, 13.8f, 17f, 15.4f);
                    body.AddLine(17f, 15.4f, 12f, 17.4f);
                    body.AddLine(12f, 17.4f, 7f, 15.4f);
                    body.AddLine(7f, 15.4f, 7f, 13.8f);
                    body.AddBezier(7f, 13.8f, 7f, 9.8f, 8.6f, 6.2f, 12f, 2.6f);
                    body.CloseFigure();
                    g.DrawPath(pen, body);
                    g.DrawEllipse(pen, 10.1f, 8.4f, 3.8f, 3.8f);

                    // 两侧尾翼
                    g.DrawLines(pen, new[] { new PointF(7.2f, 12.6f), new PointF(3.9f, 16.9f), new PointF(7.2f, 16.1f) });
                    g.DrawLines(pen, new[] { new PointF(16.8f, 12.6f), new PointF(20.1f, 16.9f), new PointF(16.8f, 16.1f) });

                    // 尾焰
                    g.DrawLines(pen, new[] { new PointF(10.4f, 19f), new PointF(12f, 22f), new PointF(13.6f, 19f) });
                    break;
                }
                case 1: // 内存优化：内存条
                {
                    using (var stick = RoundedPath(new RectangleF(3.2f, 7.2f, 17.6f, 9.6f), 2f))
                        g.DrawPath(pen, stick);

                    foreach (var x in new[] { 6f, 9f, 15f, 18f })
                    {
                        g.DrawLine(pen, x, 3.8f, x, 7.2f);
                        g.DrawLine(pen, x, 16.8f, x, 20.2f);
                    }

                    using var chip = RoundedPath(new RectangleF(7.8f, 9.9f, 8.4f, 4.2f), 1.2f);
                    g.DrawPath(pen, chip);
                    break;
                }
                case 2: // 清缓存：刷子
                {
                    using var head = new GraphicsPath();
                    head.AddPolygon(new[]
                    {
                        new PointF(6.9f, 9.6f), new PointF(17.1f, 9.6f),
                        new PointF(16.3f, 14.6f), new PointF(7.7f, 14.6f)
                    });
                    g.DrawPath(pen, head);

                    // 刷毛：从刷头底下伸出来
                    foreach (var x in new[] { 9.2f, 11.1f, 13f, 14.9f })
                        g.DrawLine(pen, x, 14.6f, x, 20f);

                    // 手柄
                    g.DrawLine(pen, 12f, 9.6f, 17.6f, 3.2f);
                    break;
                }
                case 3: // 设置：齿轮
                {
                    const float cx = 12f, cy = 12f, rOut = 8.8f, rIn = 6.5f;
                    var teeth = new PointF[32];
                    for (var t = 0; t < 8; t++)
                    {
                        var a = t * 45f;
                        teeth[t * 4] = Polar(cx, cy, rOut, a - 10f);
                        teeth[t * 4 + 1] = Polar(cx, cy, rOut, a + 10f);
                        teeth[t * 4 + 2] = Polar(cx, cy, rIn, a + 13f);
                        teeth[t * 4 + 3] = Polar(cx, cy, rIn, a + 32f);
                    }

                    using var gear = new GraphicsPath();
                    gear.AddPolygon(teeth);
                    g.DrawPath(pen, gear);
                    g.DrawEllipse(pen, cx - 3.1f, cy - 3.1f, 6.2f, 6.2f);
                    break;
                }
                case 4: // 放至托盘：箭头落进托盘
                {
                    g.DrawLines(pen, new[]
                    {
                        new PointF(4.6f, 12.6f), new PointF(4.6f, 19.4f),
                        new PointF(19.4f, 19.4f), new PointF(19.4f, 12.6f)
                    });
                    g.DrawLine(pen, 12f, 3.6f, 12f, 14.2f);
                    g.DrawLines(pen, new[] { new PointF(8.3f, 10.6f), new PointF(12f, 14.2f), new PointF(15.7f, 10.6f) });
                    break;
                }
                default: // 退出：从框里出来
                {
                    g.DrawLines(pen, new[]
                    {
                        new PointF(13.4f, 4.4f), new PointF(4.8f, 4.4f),
                        new PointF(4.8f, 19.6f), new PointF(13.4f, 19.6f)
                    });
                    g.DrawLine(pen, 10.6f, 12f, 20.4f, 12f);
                    g.DrawLines(pen, new[] { new PointF(16.7f, 8.3f), new PointF(20.4f, 12f), new PointF(16.7f, 15.7f) });
                    break;
                }
            }

            g.Restore(state);
        }

        private static GraphicsPath RoundedPath(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            var d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
            if (d <= 0.01f)
            {
                path.AddRectangle(rect);
                return path;
            }

            path.AddArc(rect.Left, rect.Top, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private static PointF Polar(float cx, float cy, float r, float degrees)
        {
            var rad = degrees * Math.PI / 180d;
            return new PointF(cx + (float)(r * Math.Cos(rad)), cy + (float)(r * Math.Sin(rad)));
        }
    }
}
