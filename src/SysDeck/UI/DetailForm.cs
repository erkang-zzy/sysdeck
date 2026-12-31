using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>详情：玻璃面板，CPU/GPU/内存 90 秒走势 + 私有内存 Top10 进程。</summary>
    public sealed class DetailForm : GlassDialog
    {
        /// <summary>普通可激活窗口：点击拿焦点，Z 序交给 Windows，不再靠置顶硬推。</summary>
        protected override bool AllowActivation => true;
        private const int Samples = 90;
        private const int TopCount = 10;

        private const float ChartLeft = 60f;
        private const float ChartTop = 46f;
        private const float ChartHeight = 70f;
        private const float ChartGap = 8f;
        private const float ListTitleTop = 274f;
        private const float ListTop = 300f;

        private static readonly Color CpuColor = Color.FromArgb(30, 108, 214);
        private static readonly Color GpuColor = Color.FromArgb(24, 138, 92);
        private static readonly Color RamColor = Color.FromArgb(196, 124, 18);

        private readonly HardwareMonitor? _monitor;
        private readonly float[] _cpu = new float[Samples];
        private readonly float[] _gpu = new float[Samples];
        private readonly float[] _ram = new float[Samples];
        private int _cursor;

        private readonly List<ProcRow> _rows = new();
        private readonly System.Windows.Forms.Timer _timer;
        private readonly System.Windows.Forms.Timer _processTimer;
        private bool _busy;

        public DetailForm(HardwareMonitor? monitor) : base("实时详情", 500f, 600f)
        {
            _monitor = monitor;

            AddButton("close", "关闭", false, 74f);

            StatusText = "每秒采样 · 进程每 5 秒刷新";
            FinishInit();

            _timer = new System.Windows.Forms.Timer { Interval = 1000 };
            _timer.Tick += (_, _) => Sample();

            _processTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            _processTimer.Tick += (_, _) => _ = RefreshProcessesAsync();

            Shown += (_, _) =>
            {
                Sample();
                _ = RefreshProcessesAsync();
                _timer.Start();
                _processTimer.Start();
            };
        }

        private void Sample()
        {
            if (_monitor == null) return;

            try
            {
                // 驱动读数由主窗那条后台读数线程统一刷（一次 180ms）。
                // 这里以前自己 RefreshIfDue，等于把 180ms 又搬回 UI 线程：详情页开着时
                // 鼠标滑过窗口也是"每秒卡一下"。这里只取最新值，不再碰驱动。
                _cpu[_cursor] = _monitor.CpuLoad;
                if (!_monitor.GpuStale) _gpu[_cursor] = _monitor.GpuLoad;
                _ram[_cursor] = _monitor.RamLoadPct;
            }
            catch
            {
                return;
            }

            _cursor = (_cursor + 1) % Samples;
            Render();
        }

        private async Task RefreshProcessesAsync()
        {
            if (_busy) return;
            _busy = true;

            try
            {
                var rows = await Task.Run(() =>
                {
                    var list = new List<ProcRow>();
                    foreach (var process in Process.GetProcesses())
                    {
                        try
                        {
                            list.Add(new ProcRow
                            {
                                Name = process.ProcessName,
                                Pid = process.Id,
                                Private = process.PrivateMemorySize64,
                                WorkingSet = process.WorkingSet64
                            });
                        }
                        catch
                        {
                            // 受保护进程读不到内存信息，忽略
                        }
                        finally
                        {
                            process.Dispose();
                        }
                    }

                    list.Sort((a, b) => b.Private.CompareTo(a.Private));
                    return list.Take(TopCount).ToList();
                });

                if (IsDisposed || Disposing) return;

                _rows.Clear();
                _rows.AddRange(rows);
                Render();
            }
            finally
            {
                _busy = false;
            }
        }

        private string Value(string kind)
        {
            if (_monitor == null) return "-";
            return kind switch
            {
                "cpu" => $"{_monitor.CpuLoad:0}%   {_monitor.CpuTemp:0}°C",
                "gpu" => _monitor.GpuStale ? "--   --" : $"{_monitor.GpuLoad:0}%   {_monitor.GpuTemp:0}°C",
                "ram" => $"{_monitor.RamLoadPct:0}%   {_monitor.RamUsedGb:0.0}/{_monitor.RamTotalGb:0.0} GB",
                _ => "-"
            };
        }

        protected override void DrawBody(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;

            DrawSeries(g, ChartTop, _cpu, CpuColor, "CPU", "cpu");
            DrawSeries(g, ChartTop + ChartHeight + ChartGap, _gpu, GpuColor, "GPU", "gpu");
            DrawSeries(g, ChartTop + (ChartHeight + ChartGap) * 2f, _ram, RamColor, "RAM", "ram");

            TextOut(g, "内存占用 Top 10（按私有内存排序）", FTiny, InkMuted,
                new RectangleF(16f, ListTitleTop, LogicalWidth - 32f, 22f));

            var listRect = new RectangleF(14f, ListTop, LogicalWidth - 28f, LogicalHeight - FooterHeight - 10f - ListTop);
            using (var path = RoundedPath(listRect, 10f))
            using (var fill = new SolidBrush(Color.FromArgb(96, 255, 255, 255)))
                g.FillPath(fill, path);

            var right = LogicalWidth - 38f;
            var headY = ListTop + 6f;
            TextOut(g, "进程", FTiny, InkMuted, new RectangleF(28f, headY, 200f, 18f));
            TextOut(g, "PID", FTiny, InkMuted, new RectangleF(right - 250f, headY, 60f, 18f), ContentAlignment.MiddleRight);
            TextOut(g, "私有内存", FTiny, InkMuted, new RectangleF(right - 190f, headY, 92f, 18f), ContentAlignment.MiddleRight);
            TextOut(g, "工作集", FTiny, InkMuted, new RectangleF(right - 92f, headY, 88f, 18f), ContentAlignment.MiddleRight);

            for (var i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                var y = ListTop + 28f + i * RowHeight;
                if (y + RowHeight > listRect.Bottom + 2f) break;   // 窗口变矮时只画放得下的行
                var rect = new RectangleF(16f, y, listRect.Width - 4f, RowHeight - 2f);
                FillRow(g, rect, false, false);

                TextOut(g, row.Name, FBody, Ink, new RectangleF(28f, y, right - 250f - 28f, RowHeight));
                TextOut(g, row.Pid.ToString(), FSmall, InkMuted,
                    new RectangleF(right - 250f, y, 60f, RowHeight), ContentAlignment.MiddleRight);
                TextOut(g, Format.Bytes(row.Private), FBold, Ink,
                    new RectangleF(right - 190f, y, 92f, RowHeight), ContentAlignment.MiddleRight);
                TextOut(g, Format.Bytes(row.WorkingSet), FSmall, InkSoft,
                    new RectangleF(right - 92f, y, 88f, RowHeight), ContentAlignment.MiddleRight);
            }

            if (_rows.Count == 0)
                TextOut(g, "正在读取进程…", FTiny, InkMuted, new RectangleF(28f, ListTop + 30f, 200f, 24f));
        }

        private void DrawSeries(Graphics g, float top, float[] data, Color color, string label, string kind)
        {
            var left = ChartLeft;
            var width = LogicalWidth - left - 24f;

            TextOut(g, label, FBold, color, new RectangleF(10f, top - 2f, left - 18f, 22f), ContentAlignment.MiddleRight);
            TextOut(g, Value(kind), FSmall, InkSoft, new RectangleF(left + 4f, top - 2f, width - 8f, 22f),
                ContentAlignment.MiddleRight);

            var area = new RectangleF(left, top + 22f, width, ChartHeight - 22f);

            using (var path = RoundedPath(area, 8f))
            using (var fill = new SolidBrush(Color.FromArgb(150, 255, 255, 255)))
                g.FillPath(fill, path);

            using (var grid = new Pen(Color.FromArgb(70, 120, 140, 168), 1f))
            {
                for (var i = 1; i < 4; i++)
                {
                    var y = area.Top + area.Height * i / 4f;
                    g.DrawLine(grid, area.Left + 4f, y, area.Right - 4f, y);
                }
            }

            var points = new PointF[Samples];
            for (var i = 0; i < Samples; i++)
            {
                var index = (_cursor + i) % Samples;
                var x = area.Left + 4f + (area.Width - 8f) * (i / (float)(Samples - 1));
                var value = Num.Clamp(data[index], 0f, 100f);
                var y = area.Bottom - 3f - value / 100f * (area.Height - 6f);
                points[i] = new PointF(x, y);
            }

            using (var fillPath = new GraphicsPath())
            {
                fillPath.AddLines(points);
                fillPath.AddLine(points[Samples - 1].X, area.Bottom - 3f, points[0].X, area.Bottom - 3f);
                fillPath.CloseFigure();

                using var fill = new SolidBrush(Color.FromArgb(38, color));
                g.FillPath(fill, fillPath);
            }

            using (var pen = new Pen(Color.FromArgb(225, color), 1.4f))
                g.DrawLines(pen, points);
        }

        protected override void Execute(string key)
        {
            if (key == "close") Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer?.Stop();
                _timer?.Dispose();
                _processTimer?.Stop();
                _processTimer?.Dispose();
            }

            base.Dispose(disposing);
        }

        private sealed class ProcRow
        {
            public string Name = string.Empty;
            public int Pid;
            public long Private;
            public long WorkingSet;
        }
    }
}







