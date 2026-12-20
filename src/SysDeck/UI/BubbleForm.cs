using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>点任务栏条弹出的面板：内存读数 + 风扇 + 一键清理。玻璃底板由 GlassForm 画。</summary>
    internal sealed class BubbleForm : GlassForm
    {
        private readonly Sampler _sampler;
        private readonly Cleaner _cleaner;
        private readonly AppSettings _settings;
        private readonly TaskbarStrip _owner;
        private readonly MemoryStats _stats;

        private readonly Rectangle _primary = new Rectangle(20, 176, 280, 38);
        private readonly Rectangle _settingsButton = new Rectangle(20, 226, 88, 30);
        private readonly Rectangle _hide = new Rectangle(116, 226, 88, 30);
        private readonly Rectangle _quit = new Rectangle(212, 226, 88, 30);

        private string _status = "";
        private bool _busy;
        private readonly Timer _watch = new Timer { Interval = 120 };

        public BubbleForm(Sampler sampler, Cleaner cleaner, AppSettings settings, MemoryStats stats, TaskbarStrip owner)
        {
            _sampler = sampler;
            _cleaner = cleaner;
            _settings = settings;
            _stats = stats;
            _owner = owner;

            Text = "SysDeckBubble";
            TopMost = true;
            Size = new Size(320, 278);

            // 点面板外面才收起：不用 Deactivate，避免清理时焦点变化把面板弹掉。
            _watch.Tick += (s, e) =>
            {
                if (Visible && (Control.MouseButtons & MouseButtons.Left) != 0 && !Bounds.Contains(Cursor.Position))
                    Hide();
            };
            VisibleChanged += (s, e) => { if (Visible) _watch.Start(); else _watch.Stop(); };

            Load += (s, e) => RefreshMemory();
            owner.CleanCompleted += OnCleanCompleted;
        }

        protected override int Radius => 16;
        protected override int PlateAlpha => 226;

        private void OnCleanCompleted(long freed)
        {
            _busy = false;
            _status = freed > 0 ? "已释放 " + Theme.Bytes(freed) : "已经很干净了";
            RefreshMemory();
        }

        public void ShowNear(TaskbarStrip strip)
        {
            RefreshMemory();

            var screen = Screen.FromControl(strip).WorkingArea;
            var x = strip.Left + (strip.Width - Width) / 2;
            var y = strip.Top - Height - 10;

            x = Math.Max(screen.Left + 8, Math.Min(screen.Right - Width - 8, x));
            if (y < screen.Top + 8) y = strip.Bottom + 10;

            Location = new Point(x, y);
            Show(strip);
            Activate();
            RenderSoon();
        }

        public void RefreshMemory()
        {
            try { _stats.Refresh(); } catch { }
            Render();
        }

        protected override void PaintContent(Graphics g, Size size)
        {
            var m = _sampler.Snapshot();

            Theme.DrawMark(g, new RectangleF(20f, 17f, 20f, 20f), Theme.Blue, Theme.Teal);
            Theme.Run(g, "SysDeck", Theme.Title, Theme.Ink, 47f, 11f);
            var sub = "内存小管家";
            var subWidth = g.MeasureString(sub, Theme.Small).Width;
            Theme.Run(g, sub, Theme.Small, Theme.Faint, Width - 20f - subWidth, 16f);

            var used = m.RamUsedGb.ToString("0.0");
            var total = m.RamTotalGb.ToString("0.0");
            var usedWidth = Theme.Run(g, used, Theme.Display, Theme.Ink, 20f, 50f);
            Theme.Run(g, " / " + total + " GB", Theme.Small, Theme.Faint, usedWidth + 2f, 68f);

            var pctText = m.RamPercent.ToString("0") + "%";
            var pillWidth = g.MeasureString(pctText, Theme.Value).Width + 20f;
            var pill = new Rectangle((int)(Width - 20f - pillWidth), 56, (int)pillWidth, 22);
            Theme.FillRound(g, pill, 11, m.RamPercent >= _settings.AutoCleanThreshold ? Color.FromArgb(255, 242, 233) : Theme.BlueSoft);
            var pctColor = m.RamPercent >= _settings.AutoCleanThreshold ? Theme.Amber : Theme.Blue;
            Theme.Run(g, pctText, Theme.Value, pctColor,
                pill.X + (pill.Width - g.MeasureString(pctText, Theme.Value).Width) / 2f, pill.Y + 5f);

            var track = new Rectangle(20, 100, Width - 40, 6);
            Theme.FillRound(g, track, 3, Theme.Line);
            var pct = Math.Max(0, Math.Min(100, m.RamPercent));
            var fillWidth = (int)(track.Width * pct / 100d);
            if (fillWidth > 3)
            {
                using var path = Theme.Round(new Rectangle(track.X, track.Y, fillWidth, track.Height), 3);
                using var brush = new LinearGradientBrush(track, Theme.Blue, Theme.Teal, 0f);
                g.FillPath(brush, path);
            }

            using (var pen = new Pen(Theme.Line, 1f))
                g.DrawLine(pen, 20, 120, Width - 20, 120);

            Theme.Run(g, "可释放", Theme.Label, Theme.Faint, 20f, 132f);
            var releasable = Cleaner.ReleasableBytes(_stats);
            Theme.Run(g, Theme.Bytes(releasable), Theme.Value, Theme.Teal, 64f, 130f);

            if (_status.Length > 0)
            {
                var statusWidth = g.MeasureString(_status, Theme.Small).Width;
                Theme.Run(g, _status, Theme.Small, Theme.Sub, Width - 20f - statusWidth, 132f);
            }

            // 风扇：读不到就显示 --
            Theme.Run(g, "风扇", Theme.Label, Theme.Faint, 20f, 154f);
            var fan = m.FanRpm > 0 ? m.FanRpm.ToString("0") + " RPM" : "--";
            Theme.Run(g, fan, Theme.Value, m.FanRpm > 0 ? Theme.Ink : Theme.Faint, 64f, 152f);

            // 风扇行右侧优先显示上一轮定时清理的结果（照 SysPilot 的 AutoCleanStatus），没清过就显示网速
            var right = _cleaner.LastAutoStatus.Length > 0
                ? _cleaner.LastAutoStatus
                : "↑" + Theme.Speed(m.NetUp) + "   ↓" + Theme.Speed(m.NetDown);
            var rightColor = _cleaner.LastAutoStatus.Length > 0 ? Theme.Teal : Theme.Sub;
            var rightWidth = g.MeasureString(right, Theme.Small).Width;
            Theme.Run(g, right, Theme.Small, rightColor, Width - 20f - rightWidth, 154f);

            var primaryColor = _busy ? Theme.BlueSoft : Theme.Blue;
            Theme.FillRound(g, _primary, 10, primaryColor);
            var text = _busy ? "清理中…" : "一键清理";
            var sizeText = g.MeasureString(text, Theme.Button);
            Theme.Run(g, text, Theme.Button, _busy ? Theme.Blue : Theme.White,
                _primary.X + (_primary.Width - sizeText.Width) / 2f,
                _primary.Y + (_primary.Height - sizeText.Height) / 2f - 1);

            DrawGhost(g, _settingsButton, "设置");
            DrawGhost(g, _hide, "隐藏");
            DrawGhost(g, _quit, "退出");
        }

        private void DrawGhost(Graphics g, Rectangle rect, string text)
        {
            Theme.FillRound(g, rect, 8, Color.FromArgb(200, 255, 255, 255));
            Theme.DrawRound(g, rect, 8, Theme.Line, 1f);

            var size = g.MeasureString(text, Theme.Label);
            Theme.Run(g, text, Theme.Label, Theme.Sub,
                rect.X + (rect.Width - size.Width) / 2f,
                rect.Y + (rect.Height - size.Height) / 2f - 1);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = _primary.Contains(e.Location) || _settingsButton.Contains(e.Location)
                     || _hide.Contains(e.Location) || _quit.Contains(e.Location)
                ? Cursors.Hand
                : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (_primary.Contains(e.Location) && !_busy)
            {
                _busy = true;
                _status = "正在深度清理…";
                Render();
                _owner.RunClean(false);
            }
            else if (_settingsButton.Contains(e.Location))
            {
                Hide();
                _owner.ShowSettings();
            }
            else if (_hide.Contains(e.Location))
            {
                Hide();
            }
            else if (_quit.Contains(e.Location))
            {
                _owner.Quit();
            }

            base.OnMouseClick(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _owner.CleanCompleted -= OnCleanCompleted;
                _watch.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

