using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SysDeck.Core;

namespace SysDeck.UI
{
    /// <summary>
    /// 健康提醒引擎：护眼 / 久坐 / 喝水三任务锚点计时，照 Health-reminder 的核心抄
    /// （全屏休息倒计时 + 空闲重置 + 任务合并），不做自定义任务/定点/悬浮窗/强制模式。
    ///
    /// 计时全部走单调计数（Stopwatch.GetTimestamp），系统时间被改也不会乱跳；
    /// 挂在 MainForm 现有 3 秒采样 tick 上，不新开线程（休息倒计时的 1 秒计时器除外）。
    /// 冻结三态（手动暂停 / 锁屏 / 空闲）恢复时锚点后移冻结时长，且已超期的直接重置，
    /// 绝不在解锁/回来那一刻弹全屏。
    /// </summary>
    internal sealed class HealthEngine : IDisposable
    {
        // 任务序号：0 护眼 / 1 久坐 / 2 喝水（设置页、摘要、文案共用这一份顺序）
        internal const int TaskEye = 0;
        internal const int TaskSit = 1;
        internal const int TaskWater = 2;
        internal const int TaskCount = 3;

        private static readonly string[] Names = { "护眼", "久坐", "喝水" };
        private static readonly string[] Descs =
        {
            "让眼睛休息一下，看看远处",
            "该起来活动了，走动一下吧",
            "该喝口水了，保持水分充足"
        };
        // 推迟时长（分钟）：护眼短一点，久坐/喝水 5 分钟，和原项目一致
        private static readonly int[] SnoozeMinutes = { 2, 5, 5 };

        private const int IdleThresholdSeconds = 300;   // 键鼠无操作 5 分钟判定离开（策略常量，不进配置）
        private const double MergeWindowCapMinutes = 5.0;

        private readonly MainForm _main;
        private readonly long[] _anchor = new long[TaskCount];   // 每任务锚点（单调计数）
        private bool _anchorsReady;
        private long _lastTick;
        private bool _paused;
        private bool _locked;
        private bool _idle;
        private bool _frozen;
        private long _freezeStart;
        private RestSession? _session;
        private bool _disposed;
        private readonly long[] _preNotifiedAnchor = new long[TaskCount];   // 已发过预通知的锚点，锚点一变自动失效

        internal HealthEngine(MainForm main)
        {
            _main = main;
        }

        internal bool Paused => _paused;
        internal bool Resting => _session != null;

        private AppSettings Settings => _main.Settings;

        private static long Now() => Stopwatch.GetTimestamp();

        private static double SecondsBetween(long from, long to) =>
            (to - from) / (double)Stopwatch.Frequency;

        private bool TaskEnabled(int i) => i switch
        {
            TaskEye => Settings.EyeEnabled,
            TaskSit => Settings.SitEnabled,
            _ => Settings.WaterEnabled
        };

        private int TaskMinutes(int i) => i switch
        {
            TaskEye => Settings.EyeMinutes,
            TaskSit => Settings.SitMinutes,
            _ => Settings.WaterMinutes
        };

        /// <summary>托盘菜单一键暂停/恢复。暂停是冻结的一种，恢复走同一套后移+超期重置。</summary>
        internal void TogglePause()
        {
            _paused = !_paused;
            Diag.Write(_paused ? "[health] 已暂停" : "[health] 已恢复");
        }

        /// <summary>锁屏/解锁（MainForm 转发 SessionSwitch）。睡眠不触发这个事件，
        /// 靠 Tick 里的 tick 间隔兜底，两个来源重复冻结也幂等。</summary>
        internal void SetLocked(bool locked)
        {
            _locked = locked;
        }

        /// <summary>设置页改了开关/间隔：对应锚点重置，免得改完立刻触发。</summary>
        internal void ResetTask(int index)
        {
            if (index < 0 || index >= TaskCount) { ResetAll(); return; }
            _anchor[index] = Now();
            _anchorsReady = true;
        }

        internal void ResetAll()
        {
            var now = Now();
            for (var i = 0; i < TaskCount; i++) _anchor[i] = now;
            _anchorsReady = true;
        }

