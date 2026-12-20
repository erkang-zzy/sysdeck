using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>
    /// 内存优化：玻璃面板，自绘系统缓存三项 + 高占用进程列表（可勾选、滚动、全选切换）。
    /// 释放量以「真正空闲页」的前后差值计算，不把待机内存算成已算释放。
    /// </summary>
    public sealed class MemoryForm : GlassDialog
    {
        /// <summary>纯鼠标界面：不抢前台，点它不会把全屏游戏切出去。</summary>
        protected override bool AllowActivation => false;
        private const int SysStandby = 0;
        private const int SysModified = 1;
        private const int SysFileCache = 2;

        private const float HintTop = 68f;
        private const float HintLine = 14.5f;
        private const float SysTitleTop = 100f;
        private const float SysRowTop = 122f;
        private const float AutoTitleTop = 210f;
        private const float AutoPctRow = 236f;
        private const float AutoMinRow = 260f;
        private const float ProcTitleTop = 290f;
        private const float ProcHeadTop = 314f;
        private const float ProcRowTop = 334f;

        private static readonly string[] ProtectedProcesses =
        {
            "system", "idle", "registry", "memory compression", "csrss", "wininit",
            "winlogon", "services", "lsass", "smss", "dwm", "svchost", "explorer", "sysdeck"
        };

        private static readonly string[] SysNames =
        {
            "待机内存（Standby List）",
            "已修改页（Modified List）",
            "文件系统缓存工作集"
        };

        private static readonly string[] SysNotes =
        {
            "备用缓存页，清理后转空闲",
            "写回磁盘后释放，占少量 IO",
            "回收读取缓存，不影响文件"
        };

        // 进程快照缓存：第一次打开要枚举全机进程，之后直接拿上次的结果先画出来。
        private static List<ProcRow> _cache = new();
        // PDH 查询句柄整进程共用一个，省掉每次开窗重新建计数器。
        private static MemoryStats? _stats;

        private readonly List<ProcRow> _processes = new();
        private readonly bool[] _sysChecked = { true, true, true };
        private readonly AppSettings _settings;

        private bool _busy;
        private int _offset;
        private int _visibleRows = 10;

        public MemoryForm(AppSettings? settings = null) : base("内存优化", 560f, 682f)
        {
            _settings = settings ?? AppSettings.Load();

            AddButton("close", "关闭", false, 74f);
            AddButton("rescan", "重新扫描", false, 86f);
            AddButton("optimize", "一键优化", true, 100f);

            StatusText = "勾选要清理的项目";
            FinishInit();

            Shown += async (_, _) =>
            {
                try { await RescanAsync(); }
                catch { /* RescanAsync 内部已兜底，这里只是最后一层保险 */ }
            };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RecalcVisibleRows();
        }

        private void RecalcVisibleRows()
        {
            var area = LogicalHeight - FooterHeight - 10f - ProcRowTop;
            _visibleRows = Math.Max(1, (int)(area / RowHeight));
        }

        private long SysBytes(int id)
        {
            var stats = _stats;
            if (stats == null) return 0L;

            return id switch
            {
                SysStandby => stats.StandbyBytes,
                SysModified => stats.ModifiedBytes,
                SysFileCache => stats.FileCacheBytes,
                _ => 0L
            };
        }

        private long CheckedBytes()
        {
            var total = 0L;
            for (var i = 0; i < 3; i++)
                if (_sysChecked[i]) total += SysBytes(i);

            foreach (var row in _processes)
                if (row.Selected) total += row.WorkingSet;

            return total;
        }

        private string SysText(int id)
        {
            var bytes = SysBytes(id);
            return bytes > 0 ? Format.Bytes(bytes) : "-";
        }

        protected override void DrawBody(Graphics g)
        {
            var total = CheckedBytes();
            TextOut(g, total > 0 ? $"当前可释放 ≈ {Format.Bytes(total)}" : "当前没有勾选可清理的项目",
                FBold, total > 0 ? Ink : InkMuted, new RectangleF(16f, 44f, LogicalWidth - 32f, 22f));

            TextOut(g, "可释放 = 待机内存 + 已修改页 + 文件缓存 + 勾选进程的工作集。", FTiny, InkSoft,
                new RectangleF(16f, HintTop, LogicalWidth - 32f, HintLine));
            TextOut(g, "清理后这些页面回到空闲列表，程序下次用到时重新加载，属正常现象。", FTiny, InkSoft,
                new RectangleF(16f, HintTop + HintLine, LogicalWidth - 32f, HintLine));

            // 系统缓存
            TextOut(g, "系统缓存（可勾选）", FTiny, InkMuted, new RectangleF(16f, SysTitleTop, 240f, 22f));
            for (var i = 0; i < 3; i++) DrawSysRow(g, i);

            // 自动清理
            DrawAutoSection(g);

            // 进程区标题
            TextOut(g, "高占用进程（按工作集排序，勾选要优化的）", FTiny, InkMuted, new RectangleF(16f, ProcTitleTop, 420f, 22f));

            var headerY = ProcHeadTop;
            var right = LogicalWidth - 38f;
            TextOut(g, "进程", FTiny, InkMuted, new RectangleF(42f, headerY, 220f, 20f));
            TextOut(g, "工作集", FTiny, InkMuted, new RectangleF(right - 96f - 8f - 100f, headerY, 100f, 20f), ContentAlignment.MiddleRight);
            TextOut(g, "私有内存", FTiny, InkMuted, new RectangleF(right - 96f, headerY, 96f, 20f), ContentAlignment.MiddleRight);

            using (var hair = new Pen(Color.FromArgb(70, 120, 140, 168), 1f))
                g.DrawLine(hair, 14f, headerY + 20f, LogicalWidth - 14f, headerY + 20f);

            DrawProcessRows(g);
        }

        private static readonly int[] PctSteps = { 85, 90, 95 };
        private static readonly int[] MinSteps = { 15, 30, 60 };

        private const float AutoChipW = 68f;
        private const float AutoChipGap = 6f;
        private const float AutoChipLeft = 80f;
        private const float AutoChipH = 22f;

        private RectangleF ToggleRect => new(LogicalWidth - 16f - 42f, AutoTitleTop + 5f, 42f, 20f);
        private static RectangleF PctChipRect(int i) =>
            new(AutoChipLeft + i * (AutoChipW + AutoChipGap), AutoPctRow, AutoChipW, AutoChipH);
        private static RectangleF MinChipRect(int i) =>
            new(AutoChipLeft + i * (AutoChipW + AutoChipGap), AutoMinRow, AutoChipW, AutoChipH);

        private void DrawAutoSection(Graphics g)
        {
            TextOut(g, "自动清理（超过阈值自动执行）", FTiny, InkMuted, new RectangleF(16f, AutoTitleTop, 420f, 22f));

            var on = _settings.AutoCleanEnabled;
            var box = ToggleRect;
            using (var path = RoundedPath(box, box.Height / 2f))
            using (var fill = new SolidBrush(on ? Color.FromArgb(235, 64, 150, 245) : Color.FromArgb(105, 108, 120, 140)))
                g.FillPath(fill, path);

            var knob = new RectangleF(on ? box.Right - box.Height + 2f : box.X + 2f, box.Y + 2f, box.Height - 4f, box.Height - 4f);
            using (var path = RoundedPath(knob, knob.Height / 2f))
            using (var fill = new SolidBrush(Color.FromArgb(250, 255, 255, 255)))
                g.FillPath(fill, path);

            // 阈值和间隔都摆出来，点哪个就是哪个，不用循环猜
            TextOut(g, "内存 ≥", FTiny, InkMuted, new RectangleF(16f, AutoPctRow, 62f, AutoChipH));
            for (var i = 0; i < PctSteps.Length; i++)
                DrawRadio(g, PctChipRect(i), $"{PctSteps[i]}%",
                    _settings.AutoCleanPercent == PctSteps[i], HoverKey == "pct:" + i);

            TextOut(g, "间隔", FTiny, InkMuted, new RectangleF(16f, AutoMinRow, 62f, AutoChipH));
            for (var i = 0; i < MinSteps.Length; i++)
                DrawRadio(g, MinChipRect(i), $"{MinSteps[i]} 分钟",
                    _settings.AutoCleanIntervalMin == MinSteps[i], HoverKey == "min:" + i);

            // 只有真的清过一次才占位置，平时这行留白，免得看着像一长串说明
            if (!string.IsNullOrEmpty(MainForm.AutoCleanStatus))
                TextOut(g, MainForm.AutoCleanStatus, FTiny, InkSoft,
                    new RectangleF(312f, AutoMinRow, LogicalWidth - 328f, AutoChipH), ContentAlignment.MiddleRight);
        }

        // 和底栏按钮同一套画法：选中＝主按钮（淡蓝底＋蓝字），未选＝普通按钮（白底＋深字）
        private void DrawRadio(Graphics g, RectangleF rect, string text, bool on, bool hover)
        {
            using (var path = RoundedPath(RectangleF.Inflate(rect, -0.5f, -0.5f), 9f))
            {
                using (var fill = new SolidBrush(on
                    ? Color.FromArgb(hover ? 255 : 226, AccentSoft)
                    : Color.FromArgb(hover ? 232 : 186, 255, 255, 255)))
                    g.FillPath(fill, path);
                using (var border = new Pen(on
                    ? Color.FromArgb(255, 120, 176, 246)
                    : Color.FromArgb(180, 255, 255, 255), 1f))
                    g.DrawPath(border, path);
            }

            TextOut(g, text, FButton, on ? Accent : Ink, rect, ContentAlignment.MiddleCenter);
        }

        private void DrawSysRow(Graphics g, int i)
        {
            var y = SysRowTop + i * RowHeight;
            var rect = new RectangleF(14f, y, LogicalWidth - 28f, RowHeight - 2f);
            FillRow(g, rect, HoverKey == "sys:" + i, false);

            DrawCheck(g, new RectangleF(20f, y + 6f, 14f, 14f), _sysChecked[i]);
            TextOut(g, SysNames[i], FBody, Ink, new RectangleF(42f, y, 180f, RowHeight));
            TextOut(g, SysText(i), FBold, Ink, new RectangleF(226f, y, 92f, RowHeight), ContentAlignment.MiddleRight);
            TextOut(g, SysNotes[i], FTiny, InkSoft, new RectangleF(326f, y, LogicalWidth - 342f, RowHeight));
        }


        private void DrawProcessRows(Graphics g)
        {
            var area = LogicalHeight - FooterHeight - 10f - ProcRowTop;
            var scroll = _processes.Count > _visibleRows;

            var listRect = new RectangleF(14f, ProcRowTop, LogicalWidth - 28f - (scroll ? 22f : 0f), area);
            using (var path = RoundedPath(listRect, 10f))
            using (var fill = new SolidBrush(Color.FromArgb(96, 255, 255, 255)))
                g.FillPath(fill, path);

            for (var i = 0; i < _visibleRows; i++)
            {
                var index = _offset + i;
                if (index >= _processes.Count) break;

                var row = _processes[index];
                var y = ProcRowTop + 2f + i * RowHeight;
                var rect = new RectangleF(16f, y, listRect.Width - 4f, RowHeight - 2f);
                FillRow(g, rect, HoverKey == "proc:" + index, false);

                DrawCheck(g, new RectangleF(24f, y + 6f, 14f, 14f), row.Selected);
                var right = LogicalWidth - 38f;
                TextOut(g, row.Name, FBody, Ink, new RectangleF(46f, y, right - 212f - 46f, RowHeight));
                TextOut(g, Format.Bytes(row.WorkingSet), FSmall, InkSoft,
                    new RectangleF(right - 96f - 8f - 100f, y, 100f, RowHeight), ContentAlignment.MiddleRight);
                TextOut(g, Format.Bytes(row.PrivateBytes), FSmall, InkMuted,
                    new RectangleF(right - 96f, y, 96f, RowHeight), ContentAlignment.MiddleRight);
            }

            if (_processes.Count == 0)
                TextOut(g, _busy ? "正在扫描进程…" : "没有读到可清理的进程", FTiny, InkMuted,
                    new RectangleF(20f, ProcRowTop + 10f, listRect.Width - 8f, 24f));

            if (scroll)
                DrawScrollbar(g, new RectangleF(LogicalWidth - 26f, ProcRowTop + 2f, 5f, area - 4f),
                    _processes.Count, _visibleRows, _offset);
        }

        protected override string HitArea(PointF p)
        {
            if (ToggleRect.Contains(p)) return "auto";
            for (var i = 0; i < PctSteps.Length; i++)
                if (PctChipRect(i).Contains(p)) return "pct:" + i;
            for (var i = 0; i < MinSteps.Length; i++)
                if (MinChipRect(i).Contains(p)) return "min:" + i;

            for (var i = 0; i < 3; i++)
            {
                var y = SysRowTop + i * RowHeight;
                if (p.Y >= y && p.Y < y + RowHeight && p.X >= 14f && p.X <= LogicalWidth - 14f) return "sys:" + i;
            }


            var rowTop = ProcRowTop + 2f;
            var area = LogicalHeight - FooterHeight - 10f - ProcRowTop;
            if (p.Y < rowTop || p.Y > ProcRowTop + area || p.X < 14f || p.X > LogicalWidth - 14f) return string.Empty;

            var index = _offset + (int)((p.Y - rowTop) / RowHeight);
            return index >= 0 && index < _processes.Count ? "proc:" + index : string.Empty;
        }

        protected override void OnBodyClick(PointF p)
        {
            var hit = HitArea(p);
            if (hit == "auto")
            {
                _settings.AutoCleanEnabled = !_settings.AutoCleanEnabled;
                _settings.Save();
            }
            else if (hit.StartsWith("pct:", StringComparison.Ordinal))
            {
                _settings.AutoCleanPercent = PctSteps[int.Parse(hit.Substring(4))];
                _settings.Save();
            }
            else if (hit.StartsWith("min:", StringComparison.Ordinal))
            {
                _settings.AutoCleanIntervalMin = MinSteps[int.Parse(hit.Substring(4))];
                _settings.Save();
            }
            else if (hit.StartsWith("sys:", StringComparison.Ordinal))
            {
                var i = int.Parse(hit.Substring(4));
                _sysChecked[i] = !_sysChecked[i];
            }

            else if (hit.StartsWith("proc:", StringComparison.Ordinal))
            {
                var i = int.Parse(hit.Substring(5));
                _processes[i].Selected = !_processes[i].Selected;
            }
            else
            {
                return;
            }

            Render();
        }

        protected override void OnScroll(int step)
        {
            var max = Math.Max(0, _processes.Count - _visibleRows);
            var next = Num.Clamp(_offset + step, 0, max);
            if (next == _offset) return;

            _offset = next;
            Render();
        }

        protected override void Execute(string key)
        {
            switch (key)
            {
                case "close":
                    Close();
                    break;
                case "rescan":
                    _ = RescanAsync();
                    break;
                case "optimize":
                    _ = OptimizeAsync();
                    break;
            }
        }

        private static string KeyName(string name)
        {
            var key = name.ToLowerInvariant();
            return ProtectedProcesses.FirstOrDefault(p => key.Equals(p, StringComparison.Ordinal)) ?? string.Empty;
        }

        private async Task RescanAsync(bool quiet = false)
        {
            if (_busy || !Alive) return;

            _busy = true;

            // 有上次的快照先摆上去，窗口不必空等枚举
            var cached = _cache;
            if (cached.Count > 0)
            {
                _processes.Clear();
                _processes.AddRange(cached);
                _offset = 0;
                Render();
            }
            else if (!quiet)
            {
                StatusText = "扫描中…";
                SetButtonEnabled("rescan", false);
                SetButtonEnabled("optimize", false);
                Render();
            }

            try
            {
                var stats = _stats ??= await Task.Run(() => new MemoryStats());
                if (!Alive) return;

                await Task.Run(() => stats.Refresh());
                if (!Alive) return;

                var rows = await Task.Run(BuildRows);
                if (!Alive) return;

                _cache = rows;

                _processes.Clear();
                _processes.AddRange(rows);
                _offset = 0;
                StatusText = $"已找到 {_processes.Count} 个进程组，3 项系统缓存";
            }
            catch (Exception ex)
            {
                // Shown 里是 async void：这里漏出去就是整个程序崩掉，必须自己兜住
                if (Alive) StatusText = "扫描失败：" + ex.Message;
            }
            finally
            {
                _busy = false;

                // 扫描期间用户可能已经把窗口关了，这时不能再碰任何控件
                if (Alive)
                {
                    SetButtonEnabled("rescan", true);
                    SetButtonEnabled("optimize", true);
                    Render();
                }
            }
        }

        /// <summary>
        /// 枚举全机进程并按工作集分组排序，取前 25 组。纯计算，放在后台线程跑。
        /// </summary>
        private static List<ProcRow> BuildRows()
        {
            var map = new Dictionary<string, ProcRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    var ws = process.WorkingSet64;
                    if (ws < 8L * 1024 * 1024) continue;
                    if (KeyName(process.ProcessName).Length > 0) continue;

                    if (!map.TryGetValue(process.ProcessName, out var row))
                    {
                        row = new ProcRow { Name = process.ProcessName };
                        map[process.ProcessName] = row;
                    }

                    row.Pids.Add(process.Id);
                    row.WorkingSet += ws;
                    row.PrivateBytes += process.PrivateMemorySize64;
                }
                catch
                {
                    // 受保护进程读不到数据，跳过
                }
                finally
                {
                    process.Dispose();
                }
            }

            var list = map.Values.ToList();
            list.Sort((a, b) => b.WorkingSet.CompareTo(a.WorkingSet));
            return list.Take(25).ToList();
        }

        private async Task OptimizeAsync()
        {
            if (_busy || !Alive) return;

            var pids = _processes.Where(r => r.Selected).SelectMany(r => r.Pids).ToList();
            if (pids.Count == 0 && !_sysChecked[SysStandby] && !_sysChecked[SysModified] && !_sysChecked[SysFileCache])
            {
                new NoticeForm("提示", "还没有选中的项目", "请先勾选要优化的系统缓存或进程，再点一键优化。")
                    .Show(this);
                return;
            }

            _busy = true;
            StatusText = "优化中…";
            SetButtonEnabled("rescan", false);
            SetButtonEnabled("optimize", false);
            Cursor = Cursors.WaitCursor;
            Render();

            TrimResult result;
            try
            {
                result = await Task.Run(() => MemoryOptimizer.OptimizeAll(
                    pids, _sysChecked[SysStandby], _sysChecked[SysModified], _sysChecked[SysFileCache]));
            }
            catch (Exception ex)
            {
                // 这里是从 `_ = OptimizeAsync()` 起的，异常漏出去没人接，自己收住
                if (Alive) StatusText = "优化失败：" + ex.Message;
                return;
            }
            finally
            {
                _busy = false;
                if (Alive)
                {
                    Cursor = Cursors.Default;
                    SetButtonEnabled("rescan", true);
                    SetButtonEnabled("optimize", true);
                }
            }

            // 优化跑完时窗口可能已经被关掉
            if (!Alive) return;

            var lines = new List<string>();
            if (result.TrimmedCount > 0)
                lines.Add($"修剪进程 {result.TrimmedCount} 个，工作集合计 {Format.Bytes(result.TrimmedWorkingSet)}");
            if (result.FailedCount > 0)
                lines.Add($"{result.FailedCount} 个进程无权限修剪，已跳过");

            lines.Add($"真正回到空闲列表：{Format.Bytes(result.FreedBytes)}");
            lines.Add($"空闲内存 {Format.Bytes((long)result.FreeBefore)} → {Format.Bytes((long)result.FreeAfter)}");

            new NoticeForm("优化完成", "优化已经执行完毕", lines.ToArray()).Show(this);

            await RescanAsync();
        }

        protected override void Dispose(bool disposing)
        {
            // PDH 查询句柄是静态共用的，这里不关，窗口关了下次打开也不用重建
            base.Dispose(disposing);
        }

        private sealed class ProcRow
        {
            public string Name = string.Empty;
            public readonly List<int> Pids = new();
            public long WorkingSet;
            public long PrivateBytes;
            public bool Selected;
        }
    }
}









