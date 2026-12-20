using System;
using System.Drawing;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>托盘入口：双击显示/隐藏，右键菜单清理与退出。</summary>
    internal sealed class TrayApp : IDisposable
    {
        private readonly NotifyIcon _icon;

        public TrayApp(TaskbarStrip strip, Sampler sampler, AppSettings settings)
        {
            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                BackColor = Theme.CanvasWarm,
                ForeColor = Theme.Ink,
                Font = Theme.Body,
                Padding = new Padding(4, 6, 4, 6),
                Renderer = new ToolStripProfessionalRenderer(new SoftMenuColors())
            };

            var toggle = new ToolStripMenuItem("显示 / 隐藏");
            toggle.Click += (s, e) => strip.ToggleVisible();

            var clean = new ToolStripMenuItem("一键清理");
            clean.Click += (s, e) => strip.RunClean(false);

            var quit = new ToolStripMenuItem("退出 SysDeck");
            quit.Click += (s, e) => strip.Quit();

            menu.Items.Add(toggle);
            menu.Items.Add(clean);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(quit);

            _icon = new NotifyIcon
            {
                Icon = BuildIcon(),
                Text = "SysDeck 小管家",
                Visible = true,
                ContextMenuStrip = menu
            };

            _icon.DoubleClick += (s, e) => strip.ToggleVisible();
        }

        private static Icon BuildIcon()
        {
            using var bmp = new Bitmap(32, 32);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            Theme.Prepare(g);
            Theme.DrawMark(g, new RectangleF(2, 2, 28, 28), Color.FromArgb(46, 52, 64), Theme.Teal);
            return Icon.FromHandle(bmp.GetHicon());
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
        }

        private sealed class SoftMenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Theme.CanvasWarm;
            public override Color ImageMarginGradientBegin => Theme.CanvasWarm;
            public override Color ImageMarginGradientMiddle => Theme.CanvasWarm;
            public override Color ImageMarginGradientEnd => Theme.CanvasWarm;
            public override Color MenuBorder => Theme.Line;
            public override Color MenuItemBorder => Theme.BlueSoft;
            public override Color MenuItemSelected => Theme.BlueSoft;
            public override Color SeparatorDark => Theme.Line;
            public override Color SeparatorLight => Theme.CanvasWarm;
        }
    }
}
