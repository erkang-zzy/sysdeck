using System;
using System.Drawing;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>
    /// 桌面小长条（照 SysPilot 的小长条：一条细横条，不占地方）。
    /// 可拖动、可置顶、带一键加速按钮；位置记在配置里。
    /// </summary>
    internal sealed class DesktopWidget : GlassForm
    {
        private const int BarHeight = 32;
        private const int PillBoostWidth = 46;
        private const int PillPinWidth = 28;
        private const int PillGap = 6;
        private const int RightPad = 8;

        private readonly Sampler _sampler;
        private readonly AppSettings _settings;
        private readonly TaskbarStrip _owner;
        private readonly Timer _tick;

        private Rectangle _boost;
        private Rectangle _pin;

        private bool _dragging;
        private bool _moved;
        private Point _grab;
        private string _status = "";
        private DateTime _statusUntil;
        private bool _busy;

        public event Action WidgetHidden;

        public DesktopWidget(Sampler sampler, AppSettings settings, TaskbarStrip owner)
        {
            _sampler = sampler;
            _settings = settings;
            _owner = owner;

            Text = "SysDeckWidget";
            TopMost = settings.WidgetTopMost;
            Size = new Size(MeasuredWidth(), BarHeight);
            LayoutPills();

            var screen = Screen.PrimaryScreen.WorkingArea;
            var x = settings.WidgetX >= 0 ? settings.WidgetX : screen.Right - Width - 24;
            var y = settings.WidgetY >= 0 ? settings.WidgetY : screen.Top + 24;
            Location = new Point(
                Math.Max(screen.Left, Math.Min(screen.Right - Width, x)),
                Math.Max(screen.Top, Math.Min(screen.Bottom - Height, y)));

            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                BackColor = Theme.CanvasWarm,
                ForeColor = Theme.Ink,
                Font = Theme.Body,
                Renderer = new ToolStripProfessionalRenderer(new SoftMenuColors())
            };

            var boost = new ToolStripMenuItem("一键加速");
            boost.Click += (s, e) => Boost();

            var top = new ToolStripMenuItem("始终置顶") { Checked = settings.WidgetTopMost, CheckOnClick = true };
            top.CheckedChanged += (s, e) =>
            {
                TopMost = top.Checked;
                settings.WidgetTopMost = top.Checked;
                settings.Save();
                Render();
            };

            var reset = new ToolStripMenuItem("回到右上角");
            reset.Click += (s, e) =>
            {
                var area = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(area.Right - Width - 24, area.Top + 24);
                settings.WidgetX = Left;
                settings.WidgetY = Top;
                settings.Save();
            };

            var hide = new ToolStripMenuItem("隐藏悬浮窗");
            hide.Click += (s, e) => { Hide(); WidgetHidden?.Invoke(); };

            menu.Items.Add(boost);
            menu.Items.Add(top);
            menu.Items.Add(reset);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(hide);
            ContextMenuStrip = menu;

            _tick = new Timer { Interval = 1000 };
            _tick.Tick += (s, e) => { GrowIfNeeded(); Render(); };
            Load += (s, e) => _tick.Start();

            _owner.CleanCompleted += OnCleanCompleted;
        }

        protected override int Radius => 8;
        protected override int PlateAlpha => 234;

        /// <summary>
        /// 按当前真实数值量宽度：只增不减。数值位数变多时会长一点，但不会在 9%↔10% 之间来回抖。
        /// </summary>
        private int MeasuredWidth()
        {
            var m = _sampler.Snapshot();
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            Theme.Prepare(g);

            var x = 29f;
            x = SegmentWidth(g, x, "CPU", m.CpuPercent < 0 ? "--" : m.CpuPercent.ToString("0") + "%",
                m.CpuTemp > 0 ? m.CpuTemp.ToString("0") + "°" : null);
            x = SegmentWidth(g, x + 7f, "GPU", m.GpuLoad <= 0 ? "--" : m.GpuLoad.ToString("0") + "%",
                m.GpuTemp > 0 ? m.GpuTemp.ToString("0") + "°" : null);
            x = SegmentWidth(g, x + 7f, "RAM", m.RamPercent.ToString("0") + "%", null);

            var pills = PillBoostWidth + PillGap + PillPinWidth + RightPad;

            // 网速不进桌面条：任务栏条和弹层里都有，条子优先瘦
            return (int)Math.Ceiling(x + 10f + pills);
        }

        private static float SegmentWidth(Graphics g, float x, string label, string value, string suffix)
        {
            x += 7f;
            x += g.MeasureString(label, Theme.Label).Width + 3f;
            x += g.MeasureString(value, Theme.Value).Width + 2f;
            if (!string.IsNullOrEmpty(suffix)) x += g.MeasureString(suffix, Theme.Small).Width;
            return x;
        }

        /// <summary>数值变宽了就把窗口跟着放宽，永远不缩（避免每秒跳来跳去）。</summary>
        private void GrowIfNeeded()
        {
            var want = MeasuredWidth();
            if (want <= Width) return;

            Width = want;
            LayoutPills();
        }
        private void LayoutPills()
        {
            _pin = new Rectangle(Width - RightPad - PillPinWidth, 5, PillPinWidth, 22);
            _boost = new Rectangle(_pin.Left - PillGap - PillBoostWidth, 5, PillBoostWidth, 22);
        }

        private void OnCleanCompleted(long freed)
        {
            _busy = false;
            _status = freed > 0 ? "已释放 " + Theme.Bytes(freed) : "已经很干净了";
            _statusUntil = DateTime.Now.AddSeconds(4);
            Render();
        }

        private void Boost()
        {
            if (_busy) return;
            _busy = true;
            _status = "加速中…";
            _statusUntil = DateTime.Now.AddSeconds(20);
            Render();
            _owner.RunClean(false);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _moved = false;
                _grab = e.Location;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
            {
                if (Math.Abs(e.X - _grab.X) + Math.Abs(e.Y - _grab.Y) > 2) _moved = true;
                Location = new Point(Left + e.X - _grab.X, Top + e.Y - _grab.Y);
                return;
            }

            Cursor = _boost.Contains(e.Location) || _pin.Contains(e.Location) ? Cursors.Hand : Cursors.SizeAll;
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                if (_moved)
                {
                    _settings.WidgetX = Left;
                    _settings.WidgetY = Top;
                    _settings.Save();
                }
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !_moved)
            {
                if (_boost.Contains(e.Location))
                {
                    Boost();
                    return;
                }

                if (_pin.Contains(e.Location))
                {
                    TopMost = !TopMost;
                    _settings.WidgetTopMost = TopMost;
                    _settings.Save();
                    Render();
                    return;
                }
            }

            base.OnMouseClick(e);
        }

        protected override void PaintContent(Graphics g, Size size)
        {
            var m = _sampler.Snapshot();
            var y = Height / 2f - 8.5f;

            Theme.DrawMark(g, new RectangleF(9f, (Height - 14f) / 2f, 14f, 14f), Theme.Ink, Theme.Teal);

            if (DateTime.Now < _statusUntil && _status.Length > 0)
            {
                Theme.Run(g, _status, Theme.Body, Theme.Blue, 29f, y);
            }
            else
            {
                var x = 29f;
                x = Segment(g, x, y, "CPU", m.CpuPercent < 0 ? "--" : m.CpuPercent.ToString("0") + "%",
                    m.CpuTemp > 0 ? m.CpuTemp.ToString("0") + "°" : null, Theme.Blue);
                x = Segment(g, x + 7f, y, "GPU", m.GpuLoad <= 0 ? "--" : m.GpuLoad.ToString("0") + "%",
                    m.GpuTemp > 0 ? m.GpuTemp.ToString("0") + "°" : null, Theme.Violet);
                x = Segment(g, x + 7f, y, "RAM", m.RamPercent.ToString("0") + "%", null, Theme.Rose);

                if (x < _boost.Left - 8f)
                {
                    var up = "↑" + Theme.Speed(m.NetUp);
                    var down = "↓" + Theme.Speed(m.NetDown);
                    var w = g.MeasureString(up + " ", Theme.Small).Width + g.MeasureString(down, Theme.Small).Width;
                    var rx = _boost.Left - 8f - w;
                    if (rx > x + 4f)
                    {
                        Theme.Run(g, up, Theme.Small, Theme.Teal, rx, y + 1.5f);
                        Theme.Run(g, down, Theme.Small, Theme.Violet, rx + g.MeasureString(up, Theme.Small).Width + 5f, y + 1.5f);
                    }
                }
            }

            // 一键加速
            Theme.FillRound(g, _boost, 7, _busy ? Theme.BlueSoft : Theme.Blue);
            var boostText = _busy ? "…" : "加速";
            var bw = g.MeasureString(boostText, Theme.Button).Width;
            Theme.Run(g, boostText, Theme.Button, _busy ? Theme.Blue : Theme.White,
                _boost.X + (_boost.Width - bw) / 2f, _boost.Y + 4f);

            // 置顶开关
            var on = TopMost;
            Theme.FillRound(g, _pin, 7, on ? Theme.BlueSoft : Color.FromArgb(190, 255, 255, 255));
            Theme.DrawRound(g, _pin, 7, on ? Theme.Blue : Theme.Line, 1f);
            var pinText = "顶";
            var pw = g.MeasureString(pinText, Theme.Small).Width;
            Theme.Run(g, pinText, Theme.Small, on ? Theme.Blue : Theme.Faint,
                _pin.X + (_pin.Width - pw) / 2f, _pin.Y + 5f);
        }

        private static float Segment(Graphics g, float x, float y, string label, string value, string suffix, Color accent)
        {
            using (var dot = new SolidBrush(accent))
                g.FillEllipse(dot, x, y + 4.5f, 3.6f, 3.6f);

            x += 7f;
            x = Theme.Run(g, label, Theme.Label, Theme.Faint, x, y + 1.2f);
            x = Theme.Run(g, value, Theme.Value, Theme.Ink, x + 3f, y);
            if (!string.IsNullOrEmpty(suffix))
                x = Theme.Run(g, suffix, Theme.Small, Theme.Sub, x + 2f, y + 1.5f);
            return x;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tick?.Dispose();
                _owner.CleanCompleted -= OnCleanCompleted;
            }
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
