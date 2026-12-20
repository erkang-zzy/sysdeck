// SysDeckTap.dll —— 注入 explorer.exe，通过 XAML Diagnostics(TAP) 摸任务栏的 XAML 树。
// 阶段一：连上 + dump 视觉树（含结构体原始字节，用来核对布局）。
// 阶段二（待做）：找到 TaskbarBackground，把它的背景刷换成全透明。

#include <windows.h>
#include <xamlom.h>
#include <ocidl.h>
#include <strsafe.h>
#include <roapi.h>
#include <inspectable.h>
#include <windows.foundation.h>
#include <windows.ui.xaml.h>
#include <windows.ui.xaml.controls.h>
#include <windows.ui.xaml.media.h>
#include <windows.ui.xaml.shapes.h>
#include <windows.ui.core.h>

// {A7B3C2D1-5E4F-4A6B-9C8D-0123456789AB}
static const CLSID CLSID_SysDeckTap =
{ 0xA7B3C2D1, 0x5E4F, 0x4A6B, { 0x9C, 0x8D, 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB } };

static HMODULE g_hSelf = nullptr;
static volatile LONG g_workerStarted = 0;
static const wchar_t* kEndpoint = L"VisualDiagConnection1";

// 任务栏外观档位：off / clear / blur / acrylic，由 SysDeck 写文件控制
static void Log(const wchar_t* fmt, ...);

typedef ABI::Windows::UI::Xaml::Media::IBrush IBrush;
typedef ABI::Windows::UI::Core::ICoreDispatcher ICoreDispatcher;
static wchar_t g_mode[24] = L"clear";
// 任务栏顶部那条细线要不要留：默认隐藏（和 TranslucentTB 的「显示任务栏细线」相反默认）
static bool g_showLine = false;
static volatile LONG g_modeDirty = 1;
// 连上诊断后先晾几秒：explorer 刚起来时 XAML 树还在搭，这时候去改会把它弄崩
static volatile LONG g_ready = 0;
static bool g_readyApplied = false;

static void ModePath(wchar_t* out, size_t cch)
{
    wchar_t base[MAX_PATH] = {};
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", base, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) lstrcpynW(base, L"C:\\Windows\\Temp", MAX_PATH);
    StringCchPrintfW(out, cch, L"%s\\SysDeck\\tap-mode.txt", base);
}