        /// <summary>tab 摘要小字：最近到期那个还有几分钟；全关/暂停有自己的说法。</summary>
        internal string Summary()
        {
            if (!Settings.HealthEnabled) return "已关";
            if (_paused) return "已暂停";
            var best = -1;
            var bestRemain = double.MaxValue;
            var now = Now();
            for (var i = 0; i < TaskCount; i++)
            {
                if (!TaskEnabled(i)) continue;
                var remain = TaskMinutes(i) * 60.0 - (_anchorsReady ? SecondsBetween(_anchor[i], now) : 0);
                if (remain < bestRemain) { bestRemain = remain; best = i; }
            }
            if (best < 0) return "已关";
            var minutes = (int)Math.Ceiling(Math.Max(0, bestRemain) / 60.0);
            return $"{Names[best]} {minutes}分";
        }

        /// <summary>设置页任务名后的小字倒计时：mm:ss 精确到秒。</summary>
        internal string RemainingText(int i)
        {
            if (!Settings.HealthEnabled || !TaskEnabled(i)) return "";
            if (_paused) return "已暂停";
            var remain = TaskMinutes(i) * 60.0 - (_anchorsReady ? SecondsBetween(_anchor[i], Now()) : 0);
            if (remain <= 0) return "00:00";
            var total = (int)Math.Ceiling(remain);
            return $"{total / 60:00}:{total % 60:00}";
        }

        /// <summary>采样 tick 末尾调用。自包 try/catch：健康逻辑抛了不能带崩监控主链路
        /// （Probe.Run 不吞异常）。</summary>
        internal void Tick()
        {
            try
            {
                TickCore();
            }
            catch (Exception ex)
            {
                Diag.Write("[health] tick 异常：" + ex.GetType().Name + " " + ex.Message);
            }
        }

        private void TickCore()
        {
            if (_disposed) return;
            var now = Now();

            // 挂起兜底：两次 tick 间隔 >10 秒 = 睡眠/休眠/系统卡死，
            // 锚点按实测间隔整体后移；若正冻结着，冻结起点同步后移，避免时长算两遍。
            if (_lastTick != 0)
            {
                var gap = SecondsBetween(_lastTick, now);
                if (gap > 10)
                {
                    var shift = now - _lastTick;
                    if (_anchorsReady)
                        for (var i = 0; i < TaskCount; i++) _anchor[i] += shift;
                    if (_frozen) _freezeStart += shift;
                    Diag.Write($"[health] 检测到挂起 {gap:0} 秒，锚点后移");
                }
            }
            _lastTick = now;

            if (!Settings.HealthEnabled)
            {
                // 关着就把锚点一直钉在现在：手动打开那一刻从零计时，不会立刻弹
                ResetAll();
                _frozen = false;
                _idle = false;
                return;
            }
            if (!_anchorsReady) ResetAll();

            var wasIdle = _idle;
            _idle = IdleSeconds() > IdleThresholdSeconds;
            var frozenNow = _paused || _locked || _idle || _session != null;

            if (frozenNow && !_frozen)
            {
                _frozen = true;
                _freezeStart = now;
                return;
            }
            if (!frozenNow && _frozen)
            {
                _frozen = false;
                var shift = now - _freezeStart;
                for (var i = 0; i < TaskCount; i++) _anchor[i] += shift;
                if (wasIdle && Settings.IdleResetEnabled)
                {
                    // 人回来了：离开这段时间本来就在休息，三任务从零计时
                    ResetAll();
                    Diag.Write("[health] 空闲回归，计时重置");
                }
                else
                {
                    // 恢复底线：已超期的直接重置，绝不一解锁/一恢复就弹全屏
                    for (var i = 0; i < TaskCount; i++)
                        if (TaskEnabled(i) && SecondsBetween(_anchor[i], now) >= TaskMinutes(i) * 60.0)
                            _anchor[i] = now;
                }
                return;
            }
            if (_frozen) return;

            // 游戏/全屏前台：推迟触发，退出后下一 tick 自然补上（锚点不动，到期状态保留）
            if (_main.GameInGame) return;

            var due = new List<int>();
            var shortest = double.MaxValue;
            for (var i = 0; i < TaskCount; i++)
            {
                if (!TaskEnabled(i)) continue;
                shortest = Math.Min(shortest, TaskMinutes(i));
                if (SecondsBetween(_anchor[i], now) >= TaskMinutes(i) * 60.0) due.Add(i);
            }
            if (due.Count == 0)
            {
                // 预通知：到期前约 5 秒右下角气泡提醒（照原项目）。tick 是 3 秒，
                // 实际在到期前 2~5 秒之间发；同一锚点只发一次，锚点变了自动失效。
                for (var i = 0; i < TaskCount; i++)
                {
                    if (!TaskEnabled(i) || _preNotifiedAnchor[i] == _anchor[i]) continue;
                    var remain = TaskMinutes(i) * 60.0 - SecondsBetween(_anchor[i], now);
                    if (remain > 0 && remain <= Settings.PreNotifySeconds)
                    {
                        _preNotifiedAnchor[i] = _anchor[i];
                        try { _main.ShowHealthBalloon($"{Names[i]}提醒", $"{Settings.PreNotifySeconds} 秒后开始休息：{Descs[i]}"); }
                        catch { /* 气泡发不出去不挡休息 */ }
                    }
                }
                return;
            }

            // 合并：窗口内将到期的任务一并休息。窗口按最短间隔收缩，
            // 手改出 3 分钟间隔时也不会把所有任务永远卷进来。
            var mergeWindow = Math.Min(MergeWindowCapMinutes, shortest / 2.0) * 60.0;
            var included = new List<int>(due);
            for (var i = 0; i < TaskCount; i++)
            {
                if (!TaskEnabled(i) || included.Contains(i)) continue;
                var remain = TaskMinutes(i) * 60.0 - SecondsBetween(_anchor[i], now);
                if (remain <= mergeWindow) included.Add(i);
            }

            StartRest(included, now);
        }

