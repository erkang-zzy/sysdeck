using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>点任务栏条弹出的面板：内存读数 + 一键清理 + 隐藏/退出。视觉与任务栏条同源。</summary>
    internal sealed class BubbleForm : Form
    {
        private readonly Sampler _sampler;
        private readonly Cleaner _cleaner;
        private readonly AppSettings _settings;
        private readonly TaskbarStrip _owner;
        private readonly MemoryStats _stats;

        private readonly Rectangle _primary = new Rectangle(20, 158, 280, 38);
        private readonly Rectangle _hide = new Rectangle(20, 208, 136, 30);
        private readonly Rectangle _quit = new Rectangle(164, 208, 136, 30);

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

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            Text = "SysDeckBubble";
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.CanvasWarm;
            DoubleBuffered = true;
            Opacity = 1;
            Size = new Size(320, 260);

            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            UpdateRegion();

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

        private void OnCleanCompleted(long freed)
        {
            _busy = false;
            _status = freed > 0 ? "已释放 " + Theme.Bytes(freed) : "已经很干净了";
            RefreshMemory();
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

        private void UpdateRegion()
        {
            Region?.Dispose();
            Region = new Region(Theme.Round(new Rectangle(0, 0, Width, Height), 16));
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
        }

        public void RefreshMemory()
        {
            try { _stats.Refresh(); } catch { }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var brush = new LinearGradientBrush(rect, Theme.Canvas, Theme.CanvasWarm, 90f))
                g.FillRectangle(brush, rect);
            Theme.DrawRound(g, rect, 16, Theme.Line, 1f);

            var m = _sampler.Snapshot();

            Theme.DrawMark(g, new RectangleF(20f, 17f, 20f, 20f), Theme.Blue, Theme.Teal);
            Theme.Run(g, "SysDeck", Theme.Title, Theme.Ink, 47f, 11f);
            var sub = "内存小管家";
            var subWidth = g.MeasureString(sub, Theme.Small).Width;
            Theme.Run(g, sub, Theme.Small, Theme.Faint, Width - 20f - subWidth, 16f);

            // 主读数：大字 + 单位小字
            var used = m.RamUsedGb.ToString("0.0");
            var total = m.RamTotalGb.ToString("0.0");
            var usedWidth = Theme.Run(g, used, Theme.Display, Theme.Ink, 20f, 52f);
            Theme.Run(g, " / " + total + " GB", Theme.Small, Theme.Faint, usedWidth + 2f, 70f);

            var pctText = m.RamPercent.ToString("0") + "%";
            var pillWidth = g.MeasureString(pctText, Theme.Value).Width + 20f;
            var pill = new Rectangle((int)(Width - 20f - pillWidth), 58, (int)pillWidth, 22);
            Theme.FillRound(g, pill, 11, m.RamPercent >= _settings.AutoCleanThreshold ? Color.FromArgb(255, 242, 233) : Theme.BlueSoft);
            var pctColor = m.RamPercent >= _settings.AutoCleanThreshold ? Theme.Amber : Theme.Blue;
            Theme.Run(g, pctText, Theme.Value, pctColor,
                pill.X + (pill.Width - g.MeasureString(pctText, Theme.Value).Width) / 2f, pill.Y + 5f);

            // 进度条
            var track = new Rectangle(20, 102, Width - 40, 6);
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
                g.DrawLine(pen, 20, 122, Width - 20, 122);

            // 可释放（左）与上次清理结果（右同一行）
            Theme.Run(g, "可释放", Theme.Label, Theme.Faint, 20f, 134f);
            var releasable = Cleaner.ReleasableBytes(_stats);
            Theme.Run(g, Theme.Bytes(releasable), Theme.Value, Theme.Teal, 64f, 132f);

            if (_status.Length > 0)
            {
                var statusWidth = g.MeasureString(_status, Theme.Small).Width;
                Theme.Run(g, _status, Theme.Small, Theme.Sub, Width - 20f - statusWidth, 134f);
            }

            // 主按钮
            var primaryColor = _busy ? Theme.BlueSoft : Theme.Blue;
            Theme.FillRound(g, _primary, 10, primaryColor);
            var text = _busy ? "清理中…" : "一键清理";
            var size = g.MeasureString(text, Theme.Button);
            Theme.Run(g, text, Theme.Button, _busy ? Theme.Blue : Theme.White,
                _primary.X + (_primary.Width - size.Width) / 2f,
                _primary.Y + (_primary.Height - size.Height) / 2f - 1);

            DrawGhost(g, _hide, "隐藏");
            DrawGhost(g, _quit, "退出");
        }

        private void DrawGhost(Graphics g, Rectangle rect, string text)
        {
            Theme.FillRound(g, rect, 8, Theme.Canvas);
            Theme.DrawRound(g, rect, 8, Theme.Line, 1f);

            var size = g.MeasureString(text, Theme.Label);
            Theme.Run(g, text, Theme.Label, Theme.Sub,
                rect.X + (rect.Width - size.Width) / 2f,
                rect.Y + (rect.Height - size.Height) / 2f - 1);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = _primary.Contains(e.Location) || _hide.Contains(e.Location) || _quit.Contains(e.Location)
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
                Invalidate();
                _owner.RunClean(false);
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
