<#
  假窗口：造一个"无边框、盖满主屏"的窗口，用来测 SysDeck 的游戏判定。
  用法：pwsh -NoProfile -File fake-fullscreen.ps1 -Mode plain|layered -Seconds 12
    plain   普通无边框全屏（应当被判成"游戏"）
    layered 带 WS_EX_LAYERED 的无边框全屏（模拟 360 桌面助手这类铺屏覆盖层，应当被判成"非游戏"）
#>
param(
    [ValidateSet('plain', 'layered')]
    [string]$Mode = 'plain',
    [int]$Seconds = 12
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

if (-not ('FakeWin.Native' -as [type])) {
    Add-Type -MemberDefinition @'
[DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
[DllImport("user32.dll")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
[DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint colorKey, byte alpha, uint flags);
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
[DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
[DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
[DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
'@ -Name Native -Namespace FakeWin
}

$form = New-Object System.Windows.Forms.Form
$form.FormBorderStyle = 'None'
$form.StartPosition = 'Manual'
$form.Text = 'fakegame'
$form.BackColor = [System.Drawing.Color]::FromArgb(20, 24, 32)
$screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$form.Bounds = $screen
$form.Show()

if ($Mode -eq 'layered') {
    $h = $form.Handle
    $ex = [FakeWin.Native]::GetWindowLongPtr($h, -20).ToInt64()
    [FakeWin.Native]::SetWindowLongPtr($h, -20, [IntPtr]($ex -bor 0x00080000)) | Out-Null
    [FakeWin.Native]::SetLayeredWindowAttributes($h, 0, 255, 2) | Out-Null
}

# 抢前台：单靠 Activate 常被系统压下去，这里挂到当前前台线程上再 SetForegroundWindow
$form.Activate()
$fg = [FakeWin.Native]::GetForegroundWindow()
$pidFg = 0
$tidFg = [FakeWin.Native]::GetWindowThreadProcessId($fg, [ref]$pidFg)
$tidSelf = [FakeWin.Native]::GetCurrentThreadId()
[FakeWin.Native]::AttachThreadInput($tidSelf, $tidFg, $true) | Out-Null
[FakeWin.Native]::BringWindowToTop($form.Handle) | Out-Null
[FakeWin.Native]::SetForegroundWindow($form.Handle) | Out-Null
[FakeWin.Native]::AttachThreadInput($tidSelf, $tidFg, $false) | Out-Null

$sw = [Diagnostics.Stopwatch]::StartNew()
while ($sw.ElapsedMilliseconds -lt ($Seconds * 1000)) {
    [System.Windows.Forms.Application]::DoEvents()
    Start-Sleep -Milliseconds 40
}

$form.Close()
$form.Dispose()