static void ReadModeFromDisk()
{
    wchar_t p[MAX_PATH] = {};
    ModePath(p, MAX_PATH);
    HANDLE f = CreateFileW(p, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    char raw[32] = {};
    DWORD got = 0;
    ReadFile(f, raw, 24, &got, nullptr);
    CloseHandle(f);
    if (got == 0) return;
    wchar_t buf[24] = {};
    MultiByteToWideChar(CP_UTF8, 0, raw, (int)got, buf, 24);

    // 档位文件允许两行：第一行档位，第二行细线（1=显示 0=隐藏）
    bool line = g_showLine;
    wchar_t mode[24] = {};
    int mi = 0;
    int li = 0;
    bool inLine2 = false;
    for (int i = 0; i < 24 && buf[i]; i++)
    {
        wchar_t c = buf[i];
        if (c == L'\r') continue;
        if (c == L'\n') { inLine2 = true; continue; }
        if (inLine2) { if (li < 22) line = (c == L'1'); li++; }
        else if (mi < 22) mode[mi++] = c;
    }
    if (li > 0 && line != g_showLine)
    {
        g_showLine = line;
        InterlockedExchange(&g_modeDirty, 1);
        Log(L"细线切换为 %s", g_showLine ? L"显示" : L"隐藏");
    }
    if (mode[0] && lstrcmpW(mode, g_mode) != 0)
    {
        lstrcpynW(g_mode, mode, 24);
        InterlockedExchange(&g_modeDirty, 1);
        Log(L"档位切换为 %s", g_mode);
    }
}

// ---------------- 日志 ----------------

static void LogV(const wchar_t* fmt, va_list ap)
{
    wchar_t body[1800] = {};
    if (FAILED(StringCchVPrintfW(body, 1800, fmt, ap))) lstrcpynW(body, L"(格式化失败)", 1800);

    wchar_t path[MAX_PATH] = {};
    wchar_t base[MAX_PATH] = {};
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", base, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) lstrcpynW(base, L"C:\\Windows\\Temp", MAX_PATH);
    StringCchPrintfW(path, MAX_PATH, L"%s\\SysDeck\\tap.log", base);

    wchar_t dir[MAX_PATH] = {};
    lstrcpynW(dir, path, MAX_PATH);
    wchar_t* slash = wcsrchr(dir, L'\\');
    if (slash) { *slash = 0; CreateDirectoryW(dir, nullptr); }

    HANDLE f = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;

    // 日志是用来定位"现在这一次"的问题的，不需要历史：超过 1MB 整份丢掉重来。
    // 不设上限的话，explorer 里这个会话一挂一整天，tap.log 会一直长下去。
    LARGE_INTEGER size = {};
    if (GetFileSizeEx(f, &size) && size.QuadPart > 1024 * 1024)
    {
        CloseHandle(f);
        DeleteFileW(path);   // 别的老会话可能还开着，删不掉就继续往原文件写，不影响功能
        f = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (f == INVALID_HANDLE_VALUE) return;
    }

    SYSTEMTIME st; GetLocalTime(&st);
    wchar_t line[2048] = {};
    StringCchPrintfW(line, 2048, L"[%02d:%02d:%02d.%03d pid=%u] %s\r\n",
                     st.wHour, st.wMinute, st.wSecond, st.wMilliseconds,
                     GetCurrentProcessId(), body);

    DWORD written = 0;
    if (GetFileSize(f, nullptr) == 0)
    {
        const unsigned char bom[2] = { 0xFF, 0xFE };
        WriteFile(f, bom, 2, &written, nullptr);
    }
    WriteFile(f, line, (DWORD)(lstrlenW(line) * sizeof(wchar_t)), &written, nullptr);
    CloseHandle(f);
}

static void Log(const wchar_t* fmt, ...)
{
    va_list ap; va_start(ap, fmt);
    LogV(fmt, ap);
    va_end(ap);
}
// 把一段内存按 hex 打出来，同时把每个 8 字节槽当作可能的宽字符串探一下
static void DumpStructBytes(const void* p, int bytes)
{
    const unsigned char* b = (const unsigned char*)p;
    wchar_t buf[1200] = {};
    int pos = 0;
    for (int i = 0; i < bytes; i++)
    {
        pos += swprintf_s(buf + pos, (size_t)(1200 - pos), L"%02X", b[i]);
        if ((i % 16) == 15 && i + 1 < bytes) { pos += swprintf_s(buf + pos, 6, L" "); }
    }
    Log(L"raw: %s", buf);

    for (int off = 0; off + 8 <= bytes; off += 8)
    {
        unsigned long long v = 0;
        memcpy(&v, b + off, 8);
        if (v > 0x10000 && v < 0x00007FFFFFFFFFFFULL)
        {
            __try
            {
                const wchar_t* s = (const wchar_t*)(uintptr_t)v;
                wchar_t probe[64] = {};
                for (int k = 0; k < 40; k++)
                {
                    wchar_t c = s[k];
                    if (!c) break;
                    probe[k] = (c >= 32 && c < 127) ? c : L'.';
                }
                if (probe[0]) Log(L"  slot+%02d = %p -> \"%s\"", off, (void*)(uintptr_t)v, probe);
            }
            __except (EXCEPTION_EXECUTE_HANDLER) {}
        }
    }
}

// ---------------- TAP 站点对象 ----------------

class TapSite;
static TapSite* g_site = nullptr;

class TapSite : public IObjectWithSite, public IVisualTreeServiceCallback2
{public:
    TapSite() : _ref(1), _site(nullptr), _diag(nullptr), _service(nullptr), _logged(0) {}

    // 会话被诊断层丢弃时，最后一个引用一放这里就会被调用：
    // 必须把 g_site 清掉，否则档位监视线程会拿着已经释放的对象调 Dispatcher()（野指针必崩 explorer）；
    // 同时把会话期间攒下的所有 COM 引用还回去，不然每断一次会话就漏一批对象。
    ~TapSite()
    {
        if (g_site == this) g_site = nullptr;
        DetachSession(true);
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IObjectWithSite)
            *ppv = static_cast<IObjectWithSite*>(this);
        else if (riid == __uuidof(IVisualTreeServiceCallback))
            *ppv = static_cast<IVisualTreeServiceCallback*>(this);
        else if (riid == __uuidof(IVisualTreeServiceCallback2))
            *ppv = static_cast<IVisualTreeServiceCallback2*>(this);
        else { *ppv = nullptr; return E_NOINTERFACE; }
        AddRef();
        return S_OK;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
    IFACEMETHODIMP_(ULONG) Release() override
    {
        ULONG c = InterlockedDecrement(&_ref);
        if (c == 0) delete this;
        return c;
    }

    IFACEMETHODIMP SetSite(IUnknown* site) override
    {
        // 先把上一轮会话的引用全放掉（含 dispatcher 和上一棵树的节点对象）
        DetachSession(true);

        if (!site) { Log(L"SetSite(nullptr)：会话断开"); return S_OK; }
        _site = site; _site->AddRef();

        IXamlDiagnostics* diag = nullptr;
        HRESULT hr = site->QueryInterface(__uuidof(IXamlDiagnostics), (void**)&diag);
        Log(L"SetSite：IXamlDiagnostics hr=0x%08X", hr);
        if (FAILED(hr)) return hr;
        _diag = diag;

        hr = diag->QueryInterface(__uuidof(IVisualTreeService), (void**)&_service);
        Log(L"IXamlDiagnostics -> IVisualTreeService hr=0x%08X", hr);
        if (SUCCEEDED(hr) && _service)
        {
            hr = _service->AdviseVisualTreeChange(this);
            Log(L"AdviseVisualTreeChange hr=0x%08X", hr);
        }

        // 拿 UI 线程调度器，供后续在档位切换时把改动 marshal 回 XAML 线程
        IInspectable* disp = nullptr;
        if (SUCCEEDED(diag->GetDispatcher(&disp)) && disp)
        {
            HRESULT h2 = disp->QueryInterface(__uuidof(ABI::Windows::UI::Core::ICoreDispatcher), (void**)&_dispatcher);
            Log(L"取 ICoreDispatcher hr=0x%08X", h2);
            disp->Release();
        }
        return S_OK;
    }

    // 在 XAML 线程上把当前档位重新刷到任务栏背景上
    void ApplyModeNow()
    {
        // 优先打在留住的节点对象上；没有对象时才退回按句柄找
        if (_fillShape) ApplyShape(_fillShape, L"BackgroundFill");
        else if (_fillHandle) ApplyToHandle(_fillHandle, L"BackgroundFill");
        if (_strokeShape) ApplyShape(_strokeShape, L"BackgroundStroke");
        else if (_strokeHandle) ApplyToHandle(_strokeHandle, L"BackgroundStroke");
    }

    ICoreDispatcher* Dispatcher() const { return _dispatcher; }
    InstanceHandle FillHandle() const { return _fillHandle; }

    IFACEMETHODIMP GetSite(REFIID riid, void** ppv) override
    {
        if (!_site) { if (ppv) *ppv = nullptr; return E_FAIL; }
        return _site->QueryInterface(riid, ppv);
    }

    IFACEMETHODIMP OnVisualTreeChange(ParentChildRelation relation, VisualElement element,
                                      VisualMutationType mutationType) override
    {
        LONG count = InterlockedIncrement(&_logged);

        const wchar_t* type = element.Type ? element.Type : L"";
        const wchar_t* name = element.Name ? element.Name : L"";
        const bool isFillName = name && (lstrcmpW(name, L"BackgroundFill") == 0 ||
                                         lstrcmpW(name, L"BackgroundStroke") == 0);
        const bool isBg = type && lstrcmpW(type, L"Taskbar.TaskbarBackground") == 0;
        // 任务栏里不止一个 Taskbar.TaskbarBackground：除了真正的任务栏底(BackgroundControl)，
        // 鼠标划过任务栏条目时还会冒出一个 HoverFlyoutBackgroundControl（悬停预览层的底），
        // 它下面同样有一个叫 BackgroundFill 的矩形。以前不分青红皂白地"最后一个 BackgroundFill 就是任务栏"，
        // 于是用户一旦把鼠标滑过任务栏，我们就改成去刷那张预览窗的矩形——
        // 之后每次换档都打在没人看的地方：hr 全 0、日志全是"应用成功"，屏幕上却一动不动。
        const bool isFlyoutBg = isBg && name && lstrcmpiW(name, L"HoverFlyoutBackgroundControl") == 0;
        // 只留关键节点的日志，整棵树全打会把日志刷爆；
        // 而且 Log 是同步写文件的，跑在 explorer 的 XAML 线程上——任务栏重建时会连来上百条，
        // 所以这里再设一个上限：前 400 条照记（够定位问题），之后只记真正要改档的那几条。
        if ((isBg || isFillName) && InterlockedIncrement(&_treeLogs) <= 400)
            Log(L"tree[%d] h=%08X%08X parent=%08X%08X type=%s name=%s",
                (int)mutationType,
                (unsigned)(element.Handle >> 32), (unsigned)element.Handle,
                (unsigned)(relation.Parent >> 32), (unsigned)relation.Parent, type, name);

        // 悬停预览层的底：只记下它的句柄，之后凡是挂在它下面的矩形一律不认
        if (isFlyoutBg)
        {
            RememberFlyoutBg(element.Handle);
            return S_OK;
        }

        if (isBg && element.Handle != _bgHandle)
        {
            if (_bgHandle)
            {
                // 任务栏重建（explorer 重载、切分辨率、换缩放）：旧树上的句柄和矩形对象全作废，
                // 不清掉的话会一直对着已经不在屏幕上的旧节点刷档位
                _bgGrid = 0;
                _fillHandle = 0;
                _strokeHandle = 0;
                if (_fillShape) { ((IUnknown*)_fillShape)->Release(); _fillShape = nullptr; }
                if (_strokeShape) { ((IUnknown*)_strokeShape)->Release(); _strokeShape = nullptr; }
                Log(L"任务栏背景换了新节点，旧的模板根与矩形作废");
            }
            _bgHandle = element.Handle;
            _bgApplied = TRUE;
            // 把 TaskbarBackground 这个对象也留住：它的 Background 才是系统原生刷子，
            // "关"档要还原就靠它，比自己抓一次 Fill 靠谱（别的副本可能已经把 Fill 改成我们的刷子了）
            if (_diag)
            {
                IInspectable* obj = nullptr;
                if (SUCCEEDED(_diag->GetIInspectableFromHandle(element.Handle, &obj)) && obj)
                {
                    if (_bgObj) _bgObj->Release();
                    _bgObj = obj;
                    Log(L"留住 TaskbarBackground 对象，供还原原生刷用");
                }
            }
        }

        // TaskbarBackground 下面是 Grid(模板根) -> Rectangle BackgroundFill / BackgroundStroke。
        // 注意树是自上而下推的，但子节点可能比父 Grid 先到，所以不强制先有 _bgGrid。
        if (type && lstrcmpW(type, L"Windows.UI.Xaml.Controls.Grid") == 0 && IsFlyoutBg(relation.Parent))
        {
            for (int i = 0; i < FlyoutSlots; i++)
            {
                if (_flyoutGrid[i] == element.Handle) return S_OK;
                if (_flyoutGrid[i] == 0)
                {
                    _flyoutGrid[i] = element.Handle;
                    Log(L"记住悬停层的模板根 Grid h=%08X%08X（这里的 BackgroundFill 不认）",
                        (unsigned)(element.Handle >> 32), (unsigned)element.Handle);
                    return S_OK;
                }
            }
            return S_OK;
        }
        if (_bgHandle && relation.Parent == _bgHandle &&
            type && lstrcmpW(type, L"Windows.UI.Xaml.Controls.Grid") == 0 &&
            element.Handle != _bgGrid)
        {
            _bgGrid = element.Handle;
            Log(L"记住背景模板根 Grid h=%08X%08X", (unsigned)(_bgGrid >> 32), (unsigned)_bgGrid);
        }
        if (isFillName && type && lstrcmpW(type, L"Windows.UI.Xaml.Shapes.Rectangle") == 0)
        {
            // 只认挂在任务栏底下面那个 Grid 的矩形；悬停预览层、其它浮层的同名矩形一律跳过
            if (IsFlyoutGrid(relation.Parent))
            {
                Log(L"跳过悬停层里的 %s h=%08X%08X", name,
                    (unsigned)(element.Handle >> 32), (unsigned)element.Handle);
                return S_OK;
            }
            if (!_bgGrid && relation.Parent)
            {
                _bgGrid = relation.Parent;   // 子节点先到也不影响；之后凡是不挂这个 Grid 的都不认
                Log(L"从矩形反推出背景模板根 Grid h=%08X%08X", (unsigned)(_bgGrid >> 32), (unsigned)_bgGrid);
            }
            if (_bgGrid && relation.Parent != _bgGrid)
            {
                Log(L"跳过别的背景里的 %s h=%08X%08X（父=%08X%08X 不是任务栏网格）", name,
                    (unsigned)(element.Handle >> 32), (unsigned)element.Handle,
                    (unsigned)(relation.Parent >> 32), (unsigned)relation.Parent);
                return S_OK;
            }
            const bool isFill = lstrcmpW(name, L"BackgroundFill") == 0;
            if (isFill) _fillHandle = element.Handle;
            else _strokeHandle = element.Handle;
            Log(L"记下 %s h=%08X%08X", name,
                (unsigned)(element.Handle >> 32), (unsigned)element.Handle);

            // 句柄只在诊断会话有效，过一阵就取不到对象了（E_ELEMENT_NOT_FOUND → 换档静默失败）。
            // 所以在这里就把节点对象本身留住：我们持着引用，任务栏那条矩形就不会消失，之后换档直接打在对象上。
            auto* shape = ResolveShape(element.Handle, name);
            if (shape)
            {
                if (isFill) { if (_fillShape) ((IUnknown*)_fillShape)->Release(); _fillShape = shape; }
                else { if (_strokeShape) ((IUnknown*)_strokeShape)->Release(); _strokeShape = shape; }
            }

            // 还没到 ready 就只记 handle，等监视线程到点再统一刷
            if (g_ready && shape) ApplyShape(shape, name);
        }
        return S_OK;
    }

    IFACEMETHODIMP OnElementStateChanged(InstanceHandle element, VisualElementState state,
                                         LPCWSTR context) override
    {
        Log(L"state h=%08X%08X state=%d ctx=%s",
            (unsigned)(element >> 32), (unsigned)element, (int)state, context ? context : L"");
        return S_OK;
    }

    IVisualTreeService* Service() const { return _service; }
    IXamlDiagnostics* Diagnostics() const { return _diag; }

private:
    // 放掉会话相关的引用。includeElements = true 时连任务栏节点对象、原生刷、句柄一起放掉。
    void DetachSession(bool includeElements)
    {
        if (_dispatcher) { _dispatcher->Release(); _dispatcher = nullptr; }
        if (_service) { _service->Release(); _service = nullptr; }
        if (_diag) { _diag->Release(); _diag = nullptr; }
        if (_site) { _site->Release(); _site = nullptr; }

        if (!includeElements) return;

        if (_fillShape) { ((IUnknown*)_fillShape)->Release(); _fillShape = nullptr; }
        if (_strokeShape) { ((IUnknown*)_strokeShape)->Release(); _strokeShape = nullptr; }
        if (_bgObj) { _bgObj->Release(); _bgObj = nullptr; }
        if (_origFill) { _origFill->Release(); _origFill = nullptr; }
        if (_origStroke) { _origStroke->Release(); _origStroke = nullptr; }

        _hasOrigFill = FALSE;
        _hasOrigStroke = FALSE;
        _fillHandle = 0;
        _strokeHandle = 0;
        _bgHandle = 0;
        _bgGrid = 0;
    }

    // 把 TaskbarBackground 的属性链打出来，看看有没有 Background
    void DumpPropertyChain(InstanceHandle h)
    {
        if (!_service) { Log(L"没有 IVisualTreeService，跳过属性 dump"); return; }
        unsigned srcCount = 0, propCount = 0;
        PropertyChainSource* srcs = nullptr;
        PropertyChainValue* vals = nullptr;
        HRESULT hr = _service->GetPropertyValuesChain(h, &srcCount, &srcs, &propCount, &vals);
        Log(L"GetPropertyValuesChain hr=0x%08X 源=%u 属性=%u", hr, srcCount, propCount);
        if (FAILED(hr)) return;

        for (unsigned i = 0; i < propCount && i < 80; i++)
        {
            PropertyChainValue* v = &vals[i];
            Log(L"  prop[%u] %s = %s   (type=%s decl=%s)",
                v->Index, v->PropertyName ? v->PropertyName : L"?",
                v->Value ? v->Value : L"", v->ValueType ? v->ValueType : L"?",
                v->DeclaringType ? v->DeclaringType : L"?");
        }
        CoTaskMemFree(vals);
        CoTaskMemFree(srcs);
    }

    // 把背景刷换成"没有刷"，也就是全透明
    void MakeBackgroundTransparent(InstanceHandle h)
    {
        if (!_diag) { Log(L"没有 IXamlDiagnostics，无法改背景"); return; }

        IInspectable* insp = nullptr;
        HRESULT hr = _diag->GetIInspectableFromHandle(h, &insp);
        Log(L"GetIInspectableFromHandle hr=0x%08X insp=%p", hr, insp);
        if (FAILED(hr) || !insp) return;

        // TaskbarBackground 是自定义控件，先试 Panel，再试 Border / Control / Shape
        ABI::Windows::UI::Xaml::Controls::IPanel* panel = nullptr;
        hr = insp->QueryInterface(__uuidof(ABI::Windows::UI::Xaml::Controls::IPanel), (void**)&panel);
        Log(L"QI IPanel hr=0x%08X", hr);
        if (SUCCEEDED(hr) && panel)
        {
            HRESULT h2 = panel->put_Background(nullptr);
            Log(L"IPanel::put_Background(nullptr) hr=0x%08X", h2);
            panel->Release();
            insp->Release();
            return;
        }

        ABI::Windows::UI::Xaml::Controls::IBorder* border = nullptr;
        hr = insp->QueryInterface(__uuidof(ABI::Windows::UI::Xaml::Controls::IBorder), (void**)&border);
        Log(L"QI IBorder hr=0x%08X", hr);
        if (SUCCEEDED(hr) && border)
        {
            HRESULT h2 = border->put_Background(nullptr);
            Log(L"IBorder::put_Background(nullptr) hr=0x%08X", h2);
            border->Release();
            insp->Release();
            return;
        }

        ABI::Windows::UI::Xaml::Controls::IControl* ctrl = nullptr;
        hr = insp->QueryInterface(__uuidof(ABI::Windows::UI::Xaml::Controls::IControl), (void**)&ctrl);
        Log(L"QI IControl hr=0x%08X", hr);
        if (SUCCEEDED(hr) && ctrl)
        {
            HRESULT h2 = ctrl->put_Background(nullptr);
            Log(L"IControl::put_Background(nullptr) hr=0x%08X", h2);
            ctrl->Release();
        }
        insp->Release();
    }

    // 探一下 GetDispatcher 能不能拿到 UI 线程调度器
    void ProbeDispatcher()
    {
        IInspectable* disp = nullptr;
        HRESULT hr = _diag->GetDispatcher(&disp);
        Log(L"GetDispatcher hr=0x%08X disp=%p", hr, disp);
        if (FAILED(hr) || !disp) return;

        ABI::Windows::UI::Core::ICoreDispatcher* cd = nullptr;
        hr = disp->QueryInterface(__uuidof(ABI::Windows::UI::Core::ICoreDispatcher), (void**)&cd);
        Log(L"QI ICoreDispatcher hr=0x%08X", hr);
        if (cd) cd->Release();
        disp->Release();
    }

    // 探一下 TAP 的 CreateInstance 能造哪些刷子（一次性调试用）
    void ProbeCreateInstance()
    {
        if (!_service) return;
        const wchar_t* types[] = {
            L"Windows.UI.Xaml.Media.SolidColorBrush",
            L"Windows.UI.Xaml.Media.AcrylicBrush",
        };
        for (auto t : types)
        {
            for (int variant = 0; variant < 2; variant++)
            {
                BSTR tn = SysAllocString(t);
                BSTR val = variant == 0 ? nullptr : SysAllocString(L"");
                InstanceHandle h = 0;
                HRESULT hr = _service->CreateInstance(tn, val, &h);
                Log(L"probe CreateInstance(%s, val=%s) hr=0x%08X h=%08X%08X",
                    t, variant == 0 ? L"null" : L"empty", hr,
                    (unsigned)(h >> 32), (unsigned)h);
                SysFreeString(tn);
                if (val) SysFreeString(val);
            }
        }
    }

    // 造一个 XAML 亚克力刷（tintOpacity=0 就是"纯模糊"）
    // XAML 类型不能用 RoActivateInstance 造，必须走 TAP 的 CreateInstance
    IBrush* MakeAcrylicBrush(double tintOpacity, BYTE a, BYTE r, BYTE g, BYTE b)
    {
        if (!_service || !_diag) return nullptr;

        BSTR typeName = SysAllocString(L"Windows.UI.Xaml.Media.AcrylicBrush");
        InstanceHandle h = 0;
        HRESULT hr = _service->CreateInstance(typeName, nullptr, &h);
        SysFreeString(typeName);
        Log(L"CreateInstance(AcrylicBrush) hr=0x%08X handle=%08X%08X", hr,
            (unsigned)(h >> 32), (unsigned)h);
        if (FAILED(hr) || !h) return nullptr;

        IInspectable* obj = nullptr;
        hr = _diag->GetIInspectableFromHandle(h, &obj);
        Log(L"GetIInspectableFromHandle(brush) hr=0x%08X", hr);
        if (FAILED(hr) || !obj) return nullptr;

        ABI::Windows::UI::Xaml::Media::IAcrylicBrush* ab = nullptr;
        hr = obj->QueryInterface(__uuidof(ABI::Windows::UI::Xaml::Media::IAcrylicBrush), (void**)&ab);
        Log(L"QI IAcrylicBrush hr=0x%08X", hr);
        if (SUCCEEDED(hr) && ab)
        {
            ABI::Windows::UI::Xaml::Media::AcrylicBackgroundSource src =
                ABI::Windows::UI::Xaml::Media::AcrylicBackgroundSource_Backdrop;
            Log(L"  put_BackgroundSource hr=0x%08X",
                ab->put_BackgroundSource(src));
            ABI::Windows::UI::Color c;
            c.A = a; c.R = r; c.G = g; c.B = b;
            Log(L"  put_TintColor hr=0x%08X", ab->put_TintColor(c));
            Log(L"  put_TintOpacity hr=0x%08X", ab->put_TintOpacity(tintOpacity));
            ab->Release();
        }

        IBrush* brush = nullptr;
        obj->QueryInterface(__uuidof(IBrush), (void**)&brush);
        obj->Release();
        Log(L"亚克力刷=%p tintOpacity=%.2f", brush, tintOpacity);
        return brush;
    }

    /// <summary>
    /// 系统原生刷子：从 TaskbarBackground 自己的 Background 拿。
    /// 我们不能只信"第一次见到的 Fill"——explorer 里可能常驻着几个版本的副本，
    /// 老副本先把 Fill 换成了我们的亚克力刷子，新副本再抓就把"自己的刷子"当成原生了，
    /// 于是"关"和"亚克力"看起来一模一样。
    /// </summary>
    IBrush* NativeBrush()
    {
        if (!_bgObj) return nullptr;

        ABI::Windows::UI::Xaml::Controls::IPanel* panel = nullptr;
        if (SUCCEEDED(_bgObj->QueryInterface(__uuidof(ABI::Windows::UI::Xaml::Controls::IPanel), (void**)&panel)) && panel)
        {
            IBrush* brush = nullptr;
            HRESULT hr = panel->get_Background(&brush);
            panel->Release();
            if (SUCCEEDED(hr) && brush) return brush;
        }

        ABI::Windows::UI::Xaml::Controls::IControl* ctrl = nullptr;
        if (SUCCEEDED(_bgObj->QueryInterface(__uuidof(ABI::Windows::UI::Xaml::Controls::IControl), (void**)&ctrl)) && ctrl)
        {
            IBrush* brush = nullptr;
            HRESULT hr = ctrl->get_Background(&brush);
            ctrl->Release();
            if (SUCCEEDED(hr) && brush) return brush;
        }

        Log(L"取原生刷失败：TaskbarBackground 既不是 Panel 也不是 Control");
        return nullptr;
    }

    /// <summary>这个刷子是不是我们自己造的那种（亚克力 243,244,246@0.30 / 模糊 白@0.00）。</summary>
    bool IsOurBrush(IBrush* brush)
    {
        if (!brush) return false;
        ABI::Windows::UI::Xaml::Media::IAcrylicBrush* ab = nullptr;
        if (FAILED(brush->QueryInterface(__uuidof(ABI::Windows::UI::Xaml::Media::IAcrylicBrush), (void**)&ab)) || !ab)
            return false;

        ABI::Windows::UI::Color c = {};
        double opacity = -1;
        ab->get_TintColor(&c);
        ab->get_TintOpacity(&opacity);
        ab->Release();

        const bool ourAcrylic = c.R == 243 && c.G == 244 && c.B == 246 && opacity > 0.29 && opacity < 0.31;
        const bool ourBlur = c.R == 255 && c.G == 255 && c.B == 255 && opacity >= 0.0 && opacity < 0.01;
        return ourAcrylic || ourBlur;
    }

    // 对 BackgroundFill / BackgroundStroke 应用当前档位（直接打在对象上，不依赖诊断句柄）
    void ApplyShape(ABI::Windows::UI::Xaml::Shapes::IShape* shape, const wchar_t* tag)
    {
        if (!shape) return;

        // 第一次见到时记下原生刷子，供"关闭"档 / 显示细线时还原。
        // 但要先认出"这不是原生，是我们自己上一版刷上去的"——executor 里可能常驻着老副本，
        // 它把 Fill 换成我们的亚克力后，新副本再把 Fill 记成"原生"，于是"关"和"亚克力"一模一样。
        bool isStroke = lstrcmpW(tag, L"BackgroundStroke") == 0;
        if (!isStroke && !_hasOrigFill)
        {
            IBrush* orig = nullptr;
            if (SUCCEEDED(shape->get_Fill(&orig)))
            {
                if (IsOurBrush(orig))
                {
                    Log(L"看到的 Fill 是我们自己刷的亚克力/模糊，不当原生记（%p）", orig);
                    if (orig) orig->Release();
                }
                else
                {
                    _origFill = orig;
                    _hasOrigFill = TRUE;
                    Log(L"记下原生 Fill 刷=%p", orig);
                }
            }
        }
        if (isStroke && !_hasOrigStroke)
        {
            IBrush* orig = nullptr;
            if (SUCCEEDED(shape->get_Fill(&orig)))
            {
                _origStroke = orig;
                _hasOrigStroke = TRUE;
                Log(L"记下原生 Stroke 刷=%p", orig);
            }
        }

        // 细线开关：显示=保留原生那条，隐藏=上面那条线刷成空
        if (InterlockedExchange(&g_modeDirty, 0) == 1) ReadModeFromDisk();

        HRESULT hr;
        if (lstrcmpW(g_mode, L"off") == 0 || (isStroke && g_showLine))
        {
            // 优先用系统原生刷子（TaskbarBackground.Background），它一定没被我们改过；
            // 拿不到才退回第一次见到的那个 Fill
            IBrush* native = nullptr;
            bool owned = false;
            if (isStroke)
            {
                native = _origStroke;
            }
            if (!native)
            {
                native = NativeBrush();
                owned = native != nullptr;
            }
            if (!native) native = isStroke ? _origStroke : _origFill;

            hr = shape->put_Fill(native);
            Log(L"[%s] 档位 %s -> 还原原生刷 %p hr=0x%08X", tag, g_mode, native, hr);
            if (owned && native) native->Release();
        }
        else if (isStroke)
        {
            hr = shape->put_Fill(nullptr);
            Log(L"[BackgroundStroke] 细线隐藏 hr=0x%08X", hr);
        }
        else if (lstrcmpW(g_mode, L"red") == 0)
        {
            // 诊断专用（只能通过手写档位文件触发）：实心红。
            // 用来确认"这条矩形到底是不是屏幕上真正在画的那一层"。
            IBrush* brush = MakeAcrylicBrush(1.0, 255, 255, 0, 0);
            hr = shape->put_Fill(brush);
            Log(L"[%s] 诊断档 red -> put_Fill hr=0x%08X", tag, hr);
            if (brush) brush->Release();
        }
        else if (lstrcmpW(g_mode, L"acrylic") == 0)
        {
            IBrush* brush = MakeAcrylicBrush(0.30, 255, 243, 244, 246);
            hr = shape->put_Fill(brush);
            Log(L"[%s] 档位 acrylic -> put_Fill hr=0x%08X", tag, hr);
            if (brush) brush->Release();
        }
        else if (lstrcmpW(g_mode, L"blur") == 0)
        {
            IBrush* brush = MakeAcrylicBrush(0.0, 255, 255, 255, 255);
            hr = shape->put_Fill(brush);
            Log(L"[%s] 档位 blur -> put_Fill hr=0x%08X", tag, hr);
            if (brush) brush->Release();
        }
        else
        {
            hr = shape->put_Fill(nullptr);
            Log(L"[%s] 档位 clear -> put_Fill(nullptr) hr=0x%08X", tag, hr);
        }
    }

    /// <summary>按句柄拿一次对象再套档位（老路径，句柄失效时返回空）。</summary>
    void ApplyToHandle(InstanceHandle h, const wchar_t* tag)
    {
        ABI::Windows::UI::Xaml::Shapes::IShape* shape = ResolveShape(h, tag);
        if (!shape) return;
        ApplyShape(shape, tag);
        shape->Release();
    }

    /// <summary>
    /// 句柄只在诊断会话里有效：explorer 跑一会儿之后再拿句柄就取不到对象（E_ELEMENT_NOT_FOUND），
    /// 于是换档全部静默失败——用户看到的就是"点了没反应"。所以抓到节点时就把对象本身留住。
    /// </summary>
    ABI::Windows::UI::Xaml::Shapes::IShape* ResolveShape(InstanceHandle h, const wchar_t* tag)
    {
        if (!_diag) { Log(L"[%s] 没有 IXamlDiagnostics，取不到对象", tag); return nullptr; }
        IInspectable* insp = nullptr;
        HRESULT hr = _diag->GetIInspectableFromHandle(h, &insp);
        if (FAILED(hr) || !insp) { Log(L"[%s] 取对象失败 hr=0x%08X", tag, hr); return nullptr; }

        ABI::Windows::UI::Xaml::Shapes::IShape* shape = nullptr;
        hr = insp->QueryInterface(__uuidof(ABI::Windows::UI::Xaml::Shapes::IShape), (void**)&shape);
        insp->Release();
        if (FAILED(hr) || !shape) { Log(L"[%s] QI IShape 失败 hr=0x%08X", tag, hr); return nullptr; }
        return shape;
    }

    LONG _ref;
    IUnknown* _site;
    IXamlDiagnostics* _diag;
    IVisualTreeService* _service;
    volatile LONG _logged;
    volatile LONG _treeLogs = 0;   // 树事件日志上限计数（见 OnVisualTreeChange）

    // 悬停预览层（HoverFlyoutBackgroundControl）的底和它的模板根 Grid：
    // 只有几个槽，记满就丢最老的——目的只是别把它的 BackgroundFill 当成任务栏矩形。
    static const int FlyoutSlots = 6;
    InstanceHandle _flyoutBg[FlyoutSlots] = {};
    InstanceHandle _flyoutGrid[FlyoutSlots] = {};
    int _flyoutNext = 0;

    void RememberFlyoutBg(InstanceHandle h)
    {
        if (!h) return;
        for (int i = 0; i < FlyoutSlots; i++)
            if (_flyoutBg[i] == h) return;
        _flyoutBg[_flyoutNext] = h;
        _flyoutNext = (_flyoutNext + 1) % FlyoutSlots;
    }

    bool IsFlyoutBg(InstanceHandle h) const
    {
        if (!h) return false;
        for (int i = 0; i < FlyoutSlots; i++)
            if (_flyoutBg[i] == h) return true;
        return false;
    }

    bool IsFlyoutGrid(InstanceHandle h) const
    {
        if (!h) return false;
        for (int i = 0; i < FlyoutSlots; i++)
            if (_flyoutGrid[i] && _flyoutGrid[i] == h) return true;
        return false;
    }

    InstanceHandle _bgHandle = 0;
    InstanceHandle _bgGrid = 0;
    BOOL _bgApplied = FALSE;
    IBrush* _origFill = nullptr;
    BOOL _hasOrigFill = FALSE;
    IBrush* _origStroke = nullptr;
    BOOL _hasOrigStroke = FALSE;
    ICoreDispatcher* _dispatcher = nullptr;
    InstanceHandle _fillHandle = 0;
    InstanceHandle _strokeHandle = 0;
    IInspectable* _bgObj = nullptr;
    ABI::Windows::UI::Xaml::Shapes::IShape* _fillShape = nullptr;
    ABI::Windows::UI::Xaml::Shapes::IShape* _strokeShape = nullptr;
};

// ---------------- 档位监视：文件一变就在 XAML 线程上重新刷 ----------------

class ModeHandler : public ABI::Windows::UI::Core::IDispatchedHandler
{
public:
    ModeHandler() : _ref(1), _ftm(nullptr) { CoCreateFreeThreadedMarshaler(this, &_ftm); }
    ~ModeHandler() { if (_ftm) _ftm->Release(); }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == __uuidof(ABI::Windows::UI::Core::IDispatchedHandler))
            *ppv = static_cast<ABI::Windows::UI::Core::IDispatchedHandler*>(this);
        else if (riid == IID_IMarshal && _ftm)
            return _ftm->QueryInterface(riid, ppv);
        else if (riid == IID_IAgileObject)
            *ppv = static_cast<IUnknown*>(this);
        else { *ppv = nullptr; return E_NOINTERFACE; }
        AddRef();
        return S_OK;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
    IFACEMETHODIMP_(ULONG) Release() override
    {
        ULONG c = InterlockedDecrement(&_ref);
        if (c == 0) delete this;
        return c;
    }
    IFACEMETHODIMP Invoke(void) override
    {
        if (g_site) g_site->ApplyModeNow();
        return S_OK;
    }

private:
    LONG _ref;
    IUnknown* _ftm;
};

