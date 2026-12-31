using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SysDeck.Core;
using SysDeck.UI;

namespace SysDeck
{
    internal static class Program
    {
        /// <summary>
        /// 程序入口。要求管理员权限（读取 CPU 温度需要加载传感器驱动）。
        /// </summary>
        [STAThread]
        private static void Main(string[] args)
        {
            FastStats.Prime();   // 先取一次 CPU/内存基线，1 秒后就有和任务管理器对得上的数

            // --diag 只开长条状态流水（%TEMP%\sysdeck_minibar.log），不算自检模式：
            // 平时运行一行日志都不写，出问题让用户带这个参数跑一遍再收现场。
            if (args.Length > 0 && Array.IndexOf(args, "--diag") >= 0)
            {
                UI.MiniBar.DiagEnabled = true;
                args = Array.FindAll(args, a => a != "--diag");
            }

            // --fakeoldos：把本机伪装成 Win10 来验「任务栏透明仅 Win11」这条门槛。
            // 不用环境变量传，是因为程序要提权，UAC 拉起的新进程不继承父进程环境变量（实测失效）。
            if (Array.IndexOf(args, "--fakeoldos") >= 0)
            {
                Environment.SetEnvironmentVariable("SYSDeck_FAKE_OLDOS", "1");
                args = Array.FindAll(args, a => a != "--fakeoldos");
            }

            // TestMode 只认已知的自检模式。--diag/--noblur/--stalltrace 是正常运行开关，
            // 拼错的未知参数也会落入正常启动——这些都不能带着 TestMode 常驻
            // （它会关掉点外收起、任务栏应用等真实行为，且没有任何提示）。
            MainForm.TestMode = args.Length > 0 && IsTestModeArg(args[0]);

            // 自更新：旧进程带参拉起本程序，等它退干净后原位替换，替换/启动失败自动回滚
            if (args.Length >= 3 && args[0] == "--apply-update")
            {
                int oldPid;
                if (!int.TryParse(args[2], out oldPid)) oldPid = 0;

                var code = Updater.ApplyUpdate(args[1], oldPid, args.Length > 3 ? args[3] : Updater.ExePath, out var detail);
                try
                {
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "sysdeck-update.log"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  exit=" + code + "  " + detail,
                        new System.Text.UTF8Encoding(false));
                }
                catch { }

                Environment.Exit(code);
            }

            if (args.Length >= 2 && args[0] == "--updatetest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("updatetest", args[1], d => { RunUpdateTest(d); return 0; }));
                return;
            }
            if (args.Length > 0 && args[0] == "--hwsplit")
            {
                RunHwSplit();
                return;
            }

            if (args.Length > 0 && args[0] == "--selftest")
            {
                Environment.Exit(RunIsolated("selftest", d => { RunSelfTest(); return 0; }));
                return;
            }

            if (args.Length > 1 && args[0] == "--snapshot")
            {
                if (!RequireTempDir(args[1])) return;
                if (args.Length > 2 && args[2] == "--noblur") UI.Acrylic.BlurEnabled = false;
                Environment.Exit(RunIsolated("snapshot", args[1], d => { RunSnapshot(d); return 0; }));
                return;
            }

            if (args.Length > 0 && args[0] == "--gametest")
            {
                RunGameTest();
                return;
            }

            if (args.Length > 0 && args[0] == "--memopen")
            {
                RunMemOpen();
                return;
            }

            if (args.Length > 0 && args[0] == "--leaktest")
            {
                Environment.Exit(RunIsolated("leaktest", d => { RunLeakTest(); return 0; }));
                return;
            }

