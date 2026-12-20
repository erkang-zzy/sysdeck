using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>
    /// 任务栏常驻条（A 方案：独立置顶窗，不嵌任务栏）。
    /// 单行紧凑版：Win11 图标居中时贴图标区左侧，Win10 居左时塞进任务列表和托盘之间的空隙。
    /// </summary>
    internal sealed class TaskbarStrip : GlassForm
    {
        private const int StripHeight = 32;

        private readonly Sampler _sampler;
        private readonly AppSettings _settings;
        private readonly Cleaner _cleaner = new Cleaner();
        private readonly MemoryStats _stats = new MemoryStats();
        private RtssOsd _osd;
        private OsdOverlay _overlay;
        private readonly Timer _tick;

        private BubbleForm _bubble;
        private SettingsForm _settingsForm;
        internal TrayApp Tray;
        private string _toast = "";
        private DateTime _toastUntil;
        private bool _hover;
        private bool _autoBusy;
        private int _ticks;
        private long _lastTrimAt;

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
            ShowInTaskbar = false;
            TopMost = true;
            Size = new Size(settings.StripWidth, StripHeight);

            _tick = new Timer { Interval = 1000 };
            _tick.Tick += (s, e) => OnTick();

            Load += (s, e) =>
            {
                Reposition();
                _tick.Start();

#if DEBUG
                // 调试钩子：免手动点开设置面板
                if (Environment.GetEnvironmentVariable("SYSDECK_OPEN_SETTINGS") == "1")
                {
                    var once = new Timer { Interval = 1200 };
                    once.Tick += (a, b) => { once.Stop(); once.Dispose(); ShowSettings(); };
                    once.Start();
                }
#endif
            };

            // 自研 OSD 是常态，配置里开着就先把窗建好（不显示，等前台全屏才露头）
            if (settings.OsdOverlay)
            {
                _overlay = new OsdOverlay(sampler, true);
                _overlay.SetActive(true);
            }

            // PDH 首采很慢（本机约 2.5s），放后台预热，避免点开弹层时卡顿。
            Task.Run(() => { try { _stats.Refresh(); } catch { } });
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE：点条不抢前台
                return cp;
            }
        }

        protected override int Radius => 8;

        // 条子压在浅色任务栏上，太透就发白，暖砂色看不出来，所以比弹层实一点。
        protected override int PlateAlpha => 246;

        /// <summary>按模板字符算所需宽度（数字位数变化不改变宽度），上限取配置里的条宽。</summary>
        private int DesiredWidth()
        {
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            Theme.Prepare(g);

            var x = 29f;
            x = TemplateWidth(g, x, "CPU", "88%", "88°");
            x = TemplateWidth(g, x + 8f, "GPU", "88%", "88°");
            x = TemplateWidth(g, x + 8f, "RAM", "88%", null);

            return (int)Math.Ceiling(x + 9f);
        }

        private static float TemplateWidth(Graphics g, float x, string label, string value, string suffix)
        {
            x += 7f;
            x += g.MeasureString(label, Theme.Label).Width + 3f;
            x += g.MeasureString(value, Theme.Value).Width + 2f;
            if (!string.IsNullOrEmpty(suffix)) x += g.MeasureString(suffix, Theme.Small).Width;
            return x;
        }

        private void OnTick()
        {
            _ticks++;
            Reposition();
            Render();

            UpdateOsd();

            TryTrimWorkingSet();

            if (_ticks % 15 == 0) TryAutoCleanTimed();
        }

        /// <summary>
        /// 界面全关、闲置时把自己的工作集交还系统：任务管理器里常驻内存会掉到 10 MB 量级。
        /// 只是把冷页面换出去，私有内存不变，点开面板会重新换回来，所以最多 3 分钟做一次。
        /// </summary>
        private void TryTrimWorkingSet()
        {
            if (!_settings.TrimIdle || _ticks < 45) return;
            if (_bubble != null && _bubble.Visible) return;
            if (_settingsForm != null && _settingsForm.Visible) return;
            if (_overlay != null && !_overlay.IsDisposed && _overlay.Visible) return;

            if (_lastTrimAt != 0 && unchecked(Environment.TickCount - _lastTrimAt) < 3 * 60 * 1000) return;

            long ws;
            try { ws = Environment.WorkingSet; }
            catch { return; }

            if (ws < 45L * 1024 * 1024) return;

            _lastTrimAt = Environment.TickCount;
            WorkingSetTrim.Trim();
        }

        /// <summary>阈值 + 间隔的定时清理，照 SysPilot 的 TryAutoClean：只清缓存，静默跑。</summary>
        private void TryAutoCleanTimed()
        {
            if (!_settings.AutoClean || _autoBusy) return;

            var m = _sampler.Snapshot();
            if (!_cleaner.ShouldAutoRunTimed(m.RamPercent, _settings.AutoCleanThreshold, _settings.AutoCleanIntervalMin))
                return;

            _autoBusy = true;
            ShowToast("内存 " + m.RamPercent.ToString("0") + "%，自动清缓存…", 5);

            Task.Run(() =>
            {
                try { return _cleaner.AutoCleanCaches(); }
                catch { return 0L; }
            }).ContinueWith(t =>
            {
                var freed = t.Status == TaskStatus.RanToCompletion ? t.Result : 0;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _autoBusy = false;
                        ShowToast("自动清理完成 · 释放 " + Theme.Bytes(freed));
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
            var fan = m.FanRpm > 0 ? "FAN " + m.FanRpm.ToString("0") + "RPM" : "FAN --";
            var text = string.Format(
                "CPU {0}% {1}C   GPU {2}% {3}C   RAM {4}% {5}G   {6}   UP {7}  DN {8}",
                m.CpuPercent.ToString("0"),
                m.CpuTemp.ToString("0"),
                m.GpuLoad.ToString("0"),
                m.GpuTemp.ToString("0"),
                m.RamPercent.ToString("0"),
                m.RamUsedGb.ToString("0.0"),
                fan,
                Theme.Speed(m.NetUp),
                Theme.Speed(m.NetDown));

            _osd.Update(text);
        }

        /// <summary>自研 OSD 开关（自己画，不需要任何外部程序）。</summary>
        public void SetOverlayOsd(bool on)
        {
            _settings.OsdOverlay = on;
            _settings.Save();

            if (on)
            {
                if (_overlay == null || _overlay.IsDisposed) _overlay = new OsdOverlay(_sampler, true);
                _overlay.SetActive(true);
            }
            else
            {
                _overlay?.SetActive(false);
            }
        }

        public bool OverlayOsdActive => _overlay != null && !_overlay.IsDisposed && _overlay.Active;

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

        /// <summary>图标居中（Win11）→ 贴图标区左边；图标居左（Win10）→ 塞任务列表和托盘之间的空隙。</summary>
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
            var height = Math.Max(26, Math.Min(StripHeight, bar.Height - 16));
            var y = bar.Top + (bar.Height - height) / 2;

            var width = Math.Max(200, Math.Min(_settings.StripWidth, DesiredWidth()));
            int x;

            var list = TaskbarGeometry.TaskListRect();
            var centered = TaskbarGeometry.IconsCentered(bar);

            if (centered)
            {
                // 居中的图标区左边还有一大块空地，条子贴在这块空地的左端（也就是"任务栏最左边"）
                var leftLimit = list.HasValue ? list.Value.Left - 10 : bar.Left + bar.Width / 3;
                var available = leftLimit - (bar.Left + 8);
                width = Math.Max(200, Math.Min(width, available));
                x = leftLimit - width;
                if (x < bar.Left + 8) x = bar.Left + 8;
            }
            else
            {
                var tray = TaskbarGeometry.TrayNotifyRect();
                var rightLimit = tray.HasValue ? tray.Value.Left : bar.Right - 180;

                if (tray.HasValue)
                {
                    var ball = TaskbarGeometry.BallLeftNearTray(bar, tray.Value);
                    if (ball.HasValue) rightLimit = ball.Value;
                }

                var taskRight = TaskbarGeometry.TaskListRight(bar);
                var gap = rightLimit - taskRight - 12;

                if (gap >= width + 12)
                {
                    x = rightLimit - width - 6;
                }
                else
                {
                    width = Math.Min(width, 420);
                    x = bar.Left + 8;
                }
            }

            var bounds = new Rectangle(x, y, width, height);
            if (Bounds != bounds) Bounds = bounds;
        }

        protected override void PaintContent(Graphics g, Size size)
        {
            var m = _sampler.Snapshot();

            var markSize = 14f;
            Theme.DrawMark(g, new RectangleF(9f, (Height - markSize) / 2f, markSize, markSize),
                _hover ? Theme.Blue : Theme.Ink, Theme.Teal);

            var y = Height / 2f - 8.5f;
            var x = 29f;

            var cpuText = m.CpuPercent < 0 ? "--" : m.CpuPercent.ToString("0") + "%";
            var gpuText = m.GpuLoad <= 0 ? "--" : m.GpuLoad.ToString("0") + "%";

            x = Segment(g, x, y, "CPU", cpuText, m.CpuTemp > 0 ? m.CpuTemp.ToString("0") + "°" : null, Theme.Blue);
            x = Segment(g, x + 8f, y, "GPU", gpuText, m.GpuTemp > 0 ? m.GpuTemp.ToString("0") + "°" : null, Theme.Violet);

            if (DateTime.Now < _toastUntil && _toast.Length > 0)
            {
                Theme.Run(g, _toast, Theme.Small, Theme.Blue, x + 10f, y + 1f);
                return;
            }

            // 单行放不下 "12.0G"，只留百分比，具体在弹层里看
            x = Segment(g, x + 8f, y, "RAM", m.RamPercent.ToString("0") + "%", null, Theme.Rose);

            if (_settings.ShowNetwork && Width >= 250)
            {
                var up = "↑" + Theme.Speed(m.NetUp);
                var down = "↓" + Theme.Speed(m.NetDown);
                var upW = g.MeasureString(up, Theme.Small).Width;
                var downW = g.MeasureString(down, Theme.Small).Width;
                var rx = Width - 9f - upW - 8f - downW;
                if (rx > x + 6f)
                {
                    Theme.Run(g, up, Theme.Small, Theme.Teal, rx, y + 1.5f);
                    Theme.Run(g, down, Theme.Small, Theme.Violet, rx + upW + 8f, y + 1.5f);
                }
            }
        }

        /// <summary>一小段：色点 + 指标名 + 主数值 + 小号后缀，返回右边缘。</summary>
        private float Segment(Graphics g, float x, float y, string label, string value, string suffix, Color accent)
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

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Render();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Render();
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

        /// <summary>设置面板（条宽/阈值/间隔/开关）；托盘菜单和弹层都能打开。</summary>
        public void ShowSettings()
        {
            if (_settingsForm == null || _settingsForm.IsDisposed)
                _settingsForm = new SettingsForm(_settings, this, Tray);

            _bubble?.Hide();
            _settingsForm.ShowNear(this);
        }

        /// <summary>设置改动后立刻重排并重画（条宽/网速开关会变）。</summary>
        public void ApplySettings()
        {
            Reposition();
            Render();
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
            Render();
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
                _settingsForm?.Dispose();
                _osd?.Dispose();
                _overlay?.Dispose();
                _stats?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