static volatile LONG g_watchStarted = 0;
static wchar_t g_selfName[MAX_PATH] = {};

/// <summary>explorer 里是不是有比我们更新的副本（tap-current.txt 指向别人）：有的话老副本该退场。</summary>
static bool Superseded()
{
    if (!g_selfName[0]) return false;
    wchar_t base[MAX_PATH] = {};
    if (GetEnvironmentVariableW(L"LOCALAPPDATA", base, MAX_PATH) == 0) return false;
    wchar_t cur[MAX_PATH] = {};
    StringCchPrintfW(cur, MAX_PATH, L"%s\\SysDeck\\tap-current.txt", base);

    HANDLE f = CreateFileW(cur, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return false;
    char raw[128] = {};
    DWORD got = 0;
    ReadFile(f, raw, 120, &got, nullptr);
    CloseHandle(f);
    if (got == 0) return false;

    wchar_t want[MAX_PATH] = {};
    MultiByteToWideChar(CP_UTF8, 0, raw, (int)(got < 120 ? got : 120), want, MAX_PATH);
    for (int i = 0; i < MAX_PATH && want[i]; i++)
        if (want[i] == L'\r' || want[i] == L'\n' || want[i] == L' ') { want[i] = 0; break; }
    return want[0] && lstrcmpiW(want, g_selfName) != 0;
}

static DWORD WINAPI ModeWatch(LPVOID)
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    Log(L"档位监视线程启动");
    // 界面写完档位文件会敲这个事件：一敲就醒，不必干等轮询。
    // 拿不到事件（旧界面 / 权限不对）就退化成 400ms 兜底轮询，行为不变。
    HANDLE wake = CreateEventW(nullptr, FALSE, FALSE, L"Local\\SysDeckTapWake");
    int tick = 0;
    for (;;)
    {
        WaitForSingleObject(wake, 400);
        Sleep(12);   // 等写文件那边落盘

        // 每 2 秒看一次：有更新的副本了就先把刷子还原成原生，再退场。
        // 不退场的话两个副本会互相把对方的刷子当成"原生"，最后"关"还原出来还是我们的亚克力。
        if (++tick % 5 == 0 && Superseded())
        {
            Log(L"发现更新的副本，还原原生刷后退出");
            lstrcpynW(g_mode, L"off", 24);
            if (TapSite* site = g_site)
            {
                if (ICoreDispatcher* disp = site->Dispatcher())
                {
                    ABI::Windows::Foundation::IAsyncAction* act = nullptr;
                    auto handler = new ModeHandler();
                    disp->RunAsync(ABI::Windows::UI::Core::CoreDispatcherPriority_Normal, handler, &act);
                    if (act) act->Release();
                    handler->Release();
                }
            }
            Sleep(150);
            return 0;
        }

        // 文件里读到的档位和内存里不同，ReadModeFromDisk 会把 g_modeDirty 置 1
        wchar_t before[24] = {};
        lstrcpynW(before, g_mode, 24);
        InterlockedExchange(&g_modeDirty, 1);
        ReadModeFromDisk();
        InterlockedExchange(&g_modeDirty, 0);
        auto changed = lstrcmpW(before, g_mode) != 0;
        // ready 刚置位时补刷一次：那一刻未必有任何树变化回调
        if (!g_readyApplied && g_ready) { g_readyApplied = true; changed = true; }
        if (!changed) continue;

        TapSite* site = g_site;
        if (!site) continue;
        ICoreDispatcher* disp = site->Dispatcher();
        if (!disp) { Log(L"没有 dispatcher，跳过这次档位应用"); continue; }

        ABI::Windows::Foundation::IAsyncAction* act = nullptr;
        auto handler = new ModeHandler();
        HRESULT hr = disp->RunAsync(ABI::Windows::UI::Core::CoreDispatcherPriority_Normal, handler, &act);
        Log(L"RunAsync 应用档位 %s hr=0x%08X", g_mode, hr);
        if (act) act->Release();
        handler->Release();
    }
    return 0;
}

