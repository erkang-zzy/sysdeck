using System;
using System.Drawing;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>桌面悬浮小卡（TrafficMonitor 那类常驻显示）：可拖动、可置顶，位置记在配置里。</summary>
    internal sealed class DesktopWidget : Form
    {
        private readonly Sampler _sampler;
        private readonly AppSettings _settings;
        private readonly Timer _tick;
        private bool _dragging;
        private Point _grab;

        public event Action Closed;

        public DesktopWidget(Sampler sampler, AppSettings settings)
        {
            _sampler = sampler;
            _settings = settings;

            Text = "SysDeckWidget";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = settings.WidgetTopMost;
            BackColor = Theme.CanvasWarm;
            DoubleBuffered = true;
            Size = new Size(198, 122);

            var screen = Screen.PrimaryScreen.WorkingArea;
            var x = settings.WidgetX >= 0 ? settings.WidgetX : screen.Right - Width - 24;
            var y = settings.WidgetY >= 0 ? settings.WidgetY : screen.Top + 24;
            Location = new Point(
                Math.Max(screen.Left, Math.Min(screen.Right - Width, x)),
                Math.Max(screen.Top, Math.Min(screen.Bottom - Height, y)));

            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            Region = new Region(Theme.Round(new Rectangle(0, 0, Width, Height), 14));

            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                BackColor = Theme.CanvasWarm,
                ForeColor = Theme.Ink,
                Font = Theme.Body,
                Renderer = new ToolStripProfessionalRenderer(new SoftMenuColors())
            };

            var top = new ToolStripMenuItem("始终置顶") { Checked = settings.WidgetTopMost, CheckOnClick = true };
            top.CheckedChanged += (s, e) =>
            {
                TopMost = top.Checked;
                settings.WidgetTopMost = top.Checked;
                settings.Save();
            };

            var hide = new ToolStripMenuItem("隐藏悬浮窗");
            hide.Click += (s, e) => { Hide(); Closed?.Invoke(); };

            menu.Items.Add(top);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(hide);
            ContextMenuStrip = menu;

            _tick = new Timer { Interval = 1000 };
            _tick.Tick += (s, e) => Invalidate();
            Load += (s, e) => _tick.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;
                return cp;
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _grab = e.Location;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
            {
                Location = new Point(Left + e.X - _grab.X, Top + e.Y - _grab.Y);
                return;
            }
            Cursor = Cursors.SizeAll;
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                _settings.WidgetX = Left;
                _settings.WidgetY = Top;
                _settings.Save();
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);

            var m = _sampler.Snapshot();
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);

            Theme.FillRound(g, rect, 14, Theme.CanvasWarm);
            Theme.DrawRound(g, rect, 14, Theme.Line, 1f);

            Theme.DrawMark(g, new RectangleF(13f, 11f, 14f, 14f), Theme.Blue, Theme.Teal);
            Theme.Run(g, "SysDeck", Theme.Small, Theme.Faint, 32f, 10f);

            using (var pen = new Pen(Theme.Line, 1f))
                g.DrawLine(pen, 12, 32, Width - 12, 32);

            Cell(g, 13f, 40f, "CPU", m.CpuPercent < 0 ? "--" : m.CpuPercent.ToString("0") + "%",
                m.CpuTemp > 0 ? m.CpuTemp.ToString("0") + "°" : "");
            Cell(g, 104f, 40f, "GPU", m.GpuLoad <= 0 ? "--" : m.GpuLoad.ToString("0") + "%",
                m.GpuTemp > 0 ? m.GpuTemp.ToString("0") + "°" : "");
            Cell(g, 13f, 76f, "RAM", m.RamPercent.ToString("0") + "%",
                m.RamUsedGb.ToString("0.0") + "G");

            Theme.Run(g, "NET", Theme.Label, Theme.Faint, 104f, 76f);
            Theme.Run(g, "↑" + Theme.Speed(m.NetUp), Theme.Small, Theme.Teal, 104f, 90f);
            Theme.Run(g, "↓" + Theme.Speed(m.NetDown), Theme.Small, Theme.Violet, 148f, 90f);
        }

        private static void Cell(Graphics g, float x, float y, string label, string value, string extra)
        {
            Theme.Run(g, label, Theme.Label, Theme.Faint, x, y);
            var w = Theme.Run(g, value, Theme.Metric, Theme.Ink, x, y + 10f);
            if (extra.Length > 0)
                Theme.Run(g, extra, Theme.Small, Theme.Sub, w + 2f, y + 17f);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tick?.Dispose();
            base.Dispose(disposing);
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
