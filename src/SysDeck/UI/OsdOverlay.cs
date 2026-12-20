using System;
using System.Drawing;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>
    /// 自研游戏内 OSD：自己画的置顶·点击穿透·不抢焦点的分层窗，不依赖 RTSS。
    /// 前台出现全屏窗口（无边框 / 窗口化全屏）时在左上角浮一小片玻璃，切回桌面自动收起。
    /// 独占全屏模式下系统不允许任何窗口盖上去，那种情况只能靠 RTSS 兼容写入。
    /// </summary>
    internal sealed class OsdOverlay : GlassForm
    {
        private const int PadTop = 6;
        private const int PadBottom = 8;

        private readonly Sampler _sampler;
        private readonly Timer _tick;
        private bool _active = true;

        public OsdOverlay(Sampler sampler, bool active)
        {
            _sampler = sampler;
            _active = active;

            Text = "SysDeck OSD";
            TopMost = true;
            ShowInTaskbar = false;
            Size = new Size(MeasureWidth(), OsdHeight);

            _tick = new Timer { Interval = 800 };
            _tick.Tick += (s, e) => Pulse();
        }

        private const float Row1Y = PadTop + 1f;
        private const float Row2Y = PadTop + 23f;
        private const int OsdHeight = 48;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE：永远不抢游戏焦点
                cp.ExStyle |= 0x00000020;   // WS_EX_TRANSPARENT：鼠标点击直接穿过去
                return cp;
            }
        }

        protected override int Radius => 9;

        /// <summary>OSD 压在游戏画面上，做得太实挡视线，太透又读不清，190 左右最稳。</summary>
        protected override int PlateAlpha => 190;

        /// <summary>游戏画面后面做亚克力模糊没意义还占合成，直接关掉。</summary>
        protected override bool AcrylicEnabled => false;

        public bool Active => _active;

        public void SetActive(bool on)
        {
            _active = on;
            if (on) _tick.Start();
            else
            {
                _tick.Stop();
                if (Visible) Hide();
            }
        }

        /// <summary>每 0.8 秒判断一次：全屏才露头，露出后按 12 项数据重画。</summary>
        public void Pulse()
        {
            if (!_active || IsDisposed) return;

            Rectangle screen;
#if DEBUG
            // 调试用：没有全屏游戏时也能把 OSD 摆到主屏左上角看排版
            if (Environment.GetEnvironmentVariable("SYSDECK_OSD_FORCE") == "1")
            {
                screen = Screen.PrimaryScreen.Bounds;
            }
            else
#endif
            if (!Fullscreen.TryGetForegroundFullscreenBounds(out screen))
            {
                if (Visible) Hide();
                return;
            }

            var target = new Rectangle(screen.Left + 26, screen.Top + 26, Width, Height);
            if (Bounds != target) Bounds = target;

            if (!Visible) { Show(); RenderSoon(3); }

            // 顶上还有别的置顶窗（例如我们自己的弹层）时重新抬一次，保证压在游戏画面上
            if (TopMost) SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_TOPMOST|NOSIZE|NOMOVE|NOACTIVATE

            Render();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        private const float LeftPad = 19f;

        private static float SegWidth(Graphics g, string label, string value, string suffix)
        {
            var x = 7f;
            x += g.MeasureString(label, Theme.Label).Width + 3f;
            x += g.MeasureString(value, Theme.Value).Width + 2f;
            if (!string.IsNullOrEmpty(suffix)) x += g.MeasureString(suffix, Theme.Small).Width;
            return x;
        }

        /// <summary>按模板位数算宽（数字从 9 → 10 也不跳），高度固定。</summary>
        private static int MeasureWidth()
        {
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            Theme.Prepare(g);

            var row1 = SegWidth(g, "CPU", "88%", "88°") + 11f
                       + SegWidth(g, "GPU", "88%", "88°") + 11f
                       + SegWidth(g, "RAM", "88%", null);

            var row2 = g.MeasureString("内存 88.8/88.8G  ·  转速 8888  ·  ↑88.8M ↓88.8M", Theme.Small).Width;

            var w = Math.Max(LeftPad + row1, LeftPad + row2) + 12f;
            return (int)Math.Ceiling(Math.Max(280f, w));
        }

        protected override void PaintContent(Graphics g, Size size)
        {
            var m = _sampler.Snapshot();

            // 左侧一根陶土橙细条当入口标记：OSD 尺寸小，品牌标太糊，一根竖条最干净
            using (var path = Theme.RoundF(new RectangleF(9f, Row1Y + 1.5f, 3f, 15f), 1.5f))
            using (var brush = new SolidBrush(Theme.Blue))
                g.FillPath(brush, path);

            var y = Row1Y;
            var x = LeftPad;

            x = Segment(g, x, y, "CPU",
                m.CpuPercent < 0 ? "--" : m.CpuPercent.ToString("0") + "%",
                m.CpuTemp > 0 ? m.CpuTemp.ToString("0") + "°" : null, Theme.Blue);

            x = Segment(g, x + 11f, y, "GPU",
                m.GpuLoad <= 0 ? "--" : m.GpuLoad.ToString("0") + "%",
                m.GpuTemp > 0 ? m.GpuTemp.ToString("0") + "°" : null, Theme.Violet);

            Segment(g, x + 11f, y, "RAM", m.RamPercent.ToString("0") + "%", null, Theme.Rose);

            // 第二行：内存用量、风扇、网速
            var y2 = Row2Y;
            var x2 = LeftPad;

            x2 = Theme.Run(g, "内存 " + m.RamUsedGb.ToString("0.0") + "/" + m.RamTotalGb.ToString("0.0") + "G",
                Theme.Small, Theme.Sub, x2, y2);
            x2 = Theme.Run(g, "  ·  ", Theme.Small, Theme.Line, x2, y2);
            x2 = Theme.Run(g, "转速 " + (m.FanRpm > 0 ? m.FanRpm.ToString("0") : "--"),
                Theme.Small, Theme.Sub, x2, y2);
            x2 = Theme.Run(g, "  ·  ", Theme.Small, Theme.Line, x2, y2);
            x2 = Theme.Run(g, "↑" + Theme.Speed(m.NetUp), Theme.Small, Theme.Teal, x2, y2);
            Theme.Run(g, "  ↓" + Theme.Speed(m.NetDown), Theme.Small, Theme.Violet, x2, y2);
        }

        private static float Segment(Graphics g, float x, float y, string label, string value, string suffix, Color accent)
        {
            using (var dot = new SolidBrush(accent))
                g.FillEllipse(dot, x, y + 4.6f, 3.6f, 3.6f);

            x += 7f;
            x = Theme.Run(g, label, Theme.Label, Theme.Faint, x, y + 1.2f);
            x = Theme.Run(g, value, Theme.Value, Theme.Ink, x + 3f, y);
            if (!string.IsNullOrEmpty(suffix))
                x = Theme.Run(g, suffix, Theme.Small, Theme.Sub, x + 2f, y + 1.5f);
            return x;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tick?.Dispose();
            base.Dispose(disposing);
        }
    }
}
