# 把 SysDeckTap.dll 注入 explorer 的任务栏线程（SetWindowsHookEx），然后读日志看有没有连上 XAML Diagnostics。
# 只做注入 + 看日志，不改外观。
param(
    [string]$Dll = 'E:\豆包工作模式保存\SysDeck\src\SysDeckTap\bin\SysDeckTap.dll',
    [int]$WaitSec = 6
)

Add-Type @"
using System;
using System.Runtime.InteropServices;

public static class Inj {
    [DllImport("user32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    public static extern IntPtr FindWindow(string cls, string name);

    [DllImport("user32.dll", SetLastError=true)]
    public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    public static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Ansi)]
    public static extern IntPtr GetProcAddress(IntPtr h, string name);

    [DllImport("kernel32.dll")]
    public static extern bool FreeLibrary(IntPtr h);

    [DllImport("user32.dll", SetLastError=true)]
    public static extern IntPtr SetWindowsHookExW(int idHook, IntPtr proc, IntPtr hMod, int threadId);

    [DllImport("user32.dll", SetLastError=true)]
    public static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll", SetLastError=true)]
    public static extern IntPtr SendMessageTimeoutW(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
}
"@

if (-not (Test-Path -LiteralPath $Dll)) { throw "DLL 不存在：$Dll" }

# 1) 拷到 explorer 能稳定读到的地方（带中文/空格的路径也能加载，但放 LocalAppData 更稳）
$dir = Join-Path $env:LOCALAPPDATA 'SysDeck\tap'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$target = Join-Path $dir ("SysDeckTap-" + (Get-Date -Format 'HHmmss') + ".dll")
Copy-Item -LiteralPath $Dll -Destination $target -Force
"拷到：$target"

# 2) 清空旧日志
$log = Join-Path $env:LOCALAPPDATA 'SysDeck\tap.log'
if (Test-Path $log) { Remove-Item $log -Force }

$tray = [Inj]::FindWindow('Shell_TrayWnd', $null)
if ($tray -eq [IntPtr]::Zero) { throw '找不到 Shell_TrayWnd' }
$pidTray = 0
$tid = [Inj]::GetWindowThreadProcessId($tray, [ref]$pidTray)
"Shell_TrayWnd=$tray  pid=$pidTray  tid=$tid"

$hMod = [Inj]::LoadLibraryW($target)
if ($hMod -eq [IntPtr]::Zero) { throw "LoadLibrary 失败 err=$([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
$proc = [Inj]::GetProcAddress($hMod, 'HookProc')
if ($proc -eq [IntPtr]::Zero) { throw "GetProcAddress 失败" }
"hMod=$hMod HookProc=$proc"

# WH_CALLWNDPROC = 4
$hook = [Inj]::SetWindowsHookExW(4, $proc, $hMod, $tid)
if ($hook -eq [IntPtr]::Zero) {
    $err = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
    throw "SetWindowsHookEx 失败 err=$err（5=拒绝访问，1400=句柄无效）"
}
"hook=$hook 已挂上，发一条消息触发加载"
$r = [IntPtr]::Zero
[Inj]::SendMessageTimeoutW($tray, 0, [IntPtr]::Zero, [IntPtr]::Zero, 2, 1500, [ref]$r) | Out-Null

Start-Sleep -Seconds $WaitSec
[Inj]::UnhookWindowsHookEx($hook) | Out-Null
[Inj]::FreeLibrary($hMod) | Out-Null
"已撤钩子（DLL 仍留在 explorer 里）"

"---- tap.log ----"
if (Test-Path $log) { Get-Content -LiteralPath $log -Encoding Unicode } else { '没有日志：DLL 可能没被加载' }
"---- explorer 还活着吗 ----"
(Get-Process explorer -ErrorAction SilentlyContinue | Measure-Object).Count
