using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>缓存清理：玻璃面板 + 自绘列表（勾选、扫描、清理）。</summary>
    public sealed class CacheForm : GlassDialog
    {
        /// <summary>普通可激活窗口：点击拿焦点，Z 序交给 Windows，不再靠置顶硬推。</summary>
        protected override bool AllowActivation => true;
        private const float HintTop = 44f;
        private const float HintLine = 14.5f;
        private const float TableTop = 100f;
        private const float TableHeader = 22f;

        private readonly List<CacheTarget> _targets = CacheCleaner.BuildTargets();
        private readonly string[] _hint =
        {
            "只删除缓存文件，不删目录；被占用或无权限的文件自动跳过。",
            "浏览器运行时跳过浏览器缓存；Windows 更新服务运行时跳过更新缓存；",
            "DirectX / NVIDIA 着色器缓存不在清理范围。"
        };

        private bool _busy;

        public CacheForm() : base("缓存清理", 600f, 386f)
        {
            AddButton("close", "关闭", false, 74f);
            AddButton("scan", "扫描", false, 74f);
            AddButton("clean", "清理选中", true, 96f);

            StatusText = "点击「扫描」统计各项缓存大小";
            FinishInit();
        }

        protected override void DrawBody(Graphics g)
        {
            for (var i = 0; i < _hint.Length; i++)
                TextOut(g, _hint[i], FTiny, InkSoft, new RectangleF(16f, HintTop + i * HintLine, LogicalWidth - 32f, HintLine));

            // 列表底衬：让文字在磨砂背景上更清楚
            var bodyBottom = TableTop + TableHeader + 4f + _targets.Count * RowHeight + 6f;
            using (var path = RoundedPath(new RectangleF(14f, TableTop - 8f, LogicalWidth - 28f, bodyBottom - TableTop + 8f), 10f))
            using (var fill = new SolidBrush(Color.FromArgb(96, 255, 255, 255)))
                g.FillPath(fill, path);

            DrawTableHeader(g);

            for (var i = 0; i < _targets.Count; i++)
                DrawRow(g, i);
        }

        private void DrawTableHeader(Graphics g)
        {
            var y = TableTop;
            TextOut(g, "项目", FTiny, InkMuted, new RectangleF(40f, y, 160f, TableHeader));
            TextOut(g, "大小", FTiny, InkMuted, new RectangleF(200f, y, 68f, TableHeader), ContentAlignment.MiddleRight);
            TextOut(g, "文件数", FTiny, InkMuted, new RectangleF(268f, y, 62f, TableHeader), ContentAlignment.MiddleRight);
            TextOut(g, "说明 / 状态", FTiny, InkMuted, new RectangleF(340f, y, LogicalWidth - 356f, TableHeader));

            using var hair = new Pen(Color.FromArgb(70, 120, 140, 168), 1f);
            g.DrawLine(hair, 16f, y + TableHeader, LogicalWidth - 16f, y + TableHeader);
        }

        private void DrawRow(Graphics g, int index)
        {
            var target = _targets[index];
            var y = TableTop + TableHeader + 4f + index * RowHeight;
            var rect = new RectangleF(14f, y, LogicalWidth - 28f, RowHeight - 2f);

            FillRow(g, rect, HoverKey == "row:" + index, false);
            DrawCheck(g, new RectangleF(20f, y + 6f, 14f, 14f), target.Selected);

            TextOut(g, target.Name, FBody, Ink, new RectangleF(42f, y, 156f, RowHeight));
            TextOut(g, target.SizeText, FBold, Ink, new RectangleF(200f, y, 68f, RowHeight), ContentAlignment.MiddleRight);
            TextOut(g, target.FileCount > 0 ? target.FileCount.ToString() : "-", FBody, InkSoft,
                new RectangleF(268f, y, 62f, RowHeight), ContentAlignment.MiddleRight);

            var note = string.IsNullOrEmpty(target.Status)
                ? $"{target.Safety} · {target.Note}"
                : $"{target.Status} · {target.Note}";
            TextOut(g, note, FTiny, target.Status != null && target.Status.Contains("跳过") ? InkMuted : InkSoft,
                new RectangleF(340f, y, LogicalWidth - 356f, RowHeight));
        }

        protected override string HitArea(PointF p)
        {
            var rowTop = TableTop + TableHeader + 4f;
            if (p.X < 14f || p.X > LogicalWidth - 14f) return string.Empty;

            var index = (int)((p.Y - rowTop) / RowHeight);
            if (p.Y < rowTop || index < 0 || index >= _targets.Count) return string.Empty;
            return "row:" + index;
        }

        protected override void OnBodyClick(PointF p)
        {
            var hit = HitArea(p);
            if (!hit.StartsWith("row:", StringComparison.Ordinal)) return;

            var index = int.Parse(hit.Substring(4));
            _targets[index].Selected = !_targets[index].Selected;
            Render();
        }

        protected override void Execute(string key)
        {
            switch (key)
            {
                case "close":
                    Close();
                    break;
                case "scan":
                    _ = ScanAsync();
                    break;
                case "clean":
                    _ = CleanAsync();
                    break;
            }
        }

        private async Task ScanAsync()
        {
            if (_busy || !Alive) return;
            _busy = true;
            StatusText = "正在扫描…";
            SetButtonEnabled("scan", false);
            SetButtonEnabled("clean", false);
            Render();
            Cursor = Cursors.WaitCursor;

            try
            {
                await Task.Run(() =>
                {
                    foreach (var target in _targets) CacheCleaner.Measure(target);
                });

                if (!Alive) return;

                var total = _targets.Sum(t => t.SizeBytes);
                StatusText = $"扫描完成，合计约 {Format.Bytes(total)}";
            }
            catch (Exception ex)
            {
                if (Alive) StatusText = "扫描失败：" + ex.Message;
            }
            finally
            {
                _busy = false;
                if (Alive)
                {
                    Cursor = Cursors.Default;
                    SetButtonEnabled("scan", true);
                    SetButtonEnabled("clean", true);
                    Render();
                }
            }
        }

        private async Task CleanAsync()
        {
            if (_busy || !Alive) return;

            var selected = _targets.Where(t => t.Selected && t.SizeBytes > 0).ToList();
            if (selected.Count == 0)
            {
                new NoticeForm("提示", "没有勾选可清理的项目", "请先点「扫描」，再勾选要清理的缓存。")
                    .ShowAndActivate(this);
                return;
            }

            if (!ConfirmForm.Ask(this, "确认清理",
                    $"将删除 {selected.Count} 个项目的缓存文件（约 {Format.Bytes(selected.Sum(t => t.SizeBytes))}）。",
                    "开始清理", "先不清理",
                    "不会影响已安装程序，但个别软件首次启动会稍慢。"))
                return;

            _busy = true;
            StatusText = "正在清理…";
            SetButtonEnabled("scan", false);
            SetButtonEnabled("clean", false);
            Render();
            Cursor = Cursors.WaitCursor;

            long freed = 0;
            var deleted = 0;
            var failed = 0;
            var skipped = new List<string>();

            try
            {
                (freed, deleted, failed, skipped) = await Task.Run(() =>
                {
                    var f = 0L;
                    var d = 0;
                    var x = 0;
                    var skip = new List<string>();

                    foreach (var target in selected)
                    {
                        var result = CacheCleaner.Clean(target);
                        f += result.freed;
                        d += result.deleted;
                        x += result.failed;
                        if (result.skipped != null) skip.Add($"{target.Name}：{result.skipped}");
                    }

                    return (f, d, x, skip);
                });
            }
            finally
            {
                if (Alive) Cursor = Cursors.Default;
            }

            if (!Alive) return;

            var lines = new List<string> { $"已删除 {deleted} 个文件，释放约 {Format.Bytes(freed)}" };
            if (failed > 0) lines.Add($"{failed} 个文件被占用或无权限，已跳过");
            if (skipped.Count > 0)
            {
                lines.Add("因正在运行而跳过：");
                lines.AddRange(skipped);
            }

            new NoticeForm("清理完成", "缓存清理已经执行完毕", lines.ToArray()).ShowAndActivate(this);

            _busy = false;
            SetButtonEnabled("scan", true);
            SetButtonEnabled("clean", true);
            await ScanAsync();
        }
    }
}