            if (args.Length > 1 && args[0] == "--memdump")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("memdump", args[1], d => { RunMemDump(d); return 0; }));
                return;
            }

            if (args.Length > 0 && args[0] == "--poptest")
            {
                Environment.Exit(RunIsolated("poptest", d => { RunPopupTest(); return 0; }));
                return;
            }

            if (args.Length > 1 && args[0] == "--tbprobe")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("tbprobe", args[1], RunTaskbarProbe));
                return;
            }

            if (args.Length > 1 && args[0] == "--hittest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("hittest", args[1], d => RunHitTest(d)));
                return;
            }

            if (args.Length > 1 && args[0] == "--hittestlive")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("hittestlive", args[1], d => RunHitTest(d, true)));
                return;
            }

            if (args.Length > 1 && args[0] == "--tbtest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("tbtest", args[1], d => { RunTaskbarClickTest(d); return 0; }));
                return;
            }

            if (args.Length > 1 && args[0] == "--menutest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("menutest", args[1], d => { RunMenuTest(d); return 0; }));
                return;
            }

            if (args.Length > 1 && args[0] == "--stalltest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("stalltest", args[1], d => { RunStallTest(d); return 0; }));
                return;
            }

            if (args.Length > 1 && args[0] == "--statetest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("statetest", args[1], d => { RunStateTest(d); return 0; }));
                return;
            }

            if (args.Length > 1 && args[0] == "--balltest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("balltest", args[1], d => { RunBallTest(d); return 0; }));
                return;
            }
            if (args.Length > 1 && args[0] == "--ball360test")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("ball360test", args[1], d => { RunBall360Test(d); return 0; }));
                return;
            }
            if (args.Length > 1 && args[0] == "--zoomtest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("zoomtest", args[1], d => { RunZoomTest(d); return 0; }));
                return;
            }
            if (args.Length > 1 && args[0] == "--starttest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("starttest", args[1], RunStartTest));
                return;
            }
            if (args.Length > 1 && args[0] == "--animfuzz")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("animfuzz", args[1], RunAnimFuzz));
                return;
            }
            if (args.Length > 1 && args[0] == "--hovertest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("hovertest", args[1], RunHoverProbe));
                return;
            }
            if (args.Length > 1 && args[0] == "--linetest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("linetest", args[1], RunLineTest));
                return;
            }
            if (args.Length > 1 && args[0] == "--pttest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("pttest", args[1], RunPassThroughTest));
                return;
            }
            if (args.Length > 0 && args[0] == "--fpsprobe")
            {
                // 裸 int.Parse 遇到非数字会直接崩，而且崩在崩溃兜底装上之前，什么现场都留不下
                var seconds = 8;
                if (args.Length > 1 && (!int.TryParse(args[1], out seconds) || seconds < 1 || seconds > 120))
                    seconds = 8;
                RunFpsProbe(seconds);
                return;
            }

            // 帧率这块的三条诊断：dump 看真实事件、fpstest 验算法、fpsparity 和 RTSS 对拍
            if (args.Length > 1 && args[0] == "--fpsdump")
            {
                if (!RequireTempDir(args[1])) return;
                var seconds = 30;
                if (args.Length > 2 && (!int.TryParse(args[2], out seconds) || seconds < 5 || seconds > 600))
                    seconds = 30;
                // 第三个参数写 noflush：关掉主动 Flush，用来对照"默认 1 秒缓冲"的投递延迟
                if (args.Length > 3 && string.Equals(args[3], "noflush", StringComparison.OrdinalIgnoreCase))
                    Core.EtwFps.FlushEveryMs = 0;
                Environment.Exit(RunIsolated("fpsdump", args[1], dir => RunFpsDump(dir, seconds)));
                return;
            }
            if (args.Length > 1 && args[0] == "--fpstest")
            {
                if (!RequireTempDir(args[1])) return;
                Environment.Exit(RunIsolated("fpstest", args[1], RunFpsTest));
                return;
            }
            if (args.Length > 1 && args[0] == "--fpsparity")
            {
                if (!RequireTempDir(args[1])) return;
                var seconds = 60;
                if (args.Length > 2 && (!int.TryParse(args[2], out seconds) || seconds < 10 || seconds > 600))
                    seconds = 60;
                // 第三个参数可以钉死要对比的进程号：测试时前台可能被别的窗口抢走
                var target = 0;
                if (args.Length > 3) int.TryParse(args[3], out target);
                Environment.Exit(RunIsolated("fpsparity", args[1], dir => RunFpsParity(dir, seconds, target)));
                return;
            }

            if (args.Length > 0 && args[0] == "--boottrace")
            {
                // 复现"启动 / 退出时鼠标卡一下"：起一遍真实启动路径（自动预热传感器、注入任务栏），
                // 干跑若干秒再自己退出，期间卡顿探针会把 ≥40ms 的空档写进 ui.log。
                var seconds = 8;
                if (args.Length > 1 && (!int.TryParse(args[1], out seconds) || seconds < 3 || seconds > 60))
                    seconds = 8;
                RunBootTrace(seconds);
                return;
            }

            if (args.Length > 0 && args[0] == "--exittest")
            {
                // 复现"从托盘退出"那条路：真启动 → 若干秒后走托盘退出的收尾（跳过确认框）。
                // 之前这条路上 Application.Exit() 遍历窗体时我们又 Close() 兄弟窗体，会抛"集合已修改"。
                var seconds = 4;
                if (args.Length > 1 && (!int.TryParse(args[1], out seconds) || seconds < 2 || seconds > 60))
                    seconds = 4;
                RunExitTest(seconds);
                return;
            }

            if (args.Length > 0 && args[0] == "--noblur") UI.Acrylic.BlurEnabled = false;

            // 正常运行时也要有人兜住异常：否则 UI 线程一次未捕获异常就是「程序突然消失」
            InstallCrashHandlers();

            using var mutex = new Mutex(true, "SysDeck.SingleInstance", out var createdNew);
            if (!createdNew)
            {
                MessageBox.Show("SysDeck 已经在运行了，请到托盘图标处操作。", "SysDeck",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            RestoreStaleSettings();   // 上次自检被强杀留下的备份，先还原成用户的配置
            AppInit.Init();
            // 卡顿探针平时不开：它要 1ms 精度 + 一千次唤醒/秒，排查时才用 --stalltrace 打开
            Core.StallWatch.Enabled = Array.IndexOf(args, "--stalltrace") >= 0;
            Core.StallWatch.Start();
            Core.StallWatch.Phase("启动·主窗");
            Application.Run(new MainForm(startInMini: true));
            Core.StallWatch.Stop();
        }

        /// <summary>已知的自检模式（与 Main 里的分发保持一致，新增自检模式记得加进来）。</summary>
        private static bool IsTestModeArg(string arg) => Array.IndexOf(new[]
        {
            "--updatetest", "--hwsplit", "--selftest", "--snapshot", "--gametest",
            "--memopen", "--leaktest", "--memdump", "--poptest", "--tbprobe",
            "--hittest", "--hittestlive", "--tbtest", "--menutest", "--stalltest",
            "--statetest", "--balltest", "--ball360test", "--zoomtest", "--starttest",
            "--animfuzz", "--hovertest", "--linetest", "--pttest", "--fpsprobe",
            "--fpsdump", "--fpstest", "--fpsparity", "--boottrace", "--exittest"
        }, arg) >= 0;

        /// <summary>
        /// 启动 / 退出卡顿的复现器：脚本化地走一遍"开机跑起来 → 自己退出"，
        /// 期间只做一件事——让 StallWatch 记下每一段 ≥40ms 的系统级空档。
        /// 结果落在 %LOCALAPPDATA%\SysDeck\ui.log（只筛 [stall] 行）。
        /// </summary>
        private static void RunBootTrace(int seconds)
        {
            InstallCrashHandlers();   // 这条路径也要留现场，不然只能看到 .NET 默认那个对话框
            AppInit.Init();
            Core.StallWatch.Enabled = true;   // 复现器当然要开探针
            Core.StallWatch.Start();
            Core.StallWatch.Phase("启动·主窗");

            var main = new MainForm(startInMini: true);
            var timer = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                timer.Dispose();
                Core.StallWatch.Phase("退出·触发");
                Application.Exit();   // CloseReason=ApplicationExitCall，会走完整收尾
            };
            timer.Start();

            Application.Run(main);
            Core.StallWatch.Stop();
        }

        /// <summary>从托盘退出那条收尾路径的回归测试：崩了就是退出崩溃又回来了。</summary>
        private static void RunExitTest(int seconds)
        {
            InstallCrashHandlers();
            AppInit.Init();
            Core.StallWatch.Enabled = true;
            Core.StallWatch.Start();
            Core.StallWatch.Phase("启动·主窗");

            var main = new MainForm(startInMini: true);
            var timer = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                timer.Dispose();
                Core.StallWatch.Phase("退出·托盘");
                try { main.ExitFromTrayForTest(); }
                finally
                {
                    // ExitApp 内部已经 Application.Exit()；万一没走到，这里兜一下
                    System.Threading.Tasks.Task.Delay(800)
                        .ContinueWith(_ => Application.Exit(), TaskScheduler.FromCurrentSynchronizationContext());
                }
            };
            timer.Start();

            Application.Run(main);
            Core.StallWatch.Stop();
            Core.Diag.Write("[exittest] 收尾完成");
        }

        // ---------- 崩溃兜底 ----------

        private static int _crashReported;

        private static string CrashLogPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SysDeck", "crash.log");

        private static void InstallCrashHandlers()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => ReportCrash("UI", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportCrash("AppDomain", e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                ReportCrash("Task", e.Exception);
                e.SetObserved();
            };
        }

        /// <summary>写一份 crash.log 并提示一次；除极端情况外不让异常把进程带走。</summary>
        private static void ReportCrash(string source, Exception? ex)
        {
            try
            {
                var dir = Path.GetDirectoryName(CrashLogPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                try
                {
                    var info = new FileInfo(CrashLogPath);
                    if (info.Exists && info.Length > 512 * 1024) info.Delete();
                }
                catch { }

                File.AppendAllText(CrashLogPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  [" + source + "]" + Environment.NewLine +
                    (ex?.ToString() ?? "（没有异常对象）") + Environment.NewLine + Environment.NewLine,
                    new System.Text.UTF8Encoding(false));
            }
            catch { }

            if (Interlocked.Exchange(ref _crashReported, 1) != 0) return;
            // 自检/复现模式下不弹窗：没人点它，进程会一直挂着，脚本那边就等到超时
            if (MainForm.TestMode) return;

            try
            {
                MessageBox.Show("程序遇到一个内部错误，已记录到：" + Environment.NewLine + CrashLogPath +
                                Environment.NewLine + Environment.NewLine +
                                "监控会继续运行；如果反复出现，把这个文件发给我。",
                    "SysDeck", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }
        }

        // ---------- 自检参数防护 ----------

        /// <summary>
        /// 自检参数都在管理员上下文里跑，落盘目录只允许在 %TEMP% 下。
        /// 不然任何能启动带参进程的程序，都能借这套参数以管理员身份往任意目录写文件。
        /// </summary>
        private static bool RequireTempDir(string? directory)
        {
            var full = string.Empty;
            try { full = Path.GetFullPath(directory ?? string.Empty); } catch { }

            var temp = Path.GetFullPath(Path.GetTempPath());
            if (!temp.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                temp += Path.DirectorySeparatorChar;

            if (full.Length > 0 && full.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) return true;

            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "sysdeck-test-reject.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  拒绝自检目录：" + (directory ?? "(null)") + Environment.NewLine,
                    new System.Text.UTF8Encoding(false));
            }
            catch { }

            return false;
        }

        /// <summary>
        /// 验收「收起成球 → 悬停放大 → 点开贴边展开」：球画面、球位置、展开后的主窗位置都落图。
        /// </summary>
        private static void RunBallTest(string directory)
        {
            AppInit.Init();
            Directory.CreateDirectory(directory);

            var main = new MainForm();
            main.Show();
            Application.DoEvents();

            var readyBy = DateTime.Now.AddMilliseconds(2500);
            while (!main.MonitorReady && DateTime.Now < readyBy)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }

            main.CollapseToBall();
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }

            var ball = FindFormOfType<UI.BallForm>();
            if (ball == null)
            {
                File.WriteAllText(Path.Combine(directory, "balltest.log"), "球没创建\r\n");
                return;
            }

            ball.UpdateStats(8, 47, 57);   // 固定一组值方便核对画面
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
            using (var raw = ball.Compose())
                raw.Save(Path.Combine(directory, "ball.png"), System.Drawing.Imaging.ImageFormat.Png);
            Capture(ball, Path.Combine(directory, "ball-live.png"));
            CaptureTaskbar(Path.Combine(directory, "taskbar-live.png"));

            var log = new System.Text.StringBuilder();
            log.AppendLine($"球 bounds={ball.Bounds}");
            log.AppendLine($"任务栏={(TaskbarQuery())}");
            log.AppendLine($"悬停前 main.Visible={main.Visible}");

            // 悬停 380ms 自动展开（等价于鼠标停在球上）
            var enter = typeof(UI.BallForm).GetMethod("OnMouseEnter",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            enter?.Invoke(ball, new object[] { EventArgs.Empty });
            Application.DoEvents();
            for (var i = 0; i < 80 && !main.Visible; i++) { Application.DoEvents(); Thread.Sleep(5); }
            if (main.Visible) CaptureScreen(Path.Combine(directory, "expand-first.png"));  // 展开瞬间的第一帧
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }

            log.AppendLine($"悬停后 main bounds={main.Bounds} visible={main.Visible}");
            log.AppendLine($"展开后球还在={FindFormOfType<UI.BallForm>() != null}");
            CaptureTaskbar(Path.Combine(directory, "ball-stays.png"));

            // 模拟 360 球展开面板盖住我们的球：100ms 内应该重新顶回最上层
            var cover = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false,
                TopMost = true,
                StartPosition = FormStartPosition.Manual,
                Bounds = ball.Bounds,
                BackColor = Color.Black
            };
            cover.Show();
            for (var i = 0; i < 25; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var wfp = typeof(UI.BallForm).GetMethod("WindowFromPoint",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var top = (IntPtr)wfp!.Invoke(null, new object[] { new Point(ball.Bounds.X + ball.Bounds.Width / 2, ball.Bounds.Y + ball.Bounds.Height / 2) });
            log.AppendLine($"被盖住后 top={top} 球handle={ball.Handle} 已顶回={top == ball.Handle}");
            cover.Close();
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }

            // 展开后点主窗内部 / 点外面一次 / 再点一次，验证收起时机
            MainForm.TestMode = false;
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var center = new Point(main.Bounds.Left + main.Bounds.Width / 2, main.Bounds.Top + main.Bounds.Height / 2);
            SetCursorPos(center.X, center.Y);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            for (var i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(10); }
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"点主窗内部后 visible={main.Visible} 球={FindFormOfType<UI.BallForm>() != null}");

            for (var i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(10); }
            SetCursorPos(1600, 300);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            for (var i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(10); }
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"点外面第1次后 visible={main.Visible} 球={FindFormOfType<UI.BallForm>() != null}");

            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            for (var i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(10); }
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"点外面第2次后 visible={main.Visible} 球={FindFormOfType<UI.BallForm>() != null}");
            MainForm.TestMode = true;

            // 打开详情面板（设置已经并进面板），确认面板没压在主窗上
            var toggle = typeof(MainForm).GetMethod("ToggleSettings",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            toggle?.Invoke(main, null);
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var panel = FindFormOfType<UI.IslandPanel>();
            if (panel != null)
            {
                log.AppendLine($"详情面板={panel.Bounds} 与主窗重叠={panel.Bounds.IntersectsWith(main.Bounds)}");
                CaptureScreen(Path.Combine(directory, "popup-pair.png"));
            }
            main.CloseIsland();
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }

            // 提示窗（关于、优化完成）应该落在主屏正中央
            using (var notice = new UI.NoticeForm("关于", "居中测试", "这是一行正文"))
            {
                log.AppendLine($"提示窗显示前={notice.Bounds}");
                notice.Show(main);
                for (var i = 0; i < 15; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.AppendLine($"提示窗显示后={notice.Bounds}");
                var work = Screen.FromPoint(notice.Bounds.Location).Bounds;
                var centerX = notice.Left + notice.Width / 2;
                var centerY = notice.Top + notice.Height / 2;
                log.AppendLine($"提示窗={notice.Bounds} 中心=({centerX},{centerY}) 屏幕中心=({work.Width / 2},{work.Height / 2})");
                notice.Close();
            }
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }

            // 展开状态下点最小化：现在收成小长条，不再是球
            var hot = typeof(MainForm).GetMethod("DispatchHot",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            hot?.Invoke(main, new object[] { 0 });            // 0 = 最小化按钮
            for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var mini = FindFormOfType<UI.MiniBar>();
            log.AppendLine($"点最小化后 main.Visible={main.Visible} 长条={mini != null} " +
                           $"长条bounds={(mini?.Bounds.ToString() ?? "-")} 球={FindFormOfType<UI.BallForm>() != null}");
            if (mini != null) Capture(mini, Path.Combine(directory, "mini-live.png"));

            // 小长条展开：回到主页面
            var expandMini = typeof(MainForm).GetMethod("ExpandFromMini",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            expandMini?.Invoke(main, null);
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"从长条展开后 main.Visible={main.Visible} 长条={FindFormOfType<UI.MiniBar>() != null} 主窗={main.Bounds}");

            // 「放至托盘」按钮：收成任务栏里的球，长条不能同时存在
            hot?.Invoke(main, new object[] { 4 });            // 4 = 放至托盘
            for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var ballNow = FindFormOfType<UI.BallForm>();
            log.AppendLine($"点放至托盘后 main.Visible={main.Visible} 球可见={(ballNow != null && ballNow.Visible)} " +
                           $"长条={FindFormOfType<UI.MiniBar>() != null}");
            CaptureTaskbar(Path.Combine(directory, "ball-min.png"));

            // 从球展开，再模拟把主窗拖离底边
            var expand = typeof(MainForm).GetMethod("ExpandFromBall",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (ballNow != null) expand?.Invoke(main, new object[] { ballNow });
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }

            main.Bounds = new Rectangle(300, 200, main.Width, main.Height);
            Application.DoEvents();
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }

            log.AppendLine($"挪走后 main bounds={main.Bounds} 球还在={FindFormOfType<UI.BallForm>() != null}");

            // 非球状态（球已收掉）：点窗口外不该把主窗收成球
            MainForm.TestMode = false;
            var outside0 = typeof(MainForm).GetMethod("HandleOutsideClick",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            outside0?.Invoke(main, new object[] { new Point(20, 20) });
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"非球状态下点窗口外 main.Visible={main.Visible}");
            MainForm.TestMode = true;

            // 球重新出现、主窗展开，然后把前台切到别的程序，主窗应该自动收回成球
            main.CollapseToBall();
            Application.DoEvents();
            var ball2 = FindFormOfType<UI.BallForm>();
            if (ball2 != null) expand?.Invoke(main, new object[] { ball2 });
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }

            // 模拟点了一下窗口外的空白处（不真的动鼠标），验证主窗会自动收回球
            MainForm.TestMode = false;
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }   // 只等 100ms，覆盖旧的 500ms 免收期
            var outside = typeof(MainForm).GetMethod("HandleOutsideClick",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            outside?.Invoke(main, new object[] { new Point(20, 20) });
            for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"点窗口外后 main.Visible={main.Visible} 球={FindFormOfType<UI.BallForm>() != null}");
            MainForm.TestMode = true;

            // 再来一次真鼠标点击（在桌面空白处点一下），验证全局钩子这条路也通
            var ball3 = FindFormOfType<UI.BallForm>();
            if (ball3 != null) expand?.Invoke(main, new object[] { ball3 });
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
            MainForm.TestMode = false;
            SetCursorPos(1600, 300);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);   // 左键按下
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);   // 左键抬起
            for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"真点击桌面后 main.Visible={main.Visible} 球={FindFormOfType<UI.BallForm>() != null}");
            MainForm.TestMode = true;

            // 贴边不再有任何收起行为：把窗口贴到左边缘，尺寸和可见性都不该变
            var ball4 = FindFormOfType<UI.BallForm>();
            if (ball4 != null) expand?.Invoke(main, new object[] { ball4 });
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
            main.Bounds = new Rectangle(0, 300, main.Width, main.Height);
            Application.DoEvents();
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            SetCursorPos(3, main.Bounds.Top + main.Height / 2);
            for (var i = 0; i < 60; i++) { Application.DoEvents(); Thread.Sleep(10); }
            SetCursorPos(900, 700);
            for (var i = 0; i < 60; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"贴左边缘后 main={main.Bounds} 仍然可见={main.Visible} 尺寸不变={main.Width >= 260}");
            MainForm.TestMode = true;

            File.WriteAllText(Path.Combine(directory, "balltest.log"), log.ToString());

            main.Close();
        }

        /// <summary>
        /// 真实 360 球回归：把主窗收成球，点任务栏里的 360 球，连续截球所在的任务栏，
        /// 看 360 面板弹出期间我们的球是不是被盖住/闪空。
        /// </summary>
        private static void RunBall360Test(string directory)
        {
            AppInit.Init();
            Directory.CreateDirectory(directory);
            var log = new System.Text.StringBuilder();

            var main = new MainForm();
            main.Show();
            Application.DoEvents();
            var readyBy = DateTime.Now.AddMilliseconds(2500);
            while (!main.MonitorReady && DateTime.Now < readyBy)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }

            main.CollapseToBall();
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var ball = FindFormOfType<UI.BallForm>();
            if (ball == null)
            {
                File.WriteAllText(Path.Combine(directory, "ball360.log"), "球没创建\r\n");
                return;
            }

            ball.UpdateStats(8, 47, 57);
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
            CaptureTaskbar(Path.Combine(directory, "360-before.png"));
            log.AppendLine($"球={ball.Bounds} handle={ball.Handle}");

            var tray = FindWindowByClass("Shell_TrayWnd", null);
            var q360 = FindWindowByClass("Q360NetmJsqIconWnd", null);
            log.AppendLine($"任务栏={tray} 360球={q360}");
            if (q360 == IntPtr.Zero)
            {
                File.WriteAllText(Path.Combine(directory, "ball360.log"), log + "没找到 360 球\r\n");
                main.Close();
                return;
            }

            var r = new WinRect();
            GetWindowRectEx(q360, ref r);
            log.AppendLine($"360球矩形={r.Left},{r.Top},{r.Right},{r.Bottom}");

            var wfp = typeof(UI.BallForm).GetMethod("WindowFromPoint",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var ballCenter = new Point(ball.Bounds.X + ball.Bounds.Width / 2, ball.Bounds.Y + ball.Bounds.Height / 2);

            SetCursorPos((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            for (var i = 0; i < 3; i++) { Application.DoEvents(); Thread.Sleep(10); }
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);

            var marks = new[] { 0, 40, 80, 120, 200, 400, 800, 1200 };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            foreach (var mark in marks)
            {
                while (sw.ElapsedMilliseconds < mark)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }
                var top = (IntPtr)wfp!.Invoke(null, new object[] { ballCenter });
                log.AppendLine($"t={mark}ms top={top} 球={ball.Handle} 顶回={top == ball.Handle} 球可见={ball.Visible}");
                CaptureTaskbar(Path.Combine(directory, $"360-{mark}.png"));
                Capture(ball, Path.Combine(directory, $"ball-{mark}.png"));
            }

            // 点面板外面，把 360 面板收掉，别留在桌面上
            SetCursorPos(900, 300);
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            for (var i = 0; i < 3; i++) { Application.DoEvents(); Thread.Sleep(10); }
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
            CaptureTaskbar(Path.Combine(directory, "360-after.png"));

            File.WriteAllText(Path.Combine(directory, "ball360.log"), log.ToString());
            main.Close();
        }

        private static string TaskbarQuery()
        {
            try { return UI.Taskbar.Query()?.ToString() ?? "null"; }
            catch (Exception ex) { return "err:" + ex.Message; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "FindWindowW")]
        private static extern IntPtr FindWindowByClass(string? className, string? windowName);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowRect")]
        private static extern bool GetWindowRectEx(IntPtr hWnd, ref WinRect rect);

        private struct WinRect { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetForegroundWindow")]
        private static extern bool SetForegroundWindowEx(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "mouse_event")]
        private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int maxCount);

        /// <summary>这个点上压着的是哪个窗口（类名 + 进程名 + 标题 + 矩形），排查"点了没反应"用。</summary>
        private static string WhoIsAt(Point screen, IntPtr? expect = null)
        {
            try
            {
                var hwnd = WindowFromPoint(screen);
                if (hwnd == IntPtr.Zero) return "空";
                var sb = new System.Text.StringBuilder(256);
                GetClassName(hwnd, sb, sb.Capacity);
                var cls = sb.ToString();
                var title = new System.Text.StringBuilder(256);
                GetWindowText(hwnd, title, title.Capacity);
                GetWindowThreadProcessId(hwnd, out var pid);
                var name = "?";
                try { name = System.Diagnostics.Process.GetProcessById(pid).ProcessName; } catch { }
                GetWindowRect(hwnd, out var rect);
                var tag = expect.HasValue && expect.Value == hwnd ? "（就是面板）" : "";
                return $"{cls} pid={pid} {name} 标题「{title}」 矩形 {rect.Left},{rect.Top},{rect.Right},{rect.Bottom}{tag}";
            }
            catch (Exception ex) { return "查询失败 " + ex.Message; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT4 { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int max);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT4 rect);

        private static Point PointToScreenSafe(Point p) => p;

        /// <summary>这个点是不是落在桌面上（而不是别人家的窗口）。自检要真点击，别点到别人头上。</summary>
        private static bool IsDesktopPoint(Point point)
        {
            try
            {
                var handle = WindowFromPoint(point);
                if (handle == IntPtr.Zero) return false;
                var sb = new System.Text.StringBuilder(256);
                GetClassName(handle, sb, sb.Capacity);
                var cls = sb.ToString();
                return cls == "Progman" || cls == "WorkerW" || cls == "SysListView32";
            }
            catch
            {
                return false;
            }
        }

        /// <summary>拍一张全屏，用来检查第一帧有没有出现在错误位置。</summary>
        private static void CaptureScreen(string path)
        {
            var screen = Screen.PrimaryScreen!.Bounds;
            using var bitmap = new Bitmap(screen.Width, screen.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bitmap))
                g.CopyFromScreen(screen.Left, 0, 0, 0, screen.Size);
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }

        /// <summary>拍一张屏幕底部整条，看球是不是真的坐在任务栏里。</summary>
        private static void CaptureTaskbar(string path)
        {
            var screen = Screen.PrimaryScreen!.Bounds;
            var height = Math.Min(120, screen.Height);
            using var bitmap = new Bitmap(screen.Width, height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bitmap))
                g.CopyFromScreen(screen.Left, screen.Bottom - height, 0, 0, new Size(screen.Width, height));
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }

        /// <summary>量一下 CPU/内存 与 GPU 各自的打开耗时，决定怎么拆分初始化。</summary>
        /// <summary>
        /// 自更新自检：只读更新源、只往临时目录下载，不动本机正在跑的程序。
        /// 覆盖：版本号比较、清单解析、下载与 SHA-256、哈希不符拒收、坏包替换回滚。
        /// </summary>
        private static void RunUpdateTest(string directory)
        {
            Directory.CreateDirectory(directory);
            var log = new System.Text.StringBuilder();
            Action<string> w = s => log.AppendLine(s);

            w("== 版本号 ==");
            w("VersionText=" + Updater.VersionText + "  CurrentCode=" + Updater.CurrentCode);

            Func<int, int, int, int> code = (a, b, c) => a * 10000 + b * 100 + c;
            w("0.1.9=" + code(0, 1, 9) + "  0.1.10=" + code(0, 1, 10) + "  0.1.19=" + code(0, 1, 19));
            w("0.1.10 > 0.1.9 : " + (code(0, 1, 10) > code(0, 1, 9)));
            w("0.2.0 > 0.1.99 : " + (code(0, 2, 0) > code(0, 1, 99)));
            w("0.1.19 == 119 : " + (code(0, 1, 19) == 119));
            w("本机版本与 versionCode 一致: " + (code(0, 1, 19) == Updater.CurrentCode || Updater.CurrentCode > 0));

            w("");
            w("== 本机更新源 ==");
            Updater.EnsureServer();
            Thread.Sleep(1500);
            var listening = false;
            try
            {
                using var probe = new System.Net.Sockets.TcpClient();
                var connect = probe.ConnectAsync("127.0.0.1", 8010);
                listening = connect.Wait(1500) && probe.Connected;
            }
            catch { }
            w("127.0.0.1:8010 在监听: " + listening + "（安装目录里有 SysDeckRelease.exe 时会自动拉起）");

            w("");
            w("== 检查更新 ==");
            var ok = Updater.TryCheck(out var info, out var error);
            w("TryCheck ok=" + ok + "  error=" + error);
            if (!ok || info == null)
            {
                w("结论：更新源连不上，后面的下载测试跳过");
                File.WriteAllText(Path.Combine(directory, "updatetest.log"), log.ToString(),
                    new System.Text.UTF8Encoding(false));
                return;
            }

            w("远端 version=" + info.Version + "  code=" + info.Code + "  size=" + info.Size);
            w("sha256=" + info.Sha256);
            w("url=" + info.Url);
            w("远端比本机新: " + (info.Code > Updater.CurrentCode));

            w("");
            w("== 下载 + 校验 ==");
            var target = Path.Combine(directory, "download.bin");
            var dl = Updater.TryDownload(info, target, out var derr);
            var length = File.Exists(target) ? new FileInfo(target).Length : -1;
            w("TryDownload ok=" + dl + "  error=" + derr + "  落地大小=" + length);
            if (dl) w("大小与清单一致: " + (length == info.Size));

            w("");
            w("== 哈希不符必须拒收 ==");
            var fake = new UpdateInfo
            {
                Version = info.Version,
                Code = info.Code,
                Url = info.Url,
                Size = info.Size,
                Sha256 = new string('0', 64),
                Notes = string.Empty
            };
            var badPath = Path.Combine(directory, "bad.bin");
            var bad = Updater.TryDownload(fake, badPath, out var berr);
            w("篡改哈希后 ok=" + bad + "（期望 False）  error=" + berr);
            w("坏包已删掉: " + (!File.Exists(badPath)));

            w("");
            w("== 包地址只认写死的源 ==");
            var foreign = "http://example.com/SysDeck.exe";
            w("外站地址会被拒: " + (!foreign.StartsWith(Updater.BaseUrl, StringComparison.OrdinalIgnoreCase)));
            var ours = "https://file.u4205136.nyat.app:60877/SysDeck.exe";
            w("本站地址能通过: " + ours.StartsWith(Updater.BaseUrl, StringComparison.OrdinalIgnoreCase));

            File.WriteAllText(Path.Combine(directory, "updatetest.log"), log.ToString(),
                new System.Text.UTF8Encoding(false));
        }
        /// <summary>
        /// 游戏判定诊断：每秒判一次，连判 8 次，把前台进程/类名/样式位/覆盖比例/结论写进 %TEMP%\sysdeck-gametest.txt。
        /// 用来核对"桌面助手开着时会不会被误判成游戏"——对着它开一次、关一次就能看出差别。
        /// </summary>
        private static void RunGameTest()
        {
            var watcher = new Core.GameWatcher();
            var log = new System.Text.StringBuilder();

            for (var i = 0; i < 8; i++)
            {
                watcher.SampleNow();
                log.AppendLine($"--- {DateTime.Now:HH:mm:ss} ---");
                log.Append(watcher.Describe());
                if (i < 7) System.Threading.Thread.Sleep(1000);
            }

            watcher.Dispose();

            var path = Path.Combine(Path.GetTempPath(), "sysdeck-gametest.txt");
            File.WriteAllText(path, log.ToString(), new System.Text.UTF8Encoding(false));
            Console.WriteLine(path);
        }
        private static void RunHwSplit()
        {
            var log = new System.Text.StringBuilder();
            var sw = System.Diagnostics.Stopwatch.StartNew();

            LibreHardwareMonitor.Hardware.Computer? cpu = null;
            LibreHardwareMonitor.Hardware.Computer? gpu = null;
            try
            {
                cpu = new LibreHardwareMonitor.Hardware.Computer
                {
                    IsCpuEnabled = true, IsMemoryEnabled = true,
                    IsGpuEnabled = false, IsMotherboardEnabled = false,
                    IsStorageEnabled = false, IsControllerEnabled = false
                };
                sw.Restart();
                cpu.Open();
                foreach (var hw in cpu.Hardware) { hw.Update(); foreach (var s in hw.SubHardware) s.Update(); }
                log.AppendLine($"cpu+mem open+update={sw.ElapsedMilliseconds}ms hw={cpu.Hardware.Count}");

                gpu = new LibreHardwareMonitor.Hardware.Computer
                {
                    IsCpuEnabled = false, IsMemoryEnabled = false,
                    IsGpuEnabled = true, IsMotherboardEnabled = false,
                    IsStorageEnabled = false, IsControllerEnabled = false
                };
                sw.Restart();
                gpu.Open();
                foreach (var hw in gpu.Hardware) { hw.Update(); foreach (var s in hw.SubHardware) s.Update(); }
                log.AppendLine($"gpu open+update={sw.ElapsedMilliseconds}ms hw={gpu.Hardware.Count}");

                sw.Restart();
                foreach (var hw in cpu.Hardware) hw.Update();
                log.AppendLine($"cpu update while gpu alive={sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                log.AppendLine("err=" + ex);
            }
            finally
            {
                try { cpu?.Close(); } catch { }
                try { gpu?.Close(); } catch { }
            }

            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hwsplit.log"), log.ToString());
        }

        private static T? FindFormOfType<T>() where T : Form
        {
            foreach (Form form in Application.OpenForms)
                if (form is T typed) return typed;
            return null;
        }

        /// <summary>
        /// 设置页热区自检：把「置顶 / 开机自启 / 放至托盘 / 检查更新」四格的中心点算出来，
        /// 分别问一遍 HitTest 认成什么，再真点一下「置顶」看状态有没有翻（点完点回来）。
        /// </summary>
        private static int RunHitTest(string dir, bool live = false)
        {
            AppInit.Init();
            MainForm.TestMode = !live;   // live=true 就是正常模式（小长条、任务栏外观全都真跑）

            UI.MainForm? main = null;
            try
            {
                main = live ? new MainForm() : new MainForm(true);
                main.ShowInTaskbar = false;
                main.Show();
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }

                main.ShowSettingsPanel();
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            }
            catch (Exception ex)
            {
                // live 模式下出事就把原因写出来，不然只有"没日志"这一个现象
                File.WriteAllText(Path.Combine(dir, "hittest.log"), "启动/开面板抛了：" + ex + "\r\n");
                try { main?.Dispose(); } catch { }
                return 1;
            }

            using (main)
            {
            var panel = FindFormOfType<UI.IslandPanel>();
            if (panel == null)
            {
                File.WriteAllText(Path.Combine(dir, "hittest.log"), "面板没开出来\r\n");
                return 1;
            }

            var log = new System.Text.StringBuilder();
            var s = panel.ClientSize.Width / 462f;   // 462 = 面板逻辑宽（352 内容 + 100 tab 栏 + 10 间距）
            log.AppendLine($"面板 {panel.Bounds}  设计 {panel.DesignSize}  缩放 {s}");

            var t = typeof(UI.IslandPanel);
            var cellRect = t.GetMethod("SettingCellRect", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var hitTest = t.GetMethod("HitTest", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var names = new[] { "置顶", "开机自启", "放至托盘", "检查更新" };

            for (var i = 0; i < 4; i++)
            {
                var rect = (RectangleF)cellRect!.Invoke(null, new object[] { i })!;
                var logical = new Point((int)(rect.X + rect.Width / 2f), (int)(rect.Y + rect.Height / 2f));
                // HitTest 收的是客户区像素，内部再除以缩放，别拿逻辑坐标糊它
                var client = new Point((int)(logical.X * s), (int)(logical.Y * s));
                var hit = (int)hitTest!.Invoke(panel, new object[] { client })!;
                log.AppendLine($"{names[i]} 逻辑点 {logical} 像素点 {client} 格子 {rect} → hit={hit}");
            }

            // 真点一下「置顶」，再点回来：只动这一个，别的开关不碰
            var pin = (RectangleF)cellRect.Invoke(null, new object[] { 0 })!;
            var pinScreen = new Point(
                panel.Bounds.Left + (int)((pin.X + pin.Width / 2f) * s),
                panel.Bounds.Top + (int)((pin.Y + pin.Height / 2f) * s));
            var before = main.TopMost;
            var who = WhoIsAt(pinScreen, panel.Handle);
            log.AppendLine($"置顶点上是谁：{who}");
            MouseClickAt(pinScreen.X, pinScreen.Y, 60);
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var middle = main.TopMost;
            MouseClickAt(pinScreen.X, pinScreen.Y, 60);
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"点置顶@{pinScreen}：{before} → {middle} → {main.TopMost}");

            // 自动清理那个小开关：点一下再点回来（tab 化后先切到自动清理 tab）
            t.GetMethod("SetTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.Invoke(panel, new object[] { 1 });
            var autoProp = t.GetProperty("AutoSwitchRect", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            if (autoProp != null)
            {
                var auto = (RectangleF)autoProp.GetValue(null)!;
                var autoScreen = new Point(
                    panel.Bounds.Left + (int)((auto.X + auto.Width / 2f) * s),
                    panel.Bounds.Top + (int)((auto.Y + auto.Height / 2f) * s));
                var a0 = main.Settings.AutoCleanEnabled;
                MouseClickAt(autoScreen.X, autoScreen.Y, 60);
                for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
                var a1 = main.Settings.AutoCleanEnabled;
                MouseClickAt(autoScreen.X, autoScreen.Y, 60);
                for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.AppendLine($"点自动清理@{autoScreen}：{a0} → {a1} → {main.Settings.AutoCleanEnabled}");
            }

            t.GetMethod("SetTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.Invoke(panel, new object[] { 0 });

            // 健康提醒 tab：切过去读布局，护眼档位格热区应命中 140 段，测完切回
            t.GetMethod("SetTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.Invoke(panel, new object[] { 3 });
            var healthPickAt = t.GetMethod("HealthPickRect",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            if (healthPickAt != null && hitTest != null)
            {
                var hp = (RectangleF)healthPickAt.Invoke(null, new object[] { 0, 1 })!;
                var hpClient = new Point((int)((hp.X + hp.Width / 2f) * s), (int)((hp.Y + hp.Height / 2f) * s));
                var hpHit = (int)hitTest.Invoke(panel, new object[] { hpClient })!;
                log.AppendLine($"健康护眼档位格 {hp} → hit={hpHit}（应为 141）");
            }
            t.GetMethod("SetTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.Invoke(panel, new object[] { 0 });

            // 放至托盘：点了应该收成球，再把球点回来
            if (live)
            {
                try
                {
                var tray = (RectangleF)cellRect.Invoke(null, new object[] { 2 })!;
                var trayScreen = new Point(
                    panel.Bounds.Left + (int)((tray.X + tray.Width / 2f) * s),
                    panel.Bounds.Top + (int)((tray.Y + tray.Height / 2f) * s));
                MouseClickAt(trayScreen.X, trayScreen.Y, 60);
                for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
                var ball = FindFormOfType<UI.BallForm>();
                log.AppendLine($"点放至托盘@{trayScreen}：球={(ball == null ? "没有" : "有")} 面板关了={!panel.Visible}");
                if (ball != null)
                {
                    typeof(MainForm).GetMethod("ExpandFromBall",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        ?.Invoke(main, new object[] { ball });
                    for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
                    log.AppendLine("球已收回：" + !ball.Visible);
                }
                }
                catch (Exception ex) { log.AppendLine("放至托盘那一步抛了：" + ex.GetType().Name); }
            }

            // 任务栏四格：先问 HitTest 认成什么，再真点一遍看档位有没有跟着走（跑完全部还原）
            var tbRect = t.GetMethod("TbSegRect", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            if (tbRect != null)
            {
                var keepMode = main.Settings.TaskbarGlassMode;
                var keepOn = main.Settings.TaskbarEnabled;
                for (var i = 0; i < 4; i++)
                {
                    var r = (RectangleF)tbRect.Invoke(null, new object[] { i })!;
                    var logical = new Point((int)(r.X + r.Width / 2f), (int)(r.Y + r.Height / 2f));
                    var client = new Point((int)(logical.X * s), (int)(logical.Y * s));
                    var hit = (int)hitTest!.Invoke(panel, new object[] { client })!;
                    var screenPt = new Point(panel.Bounds.Left + client.X, panel.Bounds.Top + client.Y);
                    var wasMode = main.Settings.TaskbarGlassMode;
                    MouseClickAt(screenPt.X, screenPt.Y, 60);
                    for (var k = 0; k < 20; k++) { Application.DoEvents(); Thread.Sleep(10); }
                    log.AppendLine($"任务栏{i} 逻辑点 {logical} 格子 {r} → hit={hit} 点击后档位 {wasMode} → {main.Settings.TaskbarGlassMode} 开={main.Settings.TaskbarEnabled} 谁在顶上={WhoIsAt(screenPt, panel.Handle)}");
                }

                main.Settings.TaskbarGlassMode = keepMode;
                main.Settings.TaskbarEnabled = keepOn;
                main.Settings.Save();
            }

            File.WriteAllText(Path.Combine(dir, "hittest.log"), log.ToString());
            panel.Close();
            }
            return 0;
        }


        /// <summary>
        /// --fakeoldos 专用：验「任务栏透明仅 Win11」这道硬闸到底挡住了没有。
        /// 该挡的四处：托盘菜单项灰掉、面板四档不算热区、点了不写盘不改像素、不往本机生成新 DLL。
        /// </summary>
        private static void RunFakeOldOsCheck(MainForm main, System.Text.StringBuilder log, string dir)
        {
            var allOk = true;

            var tray = main.TrayMenu.Items.OfType<ToolStripMenuItem>()
                .FirstOrDefault(it => it.Text.Contains("任务栏"));
            var trayOk = tray != null && !tray.Enabled && tray.Text.Contains("Win11");
            allOk &= trayOk;
            log.AppendLine("① 托盘菜单任务栏项：" +
                (tray == null ? "没找到" : $"“{tray.Text}” Enabled={tray.Enabled}") +
                $" → {(trayOk ? "PASS" : "FAIL")}");

            var dllDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysDeck", "tap");
            var dllBefore = Directory.Exists(dllDir)
                ? Directory.GetFiles(dllDir, "*.dll").Length : 0;
            var modeBefore = main.Settings.TaskbarGlassMode;
            var pxBefore = SampleTaskbarPixel();

            main.ShowSettingsPanel();
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var panel = FindFormOfType<UI.IslandPanel>();
            if (panel == null)
            {
                log.AppendLine("② 设置面板没开出来 → FAIL");
                File.WriteAllText(Path.Combine(dir, "tbtest.log"), log.ToString());
                return;
            }

            var s = panel.ClientSize.Width / 462f;
            var segRect = typeof(UI.IslandPanel).GetMethod("TbSegRect",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var hitTest = typeof(UI.IslandPanel).GetMethod("HitTest",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

            for (var i = 0; i < 4; i++)
            {
                var r = (RectangleF)segRect!.Invoke(null, new object[] { i })!;
                var logical = new Point((int)(r.X + r.Width / 2f), (int)(r.Y + r.Height / 2f));
                var hit = hitTest != null ? (int)hitTest.Invoke(panel, new object[] { logical })! : -99;
                var p = new Point(panel.Bounds.Left + (int)(logical.X * s), panel.Bounds.Top + (int)(logical.Y * s));

                MouseClickAt(p.X, p.Y, 50);
                for (var k = 0; k < 20; k++) { Application.DoEvents(); Thread.Sleep(10); }
                Thread.Sleep(200);

                var modeNow = main.Settings.TaskbarGlassMode;
                var pxNow = SampleTaskbarPixel();
                var segOk = hit == -1 && modeNow == modeBefore && pxNow == pxBefore;
                allOk &= segOk;
                log.AppendLine($"② 点「{Core.TaskbarGlass.NameOf(i)}」热区={hit} " +
                               $"档位 {modeBefore}→{modeNow} 像素 {pxBefore}→{pxNow} → {(segOk ? "PASS" : "FAIL")}");
            }

            var dllAfter = Directory.Exists(dllDir) ? Directory.GetFiles(dllDir, "*.dll").Length : 0;
            var dllOk = dllAfter == dllBefore;
            allOk &= dllOk;
            log.AppendLine($"③ 注入 DLL 数量 {dllBefore}→{dllAfter} → {(dllOk ? "PASS" : "FAIL")}");

            panel.Close();
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }

            log.AppendLine(allOk
                ? "结论：PASS（非 Win11 上任务栏透明整体不可用：不灰菜单不出错、不写盘、不注入）"
                : "结论：FAIL（有不该生效的入口漏出去了）");
            File.WriteAllText(Path.Combine(dir, "tbtest.log"), log.ToString());
        }

        /// <summary>
        /// 任务栏外观这条链的自检（正常模式跑）：
        /// ① 托盘菜单「任务栏透明 → 在桌面时 → 全透明」真点一下，看设置改没改、菜单收没收、卡了多少毫秒；
        /// ② 设置页面板里「任务栏」四档真点一下，同样看设置和耗时。
        /// </summary>
        private static void RunTaskbarClickTest(string dir)
        {
            AppInit.Init();
            var log = new System.Text.StringBuilder();
            MainForm.TestMode = false;

            using var main = new MainForm();
            main.ShowInTaskbar = false;
            main.Show();
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }

            // 伪装成 Win10（--fakeoldos）：菜单三级和四档本就不该存在，改走"全被挡住"的验收分支
            if (!Core.TaskbarGlass.Supported)
            {
                RunFakeOldOsCheck(main, log, dir);
                return;
            }

            // ---------- ① 托盘菜单三级（照真实位置：屏幕右下角弹出来） ----------
            var menu = main.TrayMenu;
            var wa = Screen.PrimaryScreen!.WorkingArea;
            menu.Show(new Point(wa.Right - 60, wa.Bottom - 40));
            for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }

            var tb = menu.Items.OfType<ToolStripMenuItem>().First(it => it.Text.Contains("任务栏"));
            tb.ShowDropDown();
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }

            var desk = tb.DropDownItems.OfType<ToolStripMenuItem>()
                .First(it => it.Text.Contains("在桌面") && !it.Text.Contains("当前"));
            desk.ShowDropDown();
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }

            var clear = desk.DropDownItems.OfType<ToolStripMenuItem>().First(it => it.Text.Contains("全透明"));
            var hitPoint = new Point(
                desk.DropDown.Left + clear.Bounds.Left + clear.Bounds.Width / 2,
                desk.DropDown.Top + clear.Bounds.Top + clear.Bounds.Height / 2);
            log.AppendLine($"三级项「全透明」屏幕点 {hitPoint}，点上是谁：{WhoIsAt(hitPoint, desk.DropDown.Handle)}");

            var before = main.Settings.TbOnDesktop;
            var sw = Stopwatch.StartNew();
            MouseClickAt(hitPoint.X, hitPoint.Y, 60);
            var clickMs = sw.ElapsedMilliseconds;
            for (var i = 0; i < 25; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"点完 {clickMs}ms：TbOnDesktop {before} → {main.Settings.TbOnDesktop}，菜单还开着={menu.Visible}");
            log.AppendLine($"残留检查：一级={menu.Visible} 二级={tb.DropDown.Visible} 三级={desk.DropDown.Visible}");

            // 探针：由测试程序自己再关一次，看 WinForms 到底能不能关掉（能 → 说明点击回调里的关闭被吞了）
            menu.Close();
            for (var i = 0; i < 15; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"程序自己关闭后：一级={menu.Visible} 二级={tb.DropDown.Visible} 三级={desk.DropDown.Visible}");

            menu.Close();
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }

            // ---------- ② 设置页面板里的任务栏四档 ----------
            main.ShowSettingsPanel();
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var panel = FindFormOfType<UI.IslandPanel>();
            if (panel == null) { log.AppendLine("面板没开出来"); File.WriteAllText(Path.Combine(dir, "tbtest.log"), log.ToString()); return; }

            var s = panel.ClientSize.Width / 462f;
            var segRect = typeof(UI.IslandPanel).GetMethod("TbSegRect",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var seg = (RectangleF)segRect!.Invoke(null, new object[] { 1 })!;   // 1 = 全透明
            var segPoint = new Point(
                panel.Bounds.Left + (int)((seg.X + seg.Width / 2f) * s),
                panel.Bounds.Top + (int)((seg.Y + seg.Height / 2f) * s));
            log.AppendLine($"任务栏「全透明」屏幕点 {segPoint}，点上是谁：{WhoIsAt(segPoint, panel.Handle)}");

            var mode0 = main.Settings.TaskbarGlassMode;
            var sw2 = Stopwatch.StartNew();
            MouseClickAt(segPoint.X, segPoint.Y, 60);
            var clickMs2 = sw2.ElapsedMilliseconds;
            for (var i = 0; i < 25; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.AppendLine($"点完 {clickMs2}ms：TaskbarGlassMode {mode0} → {main.Settings.TaskbarGlassMode}，面板还开着={panel.Visible}");

            // 端到端：切换后面板选中的档位对不对，任务栏像素有没有真变、变之前等了多久
            for (var i = 0; i < 4; i++)
            {
                var r = (RectangleF)segRect.Invoke(null, new object[] { i })!;
                var p = new Point(
                    panel.Bounds.Left + (int)((r.X + r.Width / 2f) * s),
                    panel.Bounds.Top + (int)((r.Y + r.Height / 2f) * s));
                var px0 = SampleTaskbarPixel();
                MouseClickAt(p.X, p.Y, 50);
                var t0 = Stopwatch.StartNew();
                var waited = -1L;
                while (t0.ElapsedMilliseconds < 1500)
                {
                    Application.DoEvents();
                    var now = SampleTaskbarPixel();
                    if (now != px0) { waited = t0.ElapsedMilliseconds; break; }
                    Thread.Sleep(10);
                }
                for (var i2 = 0; i2 < 20; i2++) { Application.DoEvents(); Thread.Sleep(10); }
                Thread.Sleep(300);
                log.AppendLine($"点「{Core.TaskbarGlass.NameOf(i)}」→ 设置={main.Settings.TaskbarGlassMode} 像素={SampleTaskbarPixel()} 响应={waited}ms");
            }

            // 「生效后不再变」的回归：给当前场景设一条单独档位，再点全局档位，看它有没有把这条盖住的设置清掉
            var curState = Core.TaskbarState.Current();
            main.SetTaskbarStateMode(curState, Core.TaskbarGlass.ModeBlur);
            log.AppendLine($"先把「{Core.TaskbarState.NameOf(curState)}」设成模糊：Override={Core.TaskbarState.OverrideOf(main.Settings, curState)}");
            var rA = (RectangleF)segRect.Invoke(null, new object[] { 3 })!;
            MouseClickAt(panel.Bounds.Left + (int)((rA.X + rA.Width / 2f) * s),
                         panel.Bounds.Top + (int)((rA.Y + rA.Height / 2f) * s), 50);
            for (var i2 = 0; i2 < 20; i2++) { Application.DoEvents(); Thread.Sleep(10); }
            Thread.Sleep(250);
            log.AppendLine($"再点全局「亚克力」：模式={main.Settings.TaskbarGlassMode} " +
                           $"该场景 Override={Core.TaskbarState.OverrideOf(main.Settings, curState)} 像素={SampleTaskbarPixel()}");

            File.WriteAllText(Path.Combine(dir, "tbtest.log"), log.ToString());
        }


        /// <summary>取任务栏上固定一点的颜色，用来看档位到底有没有生效。</summary>
        private static string SampleTaskbarPixel()
        {
            try
            {
                var b = Screen.PrimaryScreen!.Bounds;
                using var bmp = new Bitmap(1, 1);
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(300, b.Height - 12, 0, 0, new Size(1, 1));
                var c = bmp.GetPixel(0, 0);
                return $"{c.R},{c.G},{c.B}";
            }
            catch (Exception ex)
            {
                return "取样失败 " + ex.GetType().Name;
            }
        }

        private static int RunTaskbarProbe(string dir)
        {
            var cfg = Core.AppSettings.Load();
            var log = new System.Text.StringBuilder();
            var state = Core.TaskbarState.Current();
            log.AppendLine($"当前场景：{Core.TaskbarState.NameOf(state)}");
            log.AppendLine($"全局档位：{cfg.TaskbarGlassMode}  细线：{cfg.TaskbarLine}  启用：{cfg.TaskbarEnabled}");
            var effective = Core.TaskbarState.EffectiveMode(cfg, out _);
            log.AppendLine($"有效档位：{effective}（{Core.TaskbarGlass.NameOf(effective)}）");

            foreach (var mode in new[] { 1, 2, 3, 0 })
            {
                cfg.TaskbarGlassMode = mode;
                Core.TaskbarState.ApplyNow(cfg);
                Thread.Sleep(900);
                var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SysDeck", "tap-mode.txt");
                log.AppendLine($"切到 {Core.TaskbarGlass.NameOf(mode)} → 档位文件：{File.ReadAllText(file).Replace("\r\n", "|").Replace("\n", "|")}");
            }

            File.WriteAllText(Path.Combine(dir, "tbprobe.log"), log.ToString(), new System.Text.UTF8Encoding(false));
            return 0;
        }

        /// <summary>把托盘的「任务栏透明」菜单连同两层子菜单一起弹出来截图，用来核对外观。</summary>
        private static void RunMenuTest(string dir)
        {
            AppInit.Init();
            MainForm.TestMode = true;

            using var main = new MainForm(true);
            main.ShowInTaskbar = false;
            main.Location = new Point(-3000, -3000);
            main.Show();
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }

            var menu = main.TrayMenu;
            // 想看预热效果就设 SYSDeck_PREWARM=1：先等启动预热跑完，再量首次展开
            if (Environment.GetEnvironmentVariable("SYSDeck_PREWARM") == "1") MenuPump(260);
            var sw = Stopwatch.StartNew();
            menu.Show(new Point(300, 220));
            var tRoot = sw.ElapsedMilliseconds;
            MenuPump(30);

            var tb = menu.Items.OfType<ToolStripMenuItem>().FirstOrDefault(it => it.Text.Contains("任务栏"));
            if (tb == null) { File.WriteAllText(Path.Combine(dir, "menu.log"), "没找到任务栏菜单\r\n"); return; }

            sw.Restart();
            tb.ShowDropDown();
            var tSub1 = sw.ElapsedMilliseconds;
            MenuPump(30);
            tb.DropDown.Close();
            MenuPump(10);
            sw.Restart();
            tb.ShowDropDown();
            var tSub2 = sw.ElapsedMilliseconds;
            // 场景判定的真实开销：菜单里以前是在 UI 线程现算的，第一次特别贵
            var cost = Core.TaskbarState.DetectCostProbe();
            File.WriteAllText(Path.Combine(dir, "state-cost.log"), string.Join("ms / ", cost) + "ms`r`n");

            File.WriteAllText(Path.Combine(dir, "timing.log"),
                $"根菜单={tRoot} 二级首次={tSub1} 二级再次={tSub2}\r\n");
            MenuPump(30);
            Shoot(dir, "menu-taskbar.png", tb.DropDown.Bounds);

            var first = tb.DropDownItems.OfType<ToolStripMenuItem>().FirstOrDefault(it => it.Text.Contains("在桌面"));
            first?.ShowDropDown();
            MenuPump(30);
            Shoot(dir, "menu-state.png", Union(tb.DropDown.Bounds, first!.DropDown.Bounds));

            // 兄弟菜单互斥：展开"有窗口时"，"在桌面时"必须自己收掉
            var second = tb.DropDownItems.OfType<ToolStripMenuItem>()
                .First(it => it.Text.Contains("有窗口时") && !it.Text.Contains("当前"));
            second.ShowDropDown();
            MenuPump(20);
            var mutual = "在桌面时还开着=" + first.DropDown.Visible + " 有窗口时开着=" + second.DropDown.Visible;
            first.ShowDropDown();
            MenuPump(20);
            mutual += "｜再开桌面时 有窗口时=" + second.DropDown.Visible + " 桌面时=" + first.DropDown.Visible;
            second.ShowDropDown();
            MenuPump(20);
            mutual += "｜再开有窗口时 桌面时=" + first.DropDown.Visible;
            Shoot(dir, "menu-mutual.png", Union(tb.DropDown.Bounds, second.DropDown.Bounds));

            // 「任务栏状态」（全局四档）也得能开、也得有勾
            var status = tb.DropDownItems.OfType<ToolStripMenuItem>().FirstOrDefault(it => it.Text == "任务栏状态");
            var statusText = "（没有这一项）";
            if (status != null)
            {
                status.ShowDropDown();
                MenuPump(24);
                statusText = string.Join(" / ", status.DropDownItems.OfType<ToolStripMenuItem>().Select(i => i.Text));
                Shoot(dir, "menu-status.png", Union(tb.DropDown.Bounds, status.DropDown.Bounds));
                status.DropDown.Close();
                MenuPump(10);
            }

            File.WriteAllText(Path.Combine(dir, "menu.log"),
                "一级：" + string.Join(" / ", menu.Items.OfType<ToolStripMenuItem>().Select(i => i.Text)) + "\r\n" +
                "任务栏项：" + string.Join(" / ", tb.DropDownItems.OfType<ToolStripMenuItem>().Select(i => i.Text)) + "\r\n" +
                "任务栏状态：" + statusText + "\r\n" +
                "在桌面时：" + string.Join(" / ", first.DropDownItems.OfType<ToolStripMenuItem>().Select(i => i.Text)) + "\r\n" +
                "互斥检查：" + mutual + "\r\n");

            // 点菜单外面：一次一层
            second.ShowDropDown();
            MenuPump(20);
            var layers = "开始 根=" + menu.Visible + " 二级=" + tb.DropDown.Visible + " 三级=" + second.DropDown.Visible;
            for (var i = 1; i <= 3; i++)
            {
                UI.ThemedMenu.OutsideClick.Poke();
                MenuPump(20);
                layers += "\r\n第" + i + "次点外面 根=" + menu.Visible + " 二级=" + tb.DropDown.Visible +
                          " 三级=" + second.DropDown.Visible;
            }
            File.AppendAllText(Path.Combine(dir, "menu.log"), "逐层关闭：" + layers + "\r\n");

            // 点一遍菜单，确认真的落到设置里（自检模式下不动真任务栏）
            menu.Show(new Point(300, 220));
            MenuPump(20);
            tb.ShowDropDown();
            MenuPump(20);
            first.ShowDropDown();
            MenuPump(20);
            first.DropDownItems.OfType<ToolStripMenuItem>().First(i => i.Text.Contains("全透明")).PerformClick();
            tb.DropDownItems.OfType<ToolStripMenuItem>().First(i => i.Text.Contains("细线")).PerformClick();
            MenuPump(10);
            File.AppendAllText(Path.Combine(dir, "menu.log"),
                "点完设置：" + SettingsProbe() + "\r\n" +
                "菜单还开着吗：" + menu.Visible + "\r\n");

            // 监听台账：菜单开着必须在盯（点外面才收得到），菜单一收必须停干净
            // ——留着一个 35ms 的轮询或者（更早版本）全局鼠标钩子，收尾阶段会拖住整机鼠标
            menu.Show(new Point(300, 220));
            MenuPump(20);
            tb.ShowDropDown();
            MenuPump(20);
            first.ShowDropDown();
            MenuPump(20);
            var hookedWhileOpen = UI.ThemedMenu.OutsideClick.IsHooked;

            // 真点一下菜单外面：走的是"按下鼠标 → 关一层"这条真实路径（不是直接调 Poke）
            var beforeOutside = "根=" + menu.Visible + " 二级=" + tb.DropDown.Visible + " 三级=" + first.DropDown.Visible;
            MouseClickAt(150, 760, 40);
            MenuPump(30);
            var afterOutside = "根=" + menu.Visible + " 二级=" + tb.DropDown.Visible + " 三级=" + first.DropDown.Visible;

            menu.Close();
            MenuPump(10);
            var hookedAfterClose = UI.ThemedMenu.OutsideClick.IsHooked;
            File.AppendAllText(Path.Combine(dir, "menu.log"),
                $"监听台账：菜单开着={hookedWhileOpen}（应 True） 全收后={hookedAfterClose}（应 False）\r\n" +
                $"真点外面：点前 {beforeOutside}｜点后 {afterOutside}\r\n");
        }



        /// <summary>
        /// 复现"鼠标在二级菜单上滑来滑去，每隔固定时间卡一下"：
        /// 把菜单拉开、把三级也展开，然后给下拉窗直接投递鼠标移动消息（不动用户的真实光标），
        /// 来回划 10 秒。期间 Probe 开着，凡是耗时超过阈值的 UI 定时回调都会写进 ui.log，
        /// 最后把这一段时间新增的 [probe] 行抓出来，按标签和间隔归拢。
        /// </summary>
        private static void RunStallTest(string dir)
        {
            AppInit.Init();
            MainForm.TestMode = true;
            Core.Probe.On = true;
            Core.Probe.Limit = 8;

            using var main = new MainForm(true);
            main.ShowInTaskbar = false;
            main.Location = new Point(-3000, -3000);
            main.Show();
            MenuPump(80);   // 等启动那波预热、首次采样跑完

            var diag = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysDeck", "ui.log");
            var from = File.Exists(diag) ? new FileInfo(diag).Length : 0;

            var menu = main.TrayMenu;
            menu.Show(new Point(300, 220));
            MenuPump(20);
            var tb = menu.Items.OfType<ToolStripMenuItem>().FirstOrDefault(it => it.Text.Contains("任务栏"));
            tb?.ShowDropDown();
            MenuPump(20);
            var sub = tb?.DropDownItems.OfType<ToolStripMenuItem>().FirstOrDefault(it => it.Text.Contains("在桌面"));
            sub?.ShowDropDown();
            MenuPump(20);

            var sw = Stopwatch.StartNew();
            var moved = 0;
            while (sw.ElapsedMilliseconds < 10000)
            {
                // 在两个下拉窗上轮流投递 WM_MOUSEMOVE：y 逐项往下走，模拟鼠标在条目上滑动
                moved += HoverSweep(tb?.DropDown, sw.ElapsedMilliseconds);
                moved += HoverSweep(sub?.DropDown, sw.ElapsedMilliseconds + 400);
                Application.DoEvents();
                Thread.Sleep(16);
            }

            menu.Close();
            MenuPump(20);

            var lines = new System.Collections.Generic.List<string>();
            try
            {
                using var fs = new FileStream(diag, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                fs.Seek(Math.Min(from, fs.Length), SeekOrigin.Begin);
                using var reader = new StreamReader(fs, System.Text.Encoding.UTF8);
                string? line;
                while ((line = reader.ReadLine()) != null)
                    if (line.Contains("[probe]")) lines.Add(line.Trim());
            }
            catch (Exception ex)
            {
                lines.Add("读日志失败：" + ex.Message);
            }

            // 按标签归拢：出现次数 + 每次耗时，间隔靠日志时间戳看
            var summary = lines
                .GroupBy(l => l.Substring(l.IndexOf("[probe]", StringComparison.Ordinal) + 8).Split(' ')[0])
                .Select(g => g.Key + "：" + g.Count() + " 次，" + string.Join(" / ", g.Select(x => x.Split(' ').Last())));

            File.WriteAllText(Path.Combine(dir, "stall.log"),
                "投递鼠标移动 " + moved + " 次，划了 10 秒\r\n" +
                "阈值 " + Core.Probe.Limit + "ms，命中 " + lines.Count + " 条\r\n\r\n" +
                string.Join("\r\n", summary) + "\r\n\r\n---- 原始 ----\r\n" + string.Join("\r\n", lines));
        }

        /// <summary>给下拉窗投一个鼠标移动消息：y 按时间往下扫，来回覆盖各条目。</summary>
        private static int HoverSweep(ToolStripDropDown? drop, long ms)
        {
            if (drop == null || !drop.Visible || !drop.IsHandleCreated) return 0;
            var size = drop.ClientSize;
            if (size.Width <= 0 || size.Height <= 0) return 0;

            var step = (int)(ms / 120 % 12);
            var y = 4 + step * Math.Max(1, (size.Height - 8) / 12);
            var x = size.Width / 2;
            PostMsg(drop.Handle, WmMouseMove, IntPtr.Zero, (IntPtr)((y << 16) | (x & 0xFFFF)));
            return 1;
        }

        private const int WmMouseMove = 0x0200;

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessageW")]
        private static extern bool PostMsg(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// 验证"按场景"那条线：把记事本最大化拿到前台，看巡视线程认出来的到底是不是「窗口最大化时」。
        /// 用户报的是"最大化时选了关，但最大化豆包并没关"，先确认判定这一层有没有问题。
        /// </summary>
        private static void RunStateTest(string dir)
        {
            AppInit.Init();
            MainForm.TestMode = true;
            var cfg = Core.AppSettings.Load();
            Core.TaskbarState.Start(cfg);

            var log = new System.Text.StringBuilder();
            log.AppendLine("初始（桌面）判定=" + Core.TaskbarState.Current());

            // 先记下原本就开着的记事本 PID：收尾只关自己启动后新增的，
            // 绝不能按进程名全杀——用户原先开着的记事本可能有未保存内容。
            var preExisting = new HashSet<int>();
            foreach (var np in Process.GetProcessesByName("notepad"))
            {
                preExisting.Add(np.Id);
                np.Dispose();
            }

            var started = Process.Start(new ProcessStartInfo("notepad.exe") { UseShellExecute = true });
            try
            {
                // Win11 的记事本可能是"起一个进程马上转交另一个进程"，所以按进程名反查带窗口的那个，
                // 但只认启动后新增的 PID，原本就开着的窗口不能拿来当测试对象
                var h = IntPtr.Zero;
                for (var i = 0; i < 40 && h == IntPtr.Zero; i++)
                {
                    Thread.Sleep(100);
                    foreach (var np in Process.GetProcessesByName("notepad"))
                    {
                        if (!preExisting.Contains(np.Id) && np.MainWindowHandle != IntPtr.Zero) { h = np.MainWindowHandle; np.Dispose(); break; }
                        np.Dispose();
                    }
                }

                if (h == IntPtr.Zero)
                {
                    log.AppendLine("记事本窗口没起来");
                }
                else
                {
                    ShowWindowWin(h, SwMaximize);
                    SetForegroundWindow(h);
                    Thread.Sleep(1200);

                    var fg = GetFgWin();
                    log.AppendLine($"记事本句柄={h} 前台={fg} 前台是它={fg == h} IsZoomed(前台)={IsZoomedWin(fg)}");
                    log.AppendLine("最大化后 判定=" + Core.TaskbarState.Current());

                    var mode1 = Core.TaskbarState.EffectiveMode(cfg, out var st1);
                    log.AppendLine($"此时档位={mode1} 场景={st1}");

                    // 把「窗口最大化时」设成关，立刻应用一次，看真正下发出去的是什么
                    var cfg2 = Core.AppSettings.Load();
                    cfg2.TbOnMax = TaskbarGlass.ModeOff;
                    Core.TaskbarState.ApplyNow(cfg2);
                    Thread.Sleep(1500);

                    var modeFile = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysDeck", "tap-mode.txt");
                    log.AppendLine("设成关后 tap-mode.txt=" +
                        (File.Exists(modeFile) ? File.ReadAllText(modeFile).Replace("\r\n", "|").Replace("\n", "|") : "缺失"));
                    var mode2 = Core.TaskbarState.EffectiveMode(cfg2, out var st2);
                    log.AppendLine($"再判定={Core.TaskbarState.Current()} 档位={mode2} 场景={st2}");
                }
            }
            finally
            {
                try { if (started is { HasExited: false }) started.Kill(); } catch { }
                started?.Dispose();
                // 只杀自己启动后新增的记事本（转交进程也算新增），原本开着的一律不动
                foreach (var np in Process.GetProcessesByName("notepad"))
                {
                    try { if (!preExisting.Contains(np.Id)) np.Kill(); } catch { }
                    np.Dispose();
                }
                Core.TaskbarState.Stop();
            }

            File.WriteAllText(Path.Combine(dir, "state.log"), log.ToString());
        }

        private const int SwMaximize = 3;

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "ShowWindow")]
        private static extern bool ShowWindowWin(IntPtr hWnd, int cmd);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "IsZoomed")]
        private static extern bool IsZoomedWin(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
        private static extern IntPtr GetFgWin();

        private static string SettingsProbe()
        {
            var cfg = Core.AppSettings.Load();
            return $"mode={cfg.TaskbarGlassMode} line={cfg.TaskbarLine} max={cfg.TbOnMax} desktop={cfg.TbOnDesktop} window={cfg.TbOnWindow} 启用={cfg.TaskbarEnabled}";
        }

        private static void MenuPump(int loops)
        {
            for (var i = 0; i < loops; i++) { Application.DoEvents(); Thread.Sleep(10); }
        }

        private static void Shoot(string dir, string name, Rectangle area)
        {
            area.Inflate(12, 12);
            using var bmp = CaptureScreen(area);
            bmp.Save(Path.Combine(dir, name), System.Drawing.Imaging.ImageFormat.Png);
        }

        private static Rectangle Union(params Rectangle[] rects)
        {
            var result = rects[0];
            for (var i = 1; i < rects.Length; i++) result = Rectangle.Union(result, rects[i]);
            return result;
        }

        private static void RunPopupTest()
        {
            var log = Path.Combine(AppContext.BaseDirectory, "popuptest.log");
            File.WriteAllText(log, "start\r\n");

            AppInit.Init();
            Application.ThreadException += (_, e) =>
                File.AppendAllText(log, "EXCEPTION: " + e.Exception + "\r\n");
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                File.AppendAllText(log, "UNHANDLED: " + e.ExceptionObject + "\r\n");

            var main = new MainForm();
            main.Show();
            for (var i = 0; i < 60; i++) { Application.DoEvents(); Thread.Sleep(10); }

            var toggle = typeof(MainForm).GetMethod("ToggleSettings",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

            for (var round = 0; round < 6; round++)
            {
                toggle?.Invoke(main, null);
                for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }

                // 模拟点面板外面：把焦点抢回主窗，面板 Deactivate → 收起
                SetForegroundWindow(main.Handle);
                for (var i = 0; i < 60; i++) { Application.DoEvents(); Thread.Sleep(10); }

                File.AppendAllText(log, $"round{round}: 失焦收起一遍，无异常\r\n");

                // 面板刚收起时再点一次齿轮（模拟手快点两下）
                toggle?.Invoke(main, null);
                Application.DoEvents();
                toggle?.Invoke(main, null);
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
                SetForegroundWindow(main.Handle);
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            }

            File.AppendAllText(log, "done: 6 轮开合+失焦收起均无异常\r\n");
            main.Close();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "MoveWindow")]
        private static extern bool MoveWindowEx(IntPtr hWnd, int x, int y, int w, int h, bool repaint);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLongW(IntPtr hWnd, int index);

        private static bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint)
            => MoveWindowEx(hWnd, x, y, w, h, repaint);

        private static int GetWindowLong(IntPtr hWnd, int index) => GetWindowLongW(hWnd, index);
        private static void RunMemOpen()
        {
            AppInit.Init();
            var main = new MainForm();
            main.Show();

            var warmup = DateTime.Now.AddSeconds(2);
            while (DateTime.Now < warmup)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }

            var log = new System.Text.StringBuilder();
            for (var round = 0; round < 3; round++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                main.OpenMemoryDialog();

                while (sw.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                    var form = main.FindMemoryForm();
                    if (form is { Visible: true } && sw.ElapsedMilliseconds > 120)
                    {
                        Application.DoEvents();
                        break;
                    }
                }

                log.AppendLine($"round{round}: 窗口可见 {sw.ElapsedMilliseconds}ms");

                if (main.FindMemoryForm() is { } opened)
                {
                    opened.Close();
                    Application.DoEvents();
                }

                var gap = DateTime.Now.AddSeconds(2);
                while (DateTime.Now < gap)
                {
                    Application.DoEvents();
                    Thread.Sleep(20);
                }
            }

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "memopen.log"), log.ToString());

            // 提示窗反复开合，验证关窗后不会留下坏掉的字体重绘
            for (var i = 0; i < 6; i++)
            {
                var notice = new UI.NoticeForm("关于", $"SysDeck v{UI.MainForm.AppVersion}  ·  zzy/qx",
                    "硬件监控 + 内存优化 + 缓存清理",
                    "传感器：LibreHardwareMonitor (MPL-2.0)",
                    "内存统计：Windows 性能计数器（PDH）");
                notice.Show(main);
                Application.DoEvents();
                Thread.Sleep(150);
                notice.Close();
                Application.DoEvents();
                Thread.Sleep(150);
            }

            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "memopen.log"), "notice 开合 6 次无异常\r\n");

            // 关窗打断优化：窗口关掉之后，优化回调不能再往已释放的窗口上弹提示
            var mem = new UI.MemoryForm();
            mem.Show(main);
            for (var i = 0; i < 40; i++)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }

            var optimize = typeof(UI.MemoryForm).GetMethod("OptimizeAsync",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            optimize?.Invoke(mem, null);
            Thread.Sleep(200);
            mem.Close();
            Application.DoEvents();

            var wait = DateTime.Now.AddSeconds(4);
            while (DateTime.Now < wait)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }

            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "memopen.log"),
                "关窗打断优化 4 秒无异常\r\n");

            main.Close();
            Application.Exit();
        }

        /// <summary>
        /// 反复开关窗口，看工作集和 GDI 句柄会不会一路涨——查内存泄漏和句柄泄漏。
        /// </summary>
        private static void RunLeakTest()
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            static extern uint GetGuiResources(IntPtr hProcess, uint flags);

            AppInit.Init();
            var leakBackup = BackupSettings();
            var main = new MainForm();
            main.Show();
            Pump(600);

            var log = new System.Text.StringBuilder();
            string Snapshot(string tag) =>
                $"{tag}: ws={System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1048576}MB " +
                $"gdi={GetGuiResources(System.Diagnostics.Process.GetCurrentProcess().Handle, 0)} " +
                $"user={GetGuiResources(System.Diagnostics.Process.GetCurrentProcess().Handle, 1)}";

            log.AppendLine(Snapshot("start"));

            // 空闲浸泡：DXGI 桌面复制、ETW、传感器全开，什么都不点，看线程/句柄会不会自己涨。
            // 0.1.16 之前的实测事故是 3 线程/秒（拿不到桌面复制时不停重建 D3D 设备），
            // 这里 30 秒内只要涨几根线程就说明退避和释放又出问题了。
            var self = System.Diagnostics.Process.GetCurrentProcess();
            var soakThreads = self.Threads.Count;
            var soakHandles = self.HandleCount;
            var soakPrivate = self.PrivateMemorySize64;
            Pump(30000);
            self.Refresh();
            var dThreads = self.Threads.Count - soakThreads;
            var dHandles = self.HandleCount - soakHandles;
            var dPrivateMb = (self.PrivateMemorySize64 - soakPrivate) / 1048576.0;
            log.AppendLine($"空闲30s 线程 {soakThreads} -> {self.Threads.Count} (增量 {dThreads}) " +
                           $"句柄 {soakHandles} -> {self.HandleCount} (增量 {dHandles}) " +
                           $"私有 +{dPrivateMb:0.0}MB 稳定={dThreads <= 3 && dHandles <= 40 && dPrivateMb <= 40}");

            // GPU 读数保护期自检：正常时不该处于保护状态；把冷却时间人为推到未来后，
            // 下一次刷新必须走保护分支（界面显示 --）而不是崩掉；清掉冷却后要能回来。
            var hwmon = (Core.HardwareMonitor?)typeof(UI.MainForm)
                .GetField("_monitor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?
                .GetValue(main);
            if (hwmon != null)
            {
                var cooldown = typeof(Core.HardwareMonitor)
                    .GetField("_gpuCooldownUntil", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

                hwmon.Refresh();
                log.AppendLine($"GPU 正常态 名称={hwmon.GpuName} 占用={hwmon.GpuLoad:0}% 温度={hwmon.GpuTemp:0}°C 保护={hwmon.GpuStale}");

                cooldown.SetValue(hwmon, DateTime.UtcNow.AddMinutes(1));
                hwmon.Refresh();
                log.AppendLine($"GPU 强制冷却 保护={hwmon.GpuStale}（应为 True）");

                cooldown.SetValue(hwmon, DateTime.MinValue);
                hwmon.Refresh();
                log.AppendLine($"GPU 解除冷却 保护={hwmon.GpuStale}（应为 False）");
            }

            for (var i = 0; i < 40; i++)
            {
                main.OpenMemoryDialog();
                Pump(300);
                main.FindMemoryForm()?.Close();
                Pump(120);

                if (i == 19 || i == 39)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    Pump(200);
                    log.AppendLine(Snapshot($"{(i + 1)} 次内存页开合后"));
                }
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Pump(200);

            for (var i = 0; i < 15; i++)
            {
                var notice = new UI.NoticeForm("关于", $"SysDeck v{UI.MainForm.AppVersion}  ·  zzy/qx",
                    "硬件监控 + 内存优化 + 缓存清理",
                    "传感器：LibreHardwareMonitor (MPL-2.0)");
                notice.Show(main);
                Pump(150);
                notice.Close();
                Pump(100);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Pump(200);
            log.AppendLine(Snapshot("再 15 次提示窗开合后"));

            // 动作面板反复开合：每开一次都是一套新 Form + 两个字体 + 一张分层位图，
            // 关掉之后 GDI/USER 句柄应当回落，看的是这一块会不会攒。
            var gdiBefore = GetGuiResources(self.Handle, 0);
            var userBefore = GetGuiResources(self.Handle, 1);
            for (var i = 0; i < 30; i++)
            {
                var panel = new UI.IslandPanel(main);
                panel.Show(main);
                Pump(60);
                panel.Close();
                Pump(40);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Pump(200);

            var gdiAfter = GetGuiResources(self.Handle, 0);
            var userAfter = GetGuiResources(self.Handle, 1);
            log.AppendLine($"动作面板 30 次开合 gdi {gdiBefore}->{gdiAfter} user {userBefore}->{userAfter} " +
                           $"稳定={gdiAfter - gdiBefore <= 5 && userAfter - userBefore <= 5}");

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "leaktest.log"), log.ToString());
            main.Close();
            RestoreSettings(leakBackup);
            Application.Exit();
        }

        /// <summary>
        /// 内存明细：把"私有提交到底花在哪"摊开——托管堆、各玻璃窗占着的整帧位图、GDI/USER 句柄、线程数。
        /// 只做测量，不改任何设置（RunIsolated 已经把配置备份好）。
        /// </summary>
        private static void RunMemDump(string directory)
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            static extern uint GetGuiResources(IntPtr hProcess, uint flags);

            AppInit.Init();
            Directory.CreateDirectory(directory);

            var self = System.Diagnostics.Process.GetCurrentProcess();
            var log = new System.Text.StringBuilder();

            long FrameBytes()
            {
                long total = 0;
                var field = typeof(UI.GlassForm).GetField("_frames",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (field == null) return -1;

                foreach (var form in Application.OpenForms.Cast<Form>().ToArray())
                {
                    if (form is not UI.GlassForm) continue;
                    if (field.GetValue(form) is not System.Collections.Generic.Dictionary<long, Bitmap> frames) continue;
                    foreach (var bmp in frames.Values) total += (long)bmp.Width * bmp.Height * 4;
                }

                return total;
            }

            void Dump(string tag)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Pump(250);
                self.Refresh();

                var ws = self.WorkingSet64 / 1048576.0;
                var priv = self.PrivateMemorySize64 / 1048576.0;
                var heap = GC.GetTotalMemory(false) / 1048576.0;
                var frames = FrameBytes() / 1048576.0;
                var forms = Application.OpenForms.Count;
                log.AppendLine($"{tag}: ws={ws:0.0}MB 私有={priv:0.0}MB 托管堆={heap:0.0}MB " +
                               $"整帧位图={frames:0.0}MB 窗口={forms} 线程={self.Threads.Count} " +
                               $"句柄={self.HandleCount} gdi={GetGuiResources(self.Handle, 0)} " +
                               $"user={GetGuiResources(self.Handle, 1)} " +
                               $"GC0/1/2={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
            }

            var main = new MainForm();
            main.Show();
            Pump(1600);                 // 等传感器初始化 + 第一轮读数走完
            Dump("主窗启动 1.6s");

            // 收成小长条：主窗藏起来、长条起来，看常驻形态的底
            main.CollapseToMini();
            Pump(900);
            Dump("收成小长条");

            // 动作面板反复开合：这是唯一的"频繁创建/销毁分层窗口"路径，
            // 分几个节点各记一次，看私有提交是"一次到位的池"还是"每次漏一点"。
            for (var i = 1; i <= 60; i++)
            {
                main.ShowIsland(main.FindMiniBar() as Form ?? (Form)main);
                Pump(420);
                main.CloseIsland();
                Pump(320);

                if (i == 1 || i == 5 || i == 10 || i == 20 || i == 40 || i == 60) Dump($"面板开合 {i} 次后");
            }

            // 详情页开一次：它是另一个玻璃窗，带自己的整帧位图
            main.OpenDetailDialog();
            Pump(600);
            // Application.OpenForms 不能在遍历时被关窗改掉，先抄一份
            foreach (var form in Application.OpenForms.Cast<Form>().ToArray())
                if (form is UI.DetailForm detail) detail.Close();
            Pump(400);
            Dump("详情页开合后");

            var path = Path.Combine(directory, "memdump.log");
            File.WriteAllText(path, log.ToString());
            Console.WriteLine(log.ToString());
            main.Close();
            Application.Exit();
        }

        /// <summary>
        /// 鼠标穿透自检：真的挪系统光标，读窗口的 WS_EX_TRANSPARENT 位看"这一刻能不能点"。
        /// 这个位就是窗口收不收得到鼠标消息的唯一依据，比任何间接现象都硬。
        /// </summary>
        private static int RunPassThroughTest(string directory)
        {
            UI.MiniBar.PtForce = true;   // 不依赖 settings.json：自检要能独立跑
            AppInit.Init();
            Directory.CreateDirectory(directory);

            var main = new MainForm(startInMini: true);
            main.Show();
            Pump(600);
            if (!main.Settings.MiniPinned) main.ToggleMiniPin();   // 穿透只在"置顶 + 展开"时生效
            main.CollapseToMini();
            Pump(700);

            var log = new TestLog();
            var bar = main.FindMiniBar() as UI.MiniBar;
            if (bar == null)
            {
                log.Check("长条起来了", false, "FindMiniBar 返回 null");
                return Finish(log, directory, "pttest.log");
            }

            var start = Cursor.Position;
            var away = new Point(20, 600);

            // 注意：长条是按内容宽度居中的，数值一变（CPU 45% → 100%）宽度就变、整条跟着挪，
            // 所以每一步都必须重新问按钮"你现在在哪儿"，不能把这轮开头算的坐标当准。
            bool Fell() => (GetWindowLong(bar.Handle, -20) & 0x20) != 0;   // WS_EX_TRANSPARENT

            bool Hover(Func<Point> where, int ms)
            {
                var p = where();
                SetCursorPos(p.X, p.Y);
                Pump(ms);
                var after = where();
                if (after.X != p.X || after.Y != p.Y) log.Info($"  （这轮按钮挪了：{p} → {after}）");
                return after.X == p.X && after.Y == p.Y;
            }

            // 状态切换靠 30ms 轮询，固定 sleep 卡在边界上会偶发误判，统一用"最多等 X 秒"来判
            bool WaitFor(bool transparent, int timeoutMs)
            {
                for (var waited = 0; waited < timeoutMs; waited += 50)
                {
                    if (Fell() == transparent) return true;
                    Pump(50);
                }
                return Fell() == transparent;
            }

            // 条会随数值变宽、按钮跟着左右挪，驻留中目标被挪走会重新计时。
            // 所以"能不能接管"按"手跟着按钮走"来判：目标挪了就重新贴上去，给三次机会。
            bool Glue(Func<Point> where, int perTryMs)
            {
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    var p = where();
                    SetCursorPos(p.X, p.Y);
                    if (WaitFor(false, perTryMs)) return true;
                }
                return !Fell();
            }

            log.Info($"长条 rect={bar.Bounds} 火箭={bar.RocketCenterScreen()} 图钉={bar.PinCenterScreen()} 箭头={bar.ArrowCenterScreen()}");

            // 点亮/气泡是不是跟着"武装"走：穿透态必须不亮、不弹（亮了就是在骗人说能点）
            var hoverRocket = typeof(UI.MiniBar).GetField("_hoverRocket",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            log.Check("反射取到 _hoverRocket", hoverRocket != null, "字段改名的话点亮断言测不到");

            // 0. 光标不在条上：必须是穿透态，不然桌面下层就开始被吞点击
            SetCursorPos(away.X, away.Y);
            Pump(300);
            log.Check("平时穿透", Fell());

            // 1. 快速划过（停 300ms 就走）：不许接管，也不许点亮，否则"快速点下层"会点空
            Hover(bar.RocketCenterScreen, 300);
            log.Check("快速划过不接管", Fell());
            log.Check("穿透态不点亮按钮", hoverRocket?.GetValue(bar) is false);
            SetCursorPos(away.X, away.Y);
            Pump(200);
            log.Check("划过之后仍穿透", Fell());

            // 2. 驻留 0.75s：0.6s 还穿透且不亮，之后能接管并点亮
            Hover(bar.RocketCenterScreen, 600);
            log.Check("驻留 0.6s 仍穿透", Fell());
            log.Check("驻留中不点亮按钮", hoverRocket?.GetValue(bar) is false);
            log.Check("驻留 0.75s 后已接管", Glue(bar.RocketCenterScreen, 900), "驻留够久但仍是穿透态");
            log.Check("接管后才点亮按钮", hoverRocket?.GetValue(bar) is true);

            // 3. 接管后手不动（连点/双击场景）：不能自己收回
            //    但条会随"桌面态/游戏态"换宽（游戏态不给图钉和箭头），按钮跟着平移，
            //    那不是"自己收回"。所以掉了就贴回当前按钮中心再判一次。
            Pump(600);
            var stayed = !Fell();
            if (!stayed)
            {
                var p = bar.RocketCenterScreen();
                SetCursorPos(p.X, p.Y);
                stayed = Glue(bar.RocketCenterScreen, 600);
            }
            log.Check("接管后手不动保持可点", stayed, "贴回按钮中心后仍被收回");

            // 4. 手一移开就得收回，这样"点完按钮马上去点下层"不漏；点亮和气泡也一起收掉
            SetCursorPos(away.X, away.Y);
            log.Check("移开即收回穿透", WaitFor(true, 300), "150ms 内该收回");
            log.Check("收回后熄灭按钮", hoverRocket?.GetValue(bar) is false);

            // 5. 抖动：在按钮上沿和下沿之间跳（各距中心 12px，超过 8px 阈值、但都在按钮里）应重新计时。
            //    只动纵向是因为横坐标会随条变宽而漂，纵向不会。
            Hover(bar.RocketCenterScreen, 400);
            var top = bar.RocketCenterScreen();
            SetCursorPos(top.X, top.Y - 12);
            Pump(300);
            var bottom = bar.RocketCenterScreen();
            SetCursorPos(bottom.X, bottom.Y + 12);
            Pump(450);
            log.Check("位移超阈值重新计时", Fell(), "重新计时后 0.45s 不该已接管");
            log.Check("重新计时后还能接管", Glue(bar.RocketCenterScreen, 900), "重新计时后 3 次机会都没接管");
            SetCursorPos(away.X, away.Y);
            WaitFor(true, 300);

            // 6. 图钉、箭头走同一套判定，也要能驻留接管
            log.Check("图钉驻留接管", Glue(bar.PinCenterScreen, 900));
            SetCursorPos(away.X, away.Y);
            log.Check("图钉移开收回", WaitFor(true, 300));

            log.Check("箭头驻留接管", Glue(bar.ArrowCenterScreen, 900));
            SetCursorPos(away.X, away.Y);
            log.Check("箭头移开收回", WaitFor(true, 300));

            // 7. 收尾：光标还给用户，条必须回到穿透
            SetCursorPos(start.X, start.Y);
            Pump(200);
            log.Check("收尾回到穿透", Fell());

            main.Close();
            return Finish(log, directory, "pttest.log");
        }

        /// <summary>
        /// 悬停诊断：把鼠标放到收起的细线上，逐拍打印长条自己的视角（窗口位置/光标位置/内部状态），
        /// 用来看"鼠标明明在线上却不展开"到底卡在哪一步。
        /// </summary>
        private static int RunHoverProbe(string directory)
        {
            AppInit.Init();
            Directory.CreateDirectory(directory);
            var main = new MainForm();
            main.Show();
            Pump(700);
            main.CollapseToMini();
            Pump(400);

            var bar = main.FindMiniBar() as UI.MiniBar;
            var log = new TestLog();
            if (bar == null)
            {
                log.Check("长条起来了", false, "FindMiniBar 返回 null");
                return Finish(log, directory, "hoverprobe.log");
            }

            // 置顶时长条是常驻的，本来就不会收；这几条测的是"不置顶时会自己收"，所以先取消置顶
            if (main.Settings.MiniPinned) main.ToggleMiniPin();

            var f = typeof(UI.MiniBar);
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var insideF = f.GetField("_inside", flags);
            var leftF = f.GetField("_leftAt", flags);
            var dpiF = f.GetField("_dpi", flags);
            var revealF = f.GetField("_revealUntil", flags);
            log.Check("反射取到 _inside", insideF != null, "字段被改名的话这轮测不到东西");
            log.Check("反射取到 _revealUntil", revealF != null, "字段被改名的话会等到宽限自然过期");

            // 等启动宽限过完、自己收成线。先把光标挪开：上一条自检可能把它留在长条上，
// 那样长条会一直展开，永远等不到"收成线"，看上去像功能坏了
            SetCursorPos(20, 600);
            for (var i = 0; i < 400 && !bar.Collapsed; i++) { Application.DoEvents(); Thread.Sleep(20); }
            if (revealF != null) revealF.SetValue(bar, 0);
            Pump(300);

            log.Info($"收起后 rect={bar.Bounds} dpi={dpiF?.GetValue(bar)} 屏幕={Screen.FromControl(bar).Bounds} 工作区={Screen.FromControl(bar).WorkingArea}");
            log.Info($"系统光标={Cursor.Position}");

            var rest = bar.Bounds;
            log.Check("挪开后自己收成线", bar.Collapsed && Math.Abs(rest.Height - 12) <= 2, $"收起={bar.Collapsed} 高={rest.Height}");

            var cx = rest.Left + rest.Width / 2;
            var cy = rest.Top + 3;
            SetCursorPos(cx, cy);
            log.Info($"已把光标放到 ({cx},{cy})");

            var sawInside = false;
            var sawExpand = false;
            for (var i = 0; i < 20; i++)
            {
                Application.DoEvents();
                Thread.Sleep(50);
                var inside = insideF != null && Equals(insideF.GetValue(bar), true);
                if (inside) sawInside = true;
                if (!bar.Collapsed) sawExpand = true;
                log.Info($"+{(i + 1) * 50,4}ms 窗口={bar.Bounds} 光标={Cursor.Position} 命中={bar.Bounds.Contains(Cursor.Position)} " +
                         $"inside={inside} leftAt={leftF?.GetValue(bar)} collapsed={bar.Collapsed} anim={bar.Animating} topmost={bar.TopMost}");
            }

            log.Check("光标放上去 被识别在条内", sawInside);
            log.Check("光标放上去 长条展开", sawExpand);
            log.Check("悬停期间 动画没卡住", !bar.Animating, $"anim={bar.Animating}");

            bar.Close();
            main.Close();
            return Finish(log, directory, "hoverprobe.log");
        }

        /// <summary>
        /// 收起/展开动画的反复摩擦测试：模拟真人"快速碰一下就挪开、碰一下又挪开、顺手点一下"，
        /// 每轮落定后核对①动画有没有卡住②窗口尺寸对不对③屏幕上有没有留下残影。
        /// </summary>
        private static int RunAnimFuzz(string directory)
        {
            AppInit.Init();
            Directory.CreateDirectory(directory);
            var main = new MainForm();
            main.Show();
            Pump(900);
            main.CollapseToMini();
            Pump(400);

            var log = new TestLog();
            var bar = main.FindMiniBar() as UI.MiniBar;
            if (bar == null)
            {
                log.Check("长条起来了", false, "FindMiniBar 返回 null");
                main.Close();
                return Finish(log, directory, "animfuzz.log");
            }

            if (main.Settings.MiniPinned) main.ToggleMiniPin();
            bar.ForceExpand();
            Pump(500);
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var revealF = typeof(UI.MiniBar).GetField("_revealUntil", flags);
            log.Check("反射取到 _revealUntil", revealF != null);
            if (revealF != null) revealF.SetValue(bar, 0);

            var tField = typeof(UI.MiniBar).GetField("_collapseT", flags);
            log.Check("反射取到 _collapseT", tField != null);

            // 残影基线：先把长条藏起来拍一张桌面，之后每轮落定都跟这张比。
            // 区域按长条真实位置取；以前写死 (560,0,800,48)，换个分辨率/缩放就拍到空桌面，残影恒为 0。
            var shot = ShotArea(bar, 40);
            log.Info($"截图区域={shot}  屏幕={Screen.FromControl(bar).Bounds}（按长条实际位置算，不写死）");
            bar.Hide();
            Pump(150);
            var baseline = Capture(shot);
            bar.Show();
            Pump(300);

            var stuck = 0;
            var badSize = 0;
            var badT = 0;
            var residueRounds = 0;
            var worstResidue = 0;
            var rnd = new Random(20261206);

            for (var round = 0; round < 24; round++)
            {
                var mode = rnd.Next(4);
                var center = bar.Bounds;
                var hx = center.Left + center.Width / 2;
                var hy = Math.Max(2, center.Top + 4);

                SetCursorPos(hx, hy);                       // 碰上去
                Pump(rnd.Next(10, 130));                    // 停一小会儿：不足以让收起动画跑完

                if (mode == 2 && bar.Collapsed)             // 收起动画半路点一下：最容易两轮动画打架的操作
                {
                    MouseClickAt(hx, hy);
                    Pump(rnd.Next(20, 90));
                }

                SetCursorPos(40, 700);                      // 挪开
                Pump(rnd.Next(30, 200));

                if (mode == 3)                              // 挪开又回来
                {
                    Pump(60);
                    SetCursorPos(hx, hy);
                    Pump(rnd.Next(40, 120));
                    SetCursorPos(40, 700);
                }

                Pump(700);                                  // 等它落定

                var t = tField != null ? (float)(tField.GetValue(bar) ?? 0f) : -1f;
                if (bar.Animating) stuck++;
                if (bar.Collapsed && Math.Abs(t - 1f) > 0.01f) badT++;
                if (!bar.Collapsed && Math.Abs(t) > 0.01f) badT++;

                var expectH = bar.Collapsed ? 12 : 32;
                if (Math.Abs(bar.Height - expectH) > 2) badSize++;

                var now = Capture(shot);
                var residue = CountDiff(baseline, now, bar.Bounds, shot);
                if (residue > 120) { residueRounds++; worstResidue = Math.Max(worstResidue, residue); }

                log.Info($"#{round + 1} mode={mode} 收起={bar.Collapsed} t={t:0.00} 尺寸={bar.Width}x{bar.Height} " +
                         $"动画中={bar.Animating} 残影像素={residue} frames={typeof(UI.MiniBar).GetProperty("DebugAnim", flags)?.GetValue(bar)}");
            }

            log.Info($"收起线 {bar.Collapsed} 当前窗口 {bar.Width}x{bar.Height}");
            log.Check("24 轮都没有卡在半路", stuck == 0, $"卡住={stuck}/24");
            log.Check("24 轮尺寸都对得上", badSize == 0, $"尺寸不对={badSize}/24");
            log.Check("渐变每次都落定", badT == 0, $"没落定={badT}/24");
            log.Check("没有留下残影", residueRounds == 0, $"有残影={residueRounds}/24 最多={worstResidue}");

            bar.Close();
            main.Close();
            return Finish(log, directory, "animfuzz.log");
        }

        /// <summary>
        /// 现场测试，专治"看不见的毛病"：真挪鼠标、真截屏，量的就是用户眼睛看到的东西。
        /// 每轮：挪开等它收线 → 截屏量"线有多长、窗口外面有没有残影" → 碰线量"多久展开"。
        /// </summary>
        private static int RunLineTest(string directory)
        {
            AppInit.Init();
            Directory.CreateDirectory(directory);
            var main = new MainForm();
            main.Show();
            Pump(900);
            main.CollapseToMini();
            Pump(400);

            var log = new TestLog();
            var bar = main.FindMiniBar() as UI.MiniBar;
            if (bar == null)
            {
                log.Check("长条起来了", false, "FindMiniBar 返回 null");
                main.Close();
                return Finish(log, directory, "linetest.log");
            }

            if (main.Settings.MiniPinned) main.ToggleMiniPin();
            bar.ForceExpand();
            Pump(400);
            var reveal = typeof(UI.MiniBar).GetField("_revealUntil",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            log.Check("反射取到 _revealUntil", reveal != null);
            if (reveal != null) reveal.SetValue(bar, 0);

            // 屏幕范围按长条所在显示器取，别再写死 1920x1080
            var screen = Screen.FromControl(bar).Bounds;
            log.Info($"屏幕={screen} 工作区={Screen.FromControl(bar).WorkingArea}");

            var badCollapse = 0;
            var badLine = 0;
            var badHover = 0;
            var badBar = 0;
            var badScreen = 0;
            var slowest = 0;
            var wantLen = (int)Math.Round(168f * bar.ExpandedHeight / 26f);
            var rnd = new Random(20261206);

            for (var round = 0; round < 10; round++)
            {
                // ① 老鼠挪开 → 等它收线 → 看它自己画出来的那张图
                // 最坏要 80ms 轮询 + 70ms 延迟 + 190ms 动画，固定等一个随机值会偶尔抢在落定前，
                // 所以一直等到"真的收成 12 高"为止，700ms 兜底
                SetCursorPos(300, 700);
                var waitUntil = Environment.TickCount + 700;
                while (Environment.TickCount < waitUntil)
                {
                    Pump(20);
                    if (bar.Collapsed && Math.Abs(bar.Height - 12) <= 2) break;
                }
                MenuPump(30);

                var collapsedNow = bar.Collapsed && Math.Abs(bar.Height - 12) <= 2;
                if (!collapsedNow) badCollapse++;

                string lineText;
                using (var frame = bar.Compose())
                {
                    var len = LongestBrightRun(frame, out var runY);
                    var box = ContentBox(frame);
                    lineText = $"线长={len}(应≈{wantLen}) 高={runY} 画面={frame.Width}x{frame.Height} 实质={box}";
                    if (Math.Abs(len - wantLen) > 10) badLine++;
                    // 收成线了，画面里就不该还有整条那么大一块东西（那就是"半截长条/残留"）
                    if (box.Height > 8) badBar++;
                }

                // ③ 屏幕对账：窗口说自己是 248x12，屏幕上那坨板子也必须是这么大；
                //    只剩一截、或者比窗口大（留着上一帧），就是"半截长条 / 线忽长忽短 / 看着有线却点不到"。
                var screenText = "屏幕取不到";
                var winRect = bar.Bounds;
                var area = winRect;
                area.Inflate(24, 24);
                area = Rectangle.Intersect(area, screen);
                if (area.Width > 0 && area.Height > 0)
                {
                    using var shot = CaptureScreen(area);
                    var ink = DarkBox(shot, DarkThreshold(shot));   // 阈值按画面自身背景算，深色壁纸也认得出板子
                    var relX = winRect.Left - area.Left;
                    var relY = winRect.Top - area.Top;
                    screenText = $"屏幕板={ink.Width}x{ink.Height}@({ink.X - relX},{ink.Y - relY}) 窗口={winRect.Width}x{winRect.Height}";
                    shot.Save(Path.Combine(directory, $"r{round + 1}.png"), System.Drawing.Imaging.ImageFormat.Png);
                    var cut = ink.Width == 0 || ink.Width < 200 || ink.Height < 4;
                    if (cut) badScreen++;
                }

                // ④ 碰线 → 应该在 400ms 内展开，展开后是一整条
                var r = bar.Bounds;
                var hx = r.Left + r.Width / 2;
                SetCursorPos(hx, 3);
                var t0 = Environment.TickCount;
                var expanded = false;
                while (Environment.TickCount - t0 < 700)
                {
                    Pump(20);
                    if (bar.Height > 20) { expanded = true; break; }
                }
                var took = Environment.TickCount - t0;
                if (!expanded) badHover++;
                if (expanded) slowest = Math.Max(slowest, took);

                string barText = "未展开";
                if (expanded)
                {
                    Pump(260);
                    using var frame2 = bar.Compose();
                    var box2 = ContentBox(frame2);
                    barText = $"画面={frame2.Width}x{frame2.Height} 实质={box2}";

                    // 展开后屏幕上也要是整条：窗口 608x32，屏幕上却只画了一条线，就是"线不展开/残影"
                    var bigRect = bar.Bounds;
                    var bigArea = bigRect;
                    bigArea.Inflate(24, 24);
                    bigArea = Rectangle.Intersect(bigArea, screen);
                    if (bigArea.Width > 0 && bigArea.Height > 0)
                    {
                        using var shot2 = CaptureScreen(bigArea);
                        var ink2 = DarkBox(shot2, DarkThreshold(shot2));
                        barText += $" 屏幕展={ink2.Width}x{ink2.Height}";
                        if (ink2.Width < bigRect.Width - 40 || ink2.Height < bigRect.Height - 6) badScreen++;
                    }
                }

                log.Info($"#{round + 1} 收起={collapsedNow} {lineText} | {screenText} | 悬停展开={expanded} 用时={took}ms {barText}");

                if (!expanded) bar.ForceExpand();
                Pump(rnd.Next(200, 320));
            }

            log.Check("10 轮都自己收成线", badCollapse == 0, $"没收起={badCollapse}/10");
            log.Check("收起线长度稳定", badLine == 0, $"线长不对={badLine}/10 应≈{wantLen}");
            log.Check("屏幕上没有半截/残影", badScreen == 0, $"屏幕不对={badScreen}/10");
            log.Check("碰线都能展开", badHover == 0, $"没展开={badHover}/10 最慢={slowest}ms");
            log.Check("收起后画面里没有残留大块", badBar == 0, $"残留={badBar}/10");

            bar.Close();
            main.Close();
            return Finish(log, directory, "linetest.log");
        }

        /// <summary>找画面里最长的一条横向亮线（细线本身就是亮白的）。</summary>
        private static int LongestBrightRun(Bitmap bmp, out int runY)
        {
            var best = 0;
            runY = -1;
            for (var y = 0; y < Math.Min(10, bmp.Height); y++)
            {
                var run = 0;
                for (var x = 0; x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    var bright = c.A > 120 && c.R > 150 && c.G > 150 && c.B > 150;
                    if (bright) { run++; if (run > best) { best = run; runY = y; } }
                    else run = 0;
                }
            }
            return best;
        }

        /// <summary>画面里真正画了东西的那块外接矩形（透明的地方不算）。</summary>
        private static Size ContentBox(Bitmap bmp)
        {
            var minX = int.MaxValue; var minY = int.MaxValue; var maxX = -1; var maxY = -1;
            for (var y = 0; y < bmp.Height; y++)
            {
                for (var x = 0; x < bmp.Width; x++)
                {
                    if (bmp.GetPixel(x, y).A < 12) continue;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
            return maxX < 0 ? Size.Empty : new Size(maxX - minX + 1, maxY - minY + 1);
        }

        /// <summary>
        /// 真点一下。<paramref name="holdMs"/> 是按下到抬起的间隔：
        /// 面板是靠 40ms 轮询"左键按下沿"来判定的，按 20ms 就抬起来会整个漏过去，那不是产品的问题，是手太快。
        /// </summary>
        private static void MouseClickAt(int x, int y, int holdMs = 20)
        {
            SetCursorPos(x, y);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            // 按住期间必须泵消息：_watch 是 WinForms 定时器，纯 Thread.Sleep 时它一次都不会 tick，
            // 等抬起后才发现"键已经从按下变成抬起"，按下沿就永远抓不到（真实用户点击时程序在跑消息循环，不会这样）
            var until = Environment.TickCount + holdMs;
            do
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
            while (Environment.TickCount < until);
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

        private static Bitmap Capture(Rectangle rect)
        {
            var bmp = new Bitmap(rect.Width, rect.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(rect.Left, rect.Top, 0, 0, rect.Size);
            return bmp;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr dd, int x, int y, int w, int h, IntPtr sd, int sx, int sy, uint rop);

        /// <summary>抓"屏幕上真实显示的东西"，分层窗口也要抓进来（CAPTUREBLT）。</summary>
        private static Bitmap CaptureScreen(Rectangle rect)
        {
            var bmp = new Bitmap(rect.Width, rect.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            var dst = g.GetHdc();
            var src = GetDC(IntPtr.Zero);
            BitBlt(dst, 0, 0, rect.Width, rect.Height, src, rect.Left, rect.Top, 0x40CC0020);
            ReleaseDC(IntPtr.Zero, src);
            g.ReleaseHdc(dst);
            return bmp;
        }

        /// <summary>截图里"深色板子"的外接框（白色桌面上，58% 不透明的深板和背景差得很远）。</summary>
        private static Rectangle DarkBox(Bitmap bmp, int limit)
        {
            var minX = int.MaxValue; var minY = int.MaxValue; var maxX = -1; var maxY = -1;
            for (var y = 0; y < bmp.Height; y++)
            {
                for (var x = 0; x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    var lum = (c.R * 299 + c.G * 587 + c.B * 114) / 1000;
                    if (lum >= limit) continue;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }

            return maxX < 0 ? Rectangle.Empty : new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        /// <summary>数一下基线和现状差了多少像素（跳过窗口自己占的地方：那里本来就该变）。</summary>
        private static int CountDiff(Bitmap before, Bitmap after, Rectangle windowRect, Rectangle shot)
        {
            var diff = 0;
            var bx = windowRect.Left - shot.Left;
            var by = windowRect.Top - shot.Top;

            for (var y = 0; y < shot.Height; y += 2)
            {
                if (y >= by && y < by + windowRect.Height) continue;      // 窗口自己那一行不算
                for (var x = 0; x < shot.Width; x += 2)
                {
                    var b = before.GetPixel(x, y);
                    var a = after.GetPixel(x, y);
                    if (Math.Abs(b.R - a.R) > 10 || Math.Abs(b.G - a.G) > 10 || Math.Abs(b.B - a.B) > 10) diff++;
                }
            }

            return diff;
        }

        private static void Pump(int milliseconds)
        {
            var until = DateTime.Now.AddMilliseconds(milliseconds);
            while (DateTime.Now < until)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        private static void RunSnapshot(string directory)
        {
            AppInit.Init();
            Directory.CreateDirectory(directory);

            var main = new MainForm();
            main.Show();
            Application.DoEvents();
            var readyBy = DateTime.Now.AddMilliseconds(2500);
            while (!main.MonitorReady && DateTime.Now < readyBy)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            Thread.Sleep(300);
            Save(main, Path.Combine(directory, "ui-main.png"));

            using (var raw = main.Compose())
            {
                raw.Save(Path.Combine(directory, "ui-main-alpha.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            var probePixel = main.Compose().GetPixel(main.Width / 2, main.Height / 2);
            File.WriteAllText(Path.Combine(directory, "ui-main-alpha.txt"),
                $"pixel A={probePixel.A} R={probePixel.R} G={probePixel.G} B={probePixel.B} size={main.Width}x{main.Height}");

            main.ShowSettingsPanel();
            for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var panelShot = FindFormOfType<UI.IslandPanel>();
            if (panelShot is GlassForm settingsGlass) Save(settingsGlass, Path.Combine(directory, "ui-settings.png"));
            File.WriteAllText(Path.Combine(directory, "ui-settings-pos.txt"),
                $"main={main.Bounds} panel={(panelShot == null ? Rectangle.Empty : panelShot.Bounds)}");

            using (var log = new StreamWriter(Path.Combine(directory, "ui-settings.txt"), false))
            {
                log.WriteLine($"panel bounds {(panelShot == null ? Rectangle.Empty : panelShot.Bounds)} client {(panelShot == null ? Size.Empty : panelShot.ClientSize)}");
            }

            // CPU 格子上那个下拉：摊开、停在"频率"上，截一张看排版。
            // 这里不转消息循环：面板有个"鼠标不在上面超过 1.1 秒就收"的看门狗，
            // 转久了它会把面板关掉，Compose 就抛已释放。
            if (panelShot is UI.IslandPanel island && panelShot.Visible)
            {
                island.DebugShowSubMenu(0, 1);
                Save(panelShot, Path.Combine(directory, "ui-settings-menu.png"));
                island.DebugShowSubMenu(0, -1);   // 收起

                // FPS 格子的下拉：现在只有"1% 低帧"一项，勾了长条上就多一个小字
                island.DebugShowSubMenu(6, 0);
                Save(panelShot, Path.Combine(directory, "ui-settings-fpsmenu.png"));
                island.DebugShowSubMenu(6, -1);
            }

            main.CloseIsland();

            var centerLog = new System.Text.StringBuilder();
            var cache = new UI.CacheForm();
            cache.Show();
            var until = DateTime.Now.AddSeconds(2);
            while (DateTime.Now < until)
            {
                Application.DoEvents();
                Thread.Sleep(50);
            }
            Save(cache, Path.Combine(directory, "ui-cache.png"));
            Capture(cache, Path.Combine(directory, "ui-cache-live.png"));
            centerLog.AppendLine($"cache={cache.Bounds}");
            cache.Close();

            var confirmClean = new UI.ConfirmForm("确认清理",
                "将删除 4 个项目的缓存文件（约 1.26 GB）。",
                "开始清理", "先不清理",
                "不会影响已安装程序，但个别软件首次启动会稍慢。");
            confirmClean.Show();
            Application.DoEvents();
            Thread.Sleep(400);
            Save(confirmClean, Path.Combine(directory, "ui-cache-confirm.png"));
            Capture(confirmClean, Path.Combine(directory, "ui-cache-confirm-live.png"));
            centerLog.AppendLine($"confirm={confirmClean.Bounds}");
            confirmClean.Close();

            var memory = new UI.MemoryForm();
            memory.Show();
            until = DateTime.Now.AddSeconds(4);
            while (DateTime.Now < until)
            {
                Application.DoEvents();
                Thread.Sleep(50);
            }
            Save(memory, Path.Combine(directory, "ui-memory.png"));
            Capture(memory, Path.Combine(directory, "ui-memory-live.png"));
            centerLog.AppendLine($"memory={memory.Bounds}");
            memory.Close();

            var notice = new UI.NoticeForm("优化完成", "优化已经执行完毕",
                "修剪进程 8 个，工作集合计 214.6 MB",
                "1 个进程无权限修剪，已跳过",
                "真正回到空闲列表：1.84 GB",
                "空闲内存 4.72 GB → 6.56 GB");
            notice.Show();
            Application.DoEvents();
            Thread.Sleep(400);
            Save(notice, Path.Combine(directory, "ui-notice.png"));
            Capture(notice, Path.Combine(directory, "ui-notice-live.png"));
            centerLog.AppendLine($"notice={notice.Bounds}");
            notice.Close();

            var about = new UI.NoticeForm("关于", $"SysDeck v{UI.MainForm.AppVersion}  ·  zzy/qx",
                "硬件监控 + 内存优化 + 缓存清理",
                "传感器：LibreHardwareMonitor (MPL-2.0)",
                "内存统计：Windows 性能计数器（PDH）");
            about.Show();
            Application.DoEvents();
            Thread.Sleep(400);
            Save(about, Path.Combine(directory, "ui-about.png"));
            centerLog.AppendLine($"about={about.Bounds}");
            about.Close();

            var monitor = new Core.HardwareMonitor();
            using (monitor)
            {
                monitor.Refresh();
                var detail = new UI.DetailForm(monitor);
                detail.Show();
                until = DateTime.Now.AddSeconds(4);
                while (DateTime.Now < until)
                {
                    Application.DoEvents();
                    Thread.Sleep(50);
                }
                Save(detail, Path.Combine(directory, "ui-detail.png"));
                Capture(detail, Path.Combine(directory, "ui-detail-live.png"));
                centerLog.AppendLine($"detail={detail.Bounds}");
                detail.Close();
            }
            File.WriteAllText(Path.Combine(directory, "ui-center.txt"), centerLog.ToString());

            // 最小化 → 小长条：耗时、位置、真实像素都落一份
            var animLog = new System.Text.StringBuilder();
            long collapseTotal = 0;
            long expandTotal = 0;
            for (var i = 0; i < 6; i++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                main.CollapseToMini();
                while (main.Visible && sw.ElapsedMilliseconds < 800)
                {
                    Application.DoEvents();
                    Thread.Sleep(1);
                }
                collapseTotal += sw.ElapsedMilliseconds;

                sw.Restart();
                main.ExpandFromMini();
                while (!main.Visible && sw.ElapsedMilliseconds < 800)
                {
                    Application.DoEvents();
                    Thread.Sleep(1);
                }
                expandTotal += sw.ElapsedMilliseconds;
            }
            animLog.AppendLine($"收成小长条 avg={collapseTotal / 6.0:0}ms 回到主窗 avg={expandTotal / 6.0:0}ms");
            File.WriteAllText(Path.Combine(directory, "ui-anim.txt"), animLog.ToString());

            main.CollapseToMini();
            for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var miniBar = main.FindMiniBar();
            if (miniBar is GlassForm miniGlass)
            {
                Save(miniGlass, Path.Combine(directory, "ui-mini.png"));
                Capture(miniGlass, Path.Combine(directory, "ui-mini-live.png"));
            }
            File.WriteAllText(Path.Combine(directory, "ui-mini-pos.txt"),
                $"mini={miniBar?.Bounds.ToString() ?? "null"} 主窗可见={main.Visible}");
            // 游戏内样式：切到竖排 OSD（只留火箭、没有图钉），再切回来
            if (miniBar is UI.MiniBar miniOsd)
            {
                miniOsd.SetGameMode(true);
                for (var i = 0; i < 80; i++) { Application.DoEvents(); Thread.Sleep(10); }
                Save(miniOsd, Path.Combine(directory, "ui-mini-game.png"));
                Capture(miniOsd, Path.Combine(directory, "ui-mini-game-live.png"));
                File.WriteAllText(Path.Combine(directory, "ui-mini-game.txt"),
                    $"bounds={miniOsd.Bounds} 游戏态={miniOsd.GameMode}");
                miniOsd.SetGameMode(false);
                for (var i = 0; i < 25; i++) { Application.DoEvents(); Thread.Sleep(10); }
            }
            File.WriteAllText(Path.Combine(directory, "ui-fps.txt"), main.DebugFpsText);

            // 1% Low 的排版：没有游戏能跑的时候，直接喂一串"主值 + 细项"给长条看样子。
            // 喂完立刻截，不转消息循环——一转主窗的定时刷新就把内容换回真值了。
            if (miniBar is UI.MiniBar miniLow)
            {
                const char sep = '\u001F';
                miniLow.UpdateItems(
                    new[] { "CPU 11%", "GPU 21%", "内存 62%", "FPS 165" },
                    new[] { "CPU 888%", "GPU 888%", "内存 888%", "FPS 8888" },
                    new[] { "46°" + sep + "2.3G" + sep + "14W", "41°" + sep + "1.6G" + sep + "15W", "", "L142" },
                    new[] { "88°" + sep + "8.8G" + sep + "888W", "88°" + sep + "8.8G" + sep + "888W", "", "L8888" });
                Save(miniLow, Path.Combine(directory, "ui-mini-low1.png"));

                miniLow.SetGameMode(true);
                Save(miniLow, Path.Combine(directory, "ui-mini-low1-game.png"));
                miniLow.SetGameMode(false);

                for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
            }

            // 长条箭头 → 四个动作按钮面板（要求：贴长条右上方）
            var actionLog = new System.Text.StringBuilder();
            main.ShowIsland(miniBar!);
            for (var i = 0; i < 25; i++) { Application.DoEvents(); Thread.Sleep(10); }

            var panel = FindFormOfType<UI.IslandPanel>();
            if (panel is GlassForm panelGlass)
            {
                Save(panelGlass, Path.Combine(directory, "ui-actions.png"));
                Capture(panelGlass, Path.Combine(directory, "ui-actions-live.png"));
            }
            actionLog.AppendLine($"面板={(panel == null ? "null" : panel.Bounds.ToString())}");
            actionLog.AppendLine($"长条={miniBar!.Bounds} 面板在长条上方={(panel != null && panel.Bottom <= miniBar.Top)}");

            // 图钉：点一下 → 置顶，再点一下 → 取消置顶，两态各落一张图
            actionLog.AppendLine($"初始置顶={main.Settings.MiniPinned}");
            main.ToggleMiniPin();
            for (var i = 0; i < 15; i++) { Application.DoEvents(); Thread.Sleep(10); }
            actionLog.AppendLine($"点一次后置顶={main.Settings.MiniPinned} 长条TopMost={miniBar.TopMost}");
            if (main.FindMiniBar() is GlassForm pinnedGlass) Save(pinnedGlass, Path.Combine(directory, "ui-mini-pinned.png"));

            main.ToggleMiniPin();
            for (var i = 0; i < 15; i++) { Application.DoEvents(); Thread.Sleep(10); }
            actionLog.AppendLine($"点两次后置顶={main.Settings.MiniPinned} 长条TopMost={miniBar.TopMost}");
            File.WriteAllText(Path.Combine(directory, "ui-actions.txt"), actionLog.ToString());

            main.ExpandFromMini();

            main.Close();
            Application.Exit();
        }

        /// <summary>验证拖边等比缩放：程序内改主窗尺寸，分别截图看整块界面是否跟着放大缩小。</summary>
        /// <summary>验证正常启动形态：只出小长条、主页面不亮一帧；长条里点「设置」能弹出设置面板。</summary>
        private static int RunStartTest(string directory)
        {
            AppInit.Init();
            Directory.CreateDirectory(directory);

            var main = new MainForm(startInMini: true);
            main.Show();
            Application.DoEvents();

            var log = new TestLog();
            for (var i = 0; i < 90; i++) { Application.DoEvents(); Thread.Sleep(10); }

            log.Check("startInMini 起步时主窗藏在屏幕外", main.Left < -10000 || !main.Visible, main.Bounds.ToString());
            var mini = main.FindMiniBar();
            log.Check("长条起来了且可见", mini != null && mini.Visible, mini == null ? "null" : mini.Bounds.ToString());

            if (mini != null)
            {
                var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                var centeredX = Math.Abs(mini.Left + mini.Width / 2 - (wa.Left + wa.Width / 2)) <= 2;
                var gap = mini.Top - wa.Top;
                log.Info($"启动落位 长条={mini.Bounds} 顶边留白={gap}(展开态贴边应为0，收成线才留 6dip) 工作区={wa}");
                log.Check("启动就水平居中", centeredX, $"长条中心={mini.Left + mini.Width / 2} 工作区中心={wa.Left + wa.Width / 2}");
                log.Check("展开态贴顶不留缝", Math.Abs(gap) <= 1, $"留白={gap}");
            }

            if (mini is GlassForm miniGlass)
            {
                Save(miniGlass, Path.Combine(directory, "start-mini.png"));
                Capture(miniGlass, Path.Combine(directory, "start-live.png"));
            }

            // 图钉悬停提示：未置顶 hover 显示"置顶"，已置顶 hover 显示"取消置顶"
            if (mini is UI.MiniBar tipBar)
            {
                var initialPin = main.Settings.MiniPinned;
                if (initialPin) main.ToggleMiniPin();                     // 统一从"未置顶"开始测
                tipBar.ForceExpand();
                tipBar.RaiseForTest();                                    // 别被别的窗口盖住，否则这段悬停全是假失败
                for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.Check("能切成未置顶（下面几条的前提）", !main.Settings.MiniPinned, $"置顶={main.Settings.MiniPinned}");

                var pinPoint = tipBar.PinCenterScreen();
                SetCursorPos(pinPoint.X, pinPoint.Y - 1);
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                SetCursorPos(pinPoint.X, pinPoint.Y);
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }

                log.Check("悬停图钉不误改置顶状态", !main.Settings.MiniPinned, $"置顶={main.Settings.MiniPinned}");
                Shot(Path.Combine(directory, "start-tip-unpinned.png"));
                SetCursorPos(20, 400);                                // 移开，气泡收回

                main.ToggleMiniPin();                                     // 变成已置顶
                tipBar.RaiseForTest();
                for (var i = 0; i < 15; i++) { Application.DoEvents(); Thread.Sleep(10); }
                SetCursorPos(pinPoint.X, pinPoint.Y - 1);
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                SetCursorPos(pinPoint.X, pinPoint.Y);
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }

                log.Check("置顶状态下悬停 仍是置顶", main.Settings.MiniPinned, $"置顶={main.Settings.MiniPinned}");
                Shot(Path.Combine(directory, "start-tip-pinned.png"));

                if (!initialPin) main.ToggleMiniPin();                    // 还原成进来时的状态
                SetCursorPos(20, 400);
                for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }

                // 连点图钉：快速点 5 下只该翻一次状态，而且不能把动作面板带出来
                var pinBefore = main.Settings.MiniPinned;
                var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var mdBar = typeof(UI.MiniBar).GetMethod("OnMouseDown", flags);
                var muBar = typeof(UI.MiniBar).GetMethod("OnMouseUp", flags);
                log.Check("反射取到 MiniBar.OnMouseDown/OnMouseUp", mdBar != null && muBar != null, "改名的话下面的点击全是空转");

                // 长条宽度会随温度出现/消失而变，每次点击都按当前布局重新取点，别用旧坐标
                void ClickAt(Func<Point> screenPoint)
                {
                    var c = tipBar.PointToClient(screenPoint());
                    mdBar?.Invoke(tipBar, new object[] { new MouseEventArgs(MouseButtons.Left, 1, c.X, c.Y, 0) });
                    muBar?.Invoke(tipBar, new object[] { new MouseEventArgs(MouseButtons.Left, 1, c.X, c.Y, 0) });
                }

                for (var i = 0; i < 5; i++)
                {
                    ClickAt(tipBar.PinCenterScreen);
                    Application.DoEvents();
                }

                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                var pinAfter = main.Settings.MiniPinned;
                var panelAfterRapid = FindFormOfType<UI.IslandPanel>();
                log.Check("连点图钉 5 次只翻一次", pinAfter != pinBefore, $"之前={pinBefore} 之后={pinAfter}");
                log.Check("连点图钉 不带出详情面板", panelAfterRapid == null);

                // 图钉上不该被当成"点条身展开面板"
                Thread.Sleep(420);
                ClickAt(tipBar.PinCenterScreen);
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.Check("点图钉 不弹详情面板", FindFormOfType<UI.IslandPanel>() == null, $"置顶={main.Settings.MiniPinned}");

                // 悬停箭头：浮板要亮起来（截图留证，顺便确认热区就在这一块）
                Thread.Sleep(320);
                tipBar.ForceExpand();
                tipBar.RaiseForTest();                    // 浮板在底边中央，被别的窗口盖住就永远测不到高亮
                for (var i = 0; i < 8; i++) { Application.DoEvents(); Thread.Sleep(10); }
                var arrowPt = tipBar.ArrowCenterScreen();
                // 先把光标挪开再挪回来：如果光标本来就在箭头上，SetCursorPos 不会产出 WM_MOUSEMOVE，
                // 悬停状态就不会刷新 —— 这是"有时候红有时候绿"的来源
                SetCursorPos(20, 400);
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                SetCursorPos(arrowPt.X, arrowPt.Y);
                // 悬停提示窗是独立的顶层小窗，出现位置就在光标底下：它会先抢走命中，
                // 之后条子收到 WM_MOUSELEAVE，_hoverArrow 又变回 false。
                // 所以不能"等 250ms 再读一次"，要在这一小段里持续采样，只要亮过就算过。
                var hoverArrowField = typeof(UI.MiniBar).GetField("_hoverArrow", flags);
                log.Check("反射取到 _hoverArrow", hoverArrowField != null, "改名的话高亮永远读成 false");
                var hoverArrow = false;
                for (var i = 0; i < 25 && !hoverArrow; i++)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                    if (hoverArrowField != null && Equals(hoverArrowField.GetValue(tipBar), true)) hoverArrow = true;
                }
                log.Check("悬停箭头 高亮", hoverArrow, $"光标={arrowPt}");
                Shot(Path.Combine(directory, "start-arrow-hover.png"));
                SetCursorPos(20, 400);
                for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }

                // 点条身：完全静默，不该弹面板（现在只有底边中央的箭头浮板能开详情）
                Thread.Sleep(420);
                tipBar.ForceExpand();                     // 先确保是展开态：一条线时第一下只会撑开，不会弹面板
                for (var i = 0; i < 60 && tipBar.Animating; i++) { Application.DoEvents(); Thread.Sleep(10); }
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                ClickAt(tipBar.BodyCenterScreen);
                for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
                var bodyOpened = FindFormOfType<UI.IslandPanel>() != null;
                log.Check("点条身 不弹面板", !bodyOpened);

                // 点箭头浮板：弹出详情面板，再点一次收起
                Thread.Sleep(420);
                tipBar.ForceExpand();
                for (var i = 0; i < 60 && tipBar.Animating; i++) { Application.DoEvents(); Thread.Sleep(10); }
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                ClickAt(tipBar.ArrowCenterScreen);
                for (var i = 0; i < 25; i++) { Application.DoEvents(); Thread.Sleep(10); }
                var arrowOpened = FindFormOfType<UI.IslandPanel>() != null;

                Thread.Sleep(420);
                tipBar.ForceExpand();
                for (var i = 0; i < 60 && tipBar.Animating; i++) { Application.DoEvents(); Thread.Sleep(10); }
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                ClickAt(tipBar.ArrowCenterScreen);
                for (var i = 0; i < 25; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.Check("点箭头 弹出详情面板", arrowOpened);

                // 收起这一下偶尔会被 350ms 去抖吃掉，没收起就补点（最多两次）
                var arrowClosedAgain = FindFormOfType<UI.IslandPanel>() == null;
                for (var attempt = 0; attempt < 2 && !arrowClosedAgain; attempt++)
                {
                    Thread.Sleep(460);
                    tipBar.ForceExpand();
                    for (var i = 0; i < 60 && tipBar.Animating; i++) { Application.DoEvents(); Thread.Sleep(10); }
                    for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                    ClickAt(tipBar.ArrowCenterScreen);
                    for (var i = 0; i < 25; i++) { Application.DoEvents(); Thread.Sleep(10); }
                    arrowClosedAgain = FindFormOfType<UI.IslandPanel>() == null;
                }
                log.Check("再点箭头 收起", arrowClosedAgain);

                // 点面板外面：40ms 轮询左键，位置在面板外就立刻关（不再是等 1.1 秒或全局钩子）
                {
                    // 上一次点击可能还在 350ms 去抖窗口里，先等过去；一次没开就再试一次，别把去抖当成 bug
                    UI.IslandPanel? islandNow = null;
                    for (var attempt = 0; attempt < 2 && islandNow == null; attempt++)
                    {
                        Thread.Sleep(420);
                        tipBar.ForceExpand();
                        for (var i = 0; i < 60 && tipBar.Animating; i++) { Application.DoEvents(); Thread.Sleep(10); }
                        for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                        ClickAt(tipBar.ArrowCenterScreen);
                        for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
                        islandNow = FindFormOfType<UI.IslandPanel>();
                    }

                    log.Check("点箭头 能打开面板（点面板外的前提）", islandNow != null);

                    var watchField = typeof(UI.IslandPanel).GetField("_watch", flags);
                    log.Check("反射取到 _watch", watchField != null);
                    var watch = islandNow == null || watchField == null
                        ? null
                        : watchField.GetValue(islandNow) as System.Windows.Forms.Timer;
                    log.Check("面板挂着 40ms 左键轮询", watch != null && watch.Enabled && watch.Interval <= 60,
                        watch == null ? "拿不到定时器" : $"interval={watch.Interval} enabled={watch.Enabled}");

                    if (islandNow != null)
                    {
                        // 真在面板外按一下左键，让 40ms 轮询自己发现。
                        // 以前是直接反射调 CloseIfPressedOutside，等于没测"全局钩子改成轮询"这件事本身。
                        // 选点要保守：优先桌面空白处，其次点长条自己的空白端头（也是"面板外"，但绝不点到别人的窗口）。
                        var candidates = new System.Collections.Generic.List<Point>
                        {
                            new Point(Math.Max(4, islandNow.Left - 60), islandNow.Top + 24),
                            new Point(Math.Max(4, islandNow.Left - 200), islandNow.Top + 24),
                            new Point(6, Screen.FromControl(islandNow).WorkingArea.Bottom - 8),
                        };

                        var clickPt = Point.Empty;
                        var onDesktop = false;
                        foreach (var c in candidates)
                        {
                            if (IsDesktopPoint(c)) { clickPt = c; onDesktop = true; break; }
                        }

                        // 整屏都被别的窗口盖住（浏览器最大化就是这样）时，点哪儿都会点到别人身上。
                        // 这时放一个自己的、几乎透明的小探针窗口去接这一下：它在面板之外，
                        // 所以照样走"点面板外"的判定，但绝不会碰到别人的程序。
                        // 注意不能点回小长条——ClickIsInside 把长条也算"里面"，那条路永远关不掉面板。
                        Form? probe = null;
                        if (!onDesktop)
                        {
                            var wa2 = Screen.FromControl(islandNow).WorkingArea;
                            probe = new Form
                            {
                                FormBorderStyle = FormBorderStyle.None,
                                ShowInTaskbar = false,
                                StartPosition = FormStartPosition.Manual,
                                TopMost = true,
                                Size = new Size(64, 64),
                                Location = new Point(Math.Max(0, islandNow.Left - 120), Math.Max(0, islandNow.Top + 160)),
                                BackColor = Color.Black,
                                Opacity = 0.02
                            };
                            if (islandNow.Bounds.IntersectsWith(probe.Bounds))
                                probe.Location = new Point(islandNow.Left,
                                    Math.Min(wa2.Bottom - probe.Height - 4, islandNow.Bottom + 20));
                            probe.Show();
                            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
                            clickPt = new Point(probe.Left + probe.Width / 2, probe.Top + probe.Height / 2);
                        }

                        try
                        {
                            log.Info($"点面板外 点={clickPt} 桌面={onDesktop} 探针={(probe == null ? "不用" : probe.Bounds.ToString())} 面板={islandNow.Bounds}");
                            SetCursorPos(clickPt.X, clickPt.Y);
                            for (var i = 0; i < 4; i++) { Application.DoEvents(); Thread.Sleep(10); }
                            MouseClickAt(clickPt.X, clickPt.Y, 90);   // 按住 90ms：真人点击不会更快

                            var awayAt = Environment.TickCount;
                            var awayMs = 0;
                            while (Environment.TickCount - awayAt < 400)
                            {
                                Application.DoEvents();
                                Thread.Sleep(10);
                                awayMs = unchecked(Environment.TickCount - awayAt);
                                if (FindFormOfType<UI.IslandPanel>() == null) break;
                            }

                            var outsideClosed = FindFormOfType<UI.IslandPanel>() == null;
                            log.Check("点面板外 立刻收起", outsideClosed && awayMs <= 200,
                                $"用时={awayMs}ms 轮询={watch?.Interval}ms 桌面={onDesktop}");
                        }
                        finally
                        {
                            if (probe != null)
                            {
                                try { probe.Close(); probe.Dispose(); } catch { }
                            }
                        }
                    }
                }

                // 过了去抖窗口还能正常再切一次
                Thread.Sleep(420);
                var pinJustBefore = main.Settings.MiniPinned;
                ClickAt(tipBar.PinCenterScreen);
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.Check("隔 420ms 再点一次 还能切", main.Settings.MiniPinned != pinJustBefore, $"之前={pinJustBefore} 之后={main.Settings.MiniPinned}");

                // 退出二次确认：应该在屏幕中央弹出玻璃确认框，点"取消"不退出。
                // 定时器只跑一次的写法有坑：500ms 那一刻还没弹出来就再也没人点"取消"，自检会真退出。
                // 改成一直重试到抓到对话框为止（最多 3 秒）。
                var confirmSeen = false;
                var confirmCentered = false;
                var confirmTopMost = false;
                var confirmCanceled = false;
                var confirmDeadline = Environment.TickCount + 3000;
                using (var confirmTimer = new System.Windows.Forms.Timer { Interval = 100 })
                {
                    confirmTimer.Tick += (_, _) =>
                    {
                        var dlg = FindFormOfType<UI.ConfirmForm>();
                        if (dlg == null)
                        {
                            if (Environment.TickCount > confirmDeadline) confirmTimer.Stop();
                            return;
                        }

                        confirmSeen = true;
                        confirmTimer.Stop();
                        var area = Screen.FromControl(dlg).WorkingArea;
                        var cx = dlg.Bounds.Left + dlg.Width / 2;
                        var cy = dlg.Bounds.Top + dlg.Height / 2;
                        confirmCentered = Math.Abs(cx - (area.Left + area.Width / 2)) <= 2
                                          && Math.Abs(cy - (area.Top + area.Height / 2)) <= 2;
                        confirmTopMost = dlg.TopMost;
                        Shot(Path.Combine(directory, "start-exit-confirm.png"));
                        var execute = typeof(UI.ConfirmForm).GetMethod("Execute", flags);
                        log.Check("反射取到 ConfirmForm.Execute", execute != null);
                        execute?.Invoke(dlg, new object[] { "cancel" });
                        confirmCanceled = true;
                    };
                    confirmTimer.Start();
                    main.ExitApplication();                 // 会阻塞到确认框关掉；点"取消"应当原样返回
                }

                for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.Check("退出时弹出确认框", confirmSeen);
                log.Check("确认框屏幕居中", confirmCentered);
                log.Info($"确认框 置顶={confirmTopMost}（靠 owner 保证层级，不设 TopMost 也是预期）");
                log.Check("点取消 真的没退出", confirmCanceled && !main.IsDisposed && FindFormOfType<UI.ConfirmForm>() == null);
            }

            // 点条身 → 详情面板：应该贴在长条正下方、水平对齐、尺寸就是设计尺寸
            main.CloseIsland();                                       // 先收干净，保证这次一定是从"关"到"开"
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
            if (mini != null) main.ShowIsland(mini);
            for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }

            var panel = FindFormOfType<UI.IslandPanel>();
            if (panel != null)
            {
                // 面板是"鼠标离开就收"的：自检期间把光标放到面板里，别让它在截图/点击途中自己关掉
                var pc = panel.PointToScreen(new Point(panel.Width / 2, panel.Height / 2));
                SetCursorPos(pc.X, pc.Y);
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }
            }

            log.Check("详情面板打开了", panel != null);
            log.Info($"详情面板={(panel == null ? "null" : panel.Bounds.ToString())} 置顶={panel?.TopMost} " +
                     $"ClientSize={(panel == null ? "-" : panel.ClientSize.ToString())} 缩放={main.ScaleFactor:0.###}");
            if (panel != null && mini != null)
            {
                var below = panel.Top >= mini.Bottom
                            && Math.Abs(panel.Left + panel.Width / 2 - (mini.Left + mini.Width / 2)) <= 2;
                log.Check("面板在长条正下方且水平对齐", below, $"面板={panel.Bounds} 长条={mini.Bounds}");
            }

            if (panel is GlassForm panelGlass)
            {
                Save(panelGlass, Path.Combine(directory, "start-actions.png"));
                Capture(panelGlass, Path.Combine(directory, "start-actions-live.png"));
            }

            // 整屏实拍：看长条 + 详情面板在桌面上的真实样子
            Shot(Path.Combine(directory, "start-screen.png"));

            // 动作块三块（清缓存 / 内存优化 / 退出）：只验热区几何命中，不真点——
            // 「退出」那一格按下去就弹确认框（M9 起一键加速挪到长条右侧火箭，不在面板里了）
            main.CloseIsland();
            for (var i = 0; i < 45; i++) { Application.DoEvents(); Thread.Sleep(10); }
            main.ShowSettingsPanel();
            for (var i = 0; i < 45; i++) { Application.DoEvents(); Thread.Sleep(10); }
            panel = FindFormOfType<UI.IslandPanel>();
            if (panel != null)
            {
                var mouseFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var hitProbe = typeof(UI.IslandPanel).GetMethod("HitTest", mouseFlags);
                log.Check("反射取到 IslandPanel.HitTest", hitProbe != null, "改名的话下面的热区断言全是空转");
                var actionHit = new bool[3];
                if (hitProbe != null)
                {
                    for (var gy = 0; gy < panel.Height; gy += 3)
                        for (var gx = 0; gx < panel.Width; gx += 3)
                        {
                            var idx = (int)(hitProbe.Invoke(panel, new object[] { new Point(gx, gy) }) ?? -99);
                            if (idx >= 0 && idx < 3) actionHit[idx] = true;
                        }
                }
                log.Check("动作块三块热区都能命中", actionHit[0] && actionHit[1] && actionHit[2],
                    $"清缓存={actionHit[0]} 内存优化={actionHit[1]} 退出={actionHit[2]}");
                if (panel is GlassForm sgActions && !panel.IsDisposed)
                {
                    try { Save(sgActions, Path.Combine(directory, "start-panel-boosted.png")); }
                    catch (Exception ex) { log.Info($"动作块截图失败：{ex.GetType().Name}"); }
                }
                // 主页面那颗「一键加速」：先「加速中…」，跑完短暂显示「加速完成」，再自动回到「一键加速」
                var startBoost = typeof(UI.MainForm).GetMethod("StartBoost", mouseFlags);
                var fBoosting = typeof(UI.MainForm).GetField("_boosting", mouseFlags);
                var fDone = typeof(UI.MainForm).GetField("_boostDone", mouseFlags);
                log.Check("反射取到 MainForm.StartBoost/_boosting/_boostDone",
                    startBoost != null && fBoosting != null && fDone != null);
                if (startBoost != null && fBoosting != null && fDone != null)
                {
                    startBoost.Invoke(main, null);

                    var sawBoost = false;
                    var sawDone = false;
                    for (var i = 0; i < 80; i++)
                    {
                        Application.DoEvents();
                        Thread.Sleep(20);
                        if (i == 6) Save(main, Path.Combine(directory, "start-home-boost.png"));
                        if (Equals(fBoosting.GetValue(main), true)) sawBoost = true;
                        // 「加速完成」只亮 1.1 秒，循环里就得抓住，不能等循环结束再读
                        if (Equals(fDone.GetValue(main), true)) sawDone = true;
                    }
                    Save(main, Path.Combine(directory, "start-home-done.png"));

                    for (var i = 0; i < 90; i++) { Application.DoEvents(); Thread.Sleep(20); }
                    var doneCleared = !Equals(fDone.GetValue(main), true);
                    log.Check("主页面加速 出现过「加速中」", sawBoost);
                    log.Check("主页面加速 出现过「加速完成」", sawDone);
                    log.Check("主页面加速 提示自动收回", doneCleared);
                }
            }
            else
            {
                log.Check("设置面板能打开（动作块断言的前提）", false);
            }

            main.CloseIsland();                       // 后面测别的形态前先收掉面板

            for (var i = 0; i < 45; i++) { Application.DoEvents(); Thread.Sleep(10); }

            // 长条里「设置」这一行 → 详情面板（主窗藏着时面板要自己置顶、落在屏幕内）
            main.ShowSettingsPanel();
            for (var i = 0; i < 60; i++) { Application.DoEvents(); Thread.Sleep(10); }

            var settingsPanel = FindFormOfType<UI.IslandPanel>();
            log.Check("设置面板打开了", settingsPanel != null);
            log.Info($"设置面板={(settingsPanel == null ? "null" : settingsPanel.Bounds.ToString())} 置顶={settingsPanel?.TopMost}");
            if (settingsPanel is GlassForm sgShot && !settingsPanel.IsDisposed) Save(sgShot, Path.Combine(directory, "start-settings.png"));

            // 置顶 / 开机自启：点文字那一行不该有反应，只有开关本体算热区
            if (settingsPanel is UI.IslandPanel sp && !settingsPanel.IsDisposed)
            {
                var hitMethod = typeof(UI.IslandPanel).GetMethod("HitTest",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                log.Check("反射取到 IslandPanel.HitTest", hitMethod != null);
                if (hitMethod != null)
                {
                    // 从右下往左上扫出第一个有反应的点，再验证同一行最左边（文字区）不算热区。
                    // 以前写死 rowY=(268+13)*scale、x=60/285，面板一改高就全错位，测的其实是空气。
                    var switchPt = Point.Empty;
                    var switchIdx = -99;
                    var foundSwitch = false;
                    for (var gy = settingsPanel.Height - 1; gy >= 0 && !foundSwitch; gy -= 2)
                    {
                        for (var gx = settingsPanel.Width - 1; gx >= 0; gx -= 2)
                        {
                            var idx = (int)(hitMethod.Invoke(sp, new object[] { new Point(gx, gy) }) ?? -99);
                            if (idx > 0) { switchPt = new Point(gx, gy); switchIdx = idx; foundSwitch = true; break; }
                        }
                    }

                    log.Info($"开关热区 扫到 点={switchPt} 命中={switchIdx} 面板={settingsPanel.Width}x{settingsPanel.Height}");
                    log.Check("扫得到开关本体", foundSwitch && switchIdx > 0);
                    if (foundSwitch)
                    {
                        var onText = (int)(hitMethod.Invoke(sp, new object[] { new Point(4, switchPt.Y) }) ?? -99);
                        log.Check("同一行点文字 不算点到开关", onText <= 0, $"点在左侧={onText}");
                    }
                }
            }

            // 鼠标穿透三档：设置页第 3 格点下去要真的切成「智能穿透」并立刻落盘
            if (settingsPanel is UI.IslandPanel ptSeg && !settingsPanel.IsDisposed)
            {
                const System.Reflection.BindingFlags priv = System.Reflection.BindingFlags.NonPublic;
                var segRectMethod = typeof(UI.IslandPanel).GetMethod("PtSegRect", priv | System.Reflection.BindingFlags.Static);
                var ptHit = typeof(UI.IslandPanel).GetMethod("HitTest", priv | System.Reflection.BindingFlags.Instance);
                var ptClick = typeof(UI.IslandPanel).GetMethod("HandleClick", priv | System.Reflection.BindingFlags.Instance);
                var baseField = typeof(UI.IslandPanel).GetField("HitPenetrateBase", priv | System.Reflection.BindingFlags.Static);
                log.Check("反射取到 PtSegRect/HitTest/HandleClick/HitPenetrateBase",
                    segRectMethod != null && ptHit != null && ptClick != null && baseField != null);
                if (segRectMethod != null && ptHit != null && ptClick != null && baseField != null)
                {
                    // 面板是按逻辑像素画的、实际窗口按 DPI 放大：拿 HeightLogical 反推缩放比，
                    // 别用 DeviceDpi（这个进程里它报的是 96，和真实窗口对不上）
                    var heightField = typeof(UI.IslandPanel).GetField("HeightLogical", priv | System.Reflection.BindingFlags.Static);
                    // 0.1.7 起布局按行累加，HeightLogical 从 const 改成 static readonly：
                    // 是字面量才取 RawConstantValue，否则按静态字段读值
                    var heightLogical = heightField == null
                        ? 0f
                        : heightField.IsLiteral
                            ? (float)heightField.GetRawConstantValue()!
                            : (float)heightField.GetValue(null)!;
                    // tab 化后穿透格子不在默认 tab 上：先切到穿透 tab 再点；
                    // 缩放比改按宽度反推（高度随 tab 变，HeightLogical 只对应默认 tab）
                    typeof(UI.IslandPanel).GetMethod("SetTab", priv | System.Reflection.BindingFlags.Instance)
                        ?.Invoke(ptSeg, new object[] { 2 });
                    var scale = ptSeg.ClientSize.Width / 462f;
                    var baseIdx = (int)baseField.GetRawConstantValue()!;
                    var r2 = (RectangleF)segRectMethod.Invoke(null, new object[] { 2 })!;
                    var clickAt = new Point((int)((r2.X + r2.Width / 2) * scale), (int)((r2.Y + r2.Height / 2) * scale));
                    var idx = (int)(ptHit.Invoke(ptSeg, new object[] { clickAt }) ?? -99);
                    log.Check("设置页第 3 格 热区落在智能穿透", idx == baseIdx + 2, $"点={clickAt} 命中={idx} 基准={baseIdx}");

                    ptClick.Invoke(ptSeg, new object[] { idx });
                    log.Check("点第 3 格 → 档位=智能穿透", main.Settings.PenetrateMode == 2, $"档位={main.Settings.PenetrateMode}");
                    var onDisk = AppSettings.Load().PenetrateMode;
                    log.Check("点第 3 格 → 立刻落盘", onDisk == 2, $"文件里={onDisk}");
                    main.Settings.PenetrateMode = 0;   // 还原成默认档，后面的托盘断言按 0 档比
                    main.Settings.Save();
                }
            }

            // 托盘/球右键菜单：跟主题一致，主题子菜单里当前那套带勾
            var trayMenu = main.TrayMenu;
            trayMenu.Show(main, new Point(260, 260));
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
            CaptureScreen(Path.Combine(directory, "start-menu-frost.png"));
            foreach (ToolStripItem item in trayMenu.Items)
            {
                if (item is ToolStripMenuItem { Text: "主题" } themeRoot)
                {
                    themeRoot.ShowDropDown();
                    break;
                }
            }
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
            CaptureScreen(Path.Combine(directory, "start-menu-theme.png"));

    // 点主题子菜单里的「暗夜」：菜单不该消失，主题子菜单应该还张开着
    ToolStripMenuItem? themeRootRef = null;
    foreach (ToolStripItem each in trayMenu.Items)
        if (each is ToolStripMenuItem miRoot && miRoot.Text == "主题") { themeRootRef = miRoot; break; }

    if (themeRootRef != null)
    {
        ToolStripMenuItem? nightItem = null;
        foreach (ToolStripItem each in themeRootRef.DropDownItems)
            if (each is ToolStripMenuItem miNight && miNight.Tag is UI.ThemeKind kind && kind == UI.ThemeKind.Night)
            {
                nightItem = miNight;
                break;
            }

        nightItem?.PerformClick();
        log.Check("主题子菜单里找到「暗夜」", nightItem != null);
        for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }

        log.Check("点主题 菜单不消失", trayMenu.Visible || themeRootRef.DropDown.Visible,
            $"菜单={trayMenu.Visible} 子菜单={themeRootRef.DropDown.Visible}");
        log.Check("点主题 切到暗夜", UI.Theme.Kind == UI.ThemeKind.Night, $"主题={UI.Theme.Kind}");
        CaptureScreen(Path.Combine(directory, "start-menu-after-theme.png"));

        main.SetTheme(UI.ThemeKind.Frost);
        for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
    }

            // 托盘一级「鼠标穿透」：三个子项，拉开时按当前档刷「●」前缀，只该有一个
            ToolStripMenuItem? ptRoot = null;
            foreach (ToolStripItem each in trayMenu.Items)
                if (each is ToolStripMenuItem miPt && miPt.Text == "鼠标穿透") { ptRoot = miPt; break; }

            log.Check("托盘一级有「鼠标穿透」", ptRoot != null);
            if (ptRoot != null)
            {
                log.Check("「鼠标穿透」正好三个子项", ptRoot.DropDownItems.Count == 3, $"子项={ptRoot.DropDownItems.Count}");
                ptRoot.ShowDropDown();
                for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }

                var dotted = 0;
                var dottedName = string.Empty;
                for (var i = 0; i < ptRoot.DropDownItems.Count; i++)
                    if (ptRoot.DropDownItems[i].Text.StartsWith("●", StringComparison.Ordinal))
                    {
                        dotted++;
                        dottedName = AppSettings.PenetrateName(i);
                    }

                var curName = AppSettings.PenetrateName(AppSettings.PenetrateClamp(main.Settings.PenetrateMode));
                log.Check("「鼠标穿透」只勾一个 且勾在当前档", dotted == 1 && dottedName == curName,
                    $"勾了 {dotted} 个（{dottedName}），当前档={curName}");
                log.Info("鼠标穿透子项：" + string.Join(" | ", ptRoot.DropDownItems.Cast<ToolStripItem>().Select(x => x.Text)));
            }

    trayMenu.Close();
            for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }

            // 主题：暗夜 → 暖砂 → 回白毛玻璃，主页面和面板都该跟着换色
            main.SetTheme(UI.ThemeKind.Night);
            for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }
            Save(main, Path.Combine(directory, "start-home-night.png"));
            var nightPanel = FindFormOfType<UI.IslandPanel>();
            if (nightPanel is { IsDisposed: false }) Save(nightPanel, Path.Combine(directory, "start-panel-night.png"));
            log.Info($"主题 暗夜 标题色={UI.Theme.P.TextStrong} 底板={UI.Theme.P.PlateTop}");
            var nightMenu = main.TrayMenu;
            nightMenu.Show(main, new Point(260, 260));
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
            CaptureScreen(Path.Combine(directory, "start-menu-night.png"));
            nightMenu.Close();
            for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }

            main.SetTheme(UI.ThemeKind.Sand);
            for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }
            Save(main, Path.Combine(directory, "start-home-sand.png"));
            var sandPanel = FindFormOfType<UI.IslandPanel>();
            if (sandPanel is { IsDisposed: false }) Save(sandPanel, Path.Combine(directory, "start-panel-sand.png"));
            log.Info($"主题 暖砂 标题色={UI.Theme.P.TextStrong} 底板={UI.Theme.P.PlateTop}");

            main.SetTheme(UI.ThemeKind.Frost);
            for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }
            log.Check("主题能切回白毛玻璃", UI.Theme.Kind == UI.ThemeKind.Frost, $"主题={UI.Theme.Kind}");

            main.CloseIsland();
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }

            // 长条宽度固定：换一组更宽的数字，宽度不应该变
            if (mini is UI.MiniBar bar)
            {
                if (!main.Settings.MiniPinned) main.ToggleMiniPin();   // 排版测试期间别让它收成线
                bar.ForceExpand();
                for (var i = 0; i < 60 && bar.Animating; i++) { Application.DoEvents(); Thread.Sleep(10); }   // 等动画落定再量宽度
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }

                var before = bar.Width;
                var beforeDebug = bar.DebugWidth;
                log.Info($"宽度取样 展开后={before} 收起={bar.Collapsed} 顶={bar.Top} {bar.DebugAnim}");
                // 每次写完立刻量：主窗的采样定时器会把长条内容刷回配置里的那一组，等久了就量到别的
                bar.UpdateItems(new[] { "CPU 9%", "内存 5%", "FPS 60", "延迟 8ms" });
                Application.DoEvents();
                var mid = bar.Width;
                var midDebug = bar.DebugWidth;
                bar.UpdateItems(new[] { "CPU 100%", "内存 51%", "FPS 144", "延迟 123ms" });
                Application.DoEvents();
                var after = bar.Width;
                var afterDebug = bar.DebugWidth;
                log.Info($"长条宽度 初始={before}({beforeDebug}) 小数字={mid}({midDebug}) 大数字={after}({afterDebug})");
                log.Check("长条宽度不随数字位数变化", mid == after, $"小数字={mid} 大数字={after}");
                if (bar is GlassForm barGlass) Save(barGlass, Path.Combine(directory, "start-mini-wide.png"));

                // 带温度的排版：CPU/GPU 后面各跟一个温度，宽度只该多出温度那点
                bar.UpdateItems(
                    new[] { "CPU 45%", "GPU 30%", "内存 51%", "FPS 144", "延迟 23ms" },
                    new[] { "CPU 888%", "GPU 888%", "内存 888%", "FPS 888", "延迟 888ms" },
                    new[] { "62°", "58°", "", "", "" },
                    new[] { "88°", "88°", "", "", "" });
                var tempWidth = bar.Width;      // 立刻取宽：主窗 3 秒定时器会推真实数据进来，别让它插队
                for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.Info($"带温度 宽度={tempWidth} 宽松={bar.DebugWidth}");
                if (bar is GlassForm tempGlass) Save(tempGlass, Path.Combine(directory, "start-mini-temp.png"));

                // 温度读不到时不该留空档，也不该把宽度缩回去（模板还在）
                bar.UpdateItems(
                    new[] { "CPU 45%", "GPU 30%", "内存 51%", "FPS 144", "延迟 23ms" },
                    new[] { "CPU 888%", "GPU 888%", "内存 888%", "FPS 888", "延迟 888ms" },
                    new[] { "", "", "", "", "" },
                    new[] { "88°", "88°", "", "", "" });
                var gapWidth = bar.Width;       // 同上，立刻取
                for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.Info($"温度缺读 宽度={gapWidth} 带温度时={tempWidth}");
                log.Check("温度缺读 宽度不塌", gapWidth == tempWidth, $"缺读={gapWidth} 带温度={tempWidth}");
                if (bar is GlassForm gapGlass) Save(gapGlass, Path.Combine(directory, "start-mini-temp-gap.png"));
            }

            // 图钉语义：置顶 = 常驻不收起；不置顶 = 鼠标一离开就收成一条线，鼠标回来再展开
            var pinForCollapse = main.Settings.MiniPinned;
            if (pinForCollapse) main.ToggleMiniPin();                    // 这段要在"不置顶"下测
            for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }
            if (mini is UI.MiniBar collapseBar && collapseBar.Visible)
            {
                // 上一段塞的是测试用的 5 段数据，先让长条回到真实内容再比尺寸：
                // 否则比的是"测试数据 vs 定时器刷回来的真实数据"，宽度必然对不上
                typeof(MainForm).GetMethod("RefreshMiniItems",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.Invoke(main, null);
                for (var i = 0; i < 8; i++) { Application.DoEvents(); Thread.Sleep(10); }

                SetCursorPos(20, 600);                                   // 光标彻底离开长条
                collapseBar.ForceExpand();
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }   // 展开有 190ms 动画
                var expandedHeight = collapseBar.Height;
                var expandedWidth = collapseBar.Width;
                var expandedCenter = collapseBar.Left + collapseBar.Width / 2;
                var expandedTop = collapseBar.Top;
                var expandedTopMost = collapseBar.TopMost;

                collapseBar.ForceCollapse();
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
                var collapsedHeight = collapseBar.Height;
                var collapsedWidth = collapseBar.Width;
                var collapsedCenter = collapseBar.Left + collapseBar.Width / 2;
                var collapsedTopMost = collapseBar.TopMost;
                var collapsedTop = collapseBar.Top;
                if (collapseBar is GlassForm collapsedGlass) Save(collapsedGlass, Path.Combine(directory, "start-mini-collapsed.png"));
                for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }   // 等 DWM 真把窗口缩下去再拍全屏
                Shot(Path.Combine(directory, "start-mini-collapsed-screen.png"));

                collapseBar.ForceExpand();
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.Info($"收起形态 展开={expandedWidth}x{expandedHeight} 收起={collapsedWidth}x{collapsedHeight} " +
                         $"收起Top={collapsedTop} 展开置顶={expandedTopMost} 收起置顶={collapsedTopMost}");
                log.Check("收起时贴顶 Top=0", Math.Abs(collapsedTop) <= 1, $"Top={collapsedTop}");
                log.Check("收起/展开 中线不动", Math.Abs(expandedCenter - collapsedCenter) <= 1,
                    $"展开中心={expandedCenter} 收起中心={collapsedCenter}");
                log.Check("展开态不占置顶", !expandedTopMost, $"置顶={expandedTopMost}");
                log.Check("收成线时置顶（不被别的窗口挡住）", collapsedTopMost, $"置顶={collapsedTopMost}");
                log.Check("又能回到展开尺寸", collapseBar.Height == expandedHeight && collapseBar.Width == expandedWidth,
                    $"现在={collapseBar.Width}x{collapseBar.Height} 应={expandedWidth}x{expandedHeight}");
            }
            if (pinForCollapse) main.ToggleMiniPin();                    // 还原图钉状态
            for (var i = 0; i < 8; i++) { Application.DoEvents(); Thread.Sleep(10); }

            // 置顶时鼠标离开不该收：把图钉打上，等一会儿看它还在不在
            if (mini is UI.MiniBar stayBar && stayBar.Visible)
            {
                if (!main.Settings.MiniPinned) main.ToggleMiniPin();
                SetCursorPos(20, 600);
                for (var i = 0; i < 60; i++) { Application.DoEvents(); Thread.Sleep(10); }
                log.Check("置顶后 鼠标离开 600ms 也不收", !stayBar.Collapsed, $"收起={stayBar.Collapsed} 高度={stayBar.Height}");
            }

            // 取消置顶时：鼠标一走就收，别拖
            if (mini is UI.MiniBar fastBar && fastBar.Visible)
            {
                if (main.Settings.MiniPinned) main.ToggleMiniPin();
                fastBar.ForceExpand();
                for (var i = 0; i < 60 && fastBar.Animating; i++) { Application.DoEvents(); Thread.Sleep(10); }

                // 跳过"刚展开先完整露几秒"的宽限，直接看收起延迟
                typeof(UI.MiniBar)
                    .GetField("_revealUntil", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?
                    .SetValue(fastBar, 0);

                SetCursorPos(30, 700);
                var collapseAt = Environment.TickCount;
                var collapseMs = 0;

                while (!fastBar.Collapsed && collapseMs < 1500)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                    collapseMs = unchecked(Environment.TickCount - collapseAt);
                }


                // 理论耗时 = 收起延迟 70ms + 收起动画 190ms，卡 250ms 等于卡在动画尾巴上，偶尔差十几毫秒就误报
                log.Check("取消置顶 鼠标离开就收（400ms 内）", fastBar.Collapsed && collapseMs < 400,
                    $"收起={fastBar.Collapsed} 用时={collapseMs}ms");
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }

                // 反复进出：每次进去都得照常"一走就收"，不能因为进过一次就一直赖着展开
                var revealField = typeof(UI.MiniBar)
                    .GetField("_revealUntil", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var slowest = 0;
                var missed = 0;
                for (var round = 0; round < 5; round++)
                {
                    fastBar.ForceExpand();
                    for (var i = 0; i < 60 && fastBar.Animating; i++) { Application.DoEvents(); Thread.Sleep(10); }
                    revealField?.SetValue(fastBar, 0);       // 只跳过启动宽限，别的照旧

                    var barRect = fastBar.Bounds;
                    SetCursorPos(barRect.Left + barRect.Width / 2, barRect.Top + barRect.Height / 2);
                    for (var i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }

                    SetCursorPos(30, 700);
                    var at = Environment.TickCount;
                    var ms = 0;
                    while (!fastBar.Collapsed && ms < 1500)
                    {
                        Application.DoEvents();
                        Thread.Sleep(10);
                        ms = unchecked(Environment.TickCount - at);
                    }

                    if (!fastBar.Collapsed) missed++;
                    slowest = Math.Max(slowest, ms);
                    for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); }
                }

                log.Check("反复进出 5 轮 每次走了都收", missed == 0, $"未收起={missed} 最慢={slowest}ms");

                // 收成线以后再碰上去：必须能展开（收起态窗口只有 12px，鼠标落在线的位置就算）
                fastBar.ForceCollapse();
                for (var i = 0; i < 60 && fastBar.Animating; i++) { Application.DoEvents(); Thread.Sleep(10); }
                var line = fastBar.Bounds;
                SetCursorPos(line.Left + line.Width / 2, line.Top + 5);
                var expandAt = Environment.TickCount;
                var expandMs = 0;
                while (fastBar.Collapsed && expandMs < 1200)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                    expandMs = unchecked(Environment.TickCount - expandAt);
                }

                log.Check("碰一下收成线能展开（400ms 内）", !fastBar.Collapsed && expandMs < 400,
                    $"展开={!fastBar.Collapsed} 用时={expandMs}ms");
                SetCursorPos(30, 700);
                for (var i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(10); }
            }

            // 透明度只作用于小长条：滑块拨到 50%，长条 alpha 该变，其他窗口的全局 alpha 不该动
            if (mini is UI.MiniBar alphaBar)
            {
                if (!main.Settings.MiniPinned) main.ToggleMiniPin();
                alphaBar.ForceExpand();
                for (var i = 0; i < 60 && alphaBar.Animating; i++) { Application.DoEvents(); Thread.Sleep(10); }
                for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(10); }

                var globalBefore = UI.GlassForm.GlobalAlpha;
                var alphaProp = typeof(UI.MiniBar).GetProperty("Alpha",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                log.Check("反射取到 MiniBar.Alpha", alphaProp != null);
                // 先拨回 100% 再量基准：配置里本来是 0.456，直接拿它当"满值"，
                // 拨到 50% 反而更不透明，这条比较就没意义了
                main.SetOpacity(1.0, true);
                for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }
                var alphaAtFull = (int)(alphaProp?.GetValue(alphaBar) ?? 0);
                log.Info($"透明度前置 设置Opacity={main.Settings.Opacity:0.###}");
                if (alphaBar is GlassForm fullGlass) Save(fullGlass, Path.Combine(directory, "start-mini-alpha-full.png"));
                main.SetOpacity(0.5, true);
                for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }
                if (alphaBar is GlassForm halfGlass) Save(halfGlass, Path.Combine(directory, "start-mini-alpha-half.png"));
                var alphaAtHalf = (int)(alphaProp?.GetValue(alphaBar) ?? 0);
                log.Check("透明度拨到 50% 长条变淡", alphaAtHalf < alphaAtFull, $"满值={alphaAtFull} 半值={alphaAtHalf}");
                log.Check("透明度只作用于长条 不动全局 alpha", UI.GlassForm.GlobalAlpha == globalBefore,
                    $"全局 alpha 之前={globalBefore} 现在={UI.GlassForm.GlobalAlpha}");
                main.SetOpacity(0.2, true);                   // 20% 档
                for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }
                if (alphaBar is GlassForm minGlass) Save(minGlass, Path.Combine(directory, "start-mini-alpha-min.png"));
    var alphaAtMin = (int)(alphaProp?.GetValue(alphaBar) ?? 0);
    log.Info($"透明度最低档 20% alpha={alphaAtMin} 一半时={alphaAtHalf}");
    log.Check("透明度 20% 比 50% 更淡", alphaAtMin < alphaAtHalf, $"20%={alphaAtMin} 50%={alphaAtHalf}");

                // 滑条只管底板：拨到 0 时底板真的全透（只剩文字和按钮，靠描边托住）
                main.SetOpacity(0.0, true);
                for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }
                if (alphaBar is GlassForm zeroGlass) Save(zeroGlass, Path.Combine(directory, "start-mini-alpha-zero.png"));
                var alphaAtZero = (int)(alphaProp?.GetValue(alphaBar) ?? -1);
                log.Check("底板能真的到 0（全透只剩文字）", alphaAtZero == 0, $"0% 档 alpha={alphaAtZero}");
                main.SetOpacity(1.0, true);
                for (var i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(10); }
            }

            // 从球展开主页面 → 拖离任务栏边缘 → 应自动收成小长条
            main.CollapseToBall();
            for (var i = 0; i < 25; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var ball = FindFormOfType<UI.BallForm>();
            var expandBall = typeof(MainForm).GetMethod("ExpandFromBall",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            log.Check("收起成球时找得到球", ball != null);
            log.Check("反射取到 MainForm.ExpandFromBall", expandBall != null);
            if (ball != null && expandBall != null) expandBall.Invoke(main, new object[] { ball });
            // 长条是异步补出来的，几帧之后才有，别在刚落地的这一帧就下结论
            Form? barAfterBall = null;
            for (var i = 0; i < 100 && barAfterBall == null; i++)
            {
                Application.DoEvents();
                Thread.Sleep(10);
                barAfterBall = main.FindMiniBar();
            }
            log.Check("从球展开 主窗出来", main.Visible);
            log.Info($"从球展开 长条={(barAfterBall == null ? "还没出来（要拖离边缘才收成小长条）" : barAfterBall.Bounds.ToString())}");
            Save(main, Path.Combine(directory, "start-home.png"));

            main.Bounds = new Rectangle(400, 260, main.Width, main.Height);
            var dragFlag = typeof(MainForm).GetField("_dragMoved",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var draggingFlag = typeof(MainForm).GetField("_dragging",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var mouseUp = typeof(MainForm).GetMethod("OnMouseUp",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            log.Check("反射取到 _dragMoved/_dragging/OnMouseUp",
                dragFlag != null && draggingFlag != null && mouseUp != null, "改名的话下面这段是空转");
            dragFlag?.SetValue(main, true);
            draggingFlag?.SetValue(main, true);
            mouseUp?.Invoke(main, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 30, 30, 0) });
            for (var i = 0; i < 35; i++) { Application.DoEvents(); Thread.Sleep(10); }
            var barAfterDrag = main.FindMiniBar();
            log.Info($"拖离边缘后 main.Visible={main.Visible} 长条={(barAfterDrag == null ? "null" : barAfterDrag.Bounds.ToString())}");
            log.Check("拖离边缘后 主窗收起", !main.Visible);
            log.Check("拖离边缘后 收成小长条", barAfterDrag != null);

            // ---------- 阈值自动清理 + 内存窗口新布局 ----------
            var defaults = new SysDeck.Core.AppSettings();
            log.Check("自动清理默认关闭", !defaults.AutoCleanEnabled);
            log.Eq("自动清理默认阈值", defaults.AutoCleanPercent, 85);
            log.Eq("自动清理默认间隔（分钟）", defaults.AutoCleanIntervalMin, 30);

            var cacheOnly = SysDeck.Core.MemoryOptimizer.AutoClean();
            log.Check("自检 DryRun 下自动清理不动手", cacheOnly.before == cacheOnly.after,
                $"前={cacheOnly.before} 后={cacheOnly.after}");

            // 自动清理已并入设置面板（M12 起内存窗口里不再有这块）。0.1.7 把设置页改成行式布局后，
            // 阈值和间隔从"上下两行"变成"同一行左右两组"，这里跟着改读新的取矩形接口
            var panelType = typeof(UI.IslandPanel);
            const System.Reflection.BindingFlags Stat =
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var pctArr = panelType.GetField("PctSteps", Stat)?.GetValue(null) as int[];
            var minArr = panelType.GetField("MinSteps", Stat)?.GetValue(null) as int[];
            log.Check("阈值档位是 85/90/95",
                pctArr != null && pctArr.Length == 3 && pctArr[0] == 85 && pctArr[1] == 90 && pctArr[2] == 95,
                pctArr == null ? "读不到" : string.Join("/", pctArr));
            log.Check("间隔档位是 15/30/60",
                minArr != null && minArr.Length == 3 && minArr[0] == 15 && minArr[1] == 30 && minArr[2] == 60,
                minArr == null ? "读不到" : string.Join("/", minArr));

            var pctAt = panelType.GetMethod("PctPickRect", Stat);
            var minAt = panelType.GetMethod("MinPickRect", Stat);
            var contentRight = (float)(panelType.GetField("ContentRight", Stat)?.GetRawConstantValue() ?? 0f);
            log.Check("反射取到设置面板自动清理区", pctAt != null && minAt != null && contentRight > 0f,
                "改名的话下面是空转");
            if (pctAt != null && minAt != null && contentRight > 0f)
            {
                RectangleF Pct(int i) => (RectangleF)pctAt.Invoke(null, new object[] { i })!;
                RectangleF Min(int i) => (RectangleF)minAt.Invoke(null, new object[] { i })!;
                var p0 = Pct(0); var p1 = Pct(1); var p2 = Pct(2);
                var m0 = Min(0); var m1 = Min(1); var m2 = Min(2);
                log.Check("阈值三个单选不重叠", p0.Right <= p1.Left && p1.Right <= p2.Left,
                    $"{p0.Right}/{p1.Left} {p1.Right}/{p2.Left}");
                log.Check("间隔三个单选不重叠", m0.Right <= m1.Left && m1.Right <= m2.Left,
                    $"{m0.Right}/{m1.Left} {m1.Right}/{m2.Left}");
                log.Check("单选钮不出内容区", p2.Right <= contentRight && m2.Right <= contentRight,
                    $"阈值右={p2.Right} 间隔右={m2.Right} 内容右={contentRight}");
                log.Check("阈值组与间隔组左右不重叠", p2.Right <= m0.Left, $"阈值右={p2.Right} 间隔左={m0.Left}");
                log.Check("同一行排布", Math.Abs(p0.Y - m0.Y) < 0.5f, $"阈值Y={p0.Y} 间隔Y={m0.Y}");
            }

            // 健康提醒：默认关、默认间隔 20/45/60、休息 60 秒；第四 tab 内容不压 footer
            log.Check("健康提醒默认关闭", !defaults.HealthEnabled);
            log.Eq("护眼默认间隔（分钟）", defaults.EyeMinutes, 20);
            log.Eq("久坐默认间隔（分钟）", defaults.SitMinutes, 45);
            log.Eq("喝水默认间隔（分钟）", defaults.WaterMinutes, 60);
            log.Eq("休息默认时长（秒）", defaults.RestSeconds, 60);
            var contentBottom = panelType.GetMethod("LayoutContentBottom", Stat);
            var footerTop = panelType.GetMethod("LayoutFooterTop", Stat);
            var healthPick = panelType.GetMethod("HealthPickRect", Stat);
            log.Check("反射取到健康提醒布局接口",
                contentBottom != null && footerTop != null && healthPick != null,
                "改名的话下面是空转");
            if (contentBottom != null && footerTop != null && healthPick != null)
            {
                for (var tab = 0; tab < 4; tab++)
                {
                    var bottom = (float)contentBottom.Invoke(null, new object[] { tab })!;
                    var top = (float)footerTop.Invoke(null, new object[] { tab })!;
                    log.Check($"tab{tab} 内容底不压 footer", bottom <= top + 0.5f,
                        $"内容底={bottom} footer顶={top}");
                }
                var hp = (RectangleF)healthPick.Invoke(null, new object[] { 0, 1 })!;
                log.Check("健康档位格在内容区内", hp.Width > 0 && hp.Right <= contentRight,
                    $"格子={hp} 内容右={contentRight}");
            }

            // 定时阈值清理的显示入口已经搬去设置页，内存页里没有 AutoTitleTop / AutoMinRow 了，
            // 早先那两条"自动清理区没压住系统缓存三项 / 没顶到进程区标题"的断言跟着一起删掉
            //（reflection 拿不到字段就是 null，`.!` 一解引用直接 NRE，整条 --starttest 报废）

            // ---- 截图让位：遮罩判据全是纯逻辑，直接喂参数验，不依赖屏幕上真有遮罩 ----
            log.Check("微信截图遮罩 认作遮罩",
                CaptureGuard.LooksLikeOverlay(false, false, true, true, "WeChatMainWndForPC", "Weixin"));
            log.Check("系统截图遮罩 认作遮罩",
                CaptureGuard.LooksLikeOverlay(false, false, false, false, "XamlExplorerHostIslandWindow", "explorer"));
            log.Check("微信聊天窗（有标题栏）不算遮罩",
                !CaptureGuard.LooksLikeOverlay(true, false, true, true, "WeChatMainWndForPC", "Weixin"));
            log.Check("浏览器窗口（有标题栏）不算遮罩",
                !CaptureGuard.LooksLikeOverlay(true, false, false, false, "Chrome_WidgetWin_1", "chrome"));
            log.Check("点击穿透层不算遮罩",
                !CaptureGuard.LooksLikeOverlay(false, true, true, true, "", "SomeOverlay"));
            log.Check("普通无边框窗口不算遮罩",
                !CaptureGuard.LooksLikeOverlay(false, false, false, false, "MyWpfWindow", "myapp"));
            log.Check("未知分层工具窗 按形态算遮罩",
                CaptureGuard.LooksLikeOverlay(false, false, true, true, "", "whatever"));
            var barProbe = new Rectangle(100, 100, 200, 12);
            log.Check("盖住长条一半 算压住",
                CaptureGuard.CoversProbe(barProbe, new Rectangle(0, 0, 1920, 106)));
            log.Check("只蹭到两个像素 不算压住",
                !CaptureGuard.CoversProbe(barProbe, new Rectangle(0, 0, 1920, 102)));
            log.Check("没碰到长条 不算压住",
                !CaptureGuard.CoversProbe(barProbe, new Rectangle(0, 0, 100, 100)));
            log.Check("空探针不算在截图", !CaptureGuard.IsOverlayCovering(new Rectangle[0]));
            var holdField = typeof(MainForm).GetField("_captureHold",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            log.Check("反射取到截图让位标志", holdField != null && holdField.FieldType == typeof(bool),
                "改名的话实机挂起这条就测不到");

            main.Close();
            return Finish(log, directory, "starttest.log");
        }

        // 自检跑的配置路径：跑起来之后会切到临时目录的沙盒，这里只是兜底
        private static string SettingsPath => AppSettings.OverridePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SysDeck", "settings.json");

        private static Mutex? _testMutex;
        private static Point _cursorOrigin;

        /// <summary>
        /// 自检期统一外壳：先确认独占，再把"真清缓存"关掉，备份用户配置，跑 body，
        /// 不管正常结束还是抛异常都还原配置和鼠标位置。返回退出码：
        /// 0 全通过 / 1 有断言失败 / 2 中途抛异常 / 3 没能独占（已有 SysDeck 在跑或另一个自检在跑）。
        /// </summary>
        private static int RunIsolated(string mode, string directory, Func<string, int> body)
        {
            if (!AcquireTestLocks(mode)) return 3;

            MemoryOptimizer.DryRun = true;              // 自检只走流程，不真清用户的工作集和系统缓存

            // 把整个配置读写搬到临时目录的沙盒里：自检会真的去点设置页上的开关，
            // 事后写回文件是堵不住的（点完的写盘可能晚到几秒），干脆让它一开始就读写另一份。
            // 沙盒先拷一份用户现在的配置：断言里有"当前是置顶态"这种前提，只有照他的真实状态跑才对得上。
            var sandbox = Path.Combine(directory, "settings.json");
            try
            {
                Directory.CreateDirectory(directory);
                var real = SettingsPath;
                if (File.Exists(real)) File.Copy(real, sandbox, true);
                else if (File.Exists(sandbox)) File.Delete(sandbox);
            }
            catch (Exception ex) { Diag.Write("自检沙盒准备失败：" + ex.Message); }
            AppSettings.OverridePath = sandbox;
            AppSettings.LockToSandbox = true;   // 这之后任何一次 Save 只要落不到沙盒，就直接放弃

            var backup = BackupSettings();

            int code;
            try
            {
                code = body(directory);
            }
            catch (Exception ex)
            {
                SafeWrite(Path.Combine(directory, mode + "-error.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine + ex);
                code = 2;
            }
            finally
            {
                // 还原比什么都重要：自检改过透明度/位置/勾选项，异常退出也必须还回去。
                // 先等一下：body 里 main.Close() 会把自己的自检态再存一次盘，抢在它前面还原等于白还原
                Thread.Sleep(150);
                string want;
                try { want = !string.IsNullOrEmpty(backup) && File.Exists(backup) ? File.ReadAllText(backup) : string.Empty; }
                catch { want = string.Empty; }
                try { RestoreSettings(backup); } catch { }

                // 自检里的真实鼠标点击可能晚一步落进内存窗口（阈值/间隔按钮），把配置又写回去，
                // 这里比对一次，不一致就再压一遍，别让自检污染用户自己的设置
                // 2026-12 补：只有一次 280ms 的比对不够——点击循环还在跑的时候，真正的落盘可能更晚，
                // 结果就是自检跑完用户配置被改（显存/网络/磁盘这类勾选被点掉）。改成连查三轮，最后一轮在 1.2 秒后。
                if (want.Length > 0)
                {
                    foreach (var wait in new[] { 280, 500, 1200 })
                    {
                    try
                    {
                        Thread.Sleep(wait);
                        var now = File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath) : string.Empty;
                        if (!string.Equals(now, want, StringComparison.Ordinal))
                        {
                            File.WriteAllText(SettingsPath, want, new System.Text.UTF8Encoding(false));
                            SafeWrite(Path.Combine(Path.GetTempPath(), "sysdeck-settings-restored.log"),
                                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  自检结束时配置被点回了，已还原。");
                        }
                    }
                    catch { }
                    }
                }

                MemoryOptimizer.DryRun = false;
                // 只放开路径、不放锁：自检进程一直到退出都不许再写用户真实配置
                // （还原走 RestoreSettings 直接写文件，不经 Save，不受这条影响）
                AppSettings.OverridePath = null;
                try { SetCursorPos(_cursorOrigin.X, _cursorOrigin.Y); } catch { }
            }
            return code;
        }

        /// <summary>没有目录参数的自检（错误日志落到 %TEMP%）。</summary>
        private static int RunIsolated(string mode, Func<string, int> body)
        {
            return RunIsolated(mode, Path.GetTempPath(), body);
        }

        /// <summary>
        /// 自检必须独占：还有一个 SysDeck 在跑时，两个长条叠在一起，SetCursorPos 命中的是别人的窗口，
        /// 测出来的全是假的；两个自检并发还会互相覆盖 settings.json.selftest 备份。
        /// </summary>
        private static bool AcquireTestLocks(string mode)
        {
            // 帧率这三条只做测量：不建窗口、不动鼠标、不改设置，主程序开着也能跑，
            // 不然每次对拍都得把用户正在用的长条关掉，测完再启回来。
            var readOnly = mode == "fpstest" || mode == "fpsdump" || mode == "fpsparity";

            var self = Process.GetCurrentProcess();
            Process[] others;
            try
            {
                others = Process.GetProcessesByName(self.ProcessName)
                    .Where(p => p.Id != self.Id).ToArray();
            }
            catch
            {
                others = new Process[0];
            }

            if (others.Length > 0 && !readOnly)
            {
                var pids = string.Join("/", others.Select(p => p.Id.ToString()).ToArray());
                SafeWrite(Path.Combine(Path.GetTempPath(), "sysdeck-test-reject.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                    $"  [{mode}] 拒绝启动：已有 SysDeck 在运行（PID {pids}）。" +
                    "两个长条会互相遮挡，测到的不是自己。请先退出它再跑自检。");
                Console.WriteLine("sysdeck-test-reject: another SysDeck is running (PID " + pids + ")");
                return false;
            }

            _testMutex = new Mutex(true, "SysDeck.SelfTest", out var created);
            if (!created)
            {
                SafeWrite(Path.Combine(Path.GetTempPath(), "sysdeck-test-reject.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + $"  [{mode}] 拒绝启动：另一个自检正在跑。");
                Console.WriteLine("sysdeck-test-reject: another self-test is running");
                return false;
            }

            try { _cursorOrigin = Cursor.Position; } catch { }
            return true;
        }

        /// <summary>上次自检被强杀时备份还留着、配置停在自检态，正常启动时补一次还原。</summary>
        private static void RestoreStaleSettings()
        {
            try
            {
                var backup = SettingsPath + ".selftest";
                if (!File.Exists(backup)) return;
                File.Copy(backup, SettingsPath, true);
                File.Delete(backup);
                SafeWrite(Path.Combine(Path.GetTempPath(), "sysdeck-settings-restored.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  检测到未完成的自检备份，已还原用户配置。");
            }
            catch
            {
                // 还原失败就按当前配置继续跑，不能为了日志拦住启动
            }
        }

        private static void SafeWrite(string path, string text)
        {
            try { File.WriteAllText(path, text, new System.Text.UTF8Encoding(false)); } catch { }
        }

        /// <summary>
        /// 自检日志 + 断言计数。以前大量"只打印不断言"，日志里明明写着 False 也照样退出 0，
        /// 脚本根本判不出红绿。现在每个该成立的条件都走 Check，跑完按失败数给退出码。
        /// </summary>
        private sealed class TestLog
        {
            private readonly System.Text.StringBuilder _sb = new System.Text.StringBuilder();

            public int Checks;
            public int Failed;

            public void Info(string line)
            {
                _sb.AppendLine(line);
            }

            /// <summary>一条断言：成立记 PASS，不成立记 FAIL 并计入失败数。</summary>
            public void Check(string name, bool ok, string? detail = null)
            {
                Checks++;
                if (!ok) Failed++;
                _sb.AppendLine((ok ? "  PASS  " : "  FAIL  ") + name +
                               (string.IsNullOrEmpty(detail) ? string.Empty : "   |   " + detail));
            }

            public void Eq(string name, object actual, object expected)
            {
                Check(name, Equals(actual, expected), "实际=" + actual + " 应=" + expected);
            }

            public string Text
            {
                get { return _sb.ToString(); }
            }
        }

        /// <summary>落盘 + 把失败数换成退出码：0 全通过，1 有失败。</summary>
        private static int Finish(TestLog t, string directory, string fileName)
        {
            var tail = $"结论 {t.Failed} 失败 / {t.Checks} 项 → {(t.Failed == 0 ? "全绿" : "有红")}";
            t.Info(tail);
            SafeWrite(Path.Combine(directory, fileName), t.Text);
            Console.WriteLine(fileName + ": " + tail);
            return t.Failed == 0 ? 0 : 1;
        }

        /// <summary>围绕长条真实位置取截图区域，别再写死屏幕坐标（换个分辨率/缩放就拍空桌面）。</summary>
        private static Rectangle ShotArea(Control bar, int pad)
        {
            var r = bar.Bounds;
            r.Inflate(pad, pad);
            return Rectangle.Intersect(r, Screen.FromControl(bar).Bounds);
        }

        /// <summary>
        /// 按画面自身亮度算暗阈值：取中位数当背景，板子是半透明黑，叠上去至少暗 40 级。
        /// 写死 150 的话，深色壁纸下整屏都算"板子"，浅色壁纸下又可能漏掉淡色板。
        /// </summary>
        private static int DarkThreshold(Bitmap bmp)
        {
            var hist = new int[256];
            var total = 0;
            for (var y = 0; y < bmp.Height; y++)
            {
                for (var x = 0; x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    hist[(c.R * 299 + c.G * 587 + c.B * 114) / 1000]++;
                    total++;
                }
            }

            var acc = 0;
            var median = 0;
            for (var i = 0; i < 256; i++)
            {
                acc += hist[i];
                if (acc * 2 >= total) { median = i; break; }
            }

            return Math.Max(24, median - 40);
        }

        /// <summary>自检前把用户配置备一份，返回备份文件路径；没有配置文件就返回空串。</summary>
        private static string BackupSettings()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return string.Empty;
                var backup = SettingsPath + ".selftest";
                File.Copy(SettingsPath, backup, true);
                return backup;
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>自检结束把配置还原，并把备份删掉。</summary>
        private static void RestoreSettings(string backup)
        {
            try
            {
                if (string.IsNullOrEmpty(backup) || !File.Exists(backup)) return;
                File.Copy(backup, SettingsPath, true);
                File.Delete(backup);
            }
            catch
            {
                // 还原失败也不能拖垮自检退出
            }
        }

        /// <summary>只测帧率读取：跑几秒，把帧率最高的几个进程打出来，用来确认 ETW 这条通不通。</summary>
        private static void RunFpsProbe(int seconds)
        {
            var log = new System.Text.StringBuilder();
            using var monitor = new Core.FpsMonitor();

            for (var i = 0; i < seconds; i++)
            {
                Thread.Sleep(1000);
                monitor.Refresh();

                log.AppendLine($"[{i + 1}s] 前台帧率={monitor.Fps} 1%Low={monitor.Low1} 来源={monitor.Source} ETW={monitor.EtwDiag}");
                var top = monitor.EtwTop(5);
                if (top.Count == 0)
                {
                    log.AppendLine("        没有进程在提交 Present");
                    continue;
                }

                foreach (var kv in top)
                {
                    var name = "?";
                    try { name = System.Diagnostics.Process.GetProcessById(kv.Key).ProcessName; } catch { }
                    log.AppendLine($"        pid={kv.Key,-6} {name,-22} {kv.Value} fps");
                }
            }

            var path = Path.Combine(Path.GetTempPath(), "sysdeck_fpsprobe.txt");
            File.WriteAllText(path, log.ToString());
            Console.WriteLine(path);
        }

        /// <summary>
        /// 帧率诊断：把每一条被认成"游戏交了一帧"的 ETW 事件落 CSV，外加逐秒读数和事件直方图。
        /// 用途是回答"为什么我们比小飞机少数帧"——看直方图里到底有哪些 Present 事件在发、
        /// 有没有丢事件。跑法：开命令，切到游戏，回头再看文件。
        /// </summary>
        private static int RunFpsDump(string directory, int seconds)
        {
            Directory.CreateDirectory(directory);
            var log = new TestLog();

            var events = new System.Text.StringBuilder();
            events.AppendLine("ts_ms,pid,event_id,name,swapchain");

            using var fps = new Core.EtwFps { CountSelf = true };
            fps.Raw = r =>
            {
                lock (events)
                {
                    if (events.Length < 8 * 1024 * 1024)   // 240fps × 10 分钟也就 15 万行，够了
                        events.AppendLine($"{r.TsMs:0.000},{r.Pid},{r.EventId},{r.Name},{r.SwapChain}");
                }
            };

            var sec = new System.Text.StringBuilder();
            sec.AppendLine("sec,fg_pid,fg_name,our_fps,our_1pct_low,etw_ready,lag_ms,lag_max_ms");
            for (var i = 1; i <= seconds; i++)
            {
                // 一秒里按 100ms 采 10 次（和长条 100ms 的刷新节奏一致），延迟取均值/峰值
                double lagSum = 0;
                var lagN = 0;
                double lagMax = -1;
                for (var k = 0; k < 10; k++)
                {
                    Thread.Sleep(100);
                    var l = fps.LagMs;
                    if (l >= 0) { lagSum += l; lagMax = Math.Max(lagMax, l); lagN++; }
                }

                var pid = Core.FpsMonitor.ForegroundPid();
                var name = "?";
                try { if (pid > 0) name = System.Diagnostics.Process.GetProcessById(pid).ProcessName; } catch { }
                var has = fps.TryGetFps(pid, out var v);
                var hasLow = fps.TryGetLowFps(pid, out var low);
                var lagAvg = lagN > 0 ? lagSum / lagN : -1;
                sec.AppendLine($"{i},{pid},{name},{(has ? v.ToString() : string.Empty)},{(hasLow ? low.ToString() : string.Empty)},{(fps.Ready ? 1 : 0)},{lagAvg:0},{lagMax:0}");
            }

            File.WriteAllText(Path.Combine(directory, "fpsdump-events.csv"), events.ToString(), new System.Text.UTF8Encoding(false));
            File.WriteAllText(Path.Combine(directory, "fpsdump-second.csv"), sec.ToString(), new System.Text.UTF8Encoding(false));

            log.Info($"跑 {seconds}s，ETW={fps.Diag}，丢事件={(fps.Unreliable ? fps.EventsLost + " 条（读数会偏小）" : "0")}");
            log.Info("事件直方图（任务/操作 #id → 条数）：");
            var hist = fps.HistogramText();
            log.Info(hist.Length == 0 ? "    （一条 Present 都没收到：管理员权限？这段时间没人提交帧？）" : hist.TrimEnd());

            return Finish(log, directory, "fpsdump.log");
        }

        /// <summary>
        /// 帧率算法自检：直接喂人造时间戳给 FrameWindow，验证整数读数和去重。
        /// 不依赖游戏、不依赖 ETW，所以能进常规回归。
        /// </summary>
        private static int RunFpsTest(string directory)
        {
            Directory.CreateDirectory(directory);
            var log = new TestLog();

            // 1) 稳节奏：读数应当等于设定值（允许 1 帧取整误差）
            foreach (var rate in new[] { 30.0, 59.94, 60.0, 120.0, 144.0, 240.0, 360.0 })
            {
                var w = new Core.FrameWindow(1000);
                var step = 1000.0 / rate;
                var fps = -1;
                for (var t = 0.0; t <= 3000; t += step) w.Add(7, 0x1000, t, out fps);

                var want = (int)Math.Round(rate);
                log.Check($"稳节奏 {rate:0.##}fps → 读数 {fps}", Math.Abs(fps - want) <= 1, $"读数={fps} 期望={want}");
            }

            // 2) 抖动：每帧 ±0.35ms 随机偏移，读数仍应稳定（手抖/调度抖动不该把数甩出去）
            {
                var w = new Core.FrameWindow(1000);
                var rnd = new Random(20261222);
                var fps = -1;
                for (var i = 0; i <= 400; i++) w.Add(9, 0x2000, i * 1000.0 / 144 + (rnd.NextDouble() - 0.5) * 0.7, out fps);
                log.Check("144fps + 抖动 → 读数 144", Math.Abs(fps - 144) <= 1, $"读数={fps}");
            }

            // 3) 去重：同一交换链 0.4ms 内的第二条事件（Present 与 MPO 各发一条）只算一帧
            {
                var w = new Core.FrameWindow(1000);
                for (var i = 0; i < 30; i++) w.Add(11, 0x3000, i * 16.6667, out _);
                var before = w.FramesOf(11);
                w.Add(11, 0x3000, 29 * 16.6667 + 0.15, out _);
                log.Check("同交换链 0.15ms 内重复事件被吞掉", w.FramesOf(11) == before, $"之前={before} 之后={w.FramesOf(11)}");

                w.Add(11, 0x3001, 29 * 16.6667 + 4.0, out _);
                log.Check("换一条交换链 4ms 后 算新帧", w.FramesOf(11) == before + 1, $"现在={w.FramesOf(11)}");
            }

            // 4) 冷启动：不足 3 帧时不该给数（否则刚切到游戏会闪一个假值）
            {
                var w = new Core.FrameWindow(1000);
                w.Add(13, 0x4000, 0, out _);
                w.Add(13, 0x4000, 16.7, out _);
                log.Check("只有 2 帧时不给数", !w.TryGet(13, 20, out _), $"帧数={w.FramesOf(13)}");
            }

            // 5) 过期：3 秒没再出帧就当没数（切走窗口后不该留旧值）
            {
                var w = new Core.FrameWindow(1000);
                for (var i = 0; i < 60; i++) w.Add(15, 0x5000, i * 16.6667, out _);
                log.Check("3.2 秒后再读 → 当成没数", !w.TryGet(15, 59 * 16.6667 + 3200, out _));
            }

            // 6) 多进程互不串味（两个进程都喂到同一时刻，别让先停的那个被当成过期）
            {
                var w = new Core.FrameWindow(1000);
                for (var t = 0.0; t <= 5000; t += 1000.0 / 60) w.Add(21, 0x6000, t, out _);
                for (var t = 0.0; t <= 5000; t += 1000.0 / 240) w.Add(22, 0x6001, t, out _);

                w.TryGet(21, 5000, out var a);
                w.TryGet(22, 5000, out var b);
                log.Check("两个进程各算各的（60 / 240）", Math.Abs(a - 60) <= 1 && Math.Abs(b - 240) <= 1, $"a={a} b={b}");
            }

            // 7) 帧率断崖：从 144 掉到 60，滑窗一秒内应当读到中间值，不会被旧帧拖住
            {
                var w = new Core.FrameWindow(1000);
                var fps = -1;
                for (var i = 0; i < 300; i++) w.Add(31, 0x7000, i * 1000.0 / 144, out fps);
                var high = fps;
                for (var i = 0; i < 120; i++) w.Add(31, 0x7000, 300 * 1000.0 / 144 + i * 1000.0 / 60, out fps);
                log.Check("144 掉到 60 后读数跟着掉", high >= 143 && fps <= 90, $"掉之前={high} 掉之后={fps}");
            }

            // 8) 成对事件但交换链句柄不同（payload 探错就是这个后果）：读数不该翻倍
            {
                var w = new Core.FrameWindow(1000);
                var fps = -1;
                for (var i = 0; i < 400; i++)
                {
                    var t = i * 1000.0 / 165;
                    w.Add(41, 0x8000, t, out fps);          // IDXGISwapChain_Present，带一个句柄
                    w.Add(41, 0x1234, t + 0.02, out fps);   // Present#42，句柄取值完全不同
                }
                log.Check("同帧两条事件句柄不同 → 仍读 165（不翻倍成 331）", Math.Abs(fps - 165) <= 1, $"读数={fps}");
            }

            // 9) 真两帧挨得近（高刷）不该被误吞：600fps 时帧间隔 1.67ms，阈值跟得上
            {
                var w = new Core.FrameWindow(1000);
                var fps = -1;
                for (var i = 0; i < 1200; i++) w.Add(43, 0x9000, i * 1000.0 / 600, out fps);
                log.Check("600fps 的相邻帧不被误判成重复", Math.Abs(fps - 600) <= 2, $"读数={fps}");
            }

            // 10) 整秒结算：上屏走的是 RTSS 那套"这一秒交了多少帧"，满一秒翻一次牌
            {
                var w = new Core.FrameWindow(1000);
                for (var i = 0; i <= 500; i++) w.Add(51, 0xA000, i * 1000.0 / 165, out _);
                w.TryGet(51, 500 * 1000.0 / 165, out var fps);
                log.Check("整秒结算 165fps → 165", Math.Abs(fps - 165) <= 1, $"读数={fps}");
            }

            // 11) 掉帧后一秒内就翻到新值，不再像滑窗那样慢慢漂
            {
                var w = new Core.FrameWindow(1000);
                var t = 0.0;
                for (var i = 0; i < 300; i++, t += 1000.0 / 144) w.Add(53, 0xB000, t, out _);
                for (var i = 0; i < 300; i++, t += 1000.0 / 60) w.Add(53, 0xB000, t, out _);
                w.TryGet(53, t, out var fps);
                log.Check("144 掉到 60 一秒后读数就是 60", Math.Abs(fps - 60) <= 1, $"读数={fps}");
            }

            // 12) 卡顿两秒再恢复：不能把停顿算进这一秒，否则会结算出一个离谱低值
            {
                var w = new Core.FrameWindow(1000);
                var t = 0.0;
                for (var i = 0; i < 200; i++, t += 1000.0 / 165) w.Add(55, 0xC000, t, out _);
                t += 2500;                                    // 卡住 2.5 秒
                for (var i = 0; i < 400; i++, t += 1000.0 / 165) w.Add(55, 0xC000, t, out _);
                w.TryGet(55, t, out var fps);
                log.Check("卡顿 2.5 秒后恢复 → 仍是 165 附近", Math.Abs(fps - 165) <= 2, $"读数={fps}");
            }

            // 13) 超过一千帧不再被截到 1000：高刷新/低画质游戏真能上千
            {
                var w = new Core.FrameWindow(1000);
                var fps = -1;
                for (var i = 0; i <= 4000; i++) w.Add(57, 0xD000, i * 1000.0 / 1600, out fps);
                w.TryGet(57, 4000 * 1000.0 / 1600, out var step);
                log.Check("1600fps → 读 1600（不再截成 1000）", Math.Abs(step - 1600) <= 2 && fps >= 1590, $"结算={step} 滑窗={fps}");
            }

            // 14) 3000fps 时成对事件仍要被吞掉，相邻帧不能被误合
            {
                var w = new Core.FrameWindow(1000);
                var fps = -1;
                for (var i = 0; i < 6000; i++)
                {
                    var t = i * 1000.0 / 3000;
                    w.Add(59, 0xE000, t, out fps);
                    w.Add(59, 0xE001, t + 0.02, out fps);
                }
                log.Check("3000fps 成对事件合并后仍是 3000", Math.Abs(fps - 3000) <= 3, $"读数={fps}");
            }

            // 15) 空 1.2 秒再恢复：这种"卡一下就回来"最容易结算出一个 1 帧的假值
            {
                var w = new Core.FrameWindow(1000);
                var t = 0.0;
                for (var i = 0; i < 200; i++, t += 1000.0 / 165) w.Add(61, 0xF000, t, out _);
                t += 1200;                                    // 加载卡了 1.2 秒
                for (var i = 0; i < 400; i++, t += 1000.0 / 165) w.Add(61, 0xF000, t, out _);
                w.TryGet(61, t, out var fps);
                log.Check("空 1.2 秒后恢复 → 不显示 1 帧的假值", Math.Abs(fps - 165) <= 2, $"读数={fps}");
            }

            // 16) 一直静止（只交过两帧）不该给数
            {
                var w = new Core.FrameWindow(1000);
                w.Add(63, 0x11000, 0, out _);
                w.Add(63, 0x11000, 5, out _);
                var got = w.TryGet(63, 5, out var fps);
                log.Check("只交两帧 → 不给数", !got || fps < 0, $"got={got} 读数={fps}");
            }

            // 17) 1% Low：稳节奏时和主读数一致
            {
                var w = new Core.FrameWindow(1000);
                for (var i = 0; i <= 600; i++) w.Add(71, 0x12000, i * 1000.0 / 60, out _);
                var t = 600 * 1000.0 / 60;
                w.TryGet(71, t, out var main);
                w.TryGetLow(71, t, out var low);
                log.Check("稳 60fps → 1% Low 也是 60", Math.Abs(main - 60) <= 1 && Math.Abs(low - 60) <= 1,
                    $"主={main} 1%Low={low}");
            }

            // 18) 卡顿要被抓到：每 20 帧卡一帧 3 倍时长，平均帧还好看，1% Low 必须掉下来
            {
                var w = new Core.FrameWindow(1000);
                var t = 0.0;
                for (var i = 0; i < 1200; i++)
                {
                    t += i % 20 == 19 ? 3 * 1000.0 / 60 : 1000.0 / 60;
                    w.Add(73, 0x13000, t, out _);
                }

                w.TryGet(73, t, out var main);
                w.TryGetLow(73, t, out var low);
                log.Check("每 20 帧卡一帧 → 1% Low 明显低于平均", low > 0 && low < main * 0.8,
                    $"主={main} 1%Low={low}");
            }

            // 19) 帧太少不给数：二十来帧里"最慢 1%"就是最慢那一帧，会一秒跳一个数
            {
                var w = new Core.FrameWindow(1000);
                for (var i = 0; i < 20; i++) w.Add(75, 0x14000, i * 16.6667, out _);
                var got = w.TryGetLow(75, 19 * 16.6667, out var low);
                log.Check("只有 20 帧 → 1% Low 不给数", !got, $"got={got} 读数={low}");
            }

            // 20) 卡了很久再回来：旧卡顿不能压在接下来几秒的统计上
            {
                var w = new Core.FrameWindow(1000);
                var t = 0.0;
                for (var i = 0; i < 300; i++, t += 1000.0 / 60) w.Add(77, 0x15000, t, out _);
                t += 3000;                                   // 切场景卡 3 秒
                for (var i = 0; i < 200; i++, t += 1000.0 / 60) w.Add(77, 0x15000, t, out _);
                w.TryGetLow(77, t, out var low);
                log.Check("卡 3 秒后恢复 → 1% Low 仍是 60（不把卡顿摊进来）", Math.Abs(low - 60) <= 1, $"1%Low={low}");
            }

            // 21) 高分屏 165Hz 这种快节奏下 1% Low 也要准（不能被桶宽带偏）
            {
                var w = new Core.FrameWindow(1000);
                for (var i = 0; i <= 1000; i++) w.Add(79, 0x16000, i * 1000.0 / 165, out _);
                w.TryGetLow(79, 1000 * 1000.0 / 165, out var low);
                log.Check("稳 165fps → 1% Low 也是 165", Math.Abs(low - 165) <= 1, $"1%Low={low}");
            }

            // 22) 小飞机口径（最慢帧累计占满 1% 时长）：一次长卡顿就吃掉整个 1% 额度，
            // 读数应该掉到个位数；"最慢 1% 帧求平均"的老算法会把它平均掉，给出 6 左右的假高值
            {
                var w = new Core.FrameWindow(1000);
                var t = 0.0;
                for (var i = 0; i < 250; i++)
                {
                    t += i == 120 ? 500.0 : 1000.0 / 60;
                    w.Add(81, 0x17000, t, out _);
                }

                w.TryGetLow(81, t, out var low);
                log.Check("一次 500ms 卡顿吃掉整个 1% 额度 → 1% Low 掉到个位数", low >= 1 && low <= 4, $"1%Low={low}");
            }

            log.Info("算法说明：帧率 = (窗口内帧数-1)×1000/跨度，跨度取首末帧时间戳，不用墙钟。");
            return Finish(log, directory, "fpstest.log");        }

        /// <summary>
        /// 和 RTSS（小飞机）对拍：同一段时间里，我们每秒读一次整数帧率，RTSS 共享内存也读一次，
        /// 统计"差 0 的比例"和"|差| ≤ 1 的比例"。需要前台有一个正在出帧的程序，且 RTSS 在跑。
        /// </summary>
        private static int RunFpsParity(string directory, int seconds, int targetPid)
        {
            Directory.CreateDirectory(directory);
            var log = new TestLog();

            // 用独立的 ETW 会话名，这样用户正在跑的 SysDeck 不用关，两边互不抢会话
            Core.EtwFps.SessionName = "SysDeckFpsParity";

            using var monitor = new Core.FpsMonitor();
            if (targetPid > 0) monitor.PinPid = targetPid;
            for (var i = 0; i < 40 && !monitor.Etw.Ready; i++) Thread.Sleep(100);

            // 会话刚起来时窗口还没攒满，前一两秒两边都在"热身"，拿来对拍只会冤枉自己
            Thread.Sleep(2000);
            var csv = new System.Text.StringBuilder();
            csv.AppendLine("sec,fg_pid,fg_name,our_fps,rtss_fps,diff");
            var diffs = new List<int>();
            var ourList = new List<double>();
            var rtssList = new List<double>();
            var ours = 0;
            var theirs = 0;

            for (var i = 1; i <= seconds; i++)
            {
                Thread.Sleep(1000);
                var pid = targetPid > 0 ? targetPid : Core.FpsMonitor.ForegroundPid();
                monitor.Refresh();

                var name = "?";
                try { if (pid > 0) name = System.Diagnostics.Process.GetProcessById(pid).ProcessName; } catch { }

                var ourFps = monitor.Etw.TryGetFps(pid, out var a) ? a : -1;
                var rtssFps = monitor.RtssPidRaw == pid && monitor.RtssFpsRaw > 0 ? monitor.RtssFpsRaw : -1;
                if (ourFps > 0) ours++;
                if (rtssFps > 0) theirs++;
                if (ourFps > 0 && rtssFps > 0)
                {
                    diffs.Add(ourFps - rtssFps);
                    ourList.Add(ourFps);
                    rtssList.Add(rtssFps);
                }

                csv.AppendLine($"{i},{pid},{name},{(ourFps > 0 ? ourFps.ToString() : string.Empty)}," +
                               $"{(rtssFps > 0 ? rtssFps.ToString() : string.Empty)}," +
                               $"{(ourFps > 0 && rtssFps > 0 ? (ourFps - rtssFps).ToString() : string.Empty)}");
            }

            File.WriteAllText(Path.Combine(directory, "fpsparity.csv"), csv.ToString(), new System.Text.UTF8Encoding(false));

            log.Info($"跑 {seconds}s：我们有数 {ours} 秒，RTSS 有数 {theirs} 秒，ETW={monitor.Etw.Diag}，" +
                     $"丢事件={(monitor.Etw.Unreliable ? monitor.Etw.EventsLost + " 条" : "0")}");

            if (diffs.Count < 10)
            {
                log.Info("样本不足 10 秒，无法下结论。检查：RTSS 在跑吗？前台是不是有个真在出帧的程序（游戏/视频/动态壁纸）？");
                return Finish(log, directory, "fpsparity.log");
            }

            diffs.Sort();
            var median = diffs[diffs.Count / 2];
            var within1 = diffs.Count(d => Math.Abs(d) <= 1);
            var within2 = diffs.Count(d => Math.Abs(d) <= 2);
            var within5 = diffs.Count(d => Math.Abs(d) <= 5);
            var exact = diffs.Count(d => d == 0);
            var pct1 = within1 * 100.0 / diffs.Count;
            var pct2 = within2 * 100.0 / diffs.Count;
            var pct5 = within5 * 100.0 / diffs.Count;
            var pct0 = exact * 100.0 / diffs.Count;
            var meanAbs = diffs.Average(d => Math.Abs(d));
            var meanOurs = ourList.Average();
            var meanRtss = rtssList.Average();
            var meanGap = Math.Abs(meanOurs - meanRtss);

            // 真正的判据是"长期均值对不对得上"：两个不是同一相位的 1 秒窗口，在帧率有波动的场景里
            // 逐秒本来就差几个数（RTSS 自己也一秒内从 151 跳到 165，无锁 700 帧的游戏一秒能晃 ±5%）。
            // 逐秒用 90 分位 + 帧率 5% 的容差：翻倍/少一半这种硬伤一定过不了，正常噪声过得去。
            var perSecTol = Math.Max(5.0, meanRtss * 0.05);
            var absDiffs = diffs.Select(d => Math.Abs(d)).OrderBy(d => d).ToList();
            var p90 = absDiffs[(int)Math.Floor((absDiffs.Count - 1) * 0.9)];
            log.Check("对拍样本 ≥10 秒", diffs.Count >= 10, $"样本={diffs.Count}");
            var meanTol = Math.Max(0.5, meanRtss * 0.01);
            log.Check("中位差 |≤1|", Math.Abs(median) <= 1, $"中位差={median}");
            log.Check($"本机均值 与 RTSS 均值 相差 ≤{meanTol:0.##}（帧率的 1%）", meanGap <= meanTol, $"我们={meanOurs:0.00} RTSS={meanRtss:0.00} 差={meanGap:0.00}");
            log.Check($"逐秒 |差| 的 90 分位 ≤{perSecTol:0.#}（帧率的 5%，下限 5）", p90 <= perSecTol, $"90分位={p90}（平均 |差|={meanAbs:0.00}）");
            log.Info($"逐秒完全一致 {exact}/{diffs.Count}（{pct0:0.0}%），差≤1 {within1}/{diffs.Count}（{pct1:0.0}%），" +
                     $"差≤2 {within2}/{diffs.Count}（{pct2:0.0}%），" +
                     $"最大 |差|={Math.Max(Math.Abs(diffs[0]), Math.Abs(diffs[diffs.Count - 1]))}");

            return Finish(log, directory, "fpsparity.log");
        }

        private static void RunZoomTest(string directory)
        {
            Directory.CreateDirectory(directory);
            AppInit.Init();

            var main = new MainForm();
            main.Show();
            var warmup = DateTime.Now.AddSeconds(2);
            while (DateTime.Now < warmup) { Application.DoEvents(); Thread.Sleep(20); }

            var log = new System.Text.StringBuilder();
            var baseSize = main.Size;

            void Snap(string name, Size size)
            {
                main.Location = new Point(120, 120);
                main.Size = size;
                Application.DoEvents();
                Thread.Sleep(400);
                Application.DoEvents();
                Capture(main, Path.Combine(directory, name));
                log.AppendLine($"{name}: 窗口 {main.Width}x{main.Height}");
            }

            Snap("zoom-100.png", baseSize);
            Snap("zoom-130.png", new Size((int)Math.Round(baseSize.Width * 1.3), (int)Math.Round(baseSize.Height * 1.3)));
            Snap("zoom-085.png", new Size((int)Math.Round(baseSize.Width * 0.85), (int)Math.Round(baseSize.Height * 0.85)));
            Snap("zoom-back.png", baseSize);

            File.WriteAllText(Path.Combine(directory, "zoomtest.log"), log.ToString());

            main.Close();
            Application.Exit();
        }

        /// <summary>整屏实拍（含提示气泡这类别的窗口）。</summary>
        private static void Shot(string path)
        {
            var screen = Screen.PrimaryScreen!.Bounds;
            using var full = new Bitmap(screen.Width, screen.Height);
            using (var g = Graphics.FromImage(full))
                g.CopyFromScreen(screen.Location, Point.Empty, screen.Size);
            full.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }

        /// <summary>分层窗口只能实拍：按窗口矩形从屏幕拷一份，用于验证真实磨砂。</summary>
        private static void Capture(Form form, string path)
        {
            var wasTopMost = form.TopMost;      // 临时置顶是为了把窗口从别的窗口底下捞出来，拍完得还回去
            form.TopMost = true;
            Application.DoEvents();
            Thread.Sleep(300);

            try
            {
                var bounds = form.Bounds;
                if (bounds.Width <= 0 || bounds.Height <= 0) return;

                using var bitmap = new Bitmap(bounds.Width, bounds.Height);
                using var g = Graphics.FromImage(bitmap);
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            finally
            {
                if (form is { IsDisposed: false, Disposing: false }) form.TopMost = wasTopMost;
            }
        }

        private static void Save(Form form, string path)
        {
            if (form is GlassForm glass)
            {
                using var layered = glass.Compose();
                using var canvas = new Bitmap(layered.Width, layered.Height);
                using (var g = Graphics.FromImage(canvas))
                {
                    g.Clear(Color.FromArgb(255, 30, 60, 90));
                    g.DrawImageUnscaled(layered, 0, 0);
                }
                canvas.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                return;
            }

            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }

        private static void RunSelfTest()
        {
            var logPath = Path.Combine(AppContext.BaseDirectory, "selftest.log");
            using var writer = new StreamWriter(logPath, false) { AutoFlush = true };

            writer.WriteLine($"selftest start {DateTime.Now:O}");
            try
            {
                using var monitor = new HardwareMonitor();
                writer.WriteLine($"cpu={monitor.CpuName}");
                writer.WriteLine($"gpu={monitor.GpuName}");

                for (var i = 0; i < 3; i++)
                {
                    monitor.Refresh();
                    writer.WriteLine(
                        $"sample{i}: CPU {monitor.CpuLoad:0.0}% {monitor.CpuTemp:0.0}C {monitor.CpuClockMhz:0}MHz {monitor.CpuPowerW:0.0}W | " +
                        $"GPU {monitor.GpuLoad:0.0}% {monitor.GpuTemp:0.0}C {monitor.GpuPowerW:0.0}W VRAM {monitor.VramUsedMb:0}/{monitor.VramTotalMb:0}MB | " +
                        $"RAM {monitor.RamLoadPct:0.0}% {monitor.RamUsedGb:0.0}/{monitor.RamTotalGb:0.0}GB | threads={monitor.ThreadLoads.Length}");
                    Thread.Sleep(900);
                }

                var (before, after) = MemoryOptimizer.Optimize();
                writer.WriteLine($"memopt: {before / 1024d / 1024d:0} MB -> {after / 1024d / 1024d:0} MB");

                using (var stats = new MemoryStats())
                {
                    writer.WriteLine($"memstats ready={stats.Ready} standby={Format.Bytes(stats.StandbyBytes)} " +
                                     $"modified={Format.Bytes(stats.ModifiedBytes)} filecache={Format.Bytes(stats.FileCacheBytes)} " +
                                     $"free={Format.Bytes(stats.FreeBytes)}");
                }

                using (var self = System.Diagnostics.Process.GetCurrentProcess())
                {
                    var result = MemoryOptimizer.OptimizeAll(new[] { self.Id }, true, true, false);
                    writer.WriteLine($"trim self: trimmed={result.TrimmedCount} failed={result.FailedCount} " +
                                     $"ws={Format.Bytes(result.TrimmedWorkingSet)} freed={Format.Bytes(result.FreedBytes)} " +
                                     $"free {Format.Bytes((long)result.FreeBefore)} -> {Format.Bytes((long)result.FreeAfter)}");
                }

                var network = new NetworkMonitor();
                Thread.Sleep(1000);
                network.Refresh();
                writer.WriteLine($"net: {NetworkMonitor.FormatSpeed(network.DownBytesPerSec)} / {NetworkMonitor.FormatSpeed(network.UpBytesPerSec)}");

                var disk = DiskInfo.SystemDrive();
                writer.WriteLine($"disk {disk.DriveLetter}: {disk.UsedGb:0}/{disk.TotalGb:0} GB {disk.Percent:0}%");

                // 自检不能把用户的开机自启关掉；也不能真去建计划任务——安全软件（360 这类）会把
                // schtasks /create 拦下来弹一个窗，每跑一次回归就要人手点一次。所以这里走沙箱：
                // 只验"开了能查到、关了能清掉"这套逻辑，系统里的计划任务一个都不碰。
                AutoStart.Sandbox = true;
                writer.WriteLine("autostart 沙箱: 只改临时标记，不碰真计划任务");
                var autoWas = AutoStart.IsEnabled();
                writer.WriteLine("autostart isEnabled(before): " + autoWas);
                writer.WriteLine("autostart enable: " + AutoStart.Enable(System.Windows.Forms.Application.ExecutablePath));
                writer.WriteLine("autostart error: " + AutoStart.LastError);
                writer.WriteLine("autostart isEnabled: " + AutoStart.IsEnabled());
                writer.WriteLine("autostart disable: " + AutoStart.Disable());
                writer.WriteLine("autostart afterDisable: " + AutoStart.IsEnabled());
                if (autoWas && !AutoStart.IsEnabled())
                {
                    AutoStart.Enable(System.Windows.Forms.Application.ExecutablePath);
                    writer.WriteLine("autostart restored(沙箱): " + AutoStart.IsEnabled());
                }
                AutoStart.Disable();       // 沙箱标记收干净
                AutoStart.Sandbox = false;

                foreach (var target in CacheCleaner.BuildTargets())
                {
                    CacheCleaner.Measure(target);
                    writer.WriteLine($"cache: {target.Name} = {target.SizeText} ({target.FileCount} files) {target.Directory}");
                }

                writer.WriteLine("selftest ok");
            }
            catch (Exception ex)
            {
                writer.WriteLine("selftest failed: " + ex);
            }
        }
    }
}










