using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>
    /// 任务栏常驻条（M0 验证过的 A 方案：独立置顶窗，不嵌任务栏）。
    /// 每秒重算落点：优先任务列表右侧到 360 球之间的空隙，放不下退到左侧空白区。
    /// </summary>
    internal sealed class TaskbarStrip : Form
    {
        private readonly Sampler _sampler;
        private readonly AppSettings _settings;
        private readonly Cleaner _cleaner = new Cleaner();
        private readonly MemoryStats _stats = new MemoryStats();
        private RtssOsd _osd;
        private readonly Timer _tick;
        private readonly StringFormat _tight = (StringFormat)StringFormat.GenericTypographic.Clone();

        private BubbleForm _bubble;
        private string _toast = "";
        private DateTime _toastUntil;
        private bool _hover;
        private bool _autoBusy;
        private int _ticks;
        private Size _lastSize;

        internal static void Log(string text)
        {
#if DEBUG
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "sysdeck-ui.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " " + text + Environment.NewLine);
            }
            catch { }
#endif
        }

        public event Action<long> CleanCompleted;

        public TaskbarStrip(Sampler sampler, AppSettings settings)
        {
            _sampler = sampler;
            _settings = settings;

            Text = "SysDeck";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.CanvasWarm;
            DoubleBuffered = true;
            Opacity = 1;
            Size = new Size(settings.StripWidth, 44);

            _tight.FormatFlags |= StringFormatFlags.NoWrap;
            _tight.FormatFlags |= StringFormatFlags.NoClip;

            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _tick = new Timer { Interval = 1000 };
            _tick.Tick += (s, e) => OnTick();

            Load += (s, e) =>
            {
                Reposition();
                _tick.Start();
            };

            // PDH 首采很慢（本机约 2.5s），放后台预热，避免点开弹层时卡顿。
            Task.Run(() => { try { _stats.Refresh(); } catch { } });
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;   // WS_EX_TOOLWINDOW：不进 Alt+Tab
                return cp;
            }
        }

        private void OnTick()
        {
            _ticks++;
            Reposition();
            Invalidate();

            UpdateOsd();

            if (_settings.AutoClean && !_autoBusy && _ticks % 30 == 0)
            {
                var m = _sampler.Snapshot();
                if (_cleaner.ShouldAutoRun(m.RamPercent, _settings.AutoCleanThreshold))
                    RunClean(true);
            }
        }

        /// <summary>RTSS 游戏内 OSD：每秒写一行纯 ASCII 数据；RTSS 没跑就每 15 秒重试一次。</summary>
        private void UpdateOsd()
        {
            if (!_settings.RtssOsd)
            {
                if (_osd != null && _osd.Ready)
                {
                    _osd.Clear();
                    _osd.Dispose();
                    _osd = null;
                }
                return;
            }

            if (_osd == null || !_osd.Ready)
            {
                if (_ticks % 15 != 1) return;
                _osd?.Dispose();
                _osd = new RtssOsd();
                if (!_osd.Ready) return;
            }

            var m = _sampler.Snapshot();
            var text = string.Format(
                "CPU {0}% {1}C   GPU {2}% {3}C   RAM {4}% {5}G   UP {6}  DN {7}",
                m.CpuPercent.ToString("0"),
                m.CpuTemp.ToString("0"),
                m.GpuLoad.ToString("0"),
                m.GpuTemp.ToString("0"),
                m.RamPercent.ToString("0"),
                m.RamUsedGb.ToString("0.0"),
                Theme.Speed(m.NetUp),
                Theme.Speed(m.NetDown));

            _osd.Update(text);
        }

        public void SetOsd(bool on)
        {
            _settings.RtssOsd = on;
            _settings.Save();
            if (!on)
            {
                _osd?.Clear();
                _osd?.Dispose();
                _osd = null;
            }
            else
            {
                _ticks = 0;
            }
        }

        private void Reposition()
        {
            var tb = TaskbarGeometry.Query();
            if (!tb.HasValue)
            {
                Visible = false;
                return;
            }

            if (!Visible) Visible = true;

            var bar = tb.Value;
            var tray = TaskbarGeometry.TrayNotifyRect();
            var rightLimit = tray.HasValue ? tray.Value.Left : bar.Right - 180;

            if (tray.HasValue)
            {
                var ball = TaskbarGeometry.BallLeftNearTray(bar, tray.Value);
                if (ball.HasValue) rightLimit = ball.Value;
            }

            var taskRight = TaskbarGeometry.TaskListRight(bar);
            var gap = rightLimit - taskRight - 12;

            var height = Math.Max(38, Math.Min(48, bar.Height - 12));
            var width = _settings.StripWidth;
            int x;

            if (gap >= 300)
            {
                width = Math.Min(width, gap);
                x = rightLimit - width - 6;
            }
            else
            {
                width = Math.Min(width, 620);
                x = bar.Left + 8;
            }

            var y = bar.Top + (bar.Height - height) / 2;
            var bounds = new Rectangle(x, y, width, height);

            if (Bounds != bounds) Bounds = bounds;
            if (_lastSize != bounds.Size)
            {
                Region?.Dispose();
                Region = new Region(Theme.Round(new Rectangle(0, 0, width, height), 10));
                _lastSize = bounds.Size;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);

            var m = _sampler.Snapshot();
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);

            Theme.FillRound(g, rect, 10, _hover ? Theme.SurfaceHover : Theme.CanvasWarm);
            Theme.DrawRound(g, rect, 10, _hover ? Color.FromArgb(226, 199, 170) : Theme.Line, 1f);

            var markSize = 20f;
            Theme.DrawMark(g, new RectangleF(13f, (Height - markSize) / 2f, markSize, markSize),
                _hover ? Theme.Blue : Theme.Ink, Theme.Teal);

            var left = 42f;
            var y1 = 6f;
            var y2 = 23f;

            var cpuText = m.CpuPercent < 0 ? "--" : m.CpuPercent.ToString("0") + "%";
            var gpuText = m.GpuLoad <= 0 ? "--" : m.GpuLoad.ToString("0") + "%";

            var x = left;
            x = Metric(g, x, y1, "CPU", cpuText, m.CpuTemp > 0 ? "· " + m.CpuTemp.ToString("0") + "°" : null, Theme.Blue);
            x = Metric(g, x + 18f, y1, "GPU", gpuText, m.GpuTemp > 0 ? "· " + m.GpuTemp.ToString("0") + "°" : null, Theme.Violet);

            if (DateTime.Now < _toastUntil && _toast.Length > 0)
            {
                Theme.Run(g, _toast, Theme.Body, Theme.Blue, left, y2 - 2);
            }
            else
            {
                var ramText = m.RamPercent.ToString("0") + "%";
                var ramSuffix = "· " + m.RamUsedGb.ToString("0.0") + "G";
                x = Metric(g, left, y2, "RAM", ramText, ramSuffix, Theme.Rose);

                if (_settings.ShowNetwork && Width >= 360)
                {
                    var up = "↑" + Theme.Speed(m.NetUp);
                    var down = "↓" + Theme.Speed(m.NetDown);
                    var upW = g.MeasureString(up, Theme.Small).Width;
                    var downW = g.MeasureString(down, Theme.Small).Width;
                    var rx = Width - 14f - upW - 10f - downW;
                    Theme.Run(g, up, Theme.Small, Theme.Teal, rx, y2 + 1);
                    Theme.Run(g, down, Theme.Small, Theme.Violet, rx + upW + 10f, y2 + 1);
                }
            }
        }

        private float Metric(Graphics g, float x, float y, string label, string value, string suffix, Color accent)
        {
            using (var dot = new SolidBrush(accent))
                g.FillEllipse(dot, x, y + 5.5f, 4.5f, 4.5f);

            x += 9f;
            x = Theme.Run(g, label, Theme.Label, Theme.Faint, x, y + 1f);
            x = Theme.Run(g, "  " + value, Theme.Value, Theme.Ink, x, y);
            if (!string.IsNullOrEmpty(suffix))
                x = Theme.Run(g, "  " + suffix, Theme.Small, Theme.Sub, x, y + 1f);
            return x;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            Log("strip click " + e.Button + " at " + e.Location);
            if (e.Button == MouseButtons.Left) ToggleBubble();
            base.OnMouseClick(e);
        }

        private void ToggleBubble()
        {
            try
            {
                Log("toggle bubble, existing=" + (_bubble != null) + " visible=" + (_bubble != null && _bubble.Visible));
                if (_bubble != null && _bubble.Visible)
                {
                    _bubble.Hide();
                    return;
                }

                if (_bubble == null || _bubble.IsDisposed)
                    _bubble = new BubbleForm(_sampler, _cleaner, _settings, _stats, this);

                _bubble.ShowNear(this);
                Log("bubble shown visible=" + _bubble.Visible + " bounds=" + _bubble.Bounds);
            }
            catch (Exception ex)
            {
                Log("bubble failed: " + ex);
            }
        }

        public void RunClean(bool auto)
        {
            if (_autoBusy) return;
            _autoBusy = true;
            ShowToast(auto ? "自动清理中…" : "清理中…");

            Task.Run(() => _cleaner.DeepClean()).ContinueWith(t =>
            {
                var freed = t.Status == TaskStatus.RanToCompletion ? t.Result : 0;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _autoBusy = false;
                        ShowToast((auto ? "自动清理完成 · " : "清理完成 · 释放 ") + Theme.Bytes(freed));
                        _bubble?.RefreshMemory();
                        CleanCompleted?.Invoke(freed);
                    }));
                }
                catch
                {
                    _autoBusy = false;
                }
            });
        }

        public void ShowToast(string text, int seconds = 4)
        {
            _toast = text;
            _toastUntil = DateTime.Now.AddSeconds(seconds);
            Invalidate();
        }

        public void ToggleVisible()
        {
            Visible = !Visible;
            if (Visible) Reposition();
        }

        public void Quit()
        {
            _tick.Stop();
            _bubble?.Close();
            Application.Exit();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tick?.Dispose();
                _bubble?.Dispose();
                _osd?.Dispose();
                _stats?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