// ---------------- 类工厂 ----------------

class TapFactory : public IClassFactory
{
public:
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory) { *ppv = this; return S_OK; }
        *ppv = nullptr; return E_NOINTERFACE;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return 2; }
    IFACEMETHODIMP_(ULONG) Release() override { return 1; }

    IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override
    {
        Log(L"CreateInstance riid=%08X", riid.Data1);
        if (outer) return CLASS_E_NOAGGREGATION;
        auto site = new TapSite();
        g_site = site;
        HRESULT hr = site->QueryInterface(riid, ppv);
        if (FAILED(hr)) site->Release();
        return hr;
    }
    IFACEMETHODIMP LockServer(BOOL) override { return S_OK; }
};

// ---------------- 注入后的工作 ----------------

static DWORD WINAPI Worker(LPVOID)
{
    HMODULE selfPin = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                       GET_MODULE_HANDLE_EX_FLAG_PIN,
                       (LPCWSTR)&Worker, &selfPin);

    // 只让"最新那份"干活：explorer 里可能常驻着好几个版本的 SysDeckTap-xxxx.dll
    // （模块被 PIN 住，卸载不掉），老副本继续跑会把新副本刚设好的刷子又改回去。
    {
        wchar_t self[MAX_PATH] = {};
        GetModuleFileNameW(selfPin, self, MAX_PATH);
        wchar_t* selfName = wcsrchr(self, L'\\');
        selfName = selfName ? selfName + 1 : self;
        lstrcpynW(g_selfName, selfName, MAX_PATH);   // 之后 ModeWatch 定期自查"我是不是被顶掉了"

        wchar_t base[MAX_PATH] = {};
        GetEnvironmentVariableW(L"LOCALAPPDATA", base, MAX_PATH);
        wchar_t cur[MAX_PATH] = {};
        StringCchPrintfW(cur, MAX_PATH, L"%s\\SysDeck\\tap-current.txt", base);

        HANDLE f = CreateFileW(cur, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                               nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (f != INVALID_HANDLE_VALUE)
        {
            char raw[128] = {};
            DWORD got = 0;
            ReadFile(f, raw, 120, &got, nullptr);
            CloseHandle(f);
            wchar_t want[MAX_PATH] = {};
            MultiByteToWideChar(CP_UTF8, 0, raw, (int)(got < 120 ? got : 120), want, MAX_PATH);
            for (int i = 0; i < MAX_PATH && want[i]; i++)
                if (want[i] == L'\r' || want[i] == L'\n' || want[i] == L' ') { want[i] = 0; break; }

            if (want[0] && lstrcmpiW(want, selfName) != 0)
            {
                Log(L"本副本 %s 不是最新的（最新 %s），直接退出不干活", selfName, want);
                return 0;
            }
        }
    }

    // 说明：上面的 PIN 同时解决了两件事——注入方 UnhookWindowsHookEx 之后系统会把本 DLL
    // 从 explorer 卸载，而线程还在跑就会踩已释放内存把 explorer 带崩；PIN 之后模块永不卸载。

    Log(L"worker 启动");
    ReadModeFromDisk();
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    HMODULE xamlMod = LoadLibraryW(L"Windows.UI.Xaml.dll");
    if (!xamlMod) { Log(L"加载 Windows.UI.Xaml.dll 失败 err=%u", GetLastError()); return 0; }

    typedef HRESULT(WINAPI* PFN_InitXamlDiag)(LPCWSTR, DWORD, LPCWSTR, LPCWSTR, CLSID, LPCWSTR);
    auto init = (PFN_InitXamlDiag)GetProcAddress(xamlMod, "InitializeXamlDiagnosticsEx");
    if (!init) { Log(L"取不到 InitializeXamlDiagnosticsEx"); return 0; }

    wchar_t selfPath[MAX_PATH] = {};
    GetModuleFileNameW(g_hSelf, selfPath, MAX_PATH);

    for (int i = 0; i < 60; i++)
    {
        HRESULT hr = init(kEndpoint, GetCurrentProcessId(), nullptr, selfPath, CLSID_SysDeckTap, nullptr);
        if (SUCCEEDED(hr))
        {
            Log(L"InitializeXamlDiagnosticsEx 成功（第%d次）", i + 1);
            Sleep(4000);
            InterlockedExchange(&g_ready, 1);
            Log(L"已就绪，可以改任务栏外观了");
            if (InterlockedExchange(&g_watchStarted, 1) == 0)
            {
                HANDLE w = CreateThread(nullptr, 0, ModeWatch, nullptr, 0, nullptr);
                if (w) CloseHandle(w);
            }
            return 0;
        }
        if (i == 0) Log(L"InitializeXamlDiagnosticsEx 第1次 hr=0x%08X，继续重试", hr);
        Sleep(500);
    }
    Log(L"30 秒没连上，放弃");
    return 0;
}

// ---------------- 导出 ----------------

extern "C" __declspec(dllexport) LRESULT CALLBACK HookProc(int nCode, WPARAM wParam, LPARAM lParam)
{
    return CallNextHookEx(nullptr, nCode, wParam, lParam);
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv)
{
    if (!IsEqualCLSID(rclsid, CLSID_SysDeckTap)) return CLASS_E_CLASSNOTAVAILABLE;
    auto f = new TapFactory();
    HRESULT hr = f->QueryInterface(riid, ppv);
    if (FAILED(hr)) delete f;
    return hr;
}

STDAPI DllCanUnloadNow(void) { return S_FALSE; }

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_hSelf = inst;
        DisableThreadLibraryCalls(inst);

        wchar_t exe[MAX_PATH] = {};
        GetModuleFileNameW(nullptr, exe, MAX_PATH);
        const wchar_t* base = wcsrchr(exe, L'\\');
        base = base ? base + 1 : exe;

        if (lstrcmpiW(base, L"explorer.exe") == 0)
        {
            if (InterlockedExchange(&g_workerStarted, 1) == 0)
            {
                HANDLE t = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr);
                if (t) CloseHandle(t);
            }
        }
    }
    return TRUE;
}
