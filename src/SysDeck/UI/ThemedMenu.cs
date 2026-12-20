using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SysDeck.UI
{
    /// <summary>
    /// 托盘图标 / 任务栏小球的右键菜单：跟主界面同一套主题自绘（圆角、浅色深色都跟得上），
    /// 每一项都带一点内边距，菜单不至于挤成一行行小字。
    /// </summary>
    internal static class ThemedMenu
    {
        internal static ContextMenuStrip Create()
        {
            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                ShowCheckMargin = false,
                DropShadowEnabled = false,
                Font = new Font("Noto Sans SC", 9f),
                Padding = new Padding(5, 5, 5, 5),
                Renderer = new Renderer()
            };

            menu.Opening += (_, _) => ApplyColors(menu);
            // 记住弹出时的位置：换完主题要按原位再拉起来，位置不能靠猜
            menu.Opened += (_, _) => { Round(menu); menu.Tag = menu.Bounds.Location; };
            menu.SizeChanged += (_, _) => Round(menu);
            ApplyColors(menu);
            return menu;
        }

        private static void ApplyColors(ContextMenuStrip menu)
        {
            var pal = Theme.P;
            menu.BackColor = pal.PlateTop;
            menu.ForeColor = pal.TextBody;
            foreach (ToolStripItem item in menu.Items) Paint(item, pal);
        }

        private static void Paint(ToolStripItem item, Palette pal)
        {
            item.ForeColor = pal.TextBody;
            item.BackColor = Color.Transparent;
            if (item is not ToolStripMenuItem owner) return;
            foreach (ToolStripItem child in owner.DropDownItems) Paint(child, pal);
        }

        private static void Round(Control menu)
        {
            if (menu.Width <= 0 || menu.Height <= 0) return;
            using var path = Path(new RectangleF(0f, 0f, menu.Width, menu.Height), 8f);
            var old = menu.Region;
            menu.Region = new Region(path);
            old?.Dispose();
        }

        internal static GraphicsPath Path(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            var d = Math.Max(0.5f, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2f)) * 2f;
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        /// <summary>一条菜单项：统一的内边距，点下去干活。</summary>
        internal static ToolStripMenuItem Item(string text, Action action)
        {
            var item = new ToolStripMenuItem(text) { Padding = new Padding(2, 4, 2, 4) };
            item.Click += (_, _) => action();
            return item;
        }

        /// <summary>「主题」子菜单：三套主题，当前那套前面打勾，换完立刻生效。</summary>
        internal static ToolStripMenuItem ThemeMenu(Action<ThemeKind> apply)
        {
            var root = new ToolStripMenuItem("主题") { Padding = new Padding(2, 4, 2, 4) };
            var kinds = new[] { ThemeKind.Frost, ThemeKind.Night, ThemeKind.Sand };

            foreach (var kind in kinds)
            {
                var target = kind;
                var item = Item(Theme.NameOf(kind), () =>
                {
                    // 点完主题别让菜单跟着关掉：等它收完按原位置再拉起来，子菜单直接展开，方便连着对比
                    var menu = root.Owner as ContextMenuStrip;
                    var pos = menu?.Tag is Point p ? p : menu?.Bounds.Location ?? Point.Empty;
                    apply(target);
                    if (menu != null) Reopen(menu, root, pos);
                });
                item.Tag = kind;
                root.DropDownItems.Add(item);
            }

            root.DropDownOpening += (_, _) =>
            {
                foreach (ToolStripItem raw in root.DropDownItems)
                {
                    if (raw is not ToolStripMenuItem item || item.Tag is not ThemeKind kind) continue;
                    item.Text = (Theme.Kind == kind ? "✓  " : "     ") + Theme.NameOf(kind);
                }
            };

            return root;
        }

        /// <summary>菜单被点关掉了：等它收干净，按原位置重新弹出来，并把主题子菜单展开。</summary>
        private static void Reopen(ContextMenuStrip menu, ToolStripMenuItem root, Point location)
        {
            var timer = new System.Windows.Forms.Timer { Interval = 90 };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                timer.Dispose();

                if (menu.IsDisposed || root.IsDisposed || root.DropDown.IsDisposed) return;
                if (menu.Visible) return;

                menu.Show(location);
                root.ShowDropDown();
            };
            timer.Start();
        }

        private sealed class Renderer : ToolStripRenderer
        {
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                var pal = Theme.P;
                using var fill = new SolidBrush(pal.PlateTop);
                e.Graphics.FillRectangle(fill, new Rectangle(Point.Empty, e.ToolStrip.Size));
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                var pal = Theme.P;
                using var pen = new Pen(Color.FromArgb(pal.Light ? 64 : 30, pal.Edge), 1f);
                e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected && !e.Item.Pressed) return;

                var pal = Theme.P;
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                var rect = new RectangleF(2f, 1f, e.Item.Width - 4f, e.Item.Height - 2f);
                using var path = Path(rect, 5f);
                // 浅底上white 根本看不见，浅色主题改用强调色淡淡铺一层
                var color = pal.Light
                    ? Color.FromArgb(e.Item.Pressed ? 46 : 28, pal.Accent)
                    : Color.FromArgb(e.Item.Pressed ? pal.CellPress : pal.CellHover, 255, 255, 255);
                using var fill = new SolidBrush(color);
                g.FillPath(fill, path);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                var pal = Theme.P;
                var color = !e.Item.Enabled ? pal.TextFaint
                    : e.Item.Selected ? pal.TextStrong
                    : pal.TextBody;
                var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont ?? e.Item.Font, e.TextRectangle, color, flags);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                var pal = Theme.P;
                var y = e.Item.Height / 2;
                using var pen = new Pen(pal.Divider, 1f);
                e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                var pal = Theme.P;
                var r = e.ArrowRectangle;
                var cx = r.X + r.Width / 2f;
                var cy = r.Y + r.Height / 2f;
                using var pen = new Pen(e.Item.Selected ? pal.TextStrong : pal.TextMuted, 1.4f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.DrawLine(pen, cx - 1.6f, cy - 2.6f, cx + 1.4f, cy);
                e.Graphics.DrawLine(pen, cx + 1.4f, cy, cx - 1.6f, cy + 2.6f);
            }
        }
    }
}
