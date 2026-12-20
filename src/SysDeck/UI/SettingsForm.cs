using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>
    /// 设置面板：暖砂磨砂玻璃，开关与滑杆全部自绘（分层窗口放不了原生控件）。
    /// 改动即时生效：滑杆松手落盘，开关点一下立刻应用。
    /// </summary>
    internal sealed class SettingsForm : GlassForm
    {
        private const int W = 360;
        private const int H = 508;

        private enum Slider { None, Threshold, Interval, Width }

        private readonly AppSettings _s;
        private readonly TaskbarStrip _strip;
        private readonly TrayApp _tray;
        private readonly Timer _watch = new Timer { Interval = 120 };

        // 行布局
        private readonly Rectangle _autoCleanRow = new Rectangle(20, 62, W - 40, 46);
        private readonly Rectangle _thrTrack = new Rectangle(20, 142, W - 40, 6);
        private readonly Rectangle _intTrack = new Rectangle(20, 184, W - 40, 6);
        private readonly Rectangle _widTrack = new Rectangle(20, 226, W - 40, 6);
        private readonly Rectangle _showNetRow = new Rectangle(20, 242, W - 40, 46);
        private readonly Rectangle _osdRow = new Rectangle(20, 292, W - 40, 46);
        private readonly Rectangle _widgetRow = new Rectangle(20, 342, W - 40, 46);
        private readonly Rectangle _autoStartRow = new Rectangle(20, 392, W - 40, 46);
        private readonly Rectangle _reset = new Rectangle(20, 456, 150, 32);
        private readonly Rectangle _done = new Rectangle(182, 456, 158, 32);

        private const int ThrMin = 50, ThrMax = 95;
        private const int IntMin = 5, IntMax = 120;
        private const int WidMin = 240, WidMax = 420;

        private Slider _drag = Slider.None;

        public SettingsForm(AppSettings settings, TaskbarStrip strip, TrayApp tray)
        {
            _s = settings;
            _strip = strip;
            _tray = tray;

            Text = "SysDeckSettings";
            TopMost = true;
            Size = new Size(W, H);

            // 和弹层一样：点面板外面才收起
            _watch.Tick += (s, e) =>
            {
                if (Visible && (Control.MouseButtons & MouseButtons.Left) != 0 && !Bounds.Contains(Cursor.Position))
                    Hide();
            };
            VisibleChanged += (s, e) => { if (Visible) _watch.Start(); else _watch.Stop(); };
        }

        protected override int Radius => 16;
        protected override int PlateAlpha => 228;

        public void ShowNear(TaskbarStrip strip)
        {
            var screen = Screen.FromControl(strip).WorkingArea;
            var x = strip.Left + (strip.Width - Width) / 2;
            var y = strip.Top - Height - 10;
            x = Math.Max(screen.Left + 8, Math.Min(screen.Right - Width - 8, x));
            if (y < screen.Top + 8) y = screen.Top + 8;

            Location = new Point(x, y);
            Show(strip);
            Activate();
            RenderSoon();
        }

        // ---------- 绘制 ----------

        protected override void PaintContent(Graphics g, Size size)
        {
            Theme.DrawMark(g, new RectangleF(20f, 16f, 18f, 18f), Theme.Blue, Theme.Teal);
            Theme.Run(g, "设置", Theme.Title, Theme.Ink, 46f, 12f);

            var tag = "SysDeck · 暖砂";
            var tagW = g.MeasureString(tag, Theme.Small).Width;
            Theme.Run(g, tag, Theme.Small, Theme.Faint, W - 20f - tagW, 16f);

            using (var pen = new Pen(Theme.Line, 1f)) g.DrawLine(pen, 20, 50, W - 20, 50);

            // 开关 1：自动清理
            DrawToggle(g, _autoCleanRow, "自动清理", "内存到阈值就静默清缓存", _s.AutoClean);

            // 滑杆：阈值 / 间隔 / 条宽
            DrawSlider(g, "清理阈值", _s.AutoCleanThreshold + " %", _thrTrack,
                (_s.AutoCleanThreshold - ThrMin) / (double)(ThrMax - ThrMin));
            DrawSlider(g, "最小间隔", _s.AutoCleanIntervalMin + " 分钟", _intTrack,
                (_s.AutoCleanIntervalMin - IntMin) / (double)(IntMax - IntMin));
            DrawSlider(g, "任务栏条宽度", _s.StripWidth + " px", _widTrack,
                (_s.StripWidth - WidMin) / (double)(WidMax - WidMin));

            DrawToggle(g, _showNetRow, "显示网速", "条子右侧的 ↑↓", _s.ShowNetwork);
            DrawToggle(g, _osdRow, "游戏内 OSD", "自绘覆盖层，无边框全屏可见", _s.OsdOverlay);
            DrawToggle(g, _widgetRow, "桌面悬浮条", "右上角小长条，可拖动", _s.DesktopWidget);
            DrawToggle(g, _autoStartRow, "开机自启", "登录后自动运行", TrayApp.AutoStartEnabled());

            // 底部按钮
            Theme.FillRound(g, _reset, 9, Color.FromArgb(200, 255, 255, 255));
            Theme.DrawRound(g, _reset, 9, Theme.Line, 1f);
            var rw = g.MeasureString("恢复默认", Theme.Label).Width;
            Theme.Run(g, "恢复默认", Theme.Label, Theme.Sub,
                _reset.X + (_reset.Width - rw) / 2f, _reset.Y + (_reset.Height - 14f) / 2f - 1f);

            Theme.FillRound(g, _done, 9, Theme.Blue);
            var dw = g.MeasureString("完成", Theme.Button).Width;
            Theme.Run(g, "完成", Theme.Button, Theme.White,
                _done.X + (_done.Width - dw) / 2f, _done.Y + (_done.Height - 17f) / 2f - 1f);
        }

        private void DrawToggle(Graphics g, Rectangle row, string label, string hint, bool on)
        {
            Theme.Run(g, label, Theme.Body, Theme.Ink, row.X, row.Y + 7f);
            Theme.Run(g, hint, Theme.Small, Theme.Faint, row.X, row.Y + 25f);

            var sw = new Rectangle(row.Right - 42, row.Y + 9, 42, 22);
            var trackColor = on ? Theme.Blue : Color.FromArgb(224, 212, 195);
            Theme.FillRound(g, sw, 11, trackColor);

            var d = 16;
            var knobX = on ? sw.Right - d - 3 : sw.X + 3;
            using (var shadow = new SolidBrush(Color.FromArgb(34, 60, 42, 24)))
                g.FillEllipse(shadow, knobX, sw.Y + 4, d, d);
            using (var knob = new SolidBrush(Color.White))
                g.FillEllipse(knob, knobX, sw.Y + 3, d, d);
        }

        private void DrawSlider(Graphics g, string label, string value, Rectangle track, double ratio)
        {
            Theme.Run(g, label, Theme.Body, Theme.Sub, track.X, track.Y - 27f);

            var vw = g.MeasureString(value, Theme.Value).Width;
            Theme.Run(g, value, Theme.Value, Theme.Ink, track.Right - vw, track.Y - 28f);

            Theme.FillRound(g, track, 3, Theme.Line);

            ratio = Math.Max(0, Math.Min(1, ratio));
            var knuckle = track.X + (int)Math.Round(track.Width * ratio);
            var fillW = Math.Max(3, knuckle - track.X);
            using (var path = Theme.Round(new Rectangle(track.X, track.Y, fillW, track.Height), 3))
            using (var brush = new LinearGradientBrush(track, Theme.Blue, Theme.Teal, 0f))
                g.FillPath(brush, path);

            var knob = new Rectangle(knuckle - 7, track.Y + track.Height / 2 - 7, 14, 14);
            using (var path = Theme.Round(Rectangle.Inflate(knob, 1, 1), 8))
            using (var soft = new SolidBrush(Color.FromArgb(26, 90, 60, 30)))
                g.FillPath(soft, path);

            Theme.FillRound(g, knob, 7, Color.White);
            using (var pen = new Pen(Theme.Blue, 1.6f))
            using (var path = Theme.Round(knob, 7))
                g.DrawPath(pen, path);
        }

        // ---------- 交互 ----------

        private Rectangle SliderHit(Slider which) => which switch
        {
            Slider.Threshold => _thrTrack,
            Slider.Interval => _intTrack,
            Slider.Width => _widTrack,
            _ => Rectangle.Empty
        };

        private Slider HitTestSlider(Point p)
        {
            foreach (Slider s in new[] { Slider.Threshold, Slider.Interval, Slider.Width })
            {
                var r = SliderHit(s);
                var hit = new Rectangle(r.X - 8, r.Y - 14, r.Width + 16, r.Height + 28);
                if (hit.Contains(p)) return s;
            }
            return Slider.None;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            var which = HitTestSlider(e.Location);
            if (which != Slider.None)
            {
                _drag = which;
                DragTo(which, e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_drag != Slider.None)
            {
                DragTo(_drag, e.X);
            }
            else
            {
                var onSlider = HitTestSlider(e.Location) != Slider.None;
                var onButton = _reset.Contains(e.Location) || _done.Contains(e.Location)
                               || SwitchHit(_autoCleanRow).Contains(e.Location)
                               || SwitchHit(_showNetRow).Contains(e.Location)
                               || SwitchHit(_osdRow).Contains(e.Location)
                               || SwitchHit(_widgetRow).Contains(e.Location)
                               || SwitchHit(_autoStartRow).Contains(e.Location);
                Cursor = onSlider ? Cursors.Hand : onButton ? Cursors.Hand : Cursors.Default;
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_drag != Slider.None)
            {
                _drag = Slider.None;
                _s.Save();
                _strip.ApplySettings();
            }
            base.OnMouseUp(e);
        }

        private static Rectangle SwitchHit(Rectangle row) => new Rectangle(row.Right - 50, row.Y + 2, 54, 38);

        private void DragTo(Slider which, int x)
        {
            var track = SliderHit(which);
            var ratio = (x - track.X) / (double)track.Width;
            ratio = Math.Max(0, Math.Min(1, ratio));

            switch (which)
            {
                case Slider.Threshold:
                {
                    var v = ThrMin + (int)Math.Round(ratio * (ThrMax - ThrMin));
                    _s.AutoCleanThreshold = Math.Max(ThrMin, Math.Min(ThrMax, v));
                    break;
                }
                case Slider.Interval:
                {
                    var raw = IntMin + ratio * (IntMax - IntMin);
                    var v = (int)(Math.Round(raw / 5.0) * 5);
                    _s.AutoCleanIntervalMin = Math.Max(IntMin, Math.Min(IntMax, v));
                    break;
                }
                case Slider.Width:
                {
                    var raw = WidMin + ratio * (WidMax - WidMin);
                    var v = (int)(Math.Round(raw / 5.0) * 5);
                    _s.StripWidth = Math.Max(WidMin, Math.Min(WidMax, v));
                    break;
                }
            }

            Render();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (SwitchHit(_autoCleanRow).Contains(e.Location))
            {
                _s.AutoClean = !_s.AutoClean;
                _s.Save();
                Render();
            }
            else if (SwitchHit(_showNetRow).Contains(e.Location))
            {
                _s.ShowNetwork = !_s.ShowNetwork;
                _s.Save();
                _strip.ApplySettings();
                Render();
            }
            else if (SwitchHit(_osdRow).Contains(e.Location))
            {
                _strip.SetOverlayOsd(!_s.OsdOverlay);
                Render();
            }
            else if (SwitchHit(_widgetRow).Contains(e.Location))
            {
                _tray.SetWidgetState(!_s.DesktopWidget);
                Render();
            }
            else if (SwitchHit(_autoStartRow).Contains(e.Location))
            {
                var next = !TrayApp.AutoStartEnabled();
                TrayApp.SetAutoStart(next);
                Render();
            }
            else if (_reset.Contains(e.Location))
            {
                _s.AutoCleanThreshold = 80;
                _s.AutoCleanIntervalMin = 30;
                _s.StripWidth = 340;
                _s.Save();
                _strip.ApplySettings();
                Render();
            }
            else if (_done.Contains(e.Location))
            {
                _s.Save();
                Hide();
            }

            base.OnMouseClick(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _watch.Dispose();
            base.Dispose(disposing);
        }
    }
}