        private void StartRest(List<int> included, long now)
        {
            // 休息时长取纳入任务的最大值（本版共用一个档位，写 max 为以后分任务留口子）
            var restSeconds = 0;
            foreach (var _ in included) restSeconds = Math.Max(restSeconds, Settings.RestSeconds);

            var titles = new List<string>();
            foreach (var i in included) titles.Add(Names[i]);
            Diag.Write($"[health] 触发休息：{string.Join("、", titles)} {restSeconds} 秒");

            // 自检/沙盒只记日志绝不真弹，免得 --starttest 被自己的全屏窗挡死
            if (MainForm.TestMode || AppSettings.LockToSandbox)
            {
                foreach (var i in included) _anchor[i] = now;
                return;
            }

            // 休息开始主动收起设置页，免得全屏盖着设置页点了没反应；
            // 不登记 ModalOpen：登记了长条置顶重申会让路，反而被休息窗盖住
            try { _main.CloseIsland(); } catch { /* 收不掉也不挡休息 */ }

            _session = new RestSession(this, included, restSeconds);
            _session.Start();
        }

        /// <summary>休息会话收尾（结束/跳过/推迟/异常都走这里，只调一次）。</summary>
        internal void OnRestFinished(List<int> included, RestEndReason reason, long restStart)
        {
            _session = null;
            var now = Now();
            try
            {
                // 休息期间未纳入的任务冻结：锚点后移休息时长，超期的重置不立刻弹
                var shift = now - restStart;
                for (var i = 0; i < TaskCount; i++)
                {
                    if (included.Contains(i)) continue;
                    _anchor[i] += shift;
                    if (TaskEnabled(i) && SecondsBetween(_anchor[i], now) >= TaskMinutes(i) * 60.0)
                        _anchor[i] = now;
                }

                if (reason == RestEndReason.Snoozed)
                {
                    // 按各任务自己的推迟时长分别后移：anchor = now + 推迟 - 间隔，
                    // 下次触发正好在推迟时长之后，护眼先回来但不误伤久坐/喝水
                    foreach (var i in included)
                        _anchor[i] = now + (long)((SnoozeMinutes[i] - TaskMinutes(i)) * 60.0 * Stopwatch.Frequency);
                    Diag.Write("[health] 已推迟");
                }
                else
                {
                    // 只重置本次纳入的，未纳入的（比如刚推迟过的）不跟着豁免
                    foreach (var i in included) _anchor[i] = now;
                    Diag.Write(reason == RestEndReason.Skipped ? "[health] 已跳过本次" : "[health] 休息结束");
                }
            }
            catch (Exception ex)
            {
                Diag.Write("[health] 休息收尾异常：" + ex.Message);
                ResetAll();
            }
            // 休息期间的冻结已在这里结算（未纳入锚点后移），清掉冻结标记，
            // 免得下一 tick 解冻时把休息时长再后移一遍
            _frozen = false;
            _lastTick = now;
        }

