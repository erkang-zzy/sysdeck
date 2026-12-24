using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace SysDeck.Core
{
    /// <summary>
    /// 帧率读数。桌面程序没有官方接口能直接问"别的游戏现在多少帧"，所以走两条路：
    /// 1) 装了 RTSS（微星小飞机自带的那个）就它的共享内存，读到的是真实游戏帧率，独占全屏也有效；
    /// 2) 没装就用 DXGI 桌面复制数屏幕上每秒真正呈现了多少帧，窗口化/无边框游戏可用，
    ///    上限是显示器刷新率，独占全屏拿不到（这时显示 --）。
    /// 两条都失败就返回 -1，界面显示 "--"，绝不编数。
    /// </summary>
    public sealed class FpsMonitor : IDisposable
    {
        private const string SourceRtss = "RTSS";
        private const string SourceEtw = "事件";
        private const string SourceScreen = "屏幕";
        private const string SourceNone = "无";

        private readonly Thread _rtssThread;
        private readonly Thread _dxgiThread;
        private readonly EtwFps _etw = new();
        private volatile bool _stopping;

        private volatile int _rtssPid;
        private volatile int _rtssFps = -1;

        /// <summary>RTSS 那条线程写、UI 线程读，必须 volatile——否则 JIT 可能把旧值一直留在寄存器里。</summary>
        private volatile int _rtssAt;

        private volatile bool _dxgiAlive;
        private volatile int _screenFps = -1;

        /// <summary>最近一次读到的帧率；-1 表示没有可用数据。</summary>
        public int Fps { get; private set; } = -1;

        /// <summary>
        /// 1% Low：最近 5 秒里最慢的帧，累计到占满 1% 时长为止，折算成多少帧（小飞机同口径）。
        /// 平均帧好看但手感一顿一顿时，这个数会明显低于 Fps，一眼就看出是卡顿而不是流畅。
        /// 只有走 ETW 自己数帧时才有；RTSS / 屏幕那两条路拿不到帧间隔，一律 -1。
        /// </summary>
        public int Low1 { get; private set; } = -1;

        /// <summary>要不要算 1% Low：用户没在 FPS 下拉里勾，就别让 ETW 每帧落桶。</summary>
        public bool WantLow
        {
            set => _etw.WantLow = value;
        }

        /// <summary>这个数是从哪来的：RTSS / 屏幕 / 无。</summary>
        public string Source { get; private set; } = SourceNone;

        /// <summary>自检用：DXGI 这条路的进度/错误，看出是哪一步不通。</summary>
        public string Diag => _diag;

        private volatile string _diag = "启动";
        private static string _note = string.Empty;

        public FpsMonitor()
        {
            _rtssThread = new Thread(RtssLoop) { IsBackground = true, Name = "SysDeck.Rtss" };
            _dxgiThread = new Thread(DxgiLoop) { IsBackground = true, Name = "SysDeck.DxgiFps" };
            _rtssThread.Start();
            _dxgiThread.Start();
        }

        /// <summary>
        /// 自己的进程号，进程活一辈子不会变。
        /// 以前每次判断都在调 Process.GetCurrentProcess()——ETW 的 Present 事件一秒几十上百个，
        /// 每个事件都开一个 Process 对象，句柄和 GC 全跟着涨，这里缓存一份。
        /// </summary>
        private static readonly int SelfPid = Process.GetCurrentProcess().Id;

        /// <summary>由主窗定时器每秒调一次，按当前前台进程决定用哪个来源。</summary>
        public void Refresh()
        {
            var pid = ForegroundPid();

            // 1% Low 只有 ETW 这条路给得出（要逐帧间隔）；下面每条退路都要把它清干净，
            // 否则切到 RTSS / 屏幕兜底时会一直挂着一个旧的卡顿读数。
            Low1 = -1;

            // 1) ETW：自己数前台进程提交的帧，和小飞机是同一个测量点，且不用求别人。
            //    以前这里排在 RTSS 后面，等于有 RTSS 的机器上我们只是转发它的数；
            //    对拍过之后（均值差 0.02~0.10 帧）改回自己算，RTSS 退成备选。
            if (pid > 0 && _etw.TryGetFps(pid, out var etwFps))
            {
                // 刚丢过事件的那几秒，窗口里的帧本身就少了，算出来的数一定偏小。
                // 这种时候显示 -- 比显示一个错的数更诚实（小飞机不会丢，我们也别装作没丢）。
                if (_etw.RecentlyLossy)
                {
                    Source = SourceEtw;
                    Fps = -1;
                    return;
                }

                Source = SourceEtw;
                Fps = etwFps >= 1 ? etwFps : -1;   // 一帧没交就是没在渲染，显示 -- 而不是 0
                Low1 = _etw.TryGetLowFps(pid, out var low) ? low : -1;
                return;
            }

            // 2) RTSS 共享内存：只在我们自己数不到帧时兜底（D3D9 / OpenGL 之类不经过 DXGI 的）
            var rtssFps = _rtssFps;
            if (pid > 0 && pid == _rtssPid && rtssFps >= 0 &&
                unchecked(Environment.TickCount - _rtssAt) < 3000)
            {
                Fps = rtssFps;
                Source = SourceRtss;
                return;
            }

            // 3) 屏幕呈现帧数：只有在 ETW 一条事件都收不到的时候才有意义。
            //    它数的是桌面合成器上屏的帧（约等于刷新率），跟"这个游戏交了多少帧"没关系；
            //    游戏刚启动、首帧还没交的那一秒拿它顶替，就会先亮出一个 60 或者个位数，纯属骗人。
            if (_dxgiAlive && !_etw.Active)
            {
                var screen = _screenFps;
                // 桌面静止时呈现帧数会掉到 0，那不是"游戏 0 帧"，而是没在动，直接当作无数据
                if (screen >= MinScreenFps)
                {
                    Fps = screen;
                    Source = SourceScreen;
                    return;
                }

                Source = SourceScreen;
                Fps = -1;
                return;
            }

            Fps = -1;
            Source = _etw.Ready ? SourceEtw : SourceNone;
        }

        /// <summary>自检用：ETW 那条路的实时状态。</summary>
        public string EtwDiag => _etw.Diag;

        /// <summary>对拍用：ETW 这条路的内部句柄（拿逐秒整数、直方图、丢事件计数）。</summary>
        internal EtwFps Etw => _etw;

        /// <summary>对拍用：RTSS 共享内存里最后读到的帧率，以及它的 pid（没读到就是 -1 / 0）。</summary>
        /// <summary>对拍用：把读 RTSS 的对象钉在这个 pid 上（测试时前台容易被别的窗口抢走）。</summary>
        internal int PinPid
        {
            get => _pinPid;
            set => _pinPid = value;
        }

        private volatile int _pinPid;

        internal int RtssFpsRaw => _rtssFps;

        internal int RtssPidRaw => _rtssPid;

        /// <summary>自检用：当前帧率最高的几个进程。</summary>
        public System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int, int>> EtwTop(int count) =>
            _etw.Top(count);

        /// <summary>屏幕呈现帧率低于这个值就当没有游戏在跑（桌面静止是正常的 0~几帧）。</summary>
        private const int MinScreenFps = 12;

        // ---------- RTSS 共享内存 ----------

        // 连续拿不到 RTSS 共享内存的次数。没装 RTSS 的机器上 OpenExisting 每次都会抛异常，
        // 按 600ms 空转等于一天抛十几万次异常（CPU 白烧、GC 白抖），所以失败要退避到 20 秒一次。
        private int _rtssMiss;

        private void RtssLoop()
        {
            while (!_stopping)
            {
                var ok = false;
                try
                {
                    ReadRtss();
                    ok = true;
                }
                catch
                {
                    _rtssPid = 0;
                    _rtssFps = -1;
                }

                if (ok) _rtssMiss = 0;
                else if (_rtssMiss < 8) _rtssMiss++;

                Thread.Sleep(ok ? 600 : Math.Min(20000, 600 << Math.Min(_rtssMiss, 5)));
            }
        }

        private void ReadRtss()
        {
            using var map = MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            var entrySize = view.ReadInt32(8);
            var arrayOffset = view.ReadInt32(12);
            var arraySize = view.ReadInt32(16);

            // 结构跟着 RTSS 版本变过，字段位置固定但 stride 会变，所以按头部给的 stride 走
            if (entrySize < 300 || arrayOffset <= 0 || arraySize <= 0 || arraySize > 4096) return;

            var pid = PinPid > 0 ? PinPid : ForegroundPid();
            if (pid <= 0) return;

            for (var i = 0; i < arraySize; i++)
            {
                var at = arrayOffset + i * entrySize;
                if (view.ReadInt32(at) != pid) continue;

                var time0 = view.ReadInt32(at + 268);
                var time1 = view.ReadInt32(at + 272);
                var frames = view.ReadInt32(at + 276);
                var span = time1 - time0;

                _rtssFps = span > 0 ? (int)Math.Round(frames * 1000.0 / span) : -1;
                _rtssPid = pid;
                _rtssAt = Environment.TickCount;
                return;
            }

            _rtssPid = 0;
            _rtssFps = -1;
        }

        // ---------- DXGI 桌面复制数帧 ----------

        private void DxgiLoop()
        {
            // 连续多少轮没能真正出帧。用来做退避：本机拿不到桌面复制时，
            // 绝不能每 500ms 重建一次 D3D 设备——每次重建都会漏掉设备内部线程和句柄，
            // 一晚上能漏出上万个线程、十几 GB 提交内存（0.1.16 之前的实测事故）。
            var consecutive = 0;

            while (!_stopping)
            {
                var ok = false;
                var framesSeen = 0;
                IntPtr device = IntPtr.Zero, context = IntPtr.Zero;
                IDXGIOutputDuplication? duplication = null;
                var frameInfo = IntPtr.Zero;

                try
                {
                    if (CreateSession(out device, out context, out duplication) && duplication != null)
                    {
                        ok = true;
                        _dxgiAlive = true;
                        _diag = "dup=ok";
                        frameInfo = Marshal.AllocHGlobal(256);

                        var window = Stopwatch.StartNew();
                        var frames = 0;

                        while (!_stopping)
                        {
                            // 25ms 只是"没新帧时的等待上限"：真有新帧，这个调用会立刻返回，
                            // 所以数帧精度不受影响。以前写 12ms，桌面静止时等于每秒醒 80 次空转。
                            var hr = duplication.AcquireNextFrame(25, frameInfo, out var resource);
                            if (hr == 0)
                            {
                                if (resource != IntPtr.Zero) Marshal.Release(resource);
                                duplication.ReleaseFrame();
                                frames++;
                                framesSeen++;
                            }
                            else if (hr != DxgiErrorWaitTimeout)
                            {
                                break;   // ACCESS_LOST / 被其它抓屏软件抢占：结束这次会话，过一会儿重建
                            }

                            if (window.ElapsedMilliseconds >= 1000)
                            {
                                _screenFps = (int)Math.Round(frames * 1000.0 / window.ElapsedMilliseconds);
                                frames = 0;
                                window.Restart();
                            }
                        }
                    }
                }
                catch
                {
                    ok = false;
                }
                finally
                {
                    if (!ok) _diag = _note.Length > 0 ? _note : "异常";
                    _dxgiAlive = false;
                    _screenFps = -1;

                    if (frameInfo != IntPtr.Zero) Marshal.FreeHGlobal(frameInfo);
                    if (duplication != null)
                    {
                        try { Marshal.FinalReleaseComObject(duplication); } catch { /* 释放失败不影响重试 */ }
                    }
                    if (context != IntPtr.Zero) Marshal.Release(context);
                    if (device != IntPtr.Zero) Marshal.Release(device);
                }

                if (_stopping) break;

                // 真出过帧就把计数清零，回到 500ms 的正常节奏；
                // 一帧没拿到（拿不到桌面复制、立刻 ACCESS_LOST）就逐级退避，
                // 最坏情况 5 分钟才试一次，避免空转时不停重建 D3D 设备。
                if (framesSeen >= 30) consecutive = 0;
                else consecutive++;

                Thread.Sleep(RetryDelay(consecutive));
            }
        }

        /// <summary>没出帧时的重试间隔：500ms → 1s → 2s → 5s → 15s → 60s → 5min。</summary>
        private static int RetryDelay(int consecutive)
        {
            if (consecutive <= 0) return 500;
            if (consecutive == 1) return 1000;
            if (consecutive == 2) return 2000;
            if (consecutive == 3) return 5000;
            if (consecutive <= 5) return 15000;
            if (consecutive <= 7) return 60000;
            return 300000;
        }

        /// <summary>把 RCW 彻底放掉；指针引用另算，别只放一边。</summary>
        private static void ReleaseCom(object? obj)
        {
            if (obj == null) return;
            try
            {
                if (Marshal.IsComObject(obj)) Marshal.FinalReleaseComObject(obj);
            }
            catch
            {
                // 已经释放过就算了
            }
        }

        private const int DxgiErrorWaitTimeout = unchecked((int)0x887A0027);

        private static bool CreateSession(out IntPtr device, out IntPtr context,
            out IDXGIOutputDuplication? duplication)
        {
            duplication = null;
            context = IntPtr.Zero;
            _note = "d3d 未创建设备";

            // D3D_DRIVER_TYPE_HARDWARE = 1，BGRA 支持是桌面复制的前提
            var hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7,
                out device, out _, out context);
            if (hr < 0 || device == IntPtr.Zero)
            {
                if (context != IntPtr.Zero)
                {
                    Marshal.Release(context);
                    context = IntPtr.Zero;
                }

                _note = $"d3d=0x{hr:X8}";
                return false;
            }

            // 下面每一个 QueryInterface 出来的指针、每一个 RCW 都要在 finally 里放掉。
            // 以前这条路径失败时只放设备、不放这些，每次重建就漏一份引用和一份设备内部线程。
            var dxgiDevicePtr = IntPtr.Zero;
            var adapterPtr = IntPtr.Zero;
            var output1Ptr = IntPtr.Zero;

            try
            {
                var iidDxgiDevice = IidDxgiDeviceId;
                if (Marshal.QueryInterface(device, ref iidDxgiDevice, out dxgiDevicePtr) != 0 ||
                    dxgiDevicePtr == IntPtr.Zero)
                {
                    _note = "未拿到 IDXGIDevice";
                    return false;
                }

                var dxgiDevice = (IDXGIDevice)Marshal.GetTypedObjectForIUnknown(dxgiDevicePtr, typeof(IDXGIDevice));
                try
                {
                    if (dxgiDevice.GetAdapter(out adapterPtr) != 0 || adapterPtr == IntPtr.Zero)
                    {
                        _note = "未拿到 Adapter";
                        return false;
                    }

                    var adapter = (IDXGIAdapter)Marshal.GetTypedObjectForIUnknown(adapterPtr, typeof(IDXGIAdapter));
                    try
                    {
                        var iidOutput1 = IidOutput1Id;
                        var last = "没有输出";

                        for (uint i = 0; i < 4; i++)
                        {
                            if (adapter.EnumOutputs(i, out var outputPtr) != 0) break;

                            try
                            {
                                if (Marshal.QueryInterface(outputPtr, ref iidOutput1, out output1Ptr) != 0 ||
                                    output1Ptr == IntPtr.Zero)
                                {
                                    last = "未拿到 IDXGIOutput1";
                                    continue;
                                }

                                var output1 = (IDXGIOutput1)Marshal.GetTypedObjectForIUnknown(
                                    output1Ptr, typeof(IDXGIOutput1));
                                try
                                {
                                    var dupPtr = IntPtr.Zero;
                                    var dupHr = output1.DuplicateOutput(device, out dupPtr);
                                    if (dupHr == 0 && dupPtr != IntPtr.Zero)
                                    {
                                        duplication = (IDXGIOutputDuplication)Marshal.GetTypedObjectForIUnknown(
                                            dupPtr, typeof(IDXGIOutputDuplication));
                                        _note = "dup=ok";
                                        return duplication != null;
                                    }

                                    if (dupPtr != IntPtr.Zero) Marshal.Release(dupPtr);
                                    last = $"dup=0x{dupHr:X8}";
                                }
                                finally
                                {
                                    ReleaseCom(output1);
                                    if (output1Ptr != IntPtr.Zero)
                                    {
                                        Marshal.Release(output1Ptr);
                                        output1Ptr = IntPtr.Zero;
                                    }
                                }
                            }
                            finally
                            {
                                if (outputPtr != IntPtr.Zero) Marshal.Release(outputPtr);
                            }
                        }

                        _note = last;
                        return false;
                    }
                    finally
                    {
                        ReleaseCom(adapter);
                        if (adapterPtr != IntPtr.Zero)
                        {
                            Marshal.Release(adapterPtr);
                            adapterPtr = IntPtr.Zero;
                        }
                    }
                }
                finally
                {
                    ReleaseCom(dxgiDevice);
                    if (dxgiDevicePtr != IntPtr.Zero)
                    {
                        Marshal.Release(dxgiDevicePtr);
                        dxgiDevicePtr = IntPtr.Zero;
                    }
                }
            }
            catch
            {
                _note = "创建会话异常";
                ReleaseCom(duplication);
                duplication = null;
                throw;
            }
        }

        private static readonly Guid IidDxgiDeviceId = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        private static readonly Guid IidOutput1Id = new("00cddea8-939b-4b83-a340-a685226666cc");

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
            IntPtr featureLevels, uint featureLevelCount, uint sdkVersion,
            out IntPtr device, out int featureLevel, out IntPtr context);

        // 下面几个接口只用到个别方法，声明顺序必须和原生 vtable 对齐；
        // 不调用的槽位用占位方法填住，签名无所谓，位置错了才会崩。

        [ComImport, Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIDevice
        {
            void Slot0();
            void Slot1();
            void Slot2();
            void Slot3();
            [PreserveSig] int GetAdapter(out IntPtr adapter);
        }

        [ComImport, Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter
        {
            void Slot0();
            void Slot1();
            void Slot2();
            void Slot3();
            [PreserveSig] int EnumOutputs(uint index, out IntPtr output);
        }

        [ComImport, Guid("00cddea8-939b-4b83-a340-a685226666cc"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIOutput1
        {
            void Slot0();
            void Slot1();
            void Slot2();
            void Slot3();      // IDXGIObject 的 4 个
            void Slot4();      // IDXGIDeviceSubObject::GetDevice
            void Slot5();
            void Slot6();
            void Slot7();
            void Slot8();
            void Slot9();
            void Slot10();
            void Slot11();
            void Slot12();
            void Slot13();
            void Slot14();
            void Slot15();
            void Slot16();     // IDXGIOutput 的 12 个
            [PreserveSig] int DuplicateOutput(IntPtr device, out IntPtr duplication);
        }

        [ComImport, Guid("191cfac3-a341-470d-b26e-a864f428319c"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIOutputDuplication
        {
            void Slot0();      // GetDesc
            [PreserveSig] int AcquireNextFrame(uint timeoutMs, IntPtr frameInfo, out IntPtr resource);
            void Slot2();      // GetFrameDirtyRects
            void Slot3();      // GetFrameMoveRects
            [PreserveSig] int ReleaseFrame();
            void Slot5();      // Disconnect
        }

        // ---------- 前台进程 ----------

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        /// <summary>当前前台窗口的进程号（前台是我们自己时算 0）。对拍/诊断也用这个。</summary>
        internal static int ForegroundPid()
        {
            try
            {
                var hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return 0;
                GetWindowThreadProcessId(hwnd, out var pid);
                return pid == (uint)SelfPid ? 0 : (int)pid;
            }
            catch
            {
                return 0;
            }
        }

        public void Dispose()
        {
            _stopping = true;

            try { _rtssThread.Join(300); } catch { /* 退出时等不到就算了 */ }
            try { _dxgiThread.Join(800); } catch { /* 同上 */ }
            try { _etw.Dispose(); } catch { /* 同上 */ }
        }
    }
}