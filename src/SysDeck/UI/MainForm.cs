using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SysDeck.Core;
namespace SysDeck.UI{
     public sealed class MainForm : GlassForm {
         /// <summary>当前版本号：直接取程序集版本，不再另外维护一个常量（旧常量一直停在 0.1.9）。</summary>
         public static string AppVersion => Updater.VersionText;
         private const int LogicalWidth = 300;
         private const float TitleHeight = 34f;
         private const float RingCenterY = 72f;
         private const float RingRadius = 32f;
         private const float InfoTop = 128f;
         private const float ButtonTop = 152f;
         private const float ButtonH = 38f;
         private const float SectionHeight = 44f;
         // 旧明细页留下的常量（历史快照代码还在用）        
        private const float ButtonsHeight = 30f;
         private const float ThreadStripHeight = 16f;
         /// <summary>拖到工作区底边这个距离之内松手，就收成任务栏里的小球。</summary>
         private const int DropToBallTolerancePx = 14;
         private readonly AppSettings _settings;
         private readonly NetworkMonitor _network = new();
         private readonly FpsMonitor _fps = new();
         private readonly LatencyMonitor _latency = new();
         private readonly System.Windows.Forms.Timer _timer;
         private readonly NotifyIcon _tray;
         private readonly ContextMenuStrip _trayMenu;
         private readonly RectangleF[] _hotRects = new RectangleF[5];
         private const int HotMin = 0;
         private const int HotGear = 1;
         private const int HotMem = 2;
         private const int HotCache = 3;
         private const int HotBoost = 4;
         private int _hoverHot = -1;
         private int _pressHot = -1;
         private readonly Font _fTitle = new("Noto Sans SC Medium", 10.4f, FontStyle.Bold);
         private readonly Font _fHint = new("Noto Sans SC Medium", 7.8f);
         private readonly Font _fSmall = new("Noto Sans SC Light", 8f);
         private readonly Font _fLabel = new("Noto Sans SC", 9.5f, FontStyle.Bold);
         private readonly Font _fDetail = new("Noto Sans SC", 7.9f);
         private readonly Font _fRing = new("Noto Sans SC Medium", 12.6f, FontStyle.Bold);
         private readonly Font _fSub = new("Noto Sans SC", 9.2f, FontStyle.Bold);
         private readonly Font _fInfo = new("Noto Sans SC", 8.7f);
         private readonly Font _fButton = ButtonFonts.Get(8.8f);
         // 白霜玻璃上要压得住的三种颜色：比深色版深一档，浅底上才看得清        
        private static readonly Color CpuColor = Color.FromArgb(34, 142, 205);
         private static readonly Color RamColor = Color.FromArgb(214, 82, 132);
         private static readonly Color GpuColor = Color.FromArgb(122, 98, 180);
         private volatile HardwareMonitor? _monitor;
         // 读数线程：驱动刷新一次 180ms 上下、网卡统计一次 13ms，这些放 UI 线程就是
         // "鼠标在菜单上滑，每隔固定时间卡一下"。重活全部挪到这条后台线程，界面只取结果画图。
         private Thread? _readerThread;
         private volatile bool _readerStop = true;
         private readonly object _monitorGate = new object();
         private float _scaleBase = 1f;
         /// <summary>主页面自己画深色底板（和小长条、详情面板同一套），不用基类那层白霜玻璃。</summary>
         protected override bool DrawPlate => true;
        /// <summary>底板颜色跟着主题走（毛玻璃 / 暗夜 / 暖砂）。</summary>
        protected override bool Themed => true;
         // 主页面就是一块白霜玻璃，和 0.2.1 那版一个质感        
        /// <summary>逻辑→物理的缩放；用户拖边缩放时整块界面等比放大缩小。</summary>
         private float _scale => _scaleBase * Zoom;
         private bool _dragging;
         private Point _dragOffset;
         private Point _dragStartLocation;
         private bool _dragMoved;
         private Rectangle _expanded;
         private IslandPanel? _island;
         private readonly DateTime _appStarted;
         private BallForm? _ball;
         private MiniBar? _mini;
         /// <summary>游戏（全屏）检测：命中时把长条切成竖排 OSD 样式。</summary>
         private readonly GameWatcher _game;
         /// <summary>健康提醒引擎：挂在 3 秒采样 tick 上，全屏休息/空闲重置/合并都在里面。</summary>
         private readonly HealthEngine _health;
         private DetailForm? _detailForm;
         private MemoryForm? _memoryForm;
         private CacheForm? _cacheForm;
         /// <summary>正常启动直接进小长条形态，主页面不亮一帧。</summary>
         private readonly bool _startInMini;
         private string _status = string.Empty;
         private DiskUsage _disk;
         /// <summary>传感器就绪前每 500ms 用快速读数刷一次，避免数字停在"--"。</summary>
         private System.Windows.Forms.Timer? _warmTimer;
         /// <summary>球展开成主窗后，盯着前台窗口：点到别的程序就收回球。</summary>
         private System.Windows.Forms.Timer? _clickPoll;
         private bool _leftDownPrev;
         private bool _rightDownPrev;
         private DateTime _expandGraceUntil = DateTime.MinValue;
         private DateTime _hoverLeaveDeadline = DateTime.MinValue;   // 鼠标离开主窗+球的 500ms 收起截止，MinValue=未计时
         /// <summary>自检/截图模式：别因为前台是终端就把窗口收起来，否则没法出图。</summary>
         internal static bool TestMode;
         /// <summary>当前主页面是从任务栏小球点开的：拖离底边要改成收进小长条。</summary>
         private bool _fromBall;
         private DateTime _lastTrimAt = DateTime.MinValue;
         /// <summary>置顶重申定时器：游戏会把 z 序抢回去，低频推一次。</summary>
         private System.Windows.Forms.Timer? _topWatch;
         [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(System.Drawing.Point point);
         [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
         [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
         [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
         private static readonly IntPtr TopMostFlag = new(-1);
         /// <summary>截图遮罩压着长条时暂停置顶重申：这 800ms 一推就会跳到遮罩上面，打断框选。</summary>
         private volatile bool _captureHold;
         private int _captureBusy;
         private System.Windows.Forms.Timer? _captureWatch;
         /// <summary>帧率单独高频刷（250ms）。小飞机 OSD 几百毫秒就换一次数，我们一秒才换一次，
        /// 同样准也会被看成"反应慢"。这里只做一次字典查表 + 变值才重绘，开销可以忽略。</summary>
         private System.Windows.Forms.Timer? _fpsTimer;
         private int _lastFpsShown = int.MinValue;
         private int _lastFpsLowShown = int.MinValue;
         private const int VkLeftButton = 0x01;
         private const int VkRightButton = 0x02;
         [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
         [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyIcon(IntPtr hIcon);
         [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
         // 开机至今的毫秒数（net48 没有 Environment.TickCount64）        
        private const uint SwpNoSize = 0x0001;
         private const uint SwpNoMove = 0x0002;
         private const uint SwpNoActivate = 0x0010;
         public MainForm(bool startInMini = false) {
             _settings = AppSettings.Load();
             _game = new GameWatcher();
             _game.Changed += OnGameChanged;
             _health = new HealthEngine(this);
             Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
            Theme.Set((ThemeKind)Num.Clamp(_settings.Theme, 0, 2));
             _startInMini = startInMini;
             _appStarted = DateTime.Now;
             // 面板上的「运行 X 小时」从这里算            
            AutoScaleMode = AutoScaleMode.None;
             StartPosition = FormStartPosition.Manual;
             ShowInTaskbar = false;
             Text = "SysDeck";
             Font = new Font("Microsoft YaHei UI", 9f);
             if (_settings.Opacity < 0.2 || _settings.Opacity > 1) _settings.Opacity = 0.94;
             ApplyOpacityToGlass();
             _tray = new NotifyIcon {
                 Icon = CreateIcon(), Text = "SysDeck", Visible = true 
            }
            ;
             _trayMenu = BuildTrayMenu();
             _tray.ContextMenuStrip = _trayMenu;
             _tray.DoubleClick += (_, _) => CollapseToMini();   // 双击托盘只展示小长条，不打开主窗
             // 点托盘图标时前台会短暂变成资源管理器，先给一段免收期，免得"点一下就缩回去"            
            _tray.MouseDown += (_, _) => _expandGraceUntil = DateTime.Now.AddMilliseconds(1200);
             _tray.BalloonTipClicked += (_, _) => ShowWindow();
             _timer = new System.Windows.Forms.Timer {
                 Interval = AppSettings.SampleIntervalMs 
            }
            ;
             _timer.Tick += (_, _) => Core.Probe.Run("Sample", Sample);
             _warmTimer = new System.Windows.Forms.Timer {
                 Interval = 500 
            }
            ;
             _warmTimer.Tick += (_, _) => Core.Probe.Run("SampleFast", SampleFast);
             _topWatch = new System.Windows.Forms.Timer {
                 Interval = 800 
            }
            ;
             _topWatch.Tick += (_, _) => Core.Probe.Run("ReinforceTopMost", ReinforceTopMost);
             _topWatch.Start();
             // 二级页降层轮询：鼠标和前台都不在本进程窗口上时，把二级页降回普通层
             // 截图遮罩检测：500ms 探一次（要枚举顶层窗口 + 对覆盖窗口开进程拿名字，
             // 原 200ms 太密；遮罩停留总在秒级，500ms 反应一样看不出差别），
             // 遮罩压着长条时停掉置顶重申（不让 800ms 那一推跳到遮罩上打断框选），遮罩消失自动恢复
             _captureWatch = new System.Windows.Forms.Timer {
                 Interval = 500 
            }
            ;
             _captureWatch.Tick += (_, _) => Core.Probe.Run("CaptureOverlay", CheckCaptureOverlay);
             _captureWatch.Start();
             // FPS 读数：100ms 一次（原来注释写 250ms，实际一直是 100，按实际写清楚）
             _fpsTimer = new System.Windows.Forms.Timer {
                 Interval = 100 
            }
            ;
             _fpsTimer.Tick += (_, _) => Core.Probe.Run("Fast/FpsTick", FpsTick);
             Load += (_, _) => {
                 _scaleBase = Math.Max(DeviceDpi, Num.WindowDpi(Handle)) / 96f;
                 RestorePosition();
                 // 先把磁盘、网卡这种不依赖传感器的读数取一次，首帧就不会出现 0/0 GB 这种假值                
                _disk = DiskInfo.SystemDrive();
                 _network.Refresh();
                 RelayoutWindow();
                 Render();
                 // 启动就进长条：画完第一帧再把窗口挪到屏幕外，收尾时隐藏，屏幕上不会闪一下主页面                
                if (_startInMini) Bounds = new Rectangle(-32000, -32000, Bounds.Width, Bounds.Height);
                 EnsureBallWatch();
                 // 从球展开后点到别处能收回去                
                _timer.Start();
                 _warmTimer.Start();
                 _fpsTimer?.Start();
                 // 盯一下 UI 线程自己的空档：启动/退出时"鼠标卡"到底是整机卡，还是我们界面自己被堵住
                 Core.StallWatch.TrackUi();
                 // 驱动 / 网卡的重活从这一拍起交给后台读数线程
                 StartReads();
             _game.Start();
                 // 传感器还没好之前先用快速读数撑住画面                
                Updater.EnsureServer();
                 // 把本机更新源拉起来（安装目录里有才做）                
                Updater.CleanupResidue();
                 // 上次更新留下的 .new 包清掉，.bak 留着当回滚点                
                StartSilentUpdateCheck();
                 // 传感器初始化（LibreHardwareMonitor 要开驱动、枚举硬件）比较慢，                
                // 放到后台线程去，窗口先亮出来，数据晚一秒补上，点击就能看到界面。                
                WaitCallback warm = _ => {
                     HardwareMonitor? monitor = null;
                     var status = string.Empty;
                     try {
                         monitor = new HardwareMonitor();
                         if (!monitor.IsReady) status = "未能识别 CPU";
                         
                    } catch (Exception ex) {
                         status = "传感器不可用：" + ex.Message;
                         
                    }
                     try {
                         BeginInvoke(new Action(() => {
                             if (!Alive) return; lock (_monitorGate) _monitor = monitor; _status = status; _warmTimer.Stop(); Sample(); 
                        }
                        ));
                         
                    } catch (Exception ex) when (ex is InvalidOperationException || ex is ObjectDisposedException) {
                         monitor?.Dispose();
                         // 窗口已经关了，别把传感器漏着                    
                        
                    }
                     
                }
                ;
                 ThreadPool.QueueUserWorkItem(warm);
                 // 任务栏外观：按场景（桌面 / 有窗口 / 最大化 / 开始菜单…）自己切档，
                 // 上次退出时是什么设置，起来就恢复成什么样
                 if (!TestMode)
                 {
                     BeginInvoke(new Action(() =>
                     {
                         try { TaskbarState.Start(_settings); TaskbarState.ApplyNow(_settings); }
                         catch { /* 注入失败只影响观感 */ }
                     }));
                 }

                 // 主窗这会儿还在屏幕外，等它真正 Show 出来再切成小长条，                
                // 顺序反过来会被 Form.Show 重新点亮主页面                
                if (_startInMini) {
                     BeginInvoke(new Action(() => {
                         if (Alive) CollapseToMini(); 
                    }
                    ));
                     
                }

                // 菜单预热：第一次展开二级/三级菜单现建窗口会卡一下，启动后悄悄走一遍
                var prewarm = new System.Windows.Forms.Timer { Interval = 1500 };
                prewarm.Tick += (_, _) => {
                    prewarm.Stop();
                    prewarm.Dispose();
                    try { ThemedMenu.Prewarm(_trayMenu); } catch { /* 预热失败不影响使用 */ }
                };
                prewarm.Start();
                 
            }
            ;
             FormClosing += (_, e) => {
                 if (e.CloseReason == CloseReason.UserClosing) {
                     e.Cancel = true;
                     MinimizeToTray();
                     return;
                     
                }
                 Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
                 try { _health.Dispose(); } catch { /* 退出路径不能抛 */ }
                 _timer.Stop();
                 _timer.Dispose();
                 Core.StallWatch.Phase("退出·清理");
                 // 收尾都在 UI 线程上做：先把托盘菜单的外部点击监听停掉。
                 // （以前这里挂的是全局鼠标/键盘钩子，回调跑在我们的 UI 线程上，
                 //   这段时间整机输入都得等我们，用户看到的就是"退出时鼠标卡住"。）
                 ThemedMenu.OutsideClick.DetachAll();
                 _warmTimer?.Stop();
                 _warmTimer?.Dispose();
                 _warmTimer = null;
                 _updateTimer?.Stop();
                 _updateTimer?.Dispose();
                 _updateTimer = null;
                 _clickPoll?.Stop();
                 _clickPoll?.Dispose();
                 _boostTimer?.Stop();
                 _boostTimer?.Dispose();
                 PersistPosition();
                 // 退出就把任务栏还给系统：档位文件写回 off，DLL 那边会还原原生刷子
                 try { TaskbarState.Stop(); TaskbarGlass.Shutdown(); } catch { /* 退出路径不能抛 */ }
                 // 这里绝对不能 Close 兄弟窗体：Application.ExitInternal 正在遍历窗体集合，
                 // 中途删项会让枚举器当场抛"集合已修改"（退出时弹 .NET 报错框就是这么来的）。
                 // 只隐藏 + 断引用，真正的销毁交给 WinForms 自己那一轮收尾。
                 HideSiblingsForExit();
                 // 托盘图标和菜单也得自己收：NotifyIcon 不接管外面塞进来的 Icon
                 var trayIcon = _tray.Icon;
                 _tray.Visible = false;
                 _tray.Dispose();
                 _trayMenu.Dispose();
                 trayIcon?.Dispose();
             _game.Dispose();
                 Core.StallWatch.Phase("退出·传感器卸载");
                 StopReads();   // 停读数线程 + 释放传感器（顺序不能反）
                 Core.StallWatch.Phase("退出·收尾");
                 _fps.Dispose();
                 _latency.Dispose();
                 _fTitle.Dispose();
                 _fHint.Dispose();
                 _fSmall.Dispose();
                 _fLabel.Dispose();
                 _fDetail.Dispose();
                 _fRing.Dispose();
                 _fSub.Dispose();
                 _fInfo.Dispose();
                 _fButton.Dispose();
                 Acrylic.ReleaseSurface();
                 Core.StallWatch.StopUi();
                 
            }
            ;
             
        }
         // ---------- 供设置面板 / 小长条 / 球调用 ----------        
        /// <summary>传感器是否已经就绪（后台初始化完成）。</summary>
         public bool MonitorReady => _monitor != null;
         public float ScaleFactor => _scale;
         /// <summary>内存占用百分比（球上显示这个数）。</summary>
         public int RamPercent {
             get {
                 if (_monitor != null) return (int)Math.Round(_monitor.RamLoadPct);
                 return (int)Math.Round(FastStats.Ram().Percent);
                 
            }
             
        }
         public double CpuPercent {
             get {
                 if (_monitor != null) return _monitor.CpuLoad;
                 return FastStats.CpuPercent();
                 // 可能为 -1（窗口不够长，先不给数）            
                
            }
             
        }
         public double CpuTemp => _monitor == null ? 0 : _monitor.CpuTemp;
         /// <summary>球在任务栏里的横坐标（-1 表示还没拖过）。</summary>
         public int SavedBallX => _settings.BallX;
         public void SetSavedBallX(int x) {
             if (_settings.BallX == x) return;
             _settings.BallX = x;
             _settings.Save();
             
        }
         public AppSettings Settings => _settings;
         internal HealthEngine Health => _health;
         internal bool GameInGame => _game.InGame;

         /// <summary>健康提醒到期前预通知：右下角托盘气泡，5 秒后全屏休息。</summary>
         internal void ShowHealthBalloon(string title, string text)
         {
             _tray.BalloonTipTitle = title;
             _tray.BalloonTipText = text;
             _tray.BalloonTipIcon = ToolTipIcon.Info;
             _tray.ShowBalloonTip(Math.Max(5000, Settings.PreNotifySeconds * 1000));
         }

         private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e) {
             if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock) _health.SetLocked(true);
             else if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock) _health.SetLocked(false);
         }

         /// <summary>
        /// 游戏状态翻转：把小长条切成/切回竖排 OSD 样式。
        /// 探测在 GameWatcher 的定时器里跑，回调已经在 UI 线程上。
        /// </summary>
        private void OnGameChanged(bool inGame) {
            if (IsDisposed) return;
            _mini?.SetGameMode(inGame);
        }
         /// <summary>主窗保留可激活：右键菜单、确认框、更新提示都要拿前台。</summary>
         protected override bool AllowActivation => true;
         public bool IsTopMost => _settings.MiniPinned;   // 置顶开关只管小长条图钉，主窗/二级页是普通窗
         public void SetDisplayOption(string key, bool value) {
             // 注册表是唯一事实：键找不到就当没点过，别静默改别的项
             Metrics.ByKey(key)?.Set(_settings, value);
            Metrics.SubByKey(key)?.Set(_settings, value);
             _settings.Save();
             RelayoutWindow();
             RefreshMiniItems();
             
        }
         public void SetTopMost(bool value) {
             // 置顶开关只切小长条图钉：主窗与二级页是普通可激活窗，Z 序交给 Windows，
             // 不再写 _settings.TopMost（旧键保留作遗留字段），不推任何窗口的置顶。
            _settings.MiniPinned = value;
            _settings.MiniPinnedSet = true;
            _settings.Save();
            if (_mini is { IsDisposed: false } mini) {
                 mini.ApplyPinState();
                 mini.Repaint();
            }
            if (_ball is { IsDisposed: false } ball) ball.TopMost = true;
            // 球永远钉在任务栏上
        }
         public void ShowSettingsPanel() => ToggleSettings();
         public void SetAutoStart(bool value) {
             Cursor = Cursors.WaitCursor;
             try {
                 var ok = value ? AutoStart.Enable(Application.ExecutablePath) : AutoStart.Disable();
                 var actual = AutoStart.IsEnabledFresh();   // 开关路径查真值，不读刚写入的缓存自证
                 if (!ok && actual != value) {
                     GlassDialog.PushModal();   // 置顶重申让路，别把主窗抬到系统弹窗上面
                     try { MessageBox.Show(this, "计划任务设置失败，可能被系统或安全软件拦截。\r\n" + AutoStart.LastError, "SysDeck", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                     finally { GlassDialog.PopModal(); }
                     
                }
                 
            } finally {
                 Cursor = Cursors.Default;
                 
            }
             
        }
         /// <summary>采样间隔固定 3 秒，这里只留给老调用点对齐计时器用。</summary>
         public void SetInterval(int intervalMs) {
             _timer.Interval = AppSettings.SampleIntervalMs;
             _settings.Save();
             
        }
         public void SetOpacity(double value, bool refreshAll = false) {
             _settings.Opacity = Num.Clamp(value, 0.0, 1.0);
             ApplyOpacityToGlass(refreshAll);
             if (refreshAll) _settings.Save();
             
        }
         /// <summary>拖动中：只改内存里的值，不写盘；长条立刻按新透明度重画，别的页面不动。</summary>
         public void ApplyOpacityValue(double value) {
             _settings.Opacity = Num.Clamp(value, 0.0, 1.0);
             _mini?.Repaint();
             
        }
         /// <summary>拖动中由主窗自己补一帧（节流后调用，避免每个鼠标事件都整窗重推）。</summary>
         public void RefreshOpacityFrame() => Render();
         internal static int OpacityToAlpha(double opacity) {
             // 滑条只管底板，文字另有一套保底（见 MiniBar.PaintContent），
             // 所以底板可以一路放到 0：全透时条上只剩文字和按钮，像 RTSS 那种纯 HUD。
             // 0 → 0、20% → 64、40% → 128、100% → 255，两头都是线性。
            var alpha = opacity >= 0.4
                ? 128 + (opacity - 0.4) / 0.6 * 127
                : opacity / 0.4 * 128;
            return Num.Clamp((int)Math.Round(alpha), 0, 255);
             
        }
         /// <summary>透明度只作用于小长条，其他页面保持默认底板 alpha，不跟着滑块变。</summary>
         private void ApplyOpacityToGlass(bool refreshAll = false) {
             _mini?.Repaint();
             
        }
         public void OpenDetailDialog() {
             if (_detailForm is {
                 IsDisposed: false 
            }
            ) {
                 BringChildToFront(_detailForm);
                 return;
                 
            }
             // 详情窗口自己会采样，主窗口定时器让开，避免同一个传感器句柄被两边同时刷新            
            _timer.Stop();
             var form = new DetailForm(_monitor);
             _detailForm = form;
             AttachChild(form, () => _detailForm = null);
             form.Invoker = this;   // 只作多屏居中基准，不建立 Owner，页面生命周期独立
             form.Show();
             BringChildToFront(form);   // 首次打开也要立刻到普通层最前并拿焦点，光 Show 不够
             
        }
         public void OpenMemoryDialog() {
             if (_memoryForm is {
                 IsDisposed: false 
            }
            ) {
                 BringChildToFront(_memoryForm);
                 return;
                 
            }
             var form = new MemoryForm(_settings);
             _memoryForm = form;
             AttachChild(form, () => _memoryForm = null);
             form.Invoker = this;   // 只作多屏居中基准，不建立 Owner，页面生命周期独立
             form.Show();
             BringChildToFront(form);   // 首次打开也要立刻到普通层最前并拿焦点，光 Show 不够
             
        }
         /// <summary>调试用：拿到当前打开的内存优化窗口。</summary>
         public Form? FindMemoryForm() => _memoryForm is {
             IsDisposed: false 
        }
         ? _memoryForm : null;
         /// <summary>调试用：拿到当前显示的小长条。</summary>
         public Form? FindMiniBar() => _mini is {
             IsDisposed: false 
        }
         ? _mini : null;
         /// <summary>自检用：当前帧率来源（RTSS / 屏幕 / 无）与延迟值。</summary>
         internal string DebugFpsText => $"fps={_fps.Fps} source={_fps.Source} latency={_latency.Ms} diag={_fps.Diag} etw={_fps.EtwDiag}";
         public void OpenCacheDialog() {
             if (_cacheForm is {
                 IsDisposed: false 
            }
            ) {
                 BringChildToFront(_cacheForm);
                 return;
                 
            }
             var form = new CacheForm();
             _cacheForm = form;
             AttachChild(form, () => _cacheForm = null);
             form.Invoker = this;   // 只作多屏居中基准，不建立 Owner，页面生命周期独立
             form.Show();
             BringChildToFront(form);   // 首次打开也要立刻到普通层最前并拿焦点，光 Show 不够
             
        }
         private bool HasChildWindows() => (_detailForm is {
             IsDisposed: false 
        }
        ) || (_memoryForm is {
             IsDisposed: false 
        }
        ) || (_cacheForm is {
             IsDisposed: false 
        }
        );
         /// <summary>        /// 子窗口非模态化：主窗口随时可拖动；只要有子窗口，主窗口就取消置顶，避免压住子窗口。        /// </summary>
         private void AttachChild(Form form, Action clearReference) {
             // 二级页是普通可激活窗、不设 Owner；这里只登记关闭回调
             form.FormClosed += (_, _) => {
                 clearReference();
                 if (HasChildWindows()) return;
                 _timer.Start();
                 Sample();
                 
            }
            ;
             
        }
         public void ShowAbout() {
             new NoticeForm("关于", $"SysDeck v{AppVersion}  ·  zzy/qx", "硬件监控 + 内存优化 + 缓存清理", "传感器：LibreHardwareMonitor (MPL-2.0)", "内存统计：Windows 性能计数器（PDH）").ShowAndActivate(this);
             
        }
         /// <summary>        /// 退出前先问一句：动作面板里「退出」紧挨着「设置」，手滑点错就没得救了。        /// 确认框复用玻璃风格的 ConfirmForm，跟内存优化、缓存清理那边同一个皮。        /// </summary>
         public void ExitApplication() {
             // 先把托盘菜单的外部点击监听停掉：确认框和我们自己的收尾都在 UI 线程上，
             // 监听还在跑的话没有必要，退出路径上不该留任何后台轮询。
             if (ThemedMenu.OutsideClick.IsHooked) Core.Diag.Write("[menu] 退出前监听还在，强制停掉");
             ThemedMenu.OutsideClick.DetachAll();
             var owner = (IWin32Window?)(_mini is {
                 IsDisposed: false, Visible: true 
            }
             ? _mini : _ball is {
                 IsDisposed: false, Visible: true 
            }
             ? _ball : this);
             bool ok;
             using (var dialog = new ConfirmForm("退出程序", "确定要退出SysDeck吗？", "退出", "取消", "退出后监控、长条和托盘图标都会关闭。", $"下次启动会读回当前设置（透明度 {(int)Math.Round(_settings.Opacity * 100)}%）。")) {
                 dialog.TopMost = true;
                 GlassDialog.PushModal();
                 try { ok = dialog.ShowDialog(owner) == DialogResult.OK; }
                 finally { GlassDialog.PopModal(); }
                 
            }
             if (ok) ExitApp();
             
        }
         // ---------- 初始化与布局 ----------        
        /// <summary>自检用：拿到托盘菜单本体（截图、看主题子菜单）。</summary>
        internal ContextMenuStrip TrayMenu => _trayMenu;

        private ContextMenuStrip BuildTrayMenu() {
             var menu = ThemedMenu.Create();
             menu.Items.Add(BuildTaskbarMenu());
             menu.Items.Add(BuildPenetrateMenu());
             menu.Items.Add(new ToolStripSeparator());
             var healthItem = ThemedMenu.Item("暂停健康提醒", () => _health.TogglePause());
             menu.Opening += (_, _) => {
                 var text = _health.Paused ? "恢复健康提醒" : "暂停健康提醒";
                 if (healthItem.Text != text) healthItem.Text = text;
                 healthItem.Enabled = _settings.HealthEnabled;
             };
             menu.Items.Add(healthItem);
             menu.Items.Add(ThemedMenu.Item("检查更新…", () => CheckUpdates(true)));
             menu.Items.Add(new ToolStripSeparator());
             menu.Items.Add(ThemedMenu.Item("关于 SysDeck", ShowAbout));
             menu.Items.Add(ThemedMenu.Item("退出", ExitApp));
             // 菜单不会因为别的窗口抢焦点就自己收起来，只有点菜单外面才关
             ThemedMenu.KeepOpen(menu);
             return menu;
             
        }

        private static string Tick(bool on) => on ? "✓  " : "　　";
        private static string Dot(bool on) => on ? "●  " : "　　";

        /// <summary>
        /// 托盘里的「鼠标穿透」：和设置页那一排是同三档、同一组设置键，勾在当前档上。
        /// 点完长条下一轮（30ms）就按新档位走，不用重启。
        /// </summary>
        private ToolStripMenuItem BuildPenetrateMenu()
        {
            var root = new ToolStripMenuItem("鼠标穿透") { Padding = new Padding(2, 4, 2, 4) };
            var items = new ToolStripMenuItem[3];
            for (var i = 0; i < 3; i++)
            {
                var mode = i;
                var item = ThemedMenu.Item(AppSettings.PenetrateName(i), () => SetPenetrateMode(mode));
                items[i] = item;
                root.DropDownItems.Add(item);
            }

            // 每次拉开按当前设置刷勾；文字没变就不赋值（赋值会触发一次重排）
            root.DropDownOpening += (_, _) =>
            {
                var cur = AppSettings.PenetrateClamp(_settings.PenetrateMode);
                for (var i = 0; i < 3; i++)
                {
                    var text = Dot(cur == i) + AppSettings.PenetrateName(i);
                    if (items[i].Text != text) items[i].Text = text;
                }
            };

            return root;
        }

        /// <summary>鼠标穿透档位：写盘即可，小长条每 30ms 现读一次。</summary>
        internal void SetPenetrateMode(int mode)
        {
            _settings.PenetrateMode = AppSettings.PenetrateClamp(mode);
            _settings.Save();
        }

        /// <summary>
        /// 托盘里的「任务栏透明」：照 TranslucentTB 的套路，但只留场景这一层——
        /// 全局档位在设置页里选，这里管的是「在桌面时 / 有窗口时 / 最大化时…」各用哪一档。
        /// </summary>
        private ToolStripMenuItem BuildTaskbarMenu()
        {
            // Win10 的任务栏是经典窗口，没有可改的 XAML 背景；整项灰掉并说明原因，
            // 免得用户以为是程序坏了（也避免白白往 explorer 里加载 DLL）。
            if (!TaskbarGlass.Supported)
                return new ToolStripMenuItem("任务栏透明（仅 Win11 支持）")
                {
                    Enabled = false,
                    Padding = new Padding(2, 4, 2, 4)
                };

            var root = new ToolStripMenuItem("任务栏透明") { Padding = new Padding(2, 4, 2, 4) };

            var nowItem = new ToolStripMenuItem("当前：—") { Enabled = false, Padding = new Padding(2, 4, 2, 4) };
            root.DropDownItems.Add(nowItem);
            root.DropDownItems.Add(new ToolStripSeparator());

            // 全局四档：和设置页「任务栏」那一排是同一组设置，这里只是多一个入口（关 / 全透明 / 模糊 / 亚克力）
            var statusMenu = new ToolStripMenuItem("任务栏状态") { Padding = new Padding(2, 4, 2, 4) };
            var statusItems = new ToolStripMenuItem[4];
            for (var i = 0; i < 4; i++)
            {
                var mode = i;
                var item = ThemedMenu.Item(TaskbarGlass.NameOf(i), () => SetTaskbarGlass(mode));
                statusItems[i] = item;
                statusMenu.DropDownItems.Add(item);
            }
            root.DropDownItems.Add(statusMenu);
            root.DropDownItems.Add(new ToolStripSeparator());

            var stateChildren = new System.Collections.Generic.List<(ToolStripMenuItem parent, TbState state, ToolStripMenuItem[] items)>();
            foreach (var state in TaskbarState.All)
            {
                var s = state;
                var one = new ToolStripMenuItem(TaskbarState.NameOf(s)) { Padding = new Padding(2, 4, 2, 4) };
                var opts = new[] { -1, TaskbarGlass.ModeOff, TaskbarGlass.ModeClear, TaskbarGlass.ModeBlur, TaskbarGlass.ModeAcrylic };
                var optsItems = new ToolStripMenuItem[opts.Length];
                for (var i = 0; i < opts.Length; i++)
                {
                    var opt = opts[i];
                    var item = ThemedMenu.Item(opt < 0 ? "跟随全局" : TaskbarGlass.NameOf(opt), () => SetTaskbarStateMode(s, opt));
                    optsItems[i] = item;
                    one.DropDownItems.Add(item);
                }
                stateChildren.Add((one, s, optsItems));
                root.DropDownItems.Add(one);
            }

            root.DropDownItems.Add(new ToolStripSeparator());
            var line = ThemedMenu.Item("显示任务栏细线", () => SetTaskbarLine(!_settings.TaskbarLine));
            root.DropDownItems.Add(line);
            root.DropDownItems.Add(ThemedMenu.Item("全部恢复跟随全局", ClearTaskbarOverrides));

            // 每次拉开菜单按当前设置刷一遍勾；文字没变就别赋值——赋一次等于重排一次，菜单一多就是卡顿
            root.DropDownOpening += (_, _) =>
            {
                var opts = new[] { -1, TaskbarGlass.ModeOff, TaskbarGlass.ModeClear, TaskbarGlass.ModeBlur, TaskbarGlass.ModeAcrylic };

                // 「任务栏状态」里的四个勾：显示的是全局档位（总开关关掉时就是关）
                var glob = _settings.TaskbarEnabled ? _settings.TaskbarGlassMode : TaskbarGlass.ModeOff;
                for (var i = 0; i < 4; i++)
                {
                    var text = Dot(glob == i) + TaskbarGlass.NameOf(i);
                    if (statusItems[i].Text != text) statusItems[i].Text = text;
                }

                foreach (var (parent, state, items) in stateChildren)
                {
                    var set = TaskbarState.OverrideOf(_settings, state);
                    for (var i = 0; i < opts.Length; i++)
                    {
                        var text = Dot(set == opts[i]) + (opts[i] < 0 ? "跟随全局" : TaskbarGlass.NameOf(opts[i]));
                        if (items[i].Text != text) items[i].Text = text;
                    }
                }

                var cur = TaskbarState.Current();
                var hit = TaskbarState.OverrideOf(_settings, cur);
                var global = _settings.TaskbarEnabled ? TaskbarGlass.NameOf(_settings.TaskbarGlassMode) : "关";
                var nowText = hit >= 0
                    ? "当前：" + TaskbarState.NameOf(cur) + "（用它设的 " + TaskbarGlass.NameOf(hit) + "）"
                    : "当前：" + TaskbarState.NameOf(cur) + "（跟随全局：" + global + "）";
                if (nowItem.Text != nowText) nowItem.Text = nowText;

                var lineText = Tick(_settings.TaskbarLine) + "显示任务栏细线";
                if (line.Text != lineText) line.Text = lineText;
            };

            return root;
        }

         /// <summary>小长条右键菜单复用主菜单（在长条上右键也能直接操作）。</summary>
         public void ShowContextMenu(Form owner, Point location) => _trayMenu.Show(owner, location);
         /// <summary>        /// 长条上的六个动作；序号和面板底排一致        /// （0 一键加速 / 1 内存优化 / 2 清缓存 / 3 设置 / 4 放至托盘 / 5 退出），第 0 格在面板里自己处理。        /// </summary>
         public void RunMiniAction(int index) {
             // 0 清缓存 / 1 内存优化 / 2 一键加速（面板自己处理）/ 3 设置 / 4 放至托盘 / 5 退出            
            switch (index) {
                 case 0: OpenCacheDialog();
                 break;
                 case 1: OpenMemoryDialog();
                 break;
                 case 3: CheckUpdates(true);
                 break;
                 case 4: CollapseToBall();
                 break;
                 case 5: ExitApplication();
                 break;
                 
            }
             
        }
         /// <summary>展开面板要的三组数：CPU / 内存 / GPU 百分比，物理内存用量，运行时长。</summary>
         /// <summary>小长条当前的屏幕矩形（详情面板判断"鼠标是不是还在长条上"要用）。</summary>
         internal Rectangle? MiniBounds => _mini is {
             IsDisposed: false, Visible: true 
        }
         bar ? bar.Bounds : null;
         internal IslandData GetIslandData() {
             var m = _monitor;
             var fast = m == null ? FastStats.Ram() : default;
             var ram = m != null ? (int)Math.Round(m.RamLoadPct) : (int)Math.Round(fast.Percent);
             return new IslandData {
                 Cpu = (int)Math.Round(Num.Clamp(CpuPercent, 0, 100)), Ram = Num.Clamp(ram, 0, 100), Gpu = m == null ? 0 : (int)Math.Round(Num.Clamp(m.GpuLoad, 0, 100)), RamUsedGb = m != null ? m.RamUsedGb : fast.UsedGb, RamTotalGb = m != null ? m.RamTotalGb : fast.TotalGb, // 「运行 N 小时」跟系统一致（开机到现在），不是程序自己跑了多久                
                UptimeHours = Math.Max(0, (int)(GetTickCount64() / 3_600_000UL)) 
            }
            ;
             
        }
         /// <summary>        /// 长条上的图钉：跟"窗口置顶"是同一个开关。        /// 两边状态必须一致，不然会出现"窗口钉住了长条却会自己收"这种自相矛盾的组合。        /// </summary>
         public void ToggleMiniPin() => SetTopMost(!_settings.MiniPinned);
         /// <summary>主页面就三块：标题、三个占比圆环、三个大按钮。高度固定，不再随勾选项变。</summary>
         private float ContentHeight() => 196f;
         private Size ExpandedSize() => new( (int)Math.Round(LogicalWidth * _scale), (int)Math.Round(ContentHeight() * _scale));
         private void RelayoutWindow() {
             var size = ExpandedSize();
             _expanded = new Rectangle(_expanded.Location, size);
             ClampToScreen();
             Bounds = _expanded;
             ApplyControlLayout();
             Render();
             
        }
         private void ApplyControlLayout() {
             var s = _scale;
             var w = ClientSize.Width / s;
             var h = ClientSize.Height / s;
             // 标题栏只留最小化，挪到最右边；设置不再从主页面进（托盘菜单里还有）            
            _hotRects[HotMin] = new RectangleF(w - 34, 4, 20, 18);
             _hotRects[HotGear] = RectangleF.Empty;
             // 底部三个大按钮：清缓存 / 一键加速 / 内存优化（加速放正中，最顺手的位置）            
            var gap = 8f;
             var buttonWidth = (w - gap * 4) / 3f;
             var y = h - ButtonH - 6f;
             _hotRects[HotCache] = new RectangleF(gap, y, buttonWidth, ButtonH);
             _hotRects[HotBoost] = new RectangleF(gap * 2 + buttonWidth, y, buttonWidth, ButtonH);
             _hotRects[HotMem] = new RectangleF(gap * 3 + buttonWidth * 2, y, buttonWidth, ButtonH);
             
        }
         /// <summary>物理像素坐标换算成逻辑坐标后，判断落在哪个热点上。</summary>
         private int HitTest(Point clientPoint) {
             var s = _scale;
             if (s <= 0) return -1;
             var logical = new PointF(clientPoint.X / s, clientPoint.Y / s);
             for (var i = 0; i < _hotRects.Length; i++) if (_hotRects[i].Contains(logical)) return i;
             return -1;
             
        }
         private void ClampToScreen() {
             var area = Screen.FromControl(this).WorkingArea;
             var x = Num.Clamp(_expanded.X, area.Left, Math.Max(area.Left, area.Right - _expanded.Width));
             var y = Num.Clamp(_expanded.Y, area.Top, Math.Max(area.Top, area.Bottom - _expanded.Height));
             _expanded = new Rectangle(x, y, _expanded.Width, _expanded.Height);
             
        }
         private void RestorePosition() {
             // 启动一律落在主屏正中：位置不再沿用上次拖动的位置，避免开机时跑到屏幕外或角落            
            var area = Screen.PrimaryScreen!.WorkingArea;
             var size = ExpandedSize();
             var x = area.Left + (area.Width - size.Width) / 2;
             var y = area.Top + (area.Height - size.Height) / 2;
             _expanded = new Rectangle(x, y, size.Width, size.Height);
             Bounds = _expanded;
             
        }
         // ---------- 阈值自动清理 ----------
         private long _lastAutoCleanAtMs = -1;   // 单调时钟（TickCount64 口径），系统时钟回拨不影响间隔判定
         private bool _autoCleaning;
         /// <summary>内存窗口里显示的上一轮自动清理结果（没人清过就是空）。</summary>
         internal static string AutoCleanStatus = string.Empty;

         /// <summary>
         /// 每轮采样检查一次：内存到阈值、距上次够久、当前没在跑别的加速，就静默清一遍。
         /// 口径照 Mem Reduct 默认：工作集+文件缓存+低优先待机+注册表缓存，不清完整待机/修改页。
         /// </summary>
         private void TryAutoClean() {
             if (TestMode) return;
             if (!_settings.AutoCleanEnabled || _autoCleaning) return;
             if (RamPercent < _settings.AutoCleanPercent) return;

             var gap = Math.Max(1, _settings.AutoCleanIntervalMin);
             var nowMs = System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;
             if (_lastAutoCleanAtMs >= 0 && nowMs - _lastAutoCleanAtMs < gap * 60000L) return;

             _autoCleaning = true;
             _lastAutoCleanAtMs = nowMs;
             Core.Diag.Write($"[autoclean] 触发 ram={RamPercent}% 阈值={_settings.AutoCleanPercent}% 间隔={gap}分");

             System.Threading.Tasks.Task.Run(() => {
                 try {
                     var (before, after) = MemoryOptimizer.AutoClean();
                     var freed = after > before ? (long)(after - before) : 0L;
                     AutoCleanStatus = $"上次 {DateTime.Now:HH:mm} · 释放 {Format.Bytes(freed)}";
                     Core.Diag.Write($"[autoclean] 完成 释放={Format.Bytes(freed)} 空闲 {Format.Bytes((long)before)} -> {Format.Bytes((long)after)}");
                 } catch {
                     AutoCleanStatus = $"上次 {DateTime.Now:HH:mm} · 清理失败";
                     Core.Diag.Write("[autoclean] 清理失败");
                 } finally {
                     _autoCleaning = false;
                 }
             });
         }
         // ---------- 采样 ----------        
        private void Sample() {
             Core.Probe.Run("Sample/磁盘", () => _disk = DiskInfo.SystemDrive());
             // FPS 交给 FpsTick（100ms 一次，从不暂停），这里不再重入同一个读取
             // 置顶重申在 ReinforceTopMost（800ms）里做，主窗本身不置顶            
            
             TrimSelfIfDue();
             TryAutoClean();
             if (_monitor != null) {
                 try {
                     _tray.Text = $"CPU {_monitor.CpuLoad:0}% {_monitor.CpuTemp:0}°C\r\n内存 {_monitor.RamLoadPct:0}%";
                     
                } catch (Exception ex) {
                     _status = "采样异常：" + ex.Message;
                     
                }
                 
            }
             if (_ball is {
                 IsDisposed: false 
            }
             ball) ball.UpdateStats((int)Math.Round(CpuPercent), (int)Math.Round(CpuTemp), RamPercent);
             Core.Probe.Run("Sample/小长条", RefreshMiniItems);
             Core.Probe.Run("Sample/主窗重绘", Render);
             _health.Tick();   // 自包 try/catch，健康逻辑不带崩监控主链路
             
        }
         /// <summary>传感器就绪前的快速刷新：只跑不依赖驱动的读数，让数字立刻有值。</summary>
         private void SampleFast() {
             Core.Probe.Run("Fast/磁盘", () => _disk = DiskInfo.SystemDrive());
             // FPS 不在这儿刷：FpsTick 每 100ms 已经在刷，这里再来一次纯属重入
             if (_ball is {
                 IsDisposed: false 
            }
             ball) ball.UpdateStats((int)Math.Round(CpuPercent), (int)Math.Round(CpuTemp), RamPercent);
             Core.Probe.Run("Fast/小长条", RefreshMiniItems);
             Core.Probe.Run("Fast/主窗重绘", Render);
             
        }

        // ---------- 后台读数线程 ----------
        /// <summary>
        /// 驱动读数（LHM 一次约 180ms）和网卡统计（一次约 13ms）是这条链路的两个"卡点"：
        /// 放在 UI 线程的定时器里，就是"鼠标在菜单上滑，每隔固定时间卡一下"。
        /// 现在它们全在这一条后台线程上跑，界面线程和菜单线程只读结果、只画图。
        /// </summary>
        private void StartReads()
        {
            if (_readerThread != null) return;
            _readerStop = false;
            _readerThread = new Thread(ReadLoop) { IsBackground = true, Name = "SysDeck.Reads" };
            _readerThread.Start();
        }

        private void ReadLoop()
        {
            while (!_readerStop)
            {
                try
                {
                    var monitor = _monitor;
                    if (monitor != null) monitor.Refresh();   // 内部自带锁，和详情页的定时刷新串行
                    if (_readerStop) break;
                    _network.Refresh();
                }
                catch
                {
                    // 读数线程不能因为一次驱动异常就退出
                }

                var wait = Math.Max(200, AppSettings.SampleIntervalMs);
                for (var slept = 0; slept < wait && !_readerStop; slept += 50) Thread.Sleep(50);
            }
        }

        /// <summary>退出前收工：先停线程再释放传感器，免得驱动在 Refresh 中途被 Close。</summary>
        private void StopReads()
        {
            _readerStop = true;
            try { _readerThread?.Join(800); } catch { }
            _readerThread = null;
            lock (_monitorGate)
            {
                _monitor?.Dispose();
                _monitor = null;
            }
        }

         /// <summary>把小长条要显示的几段文字推过去，只跟设置里的勾选项走。</summary>
         /// <summary>
         /// 250ms 刷一次帧率，数值变了才重画长条。
         /// 目的只有一个：读数变的那一下能马上上屏，而不是等下一个整秒采样把人看着急。
         /// </summary>
         private void FpsTick() {
             _fps.WantLow = _settings.ShowFpsLow;   // 没勾 1% Low 就不让 ETW 逐帧落桶
             _fps.Refresh();

             // 1% Low 和主读数走同一趟刷新：只盯着 Fps 变化的话，
             // 帧率很稳、卡顿在变的时候（1% Low 才是要看的那一项）长条根本不动。
             if (_fps.Fps == _lastFpsShown && _fps.Low1 == _lastFpsLowShown) return;
             _lastFpsShown = _fps.Fps;
             _lastFpsLowShown = _fps.Low1;
             RefreshMiniItems();
             
        }
         private void RefreshMiniItems() {
             if (_mini is not {
                 IsDisposed: false 
            }
            ) return;
             UpdateMini();
             
        }
         private void UpdateMini() {
             var items = BuildMiniItems(out var templates, out var extras, out var extraTemplates);
             _mini?.UpdateItems(items, templates, extras, extraTemplates);
             
        }
        /// <summary>
        /// 按勾选拼"副值"：45°|4.2G|62W，谁勾了谁上，用 \u001F 分开（长条那边摆成 2×2）。
         /// 模板同步拼一份（88°|8.8G|888W），宽度按模板走，数值怎么跳长条都不宽不窄。
         /// </summary>
         private void PushSubs(MetricKind chip, int temp, bool tempStale, List<string> extras, List<string> extraTemplates) {
             var st = _settings;

             string Value(SubMetricDef def) => def.Key switch {
                 "cpu.temp" or "gpu.temp" => tempStale || temp <= 0 ? string.Empty : $"{temp}°",
                 "cpu.freq" => CpuClock.CurrentMhz() is var mhz && mhz > 0 ? $"{mhz / 1000.0:0.0}G" : string.Empty,
                 "gpu.freq" => GpuNvml.ClockMhz() is var gmhz && gmhz > 0
                     ? $"{gmhz / 1000.0:0.0}G"
                     : _monitor != null && _monitor.GpuClockMhz > 0 ? $"{_monitor.GpuClockMhz / 1000.0:0.0}G" : string.Empty,
                 "gpu.power" => GpuNvml.PowerWatt() is var watt && watt > 0
                     ? $"{watt}W"
                     : _monitor != null && _monitor.GpuPowerW > 0 ? $"{_monitor.GpuPowerW:0}W" : string.Empty,
                 "cpu.power" => CpuRapl.Watts is var cpuW && cpuW >= 0 ? $"{cpuW:0}W" : string.Empty,
                 _ => string.Empty
             };

             var values = new List<string>();
             var samples = new List<string>();
             foreach (var def in Metrics.SubsOf(chip)) {
                 if (!def.Get(st) || !def.Available()) continue;

                 // 勾了就占位，不管这一刻有没有值。
                 // 以前是"有值才占宽"，于是第一个值到的时候条会突然变宽、整条重新居中，
                 // 鼠标没动却相对按钮"离开"了——穿透的武装被这一下打断，看着就是条抽一下。
                 values.Add(Value(def));
                 samples.Add(def.Sample);   // 宽度按最宽的样子占好，空位只留白不留点
             }

             const char sep = '\u001F';
             extras.Add(string.Join(sep.ToString(), values));
             extraTemplates.Add(string.Join(sep.ToString(), samples));
         }

         private void PushNoTemp(List<string> extras, List<string> extraTemplates) {
             extras.Add(string.Empty);
             extraTemplates.Add(string.Empty);
             
        }

        /// <summary>
        /// FPS 后面的 1% Low：和温度/功耗同一套小字，跟在 FPS 数字右边。
        /// 勾了就占位（哪怕这一秒还没算出数），长条不会在第一次出数时突然变宽。
        /// </summary>
        private void PushFpsSubs(List<string> extras, List<string> extraTemplates) {
            var values = new List<string>();
            var samples = new List<string>();
            foreach (var def in Metrics.SubsOf(MetricKind.Fps)) {
                if (!def.Get(_settings)) continue;

                values.Add(_fps.Low1 >= 1 ? $"L{_fps.Low1}" : string.Empty);
                samples.Add(def.Sample);
            }

            const char sep = '\u001F';
            extras.Add(string.Join(sep.ToString(), values));
            extraTemplates.Add(string.Join(sep.ToString(), samples));
        }
         private string[] BuildMiniItems(out string[] templates, out string[] extras, out string[] extraTemplates) {
             var items = new List<string>();
             var max = new List<string>();
             var ext = new List<string>();
             var extMax = new List<string>();
             var m = _monitor;

             // 顺序和"显示哪些"全交给注册表：这里只负责把每一项的数取出来。
             // 以后加一项指标 = Metrics.All 加一行 + 这里加一支 case，不用再动别的。
             foreach (var def in Metrics.All) {
                 if (!def.Get(_settings)) continue;

                 switch (def.Kind) {
                     case MetricKind.Cpu: {
                         var cpu = CpuPercent;
                         items.Add(cpu >= 0 ? $"CPU {cpu:0}%" : "CPU --");
                         max.Add(def.Sample);
                         PushSubs(MetricKind.Cpu, (int)(m == null || m.CpuStale ? 0f : m.CpuTemp), m == null || m.CpuStale, ext, extMax);
                         break;
                     }
                     case MetricKind.Gpu: {
                         items.Add(m == null || m.GpuStale ? "GPU --" : $"GPU {m.GpuLoad:0}%");
                         max.Add(def.Sample);
                         PushSubs(MetricKind.Gpu, (int)(m == null || m.GpuStale ? 0f : m.GpuTemp), m == null || m.GpuStale, ext, extMax);
                         break;
                     }
                     case MetricKind.Vram: {
                         var ok = m != null && !m.GpuStale && m.VramTotalMb > 1f;
                         var vram = m;
                         items.Add(ok
                             ? $"显存 {vram!.VramUsedMb / 1024f:0.0}/{vram.VramTotalMb / 1024f:0}G"
                             : "显存 --");
                         max.Add(def.Sample);
                         PushNoTemp(ext, extMax);
                         break;
                     }
                     case MetricKind.Ram:
                         items.Add($"内存 {RamPercent}%");
                         max.Add(def.Sample);
                         PushNoTemp(ext, extMax);
                         break;
                     case MetricKind.Network:
                         items.Add($"↓{NetworkMonitor.FormatSpeed(_network.DownBytesPerSec)} ↑{NetworkMonitor.FormatSpeed(_network.UpBytesPerSec)}");
                         max.Add(def.Sample);
                         PushNoTemp(ext, extMax);
                         break;
                     case MetricKind.Disk:
                         items.Add($"{_disk.DriveLetter}: {_disk.Percent:0}%");
                         max.Add($"{_disk.DriveLetter}: 888%");
                         PushNoTemp(ext, extMax);
                         break;
                     case MetricKind.Fps:
                         items.Add(_fps.Fps >= 0 ? $"FPS {_fps.Fps}" : "FPS --");
                         max.Add(def.Sample);   // 高帧游戏会到四位数，模板按四位留宽，长条才不会跳宽
                         PushFpsSubs(ext, extMax);
                         break;
                     case MetricKind.Latency:
                         items.Add(_latency.Ms >= 0 ? $"延迟 {_latency.Ms}ms" : "延迟 --");
                         max.Add(def.Sample);
                         PushNoTemp(ext, extMax);
                         break;
                 }
             }

             templates = max.ToArray();
             extras = ext.ToArray();
             extraTemplates = extMax.ToArray();
             return items.ToArray();
             
        }
         /// <summary>        /// 十分钟看一眼自身工作集，超过 80MB 就把页面交还给系统（数字维持在用户熟悉的量级）。        /// </summary>
         private void TrimSelfIfDue() {
             // 以前是每 5 分钟无条件 GC.Collect(Forced, blocking) + WaitForPendingFinalizers + EmptyWorkingSet，
             // 等于在 UI 线程上同步等一次全量 GC —— 这就是"每 5 分钟固定卡一下"的由来。
             // 现在 10 分钟一次、只有真涨上去才动，并且把最卡的那步换成非阻塞 GC：
             // EmptyWorkingSet 留着（它不回收内存，只是把页面交给系统 standby，再访问是微秒级软缺页），
             // 任务管理器里那个数字才停在用户熟悉的六七十兆，而不是一路涨到一百二。
             if ((DateTime.Now - _lastTrimAt).TotalMinutes < 10) return;
             _lastTrimAt = DateTime.Now;
             try {
                 using var me = System.Diagnostics.Process.GetCurrentProcess();
                 if (me.WorkingSet64 < 80L * 1024 * 1024) return;   // 本来就干净，别白折腾
                 GC.Collect(2, GCCollectionMode.Optimized, false, false);
                 MemoryOptimizer.TrimProcess(me.Id, out _);
                 
            } catch {
                 // 收内存失败不影响功能            
                
            }
             
        }
         // ---------- 交互 ----------        
         protected override void OnMouseLeave(EventArgs e) {
             if (_hoverHot >= 0) {
                 _hoverHot = -1;
                 Cursor = Cursors.Default;
                 Render();
                 
            }
             base.OnMouseLeave(e);
             
        }
         protected override void OnMouseDown(MouseEventArgs e) {
             if (e.Button == MouseButtons.Left) {
                 if (BeginResize(e.Location)) return;
                 var hit = HitTest(e.Location);
                 if (hit >= 0) {
                     // 按下就执行：即使手快、按下和松开之间鼠标动了 1 像素也不会丢点击                    
                    _pressHot = hit;
                     Render();
                     DispatchHot(hit);
                     return;
                     
                }
                 _dragging = true;
                 _dragOffset = e.Location;
                 _dragStartLocation = Location;
                 _dragMoved = false;
                 
            } else if (e.Button == MouseButtons.Right) {
                 _trayMenu.Show(this, e.Location);
                 
            }
             base.OnMouseDown(e);
             
        }
         protected override void OnMouseMove(MouseEventArgs e) {
             if (Resizing) {
                 ResizeToCursor();
                 _expanded = new Rectangle(Location, Size);
                 return;
                 
            }
             if (_dragging) {
                 var screenPoint = PointToScreen(e.Location);
                 Location = new Point(screenPoint.X - _dragOffset.X, screenPoint.Y - _dragOffset.Y);
                 _expanded = new Rectangle(Location, Size);
                 if (!_dragMoved && (Math.Abs(Location.X - _dragStartLocation.X) > 2 || Math.Abs(Location.Y - _dragStartLocation.Y) > 2)) _dragMoved = true;
                 base.OnMouseMove(e);
                 return;
                 
            }
             UpdateResizeCursor(e.Location);
             if (IsResizeEdge(e.Location)) {
                 if (_hoverHot != -1) {
                     _hoverHot = -1;
                     Render();
                     
                }
                 base.OnMouseMove(e);
                 return;
                 
            }
             var hit = HitTest(e.Location);
             if (hit != _hoverHot) {
                 _hoverHot = hit;
                 Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
                 Render();
                 
            }
             base.OnMouseMove(e);
             
        }
         protected override void OnMouseUp(MouseEventArgs e) {
             if (Resizing) {
                 EndResize();
                 PersistPosition();
                 Render();
                 base.OnMouseUp(e);
                 return;
                 
            }
             if (_dragging) {
                 _dragging = false;
                 // 只是点了一下、没有真的拖动：不要走贴边判定，否则点在主窗上会被误判成                
                // "拖到底边松手"，主窗立刻收成球。                
                if (_dragMoved) {
                     if (IsDockedToTaskbar()) {
                         CollapseToBall();
                         base.OnMouseUp(e);
                         return;
                         
                    }
                     _expanded = new Rectangle(Location, Size);
                     // 从球展开的主页面被拖离任务栏边缘：说明用户想把它当常驻小工具，直接收成小长条                    
                    if (_fromBall) {
                         _settings.MiniX = Location.X;   // 不钳 0：副屏在主屏左/上方时负坐标合法
                         _settings.MiniY = Location.Y;
                         _fromBall = false;
                         CollapseToMini();
                         base.OnMouseUp(e);
                         return;
                         
                    }
                     CloseBall();
                     // 主窗被拖离底边了，托盘里的球跟着收掉                    
                    PersistPosition();
                     Render();
                     
                }
                 
            }
             if (_pressHot >= 0) {
                 _pressHot = -1;
                 Render();
                 
            }
             base.OnMouseUp(e);
             
        }
         /// <summary>窗口是不是正骑在任务栏上（拖到底边松手就当作"要收进球"）。</summary>
         private bool IsDockedToTaskbar() {
             var taskbar = Taskbar.Query();
             if (taskbar == null || !Taskbar.DockedBottom(taskbar.Value)) return false;
             var area = Screen.FromControl(this).WorkingArea;
             var tolerance = (int)(DropToBallTolerancePx * _scale);
             return Bounds.Bottom >= area.Bottom - tolerance;
             
        }
         private void DispatchHot(int index) {
             switch (index) {
                 case HotMin: // 最小化：直接缩回托盘那颗球，不改成置顶                    
                CollapseToBall();
                 break;
                 case HotGear: ToggleSettings();
                 break;
                 case HotMem: if (!_boosting) OpenMemoryDialog();
                 break;
                 case HotCache: if (!_boosting) OpenCacheDialog();
                 break;
                 case HotBoost: // 「一键加速」：静默清一遍系统缓存，不弹窗、不动任何进程；按钮转圈显示「加速中…」                    
                StartBoost();
                 break;
                 
            }
             
        }
         protected override void OnMouseDoubleClick(MouseEventArgs e) {
             // 按钮上双击不额外触发（按下时已经执行过动作了）            
            if (e.Button == MouseButtons.Left && HitTest(e.Location) < 0) OpenDetailDialog();
             base.OnMouseDoubleClick(e);
             
        }
         /// <summary>把已经开着的二级页提到普通层最前并激活拿焦点（复用同一实例，不用 TopMost）。</summary>
         private void BringChildToFront(Form? child) {
             if (child == null || child.IsDisposed) return;
             if (child is GlassDialog page) page.Invoker = this;
             if (!child.Visible) child.Show();
             child.BringToFront();
             child.Activate();   // 普通窗：靠激活抬到普通层最前并拿焦点，不用 TopMost 硬推
        }
         /// <summary>把还在屏幕上的窗口推回 topmost 组最前：不动位置、不改尺寸、不激活。</summary>
         private static void Nudge(Form? form) {
             if (form == null || form.IsDisposed || !form.Visible || form.Handle == IntPtr.Zero) return;
             SetWindowPos(form.Handle, TopMostFlag, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
         }
         /// <summary>
         /// 置顶重申：全屏游戏会把自己的窗口压回最前，这里 800ms 轻推一次，
         /// 让长条、球、设置面板始终待在 topmost 组顶部。只在长条置顶开着时跑；主窗与二级页是普通窗，不参与。
         /// </summary>
         private void ReinforceTopMost() {
             if (TestMode) return;   // 自检里别插手，免得干扰点击/截图时序
             if (_captureHold) return;   // 正在截图：这时候往上推就等于把自己塞进截图
             if (!_settings.MiniPinned) return;
             if (GlassDialog.ModalOpen) return;   // 模态弹窗开着：别推 z 序盖住它
             Nudge(_mini);
             Nudge(_ball);
         }
         /// <summary>
         /// 截图让位：遮罩一压上来就停掉置顶重申，免得长条每 800ms 跳到遮罩上面，
         /// 打断框选、让遮罩闪一下。长条照旧显示、照旧可能被拍进去，只是不再抢 z 序；
         /// 窗口状态和置顶开关一概不动，遮罩消失后重申自动恢复。
         /// 枚举窗口 + 查进程名要几十毫秒，扔后台探，别占着 UI 线程拖慢长条的悬停和点击。
         /// </summary>
         private void CheckCaptureOverlay() {
             if (TestMode) return;
             if (!_settings.MiniPinned) {
                 _captureHold = false;
                 return;
             }
             var probes = new List<Rectangle>(3);
             if (_mini is { IsDisposed: false, Visible: true } mini && mini.Handle != IntPtr.Zero) probes.Add(mini.Bounds);
             if (_island is { IsDisposed: false, Visible: true } island && island.Handle != IntPtr.Zero) probes.Add(island.Bounds);
             if (Handle != IntPtr.Zero && Visible) probes.Add(Bounds);
             if (probes.Count == 0) {
                 _captureHold = false;
                 return;
             }
             if (Interlocked.CompareExchange(ref _captureBusy, 1, 0) != 0) return;   // 上一轮还没探完，不叠着跑
             Task.Run(() => {
                 try { _captureHold = CaptureGuard.IsOverlayCovering(probes); }
                 catch { }
                 finally { Interlocked.Exchange(ref _captureBusy, 0); }
             });
         }
         /// <summary>关掉还开着的详情面板（设置已经并进面板，不再有单独的设置弹窗）。</summary>
        private void ClosePopup() => CloseIsland();
         // ---------- 三种形态：主窗 / 小长条 / 任务栏球 ----------        
        /// <summary>最小化：收成屏幕上的小长条，仍然显示勾选项目的主要数据。</summary>
         public void CollapseToMini() {
             if (!Alive) return;
             ClosePopup();
             PersistPosition();
             CloseBall();
             // 长条和球不共存            
            _fromBall = false;
             _timer.Start();
             // 长条要实时刷新，采样别停            
            var mini = _mini;
             if (mini == null || mini.IsDisposed) {
                 mini = new MiniBar(this);
                 _mini = mini;
             mini.SetGameMode(_game.InGame);
                 mini.ExpandRequested += (_, _) => ShowIsland(mini);
                 mini.PinRequested += (_, _) => ToggleMiniPin();
                 mini.FormClosed += (_, _) => {
                     if (ReferenceEquals(_mini, mini)) _mini = null;
                     
                }
                ;
                 
            }
             UpdateMini();
             Hide();
             mini.ShowOnly();
             EnsureBallWatch();
             
        }
         /// <summary>从不带主窗的状态回到主页面（球或长条都先收掉）。</summary>
         internal void ExpandFromMini() {
             CloseIsland();
             CloseMini();
             ShowWindow();
             
        }
         /// <summary>        /// 点小长条：在它正下方弹出详情面板（三个圆环 + 六个动作）。        /// 再点一次长条就收起；长条收起成一条线时面板也一起关。        /// </summary>
         public void ShowIsland(Form anchor) {
             // 双击/连点：面板正在开或关的这三百毫秒里，后面那几下直接吞掉，
             // 免得上一块还在淡出、下一块又淡入，动画叠在一起看着像抽了一下
            var stamp = Environment.TickCount;
             if (_islandToggledAt != 0 && unchecked(stamp - _islandToggledAt) < 320) return;
             _islandToggledAt = stamp;

             if (_island is {
                 IsDisposed: false, Disposing: false 
            }
            ) {
                 // 已经开着：再点一次就是收起；                
                // 只剩一个没显示出来的残壳（比如刚才被鼠标离开自动收掉）就先清掉，重新开                
                var visible = _island.Visible;
                 CloseIsland();
                 if (visible) return;
                 
            }
             var panel = new IslandPanel(this);
             var area = Screen.FromControl(anchor).WorkingArea;
             Point Place(Size size) {
                 // 锚是长条时要按"展开后的底边"留位置：长条此刻可能只剩一条线，直接贴线的话等它展开会压住面板顶
                var bottom = anchor.Bottom;
                 if (ReferenceEquals(anchor, _mini) && _mini is {
                     IsDisposed: false 
                }
                 mb) bottom = Math.Max(bottom, mb.Top + mb.ExpandedHeight);
                 return new(Num.Clamp(anchor.Left + (anchor.Width - size.Width) / 2, area.Left + 4, Math.Max(area.Left + 4, area.Right - size.Width - 4)), Num.Clamp(bottom + 8, area.Top + 4, Math.Max(area.Top + 4, area.Bottom - size.Height - 4)));
                 
            }
             panel.Location = Place(panel.Size);
             _island = panel;
             panel.FormClosed += (_, _) => {
                 if (ReferenceEquals(_island, panel)) _island = null;
                 if (_mini is {
                     IsDisposed: false 
                }
                 bar) bar.SetDetailOpen(false);
                 
            }
            ;
             panel.Show();
             if (panel.ClientSize != panel.DesignSize) panel.ClientSize = panel.DesignSize;
             panel.Location = Place(panel.Size);
             panel.BringToFront();
             panel.Activate();   // 普通窗：打开即到普通层最前并拿焦点，不靠置顶硬推
             if (_mini is {
                 IsDisposed: false 
            }
             mini) mini.SetDetailOpen(true);

        }
         internal void CloseIsland() {
             var panel = _island;
             _island = null;
             if (panel is {
                 IsDisposed: false, Disposing: false 
            }
            ) panel.ClosePanel();
             if (_mini is {
                 IsDisposed: false 
            }
             mini) mini.SetDetailOpen(false);
             
        }
         /// <summary>        /// 「一键加速」：只清三项系统缓存（待机 / 已修改 / 文件缓存），        /// 不碰任何进程，也不弹提示，跑完就完事。        /// </summary>
         // 「加速中」那套反馈：按钮图标转圈 + 文字变「加速中…」+ 另外两个按钮压灰，最少演 420ms        
        private bool _boosting;
         private bool _boostDone;
         // 加速完成后的短暂"加速完成"提示态        
        private int _boostAngle;
         private int _boostStarted;
         private int _boostDoneAt;
         private const int BoostDoneMs = 1100;
         private System.Windows.Forms.Timer? _boostTimer;
         private void StartBoost() {
             if (_boosting) return;
             _boosting = true;
             _boostDone = false;
             _boostAngle = 0;
             _boostStarted = Environment.TickCount;
             if (_boostTimer == null) {
                 _boostTimer = new System.Windows.Forms.Timer {
                     Interval = 30 
                }
                ;
                 _boostTimer.Tick += (_, _) => {
                     _boostAngle = (_boostAngle + 26) % 360;
                     if (_boosting) {
                         Render();
                         
                    } else if (_boostDone && unchecked(Environment.TickCount - _boostDoneAt) >= BoostDoneMs) {
                         // 提示够了，恢复成「一键加速」                        
                        _boostDone = false;
                         _boostTimer?.Stop();
                         Render();
                         
                    }
                     
                }
                ;
                 
            }
             _boostTimer.Start();
             Render();
             _ = RunBoostAsync();
             
        }
         private async System.Threading.Tasks.Task RunBoostAsync() {
             try {
                 await SilentOptimizeAsync();
                 
            } catch {
                 // 静默：失败也不弹            
                
            }
             // 清理往往几十毫秒就完了，留个最短展示时间，别让"加速中…"一闪而过像没反应            
            var left = 420 - unchecked(Environment.TickCount - _boostStarted);
             if (left > 0) await System.Threading.Tasks.Task.Delay(left);
             _boosting = false;
             _boostDone = true;
             _boostDoneAt = Environment.TickCount;
             _boostTimer?.Start();
             // 计时器继续跑，到点把「加速完成」收回去            
            if (Alive) Render();
             
        }
         public System.Threading.Tasks.Task SilentOptimizeAsync() {
             return System.Threading.Tasks.Task.Run(() => {
                 try {
                     Core.Diag.Write($"[boost] 小火箭 InGame={_game.InGame} 口径={(_game.InGame ? "轻" : "重")}");
                     MemoryOptimizer.DeepBoost(_game.InGame);   // 小火箭深度加速；游戏模式只走轻口径，不影响游戏 
                } catch {
                     // 一键加速是静默的：失败也不弹窗，下一次采样照常刷新数值                
                    
                }
                 
            }
            );
             
        }
         private void CloseMini() {
             var mini = _mini;
             _mini = null;
             if (mini is {
                 IsDisposed: false, Disposing: false 
            }
            ) mini.Close();
             
        }
         /// <summary>收起成任务栏里的小圆球（显示内存百分比）。</summary>
         public void CollapseToBall() {
             if (!Alive) return;
             ClosePopup();
             PersistPosition();
             CloseIsland();
             // 详情面板跟着收掉            
            CloseMini();
             // 球和长条不共存            
            var ball = _ball;
             if (ball == null || ball.IsDisposed) {
                 ball = new BallForm(this);
                 _ball = ball;
                 ball.ExpandRequested += ExpandFromBall;
                 ball.FormClosed += (_, _) => {
                     if (ReferenceEquals(_ball, ball)) _ball = null;
                     
                }
                ;
                 
            }
             Hide();
             ball.Show();
             // 已经是显示状态时是空操作，不会重建窗口            
            ball.RefreshPixels();
             // 立刻把像素推一遍，别等下一次同步，避免任务栏重绘时球闪空            
            ball.UpdateStats((int)Math.Round(CpuPercent), (int)Math.Round(CpuTemp), RamPercent);
             EnsureBallWatch();
             
        }
         /// <summary>点球 → 展开成贴着任务栏上方、横向居中于球的主窗，球本身继续留在托盘里。</summary>
         private void ExpandFromBall(BallForm ball) {
             if (!ReferenceEquals(_ball, ball)) return;
             // 主窗已经在台面上（从球展开后用户又点了球）：只把主窗提到前面            
            if (Visible) {
                 Activate();
                 return;
                 
            }
             var anchor = ball.AnchorBounds;
             var size = ExpandedSize();
             var area = Screen.FromRectangle(anchor).WorkingArea;
             var x = anchor.Left + anchor.Width / 2 - size.Width / 2;
             var y = area.Bottom - size.Height - 8;
             _expanded = new Rectangle(x, y, size.Width, size.Height);
             _expanded.X = Num.Clamp(_expanded.X, area.Left, Math.Max(area.Left, area.Right - size.Width));
             _expanded.Y = Num.Clamp(_expanded.Y, area.Top, Math.Max(area.Top, area.Bottom - size.Height));
             // 先把窗口摆到目标位置、把像素画好，最后才 Show，            
            // 否则会先按收起前的老位置亮一帧（看起来就是从旧位置闪过来）            
            Bounds = _expanded;
             RelayoutWindow();
             ShowWindow();
             _fromBall = true;
             // 记住来源：拖离底边要收成小长条
             // 球展开同样保留 ShowWindow 的 500ms 免收期（用户定）：展开瞬间鼠标还在球上，不误收
             Render();
             EnsureBallWatch();
             _timer.Start();
             
        }
         /// <summary>主窗离开底边（被拖走、或者收起来）时，把托盘里的球收掉。</summary>
          /// <summary>
         /// 退出时把兄弟窗体（面板 / 长条 / 球 / 详情页…）都藏起来并断开引用，
         /// 但不在这里 Close —— 见 FormClosing 里的说明：枚举中途删项会抛"集合已修改"。
         /// </summary>
         private void HideSiblingsForExit() {
             HideForExit(_island);
             HideForExit(_mini);
             HideForExit(_ball);
             HideForExit(_detailForm);
             HideForExit(_memoryForm);
             HideForExit(_cacheForm);
             _island = null;
             _mini = null;
             _ball = null;
             _detailForm = null;
             _memoryForm = null;
             _cacheForm = null;
         }

         private static void HideForExit(Form? form) {
             if (form is not { IsDisposed: false, Disposing: false }) return;
             try { form.Hide(); } catch { /* 收尾阶段窗体可能已经没了 */ }
         }

        private void CloseBall() {
             var ball = _ball;
             _ball = null;
             if (ball is {
                 IsDisposed: false, Disposing: false 
            }
            ) ball.Close();
             
        }
         /// <summary>        /// 只有"已经是球状态"（任务栏里有我们的球）时，点到窗口外面才把主窗收回球。        /// 不用全局鼠标钩子：钩子回调跑在 UI 线程上，窗口在重绘时会把系统鼠标输入一起拖住，        /// 表现为鼠标滑过界面很卡。改成 40ms 轮询按键状态，开销可以忽略，也不影响光标。        /// </summary>
         private void EnsureBallWatch() {
             if (_clickPoll != null) return;
             _clickPoll = new System.Windows.Forms.Timer {
                 Interval = 40 
            }
            ;
             _clickPoll.Tick += (_, _) => Core.Probe.Run("PollMouse", PollMouseButtons);
             _clickPoll.Start();
             
        }
         private void PollMouseButtons() {
             CheckHoverLifetime();
             var left = IsKeyDown(VkLeftButton);
             var right = IsKeyDown(VkRightButton);
             if ((left && !_leftDownPrev) || (right && !_rightDownPrev)) HandleOutsideClick(Cursor.Position);
             _leftDownPrev = left;
             _rightDownPrev = right;
             
        }
         private static bool IsKeyDown(int vk) {
             try {
                 return (GetAsyncKeyState(vk) & 0x8000) != 0;
                 
            } catch {
                 return false;
                 
            }
             
        }
         /// <summary>
         /// 主窗悬停寿命（P2）：展开后 500ms 免收；之后鼠标离开主窗与托盘球两个独立矩形满 500ms，
         /// 到期再读一次鼠标位置，仍在两窗之外才 CollapseToBall()。期间回到任一窗口取消计时。
         /// 长条/二级页/设置面板不算"里面"；页面不随主窗关闭（P4）。模态弹窗开着时不收。
         /// </summary>
         private void CheckHoverLifetime() {
             if (TestMode || !Visible || _dragging || GlassDialog.ModalOpen) { _hoverLeaveDeadline = DateTime.MinValue; return; }
             if (_ball is not { IsDisposed: false, Visible: true } ball) { _hoverLeaveDeadline = DateTime.MinValue; return; }
             var now = DateTime.Now;
             if (now < _expandGraceUntil) { _hoverLeaveDeadline = DateTime.MinValue; return; }
             var cursor = Cursor.Position;
             if (Bounds.Contains(cursor) || ball.Bounds.Contains(cursor)) { _hoverLeaveDeadline = DateTime.MinValue; return; }
             if (_hoverLeaveDeadline == DateTime.MinValue) { _hoverLeaveDeadline = now.AddMilliseconds(500); return; }
             if (now < _hoverLeaveDeadline) return;
             _hoverLeaveDeadline = DateTime.MinValue;
             cursor = Cursor.Position;   // 到期再读一次，不无条件收
             if (Bounds.Contains(cursor) || ball.Bounds.Contains(cursor)) return;
             CollapseToBall();
        }
         private void HandleOutsideClick(Point screenPoint) {
             if (TestMode) return;
             if (_ball is not {
                 IsDisposed: false 
            }
            ) return;
             // 不是球状态就别收            
            if (!Visible || GlassDialog.ModalOpen) return;   // 页面开着不挡收起（P4），模态弹窗开着才让路
             if (DateTime.Now < _expandGraceUntil) return;            
            // 点在自己任何一个窗口上都算"里面"：主窗、球、长条、二级页、提示框            
            foreach (Form form in Application.OpenForms) {
                 if (!form.Visible) continue;
                 if (form.Bounds.Contains(screenPoint)) return;
                 
            }
             CollapseToBall();
             
        }
         private void MinimizeToTray() {
             ClosePopup();
             Hide();
             
        }
         private void ShowWindow() {
             _expandGraceUntil = DateTime.Now.AddMilliseconds(500);
             // 主页面和长条不同时在场：长条、动作面板开着就先收掉            
            CloseIsland();
             CloseMini();
             _fromBall = false;
             if (_expanded.Width > 0 && _expanded.Height > 0) Bounds = _expanded;
             Show();
             ApplyControlLayout();
             EnsureBallWatch();
             Render();
             
        }
         /// <summary>现在是不是"托盘球"那一态（设置页的「放至托盘」开关要按这个亮，别按主窗可不可见算）。</summary>
         internal bool IsBallMode => _ball is {
             IsDisposed: false,
            Disposing: false,
            Visible: true
        };

         internal void ToggleVisible() {             if (Visible) {
                 // 主页面收起来就回到小长条（三态里长条是"常态"）                
                CollapseToMini();
                 return;
                 
            }
             if (_ball is {
                 IsDisposed: false 
            }
             ball) {
                 ExpandFromBall(ball);
                 return;
                 
            }
             ShowWindow();
             
        }
                 private int _islandToggledAt;

        private void ToggleSettings() {
            // 面板正在开/关的那三百毫秒里，双击的第二、第三下直接吞掉：
            // 否则上一块还在收、下一块已经开，动画叠在一起看着就是"抽一下"。

            // 设置已并进详情面板：有就收起来，没有就从长条下面拉出来
            if (_island is { IsDisposed: false, Disposing: false }) {
                _island.ClosePanel();
                return;
            }
            if (_mini is { IsDisposed: false, Visible: true } bar) ShowIsland(bar);
            else ShowIsland(this);
        }

        /// <summary>换主题：写盘 + 立刻重画主页面、详情面板、小长条。</summary>
        internal void SetTheme(ThemeKind kind) {
            _settings.Theme = (int)kind;
            _settings.Save();
            Theme.Set(kind);
            Render();
            _island?.Repaint();
            _mini?.Repaint();
        }

        /// <summary>任务栏外观：写盘并立刻交给注入模块（0 关 / 1 全透明 / 2 模糊 / 3 亚克力）。</summary>
        internal void SetTaskbarGlass(int mode)
        {
            // 不支持的机器（Win10）一律不改、不写盘：连设置里的值都保持原样，
            // 免得将来换到 Win11 机器上打开就是一个"随手点出来"的档位。
            if (!Core.TaskbarGlass.Supported) return;
            if (mode < 0 || mode > 3) mode = 0;
            Core.Diag.Write($"SetTaskbarGlass({mode}) 进入 TestMode={TestMode}");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _settings.TaskbarGlassMode = mode;
            _settings.TaskbarEnabled = true;

            // 在设置页选全局档位时，顺手清掉"当前场景"那条单独设置：
            // 否则那条例外会一直盖着全局档位，怎么点都看不到变化（用户说的"生效后不会再变"就是这个）。
            var state = TaskbarState.Current();
            if (TaskbarState.OverrideOf(_settings, state) >= 0)
            {
                TaskbarState.SetOverride(_settings, state, -1);
                Core.Diag.Write($"清掉场景「{TaskbarState.NameOf(state)}」的单独档位，让全局「{TaskbarGlass.NameOf(mode)}」生效");
            }

            _settings.Save();
            if (!TestMode) TaskbarState.ApplyNow(_settings);
            Core.Diag.Write($"SetTaskbarGlass({mode}) 完成 {Core.Diag.Ms(sw)}ms 当前档位={_settings.TaskbarGlassMode}");
        }

        /// <summary>设置页里那个「关」：只关外观，不动总开关里的细线等其它设置。</summary>
        internal void SetTaskbarEnabled(bool on)
        {
            _settings.TaskbarEnabled = on;
            _settings.Save();
            if (!TestMode) TaskbarState.ApplyNow(_settings);
        }

        internal void SetTaskbarLine(bool show)
        {
            _settings.TaskbarLine = show;
            _settings.Save();
            if (!TestMode) TaskbarState.ApplyNow(_settings);
        }

        /// <summary>任务栏现在到底用的哪一档：被「按场景」盖住时要说清楚，否则用户会以为设置没生效。</summary>
        internal string TaskbarHint()
        {
            if (!_settings.TaskbarEnabled) return "已关闭";
            var state = TaskbarState.Current();
            var set = TaskbarState.OverrideOf(_settings, state);
            if (set >= 0) return "按场景·" + TaskbarState.NameOf(state) + "：" + TaskbarGlass.NameOf(set);
            return string.Empty;
        }

        /// <summary>把所有「按场景」恢复成跟随全局。</summary>
        internal void ClearTaskbarOverrides()
        {
            foreach (var state in TaskbarState.All) TaskbarState.SetOverride(_settings, state, -1);
            _settings.Save();
            if (!TestMode) TaskbarState.ApplyNow(_settings);
        }

        internal void SetTaskbarStateMode(TbState state, int mode)
        {
            Core.Diag.Write($"SetTaskbarStateMode({state},{mode}) 进入 TestMode={TestMode} 当前场景={TaskbarState.Current()}");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            TaskbarState.SetOverride(_settings, state, mode);
            _settings.Save();
            if (!TestMode) TaskbarState.ApplyNow(_settings);
            Core.Diag.Write($"SetTaskbarStateMode({state},{mode}) 完成 {Core.Diag.Ms(sw)}ms");
        }
        // ---------- 自更新 ----------        
        private bool _updateBusy;
         private System.Windows.Forms.Timer? _updateTimer;
         /// <summary>被「稍后」过的版本，本次运行不再重复弹窗。</summary>
         private int _silentSkipCode;
         /// <summary>        /// 启动 10 秒后安静地看一眼有没有新版，之后每 6 小时再看一次；自检模式下不跑，免得干扰断言。        /// 单文件拿走也能用：更新源走公网，不依赖同目录有没有 SysDeckRelease.exe。        /// 连不上只当没查过，不打扰用户。        /// </summary>
         private void StartSilentUpdateCheck() {
             if (TestMode) return;
             // 没有更新源（BaseUrl 为空）就别开定时器：既不联网，也不在托盘留无用的定时任务
             if (string.IsNullOrEmpty(Updater.BaseUrl)) return;
             _updateTimer = new System.Windows.Forms.Timer {
                 Interval = 10000 
            }
            ;
             _updateTimer.Tick += (_, _) => {
                 if (_updateTimer != null) _updateTimer.Interval = 6 * 60 * 60 * 1000;
                 Updater.CleanupResidue();
                 // 更新时替换进程自己就在 update 里，退出前删不掉，隔 10 秒再补一次                
                CheckUpdates(false);
                 
            }
            ;
             _updateTimer.Start();
             
        }
         /// <summary>manual=true 时无论成功失败都给反馈；启动静默检查只在发现新版时弹窗。</summary>
         public void CheckUpdates(bool manual) {
             if (_updateBusy) {
                 if (manual) ShowNotice("检查更新", "正在检查，请稍候…");
                 return;
                 
            }
             _updateBusy = true;
             ThreadPool.QueueUserWorkItem(_ => {
                 var ok = Updater.TryCheck(out var info, out var error); try {
                     BeginInvoke(new Action(() => {
                         _updateBusy = false; if (!Alive) return; OnUpdateChecked(ok, info, error, manual); 
                    }
                    )); 
                } catch (Exception ex) when (ex is InvalidOperationException || ex is ObjectDisposedException) {
                     // 窗口已经关了                
                    
                }
                 
            }
            );
             
        }
         private void OnUpdateChecked(bool ok, UpdateInfo? info, string error, bool manual) {
             if (!ok) {
                 if (manual) ShowNotice("检查更新", "没能连上更新服务器", error, "不影响正常使用，稍后再试。");
                 return;
                 
            }
             if (info == null || info.Code <= Updater.CurrentCode) {
                 if (manual) ShowNotice("检查更新", "当前已是最新版本 v" + Updater.VersionText + "，不用更新。");
                 return;
                 
            }
             // 静默检查时，同一个版本被「稍后」过一次就不再每 6 小时来烦人；手动检查照常弹。            
            if (!manual && info.Code == _silentSkipCode) return;
             // 更新说明按行拆开、逐条编号：一条一行，别再挤成一长行            
            var noteLines = new List<string>();
             if (!string.IsNullOrWhiteSpace(info.Notes)) {
                 foreach (var raw in info.Notes.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')) {
                     var text = raw.Trim();
                     if (text.Length > 0) noteLines.Add(text);
                     
                }
                 
            }
             var lines = new List<string> {
                 "大小 " + (info.Size / 1048576.0).ToString("0.0") + " MB · 校验通过后自动替换并重启" 
            }
            ;
             for (var i = 0; i < noteLines.Count && i < 8; i++) lines.Add(Numbered(noteLines[i], i + 1));
             bool go;
             using (var dialog = new ConfirmForm("发现新版本", "v" + Updater.VersionText + " → v" + info.Version, "下载并更新", "稍后", lines.ToArray())) {
                 dialog.Detail = string.IsNullOrWhiteSpace(info.Notes) ? string.Empty : info.Notes.Trim();
                 dialog.TopMost = true;
                 GlassDialog.PushModal();
                 try { go = dialog.ShowDialog(PickOwner()) == DialogResult.OK; }
                 finally { GlassDialog.PopModal(); }
                 
            }
             if (go) DownloadAndApply(info);
             else if (!manual) _silentSkipCode = info.Code;
             
        }
         /// <summary>「1. 」前缀；原文自己带了 1. / 1、/ 1) 就先去掉，免得出现「1. 1、…」。</summary>
         private static string Numbered(string text, int index) {
             var cut = 0;
             while (cut < text.Length && char.IsDigit(text[cut])) cut++;
             if (cut > 0 && cut < text.Length && (text[cut] == '.' || text[cut] == '、' || text[cut] == ')')) text = text.Substring(cut + 1).TrimStart();
             return index + ". " + text;
             
        }
         private void DownloadAndApply(UpdateInfo info) {
             _updateBusy = true;
             var notice = new NoticeForm("正在下载更新", "v" + info.Version + " · " + (info.Size / 1048576.0).ToString("0.0") + " MB", "下载完成后会自动重启，请不要手动关闭程序。");
             notice.ShowAndActivate(PickOwner());
             ThreadPool.QueueUserWorkItem(_ => {
                 Directory.CreateDirectory(Updater.UpdateDir); var package = Updater.PackagePath; var ok = Updater.TryDownload(info, package, out var error); try {
                     BeginInvoke(new Action(() => {
                         _updateBusy = false; try {
                             notice.Close(); 
                        } catch {
                             
                        }
                         if (!ok) {
                             ShowNotice("更新失败", "下载或校验没过，已放弃本次更新", error, "程序仍在用当前版本，可以稍后再试。"); return; 
                        }
                         if (!Updater.LaunchApply(package, out var launchError)) {
                             ShowNotice("更新失败", "更新进程没有起来", launchError); return; 
                        }
                         ExitForUpdate(); 
                    }
                    )); 
                } catch (Exception ex) when (ex is InvalidOperationException || ex is ObjectDisposedException) {
                     
                }
                 
            }
            );
             
        }
         /// <summary>为更新让路：存盘、收窗、退进程，剩下的替换交给 --apply-update 分支。</summary>
         private void ExitForUpdate() {
             try {
                 _timer.Stop();
                 _warmTimer?.Stop();
                 
            } catch {
                 
            }
             try {
                 PersistPosition();
                 _settings.Save();
                 
            } catch {
                 
            }
             try {
                 ClosePopup();
                 
            } catch {
                 
            }
             try {
                 CloseIsland();
                 
            } catch {
                 
            }
             try {
                 CloseMini();
                 
            } catch {
                 
            }
             try {
                 _tray.Visible = false;
                 
            } catch {
                 
            }
             Environment.Exit(0);
             
        }
         private IWin32Window PickOwner() {
             if (_mini is {
                 IsDisposed: false, Visible: true 
            }
            ) return _mini;
             if (_ball is {
                 IsDisposed: false, Visible: true 
            }
            ) return _ball;
             return this;
             
        }
         private void ShowNotice(string title, string lead, params string[] lines) {
             using var dialog = new NoticeForm(title, lead, lines);
             dialog.Shown += (_, _) => GlassDialog.TryActivateAutomatically(dialog, "ShowNotice");
             GlassDialog.PushModal();
             try { dialog.ShowDialog(PickOwner()); }
             finally { GlassDialog.PopModal(); }
             
        }
         private void PersistPosition() {
             _settings.WindowX = _expanded.X;
             _settings.WindowY = _expanded.Y;
             _settings.Save();
             
        }
         /// <summary>自检用：直接走托盘「退出」那条收尾路径（跳过确认框），用来复现退出崩溃。</summary>
         internal void ExitFromTrayForTest() {
             ExitApp();
        }
         private void ExitApp() {
             ThemedMenu.OutsideClick.DetachAll();   // 双保险：退出路径上不留任何后台监听
             _timer.Stop();
             PersistPosition();
             _settings.Save();
             ClosePopup();
             CloseIsland();
             CloseMini();
             _detailForm?.Close();
             _memoryForm?.Close();
             _cacheForm?.Close();
             _tray.Visible = false;
             StopReads();
             Application.Exit();
             
        }
         // ---------- 绘制 ----------        
        protected override void PaintContent(Graphics g, Size size, float scale) {
             g.ScaleTransform(scale, scale);
             var w = size.Width / scale;
             var h = size.Height / scale;
             // 底板就是那层白霜玻璃（DrawPlate），这里只画字和图形            
            TextOut(g, "系统状态", _fTitle, Theme.P.TextStrong, new RectangleF(14f, 8f, 160f, 18f), ContentAlignment.MiddleLeft);
             TextOut(g, "拖离任务栏自动置顶", _fHint, Theme.P.Hint, new RectangleF(w - 34f - 8f - 150f, 8f, 150f, 18f), ContentAlignment.MiddleRight);
             DrawChromeButton(g, HotMin, "—");
             // 三个占比圆环：CPU / 内存 / GPU
            var m = _monitor;
             var fastRam = m == null ? FastStats.Ram() : default;
             var cruPct = m != null ? (int)Math.Round(Num.Clamp(m.CpuLoad, 0, 100)) : (int)Math.Round(Num.Clamp(FastStats.CpuPercent(), 0, 100));
             var ramPct = m != null ? (int)Math.Round(Num.Clamp(m.RamLoadPct, 0, 100)) : (int)Math.Round(Num.Clamp(fastRam.Percent, 0, 100));
             var gruPct = m == null || m.GpuStale ? -1 : (int)Math.Round(Num.Clamp(m.GpuLoad, 0, 100));
             DrawRing(g, 0, cruPct, Theme.P.Cpu, "CPU");
             DrawRing(g, 1, ramPct, Theme.P.Ram, "内存");
             DrawRing(g, 2, gruPct, Theme.P.Gpu, "GPU");
             var usedGb = m != null ? m.RamUsedGb : fastRam.UsedGb;
             var totalGb = m != null ? m.RamTotalGb : fastRam.TotalGb;
             var memText = totalGb > 0.1 ? $"物理内存 {usedGb:0.0} / {totalGb:0.0} GB" : "物理内存 --";
             TextOut(g, $"{memText} · 运行 {GetTickCount64() / 3_600_000UL} 小时", _fInfo, Theme.P.TextMuted, new RectangleF(6f, InfoTop - 3f, w - 12f, 20f), ContentAlignment.MiddleCenter);
             // 底部三项主操作：清缓存 / 一键加速 / 内存优化（加速在正中）            
            DrawActionCell(g, HotCache, 2, "清缓存");
             DrawActionCell(g, HotBoost, 0, "一键加速");
             DrawActionCell(g, HotMem, 1, "内存优化");
             
        }
         private void DrawChromeButton(Graphics g, int index, string glyph) {
             var rect = _hotRects[index];
             using var path = RoundedPath(RectangleF.Inflate(rect, -0.5f, -0.5f), 6f);
             // 平时不铺底色，悬停/按下才淡淡染一层，深色主题下才不会出现一块突兀的白底
            var alpha = index == _pressHot ? 54 : index == _hoverHot ? 32 : 0;
             if (alpha > 0) using (var fill = new SolidBrush(Color.FromArgb(alpha, Theme.P.Hint))) g.FillPath(fill, path);
             TextOut(g, glyph, _fButton, Theme.P.Hint, rect, ContentAlignment.MiddleCenter);
             
        }
         /// <summary>底部大按钮：图标 + 文字，风格跟置顶小长条/详情面板一致（深色字，压在白霜上）。</summary>
         private void DrawActionCell(Graphics g, int index, int glyph, string label)
        {
            var rect = _hotRects[index];
            if (rect.Width <= 0.5f || rect.Height <= 0.5f) return;   // 布局没算完就先不画

            var boosting = index == HotBoost && _boosting;
            var done = index == HotBoost && _boostDone;
            var lit = _hoverHot == index && !_boosting && !_boostDone;
            var press = _pressHot == index && !_boosting && !_boostDone;
            var dim = _boosting && !boosting;

            // 跟详情面板的动作格同一块浮板：底影 + 上亮下暗渐变 + 顶高光 + 底暗线
            IslandPanel.DrawEmboss(g, rect, 9f, Theme.P, lit || press, !dim);

            var iconAlpha = dim ? 90 : lit || press ? 255 : 214;
            var textAlpha = dim ? 90 : lit || press ? 255 : 232;
            var labelText = boosting ? "加速中…" : done ? "加速完成" : label;
            var labelColor = done ? Theme.P.Success : Color.FromArgb(textAlpha, Theme.P.CellText);
            var iconColor = done ? Theme.P.Success : Color.FromArgb(iconAlpha, Theme.P.CellIcon);

            // 图标 + 文字当成一整组居中：原来文字在右侧余量里居中，整块看着偏右
            const float iconSize = 17f;
            const float iconGap = 7f;
            var textW = g.MeasureString(labelText, _fButton, PointF.Empty, StringFormat.GenericTypographic).Width;
            var group = iconSize + iconGap + textW;
            var x0 = rect.X + Math.Max(5f, (rect.Width - group) / 2f);

            var icon = new RectangleF(x0, rect.Y + (rect.Height - iconSize) / 2f, iconSize, iconSize);
            if (boosting)
            {
                var spinner = RectangleF.Inflate(icon, -1.4f, -1.4f);
                using var track = new Pen(Color.FromArgb(70, Theme.P.Accent), 1.8f);
                g.DrawEllipse(track, spinner);
                using var arc = new Pen(Color.FromArgb(240, Theme.P.Accent), 1.9f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawArc(arc, spinner, _boostAngle, 250f);
            }
            else if (done)
            {
                DrawCheckMark(g, RectangleF.Inflate(icon, 0.6f, 0.6f), Theme.P.Success, 2.3f);
            }
            else
            {
                Glyph.Draw(g, glyph, icon, iconColor, 1.4f);
            }

            TextOut(g, labelText, _fButton, labelColor,
                new RectangleF(x0 + iconSize + iconGap, rect.Y, textW + 2f, rect.Height), ContentAlignment.MiddleLeft);
        }

         /// <summary>加速完成提示用的小勾。</summary>
         private static void DrawCheckMark(Graphics g, RectangleF box, Color color, float width) {
             using var pen = new Pen(color, width) {
                 StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round 
            }
            ;
             var pts = new[] {
                 new PointF(box.X + box.Width * 0.10f, box.Y + box.Height * 0.55f), new PointF(box.X + box.Width * 0.40f, box.Y + box.Height * 0.82f), new PointF(box.X + box.Width * 0.92f, box.Y + box.Height * 0.20f) 
            }
            ;
             g.DrawLines(pen, pts);
             
        }
         /// <summary>占比圆环：底色轨道 + 彩色进度弧 + 中间的百分比；percent 为负表示这一拍没读到。</summary>
         private void DrawRing(Graphics g, int index, int percent, Color color, string label) {
             var cx = index switch {
                 0 => 62f, 1 => LogicalWidth / 2f, _ => LogicalWidth - 62f 
            }
            ;
             var cy = RingCenterY;
             var known = percent >= 0;
             var pct = Num.Clamp(percent, 0, 100);
             using (var track = new Pen(Theme.P.RingTrack, 5.4f)) g.DrawEllipse(track, cx - RingRadius, cy - RingRadius, RingRadius * 2f, RingRadius * 2f);
             var sweep = pct * 3.6f;
             if (known && sweep > 0.6f) {
                 using var arc = new Pen(color, 5.4f) {
                     StartCap = LineCap.Round, EndCap = LineCap.Round 
                }
                ;
                 g.DrawArc(arc, cx - RingRadius, cy - RingRadius, RingRadius * 2f, RingRadius * 2f, -90f, sweep);
                 
            }
             TextOut(g, known ? $"{pct}%" : "--", _fRing, Theme.P.RingText, new RectangleF(cx - RingRadius, cy - 12f, RingRadius * 2f, 24f), ContentAlignment.MiddleCenter);
             TextOut(g, label, _fSub, color, new RectangleF(cx - 40f, cy + RingRadius + 2f, 80f, 16f), ContentAlignment.MiddleCenter);
             
        }
         private void Section(Graphics g, float y, string label, string value, Color accent, string detail, float percent, float width) {
             // 第一行：名称 + 数值；第二行：备注（整行宽度右对齐，字更大更清楚）；第三行：进度条            
            TextOut(g, label, _fLabel, Color.FromArgb(30, 42, 60), new RectangleF(12, y, 60, 22));
             TextOut(g, value, _fLabel, accent, new RectangleF(58, y, width - 46, 22));
             TextOut(g, detail, _fDetail, Color.FromArgb(52, 66, 86), new RectangleF(12, y + 16, width, 17), ContentAlignment.MiddleRight);
             var bar = new RectangleF(12, y + 33, width, 5);
             using (var back = new SolidBrush(Color.FromArgb(58, 88, 108, 132))) g.FillRectangle(back, bar);
             var filled = bar.Width * Num.Clamp(percent, 0f, 1f);
             if (filled > 1) {
                 using var brush = new LinearGradientBrush( new RectangleF(bar.X, bar.Y, Math.Max(2f, filled), bar.Height), Color.FromArgb(235, accent), Color.FromArgb(255, accent), 0f);
                 g.FillRectangle(brush, new RectangleF(bar.X, bar.Y, filled, bar.Height));
                 
            }
             
        }
         private static Icon CreateIcon() {
             // 直接用 exe 里嵌入的应用图标（白猫），文件图标和托盘图标保持一致            
            try {
                 var exe = Application.ExecutablePath;
                 var icon = Icon.ExtractAssociatedIcon(exe);
                 if (icon != null) return icon;
                 var module = System.Diagnostics.Process.GetCurrentProcess().MainModule;
                 if (module?.FileName != null) {
                     var fromModule = Icon.ExtractAssociatedIcon(module.FileName);
                     if (fromModule != null) return fromModule;
                     
                }
                 
            } catch {
                 // 取不到就回落到手绘图标            
                
            }
             var bitmap = new Bitmap(32, 32);
             IntPtr handle = IntPtr.Zero;
             try {
                 using (var g = Graphics.FromImage(bitmap)) {
                     g.SmoothingMode = SmoothingMode.AntiAlias;
                     g.Clear(Color.Transparent);
                     using (var brush = new SolidBrush(Color.FromArgb(76, 154, 255))) g.FillEllipse(brush, 2, 2, 28, 28);
                     using (var pen = new Pen(Color.White, 2f)) {
                         g.DrawLine(pen, 16, 16, 16, 8);
                         g.DrawLine(pen, 16, 16, 23, 20);
                         
                    }
                     
                }
                 // FromHandle 只是包一层，HICON 的归属还是调用方：复制一份再销毁，别把句柄漏掉                
                handle = bitmap.GetHicon();
                 using var temp = Icon.FromHandle(handle);
                 return (Icon)temp.Clone();
                 
            } finally {
                 if (handle != IntPtr.Zero) DestroyIcon(handle);
                 bitmap.Dispose();
                 
            }
             
        }
         
    }
    
}