        internal static string TaskName(int i) => Names[i];
        internal static string TaskDesc(int i) => Descs[i];
        internal static int SnoozeOf(int i) => SnoozeMinutes[i];

        public void Dispose()
        {
            _disposed = true;
            try { _session?.ForceClose(); } catch { /* 退出路径不能抛 */ }
            _session = null;
        }

        // ---------- 空闲检测 ----------
        [StructLayout(LayoutKind.Sequential)]
        private struct LastInputInfo
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LastInputInfo info);

        private static uint IdleSeconds()
        {
            var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
            if (!GetLastInputInfo(ref info)) return 0;
            // dwTime 是 32 位 tick，差值必须 unchecked，49 天回绕才不会算出负数
            var idleMs = unchecked((uint)Environment.TickCount - info.dwTime);
            return idleMs / 1000;
        }
    }

    internal enum RestEndReason
    {
        Finished,
        Skipped,
        Snoozed
    }

    /// <summary>
    /// 一次休息会话：1 个 1 秒计时器统管所有屏幕的窗，窗口只负责画。
    /// 结束/跳过/推迟/超时/异常全部走 End 的 finally 强制关全部窗，
    /// 再加最大存活（休息时长+60 秒）兜底——全屏窗绝不能关不掉。
    /// </summary>
    internal sealed class RestSession
    {
        private readonly HealthEngine _engine;
        private readonly List<int> _included;
        private readonly int _restSeconds;
        private readonly List<HealthRestForm> _forms = new List<HealthRestForm>();
        private readonly System.Windows.Forms.Timer _timer;
        private readonly long _start;
        private bool _ended;
        private bool _endRequested;

        internal RestSession(HealthEngine engine, List<int> included, int restSeconds)
        {
            _engine = engine;
            _included = included;
            _restSeconds = restSeconds;
            _start = Stopwatch.GetTimestamp();
            _timer = new System.Windows.Forms.Timer { Interval = 1000 };
            _timer.Tick += (_, _) => OnTick();
        }

        internal int RemainingSeconds
        {
            get
            {
                var elapsed = (Stopwatch.GetTimestamp() - _start) / (double)Stopwatch.Frequency;
                return Math.Max(0, (int)Math.Ceiling(_restSeconds - elapsed));
            }
        }

        internal List<int> Included => _included;

        internal void Start()
        {
            try
            {
                foreach (var screen in Screen.AllScreens)
                {
                    var form = new HealthRestForm(this, screen.Bounds);
                    _forms.Add(form);
                    form.Show();
                }
                if (_forms.Count > 0) _forms[0].Activate();
                _timer.Start();
            }
            catch (Exception ex)
            {
                Diag.Write("[health] 休息窗打开失败：" + ex.Message);
                End(RestEndReason.Skipped);
            }
        }

        private void OnTick()
        {
            try
            {
                var elapsed = (Stopwatch.GetTimestamp() - _start) / (double)Stopwatch.Frequency;
                if (elapsed >= _restSeconds + 60)
                {
                    // 最大存活兜底：不管什么原因没正常结束，到这里强制关
                    End(RestEndReason.Finished);
                    return;
                }
                if (elapsed >= _restSeconds)
                {
                    End(RestEndReason.Finished);
                    return;
                }
                foreach (var form in _forms)
                    if (!form.IsDisposed) form.Invalidate();
            }
            catch (Exception ex)
            {
                Diag.Write("[health] 休息倒计时异常：" + ex.Message);
                End(RestEndReason.Skipped);
            }
        }

        /// <summary>按钮/Esc 入口：延迟一拍再关窗，避免在 Click 事件里
        /// Close+Dispose 自己所在的窗体（偶发崩溃嫌疑点）。</summary>
        internal void RequestEnd(RestEndReason reason)
        {
            if (_ended || _endRequested) return;
            _endRequested = true;
            foreach (var form in _forms)
            {
                if (!form.IsDisposed && form.IsHandleCreated)
                {
                    form.BeginInvoke((Action)(() => End(reason)));
                    return;
                }
            }
            End(reason);
        }

        internal void End(RestEndReason reason)
        {
            if (_ended) return;
            _ended = true;
            try
            {
                _timer.Stop();
                _timer.Dispose();
            }
            finally
            {
                foreach (var form in _forms)
                {
                    try { if (!form.IsDisposed) form.Close(); } catch { /* 关窗不能抛 */ }
                    try { form.Dispose(); } catch { /* 同上 */ }
                }
                _forms.Clear();
                _engine.OnRestFinished(_included, reason, _start);
            }
        }

        internal void ForceClose() => End(RestEndReason.Skipped);
    }

    /// <summary>
    /// 全屏休息窗：固定护眼色（深墨绿近黑底 + 柔和浅绿字），不随当前主题。
    /// 普通可激活窗、Alt+Tab 可切走、有跳过/推迟按钮，不锁键鼠。
    /// </summary>
    internal sealed class HealthRestForm : Form
    {
        private static readonly Color Bg = Color.FromArgb(13, 26, 18);        // #0d1a12
        private static readonly Color Fg = Color.FromArgb(168, 205, 178);
        private static readonly Color FgDim = Color.FromArgb(110, 145, 122);
        private static readonly Color BtnBg = Color.FromArgb(24, 42, 30);
        private static readonly Color BtnEdge = Color.FromArgb(62, 96, 74);

        private readonly RestSession _session;
        private readonly Font _fCount = new Font("Noto Sans SC Light", 72f);
        private readonly Font _fTitle = new Font("Noto Sans SC Medium", 22f);
        private readonly Font _fDesc = new Font("Noto Sans SC", 13f);

        internal HealthRestForm(RestSession session, Rectangle bounds)
        {
            _session = session;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = true;
            BackColor = Bg;
            Text = "休息一下";
            KeyPreview = true;
            // ShowInTaskbar 不设 false：保持 Alt+Tab 能切走，这是一条逃生路
            SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);

            var btnSnooze = MakeButton("推迟");
            btnSnooze.Click += (_, _) => _session.RequestEnd(RestEndReason.Snoozed);
            var btnSkip = MakeButton("跳过本次");
            btnSkip.Click += (_, _) => _session.RequestEnd(RestEndReason.Skipped);
            Controls.Add(btnSnooze);
            Controls.Add(btnSkip);
            LayoutButtons(btnSnooze, btnSkip);
        }

        private Button MakeButton(string text) => new Button
        {
            Text = text,
            Size = new Size(150, 44),
            FlatStyle = FlatStyle.Flat,
            BackColor = BtnBg,
            ForeColor = Fg,
            Font = new Font("Noto Sans SC", 12f),
            Cursor = Cursors.Hand,
            TabStop = false,
            FlatAppearance = { BorderColor = BtnEdge, BorderSize = 1 }
        };

        private void LayoutButtons(Button snooze, Button skip)
        {
            var cy = Height * 3 / 4;
            snooze.Location = new Point(Width / 2 - 160, cy);
            skip.Location = new Point(Width / 2 + 10, cy);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) _session.RequestEnd(RestEndReason.Skipped);
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Bg);
            var remain = _session.RemainingSeconds;
            var count = $"{remain / 60}:{remain % 60:00}";

            var titles = new List<string>();
            var descs = new List<string>();
            foreach (var i in _session.Included)
            {
                titles.Add(HealthEngine.TaskName(i));
                descs.Add(HealthEngine.TaskDesc(i));
            }

            using (var brush = new SolidBrush(Fg))
            using (var dim = new SolidBrush(FgDim))
            {
                var center = new StringFormat { Alignment = StringAlignment.Center };
                g.DrawString(string.Join(" · ", titles), _fTitle, brush,
                    new RectangleF(0, Height / 4f, Width, 60), center);
                g.DrawString(count, _fCount, brush,
                    new RectangleF(0, Height / 4f + 70, Width, 140), center);
                g.DrawString(string.Join("\n", descs), _fDesc, dim,
                    new RectangleF(0, Height / 4f + 220, Width, 90), center);
            }
            base.OnPaint(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fCount.Dispose();
                _fTitle.Dispose();
                _fDesc.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
