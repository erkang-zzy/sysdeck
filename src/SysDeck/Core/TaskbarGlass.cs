using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SysDeck.Core
{
    /// <summary>
    /// 任务栏透明/模糊：把自己的 SysDeckTap.dll 注入 explorer 的任务栏线程，
    /// 通过 XAML Diagnostics 把任务栏背景的 Fill 刷换掉。
    /// 档位写在 %LOCALAPPDATA%\SysDeck\tap-mode.txt，DLL 那边每 700ms 读一次，变了就实时应用。
    /// 0=关（还原原生刷）1=全透明 2=模糊 3=亚克力
    /// </summary>
    public static class TaskbarGlass
    {
        public const int ModeOff = 0;
        public const int ModeClear = 1;
        public const int ModeBlur = 2;
        public const int ModeAcrylic = 3;

        private static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysDeck", "tap");

        private static readonly string ModeFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysDeck", "tap-mode.txt");

        private static string? _dllPath;
        private static int _injectedIntoPid;
        private static int _injectTries;
        private static volatile int _wantMode = ModeOff;
        private static Thread? _watch;
        private static volatile bool _watching;

        /// <summary>
        /// 本机能不能做任务栏透明：只有 Win11（build ≥ 22000）的任务栏是 XAML 岛，才有可改的
        /// Taskbar.TaskbarBackground。Win10 是经典窗口，注入进去连不上、白跑 30 秒，
        /// 所以这里一次性判定，后面所有注入入口一律先看它。
        /// 用 RtlGetVersion 而不是 Environment.OSVersion：后者受 manifest 里的 supportedOS 影响，
        /// 没写全时会报成 6.2（Win8），判断就废了。
        /// </summary>
        public static bool Supported { get; } = ProbeSupported();

        private static bool ProbeSupported()
        {
            // 自检用：假装自己是 Win10，验证"不支持时一个字节都不往 explorer 里塞"
            if (Environment.GetEnvironmentVariable("SYSDeck_FAKE_OLDOS") == "1") return false;

            try
            {
                var info = new OsVersionInfo { Size = Marshal.SizeOf(typeof(OsVersionInfo)) };
                if (RtlGetVersion(ref info) == 0 && info.Major > 0) return info.Build >= 22000;
            }
            catch
            {
                // 取不到版本就退回托管版本号
            }

            return Environment.OSVersion.Version.Build >= 22000;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OsVersionInfo
        {
            public int Size;
            public int Major;
            public int Minor;
            public int Build;
            public int Platform;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string ServicePack;
            public short ServicePackMajor;
            public short ServicePackMinor;
            public short SuiteMask;
            public byte ProductType;
            public byte Reserved;
        }

        [DllImport("ntdll.dll", CharSet = CharSet.Unicode)]
        private static extern int RtlGetVersion(ref OsVersionInfo info);

        public static string NameOf(int mode) => mode switch
        {
            ModeClear => "全透明",
            ModeBlur => "模糊",
            ModeAcrylic => "亚克力",
            _ => "关"
        };

        private static string TokenOf(int mode) => mode switch
        {
            ModeClear => "clear",
            ModeBlur => "blur",
            ModeAcrylic => "acrylic",
            _ => "off"
        };

        /// <summary>从 exe 里取内置的 DLL，按内容哈希落盘（换新版就是新文件名，不会撞已被加载的旧文件）。</summary>
        private static string? EnsureDll()
        {
            if (!Supported) return null;   // Win10：连解压都不做，磁盘上不留痕迹
            if (_dllPath != null) return _dllPath;
            try
            {
                using var stream = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("SysDeck.SysDeckTap.dll");
                if (stream == null) return null;

                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var bytes = ms.ToArray();

                string hash;
                using (var sha = SHA256.Create())
                    hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").Substring(0, 8).ToLowerInvariant();

                Directory.CreateDirectory(Dir);
                var path = Path.Combine(Dir, "SysDeckTap-" + hash + ".dll");
                if (!File.Exists(path)) File.WriteAllBytes(path, bytes);

                // 告诉 explorer 里那些常驻副本谁才是最新的：老的自己会退出，不会跟新的抢着改刷子
                try
                {
                    File.WriteAllText(Path.Combine(Path.GetDirectoryName(Dir)!, "tap-current.txt"),
                        Path.GetFileName(path), new UTF8Encoding(false));
                }
                catch
                {
                    // 写不了就退化成"谁后注入谁生效"
                }

                _dllPath = path;
                return path;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>切档：先写档位文件（已注入的话 DLL 会自己实时应用），需要时再注入。
        /// 文件内容两行：第一行档位，第二行细线（1 显示 / 0 隐藏）。</summary>
        public static void Apply(int mode, bool showLine = false)
        {
            // Win10 直接不动：不写档位文件、不敲事件、不注入，界面那边由 UI 层说明"仅 Win11"
            if (!Supported) return;

            _wantMode = mode;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ModeFile)!);
                File.WriteAllText(ModeFile, TokenOf(mode) + (showLine ? "\n1" : "\n0"), new UTF8Encoding(false));
            }
            catch
            {
                // 写不了就只在本次进程里生效，不影响主流程
            }

            // 写完立刻敲一下 explorer 里的 DLL：它平时在等这个事件，醒来就读文件，
            // 不再干等 250ms 轮询——这就是"点了菜单要缓一下才变"的来源。
            Kick();

            if (mode == ModeOff) return;
            // 注入要 SendMessageTimeout(1500ms) 等任务栏线程应答，放 UI 线程上就是"点菜单卡一下"，
            // 所以只在后台线程做；界面这边写完文件就可以返回了。
            EnsureInjectedAsync();
            StartWatch();
        }

        private const string WakeName = "Local\\SysDeckTapWake";
        private static EventWaitHandle? _wake;

        private static void Kick()
        {
            try
            {
                _wake ??= new EventWaitHandle(false, EventResetMode.AutoReset, WakeName);
                _wake.Set();
            }
            catch (Exception ex)
            {
                Diag.Write("敲醒 DLL 失败：" + ex.GetType().Name);
            }
        }

        private static readonly object InjectGate = new object();
        private static volatile bool _injectWanted;
        private static Thread? _injector;

        /// <summary>只保证"有人会去注入"，不等它做完（注入要等任务栏线程应答，放 UI 线程上就是点菜单卡一下）。</summary>
        private static void EnsureInjectedAsync()
        {
            if (!Supported) return;
            _injectWanted = true;
            lock (InjectGate)
            {
                if (_injector != null) return;
                _injector = new Thread(() =>
                {
                    while (true)
                    {
                        _injectWanted = false;
                        try { EnsureInjected(); }
                        catch (Exception ex) { Diag.Write("注入失败：" + ex.GetType().Name + " " + ex.Message); }

                        // 注入期间又有人点了档位就再来一轮；没人点就退场，下次 Apply 再起线程
                        lock (InjectGate)
                        {
                            if (!_injectWanted) { _injector = null; return; }
                        }
                    }
                })
                { IsBackground = true, Name = "SysDeck.Inject" };
                _injector.Start();
            }
        }

        public static void Shutdown()
        {
            _watching = false;
            if (!Supported) return;
            StallWatch.Phase("退出·任务栏还原");
            try
            {
                if (File.Exists(ModeFile)) File.WriteAllText(ModeFile, "off", new UTF8Encoding(false));
            }
            catch
            {
                // 退出时写不动就算了，下次启动会重新写
            }
        }

        private static void StartWatch()
        {
            if (!Supported) return;
            if (_watching) return;
            _watching = true;
            _watch = new Thread(() =>
            {
                while (_watching)
                {
                    Thread.Sleep(2500);
                    try
                    {
                        if (_wantMode == ModeOff) continue;
                        // explorer 重启过：新进程里没有我们的 DLL，要重新注入
                        if (CurrentTaskbarPid() != _injectedIntoPid) EnsureInjected();
                    }
                    catch
                    {
                        // 监视线程不能因为一次异常就退出
                    }
                }
            })
            { IsBackground = true, Name = "SysDeck.TaskbarGlass" };
            _watch.Start();
        }

        private static int CurrentTaskbarPid()
        {
            var tray = FindWindowW("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(tray, out var pid);
            return pid;
        }

        /// <summary>把 DLL 塞进任务栏线程：SetWindowsHookEx(WH_CALLWNDPROC) + 一条消息触发加载，随后立刻撤钩子。</summary>
        private static void EnsureInjected()
        {
            StallWatch.Phase("启动·任务栏注入");
            try { EnsureInjectedCore(); }
            finally { StallWatch.Phase("运行中"); }
        }

        private static void EnsureInjectedCore()
        {
            var dll = EnsureDll();
            if (dll == null) return;

            var tray = FindWindowW("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return;

            var tid = GetWindowThreadProcessId(tray, out var pid);
            if (pid == 0 || tid == 0) return;
            if (pid == _injectedIntoPid) return;
            _injectTries = 0;   // 换了个任务栏进程（explorer 重启）就重新计数

            var hMod = LoadLibraryW(dll);
            if (hMod == IntPtr.Zero) return;

            try
            {
                var proc = GetProcAddress(hMod, "HookProc");
                if (proc == IntPtr.Zero) return;

                var hook = SetWindowsHookExW(WhCallWndProc, proc, hMod, (int)tid);
                if (hook == IntPtr.Zero) return;

                bool delivered;
                try
                {
                    delivered = SendMessageTimeoutW(tray, 0, IntPtr.Zero, IntPtr.Zero, SmtoAbortIfHung, 1500, out _) != IntPtr.Zero;
                }
                finally
                {
                    UnhookWindowsHookEx(hook);
                }

                // 消息没送达（任务栏线程忙着 / 超时）时 DLL 可能压根没被加载，
                // 直接标"已注入"就再也不会重试，之后换档全静默失效。这里多试两次再认，
                // 既不会因为一次超时废掉，也不会在失败时每 2.5 秒空转重注。
                if (!delivered && ++_injectTries < 3) return;
                if (!delivered) Diag.Write("注入消息连续未送达，先按已注入处理（explorer 重载后会重新注入）");

                _injectTries = 0;
                _injectedIntoPid = pid;
            }
            finally
            {
                // DLL 已经留在 explorer 里，本进程这份可以放掉
                FreeLibrary(hMod);
            }
        }

        private const int WhCallWndProc = 4;
        private const uint SmtoAbortIfHung = 0x0002;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindowW(string? cls, string? name);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr hModule);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookExW(int idHook, IntPtr lpfn, IntPtr hMod, int threadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
            uint flags, uint timeout, out IntPtr result);
    }
}
