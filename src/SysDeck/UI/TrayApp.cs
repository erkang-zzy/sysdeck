using System;
using System.Drawing;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>托盘入口：双击显示/隐藏任务栏条，右键菜单管理悬浮窗、清理与退出。</summary>
    internal sealed class TrayApp : IDisposable
    {
        private readonly NotifyIcon _icon;
        private readonly Sampler _sampler;
        private readonly AppSettings _settings;
        private readonly TaskbarStrip _strip;
        private readonly ToolStripMenuItem _widgetItem;
        private DesktopWidget _widget;

        public TrayApp(TaskbarStrip strip, Sampler sampler, AppSettings settings)
        {
            _sampler = sampler;
            _settings = settings;
            _strip = strip;
            strip.Tray = this;

            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                BackColor = Theme.CanvasWarm,
                ForeColor = Theme.Ink,
                Font = Theme.Body,
                Padding = new Padding(4, 6, 4, 6),
                Renderer = new ToolStripProfessionalRenderer(new SoftMenuColors())
            };

            var toggle = new ToolStripMenuItem("显示 / 隐藏任务栏条");
            toggle.Click += (s, e) => strip.ToggleVisible();

            var widgetItem = new ToolStripMenuItem("桌面悬浮窗") { CheckOnClick = true, Checked = settings.DesktopWidget };
            widgetItem.CheckedChanged += (s, e) => SetWidget(widgetItem.Checked, widgetItem, strip);
            _widgetItem = widgetItem;

            var settingsItem = new ToolStripMenuItem("设置…");
            settingsItem.Click += (s, e) => strip.ShowSettings();

            var osdItem = new ToolStripMenuItem("游戏内 OSD（SysDeck 自绘）")
            {
                CheckOnClick = true,
                Checked = settings.OsdOverlay
            };
            osdItem.CheckedChanged += (s, e) => strip.SetOverlayOsd(osdItem.Checked);

            var rtssItem = new ToolStripMenuItem("游戏内 OSD · 兼容写入 RTSS")
            {
                CheckOnClick = true,
                Checked = settings.RtssOsd
            };
            rtssItem.CheckedChanged += (s, e) => strip.SetOsd(rtssItem.Checked);

            var clean = new ToolStripMenuItem("一键清理");
            clean.Click += (s, e) => strip.RunClean(false);

            var startupItem = new ToolStripMenuItem("开机自启") { CheckOnClick = true, Checked = AutoStartEnabled() };
            startupItem.CheckedChanged += (s, e) => SetAutoStart(startupItem.Checked);

            var about = new ToolStripMenuItem("SysDeck 0.1.0 · 暖砂") { Enabled = false };

            var quit = new ToolStripMenuItem("退出 SysDeck");
            quit.Click += (s, e) => strip.Quit();

            menu.Items.Add(toggle);
            menu.Items.Add(widgetItem);
            menu.Items.Add(osdItem);
            menu.Items.Add(rtssItem);
            menu.Items.Add(settingsItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(clean);
            menu.Items.Add(startupItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(about);
            menu.Items.Add(quit);

            _icon = new NotifyIcon
            {
                Icon = BuildIcon(),
                Text = "SysDeck 小管家",
                Visible = true,
                ContextMenuStrip = menu
            };

            _icon.DoubleClick += (s, e) => strip.ToggleVisible();

            if (settings.DesktopWidget) SetWidget(true, widgetItem, strip);
        }

        /// <summary>设置面板/菜单共用：开或关桌面悬浮条，并同步菜单勾选。</summary>
        public void SetWidgetState(bool on)
        {
            if (_widgetItem.Checked != on)
            {
                _widgetItem.Checked = on;   // 走 CheckedChanged，统一到 SetWidget
                return;
            }

            SetWidget(on, _widgetItem, _strip);
        }

        private void SetWidget(bool on, ToolStripMenuItem item, TaskbarStrip strip)
        {
            _settings.DesktopWidget = on;
            _settings.Save();

            if (on)
            {
                if (_widget == null || _widget.IsDisposed)
                {
                    _widget = new DesktopWidget(_sampler, _settings, strip);
                    _widget.WidgetHidden += () =>
                    {
                        _settings.DesktopWidget = false;
                        _settings.Save();
                        if (!item.Checked) return;
                        item.Checked = false;
                    };
                }
                _widget.Show();
                _widget.Activate();
            }
            else
            {
                _widget?.Hide();
            }
        }

        internal static bool AutoStartEnabled()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run");
                return key?.GetValue("SysDeck") != null;
            }
            catch { return false; }
        }

        internal static void SetAutoStart(bool on)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run");
                if (key == null) return;
                if (on) key.SetValue("SysDeck", "\"" + Application.ExecutablePath + "\"");
                else key.DeleteValue("SysDeck", false);
            }
            catch { }
        }

        private static Icon BuildIcon()
        {
            using var bmp = new Bitmap(32, 32);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            Theme.Prepare(g);
            Theme.DrawMark(g, new RectangleF(2, 2, 28, 28), Color.FromArgb(54, 42, 32), Theme.Teal);
            return Icon.FromHandle(bmp.GetHicon());
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
            _widget?.Dispose();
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
