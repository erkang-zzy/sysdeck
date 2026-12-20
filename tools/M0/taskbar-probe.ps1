param(
    [switch]$Json
)

# M0 探针：只读，不改任何系统状态。
# 输出主任务栏的矩形、DPI、方向、子窗口布局、托盘位置、可用空隙、任务栏对齐与自动隐藏。

Add-Type -AssemblyName System.Windows.Forms | Out-Null

Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;

public static class W {
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindWindow(string cls, string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr h, out RECT r);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr h);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr h);

    [DllImport("user32.dll")]
    public static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr h, StringBuilder s, int n);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr h, uint cmd);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumProc cb, IntPtr l);

    public delegate bool EnumProc(IntPtr h, IntPtr l);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    public static string ClassOf(IntPtr h) {
        var sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }
}
"@

function RectOf([IntPtr]$h) {
    $r = New-Object W+RECT
    if (-not [W]::GetWindowRect($h, [ref]$r)) { return $null }
    [pscustomobject]@{ Left = $r.Left; Top = $r.Top; Right = $r.Right; Bottom = $r.Bottom; Width = $r.Right - $r.Left; Height = $r.Bottom - $r.Top }
}

$bar = [W]::FindWindow('Shell_TrayWnd', $null)
if ($bar -eq [IntPtr]::Zero) { throw '找不到 Shell_TrayWnd' }

$barRect = RectOf $bar
$dpi = [W]::GetDpiForWindow($bar)
$screen = [System.Windows.Forms.Screen]::PrimaryScreen

$children = New-Object System.Collections.Generic.List[object]
$cb = [W+EnumProc]{
    param($h, $l)
    $r = RectOf $h
    if ($r) {
        $children.Add([pscustomobject]@{
            Class = [W]::ClassOf($h)
            Handle = ('0x{0:X}' -f $h.ToInt64())
            X = $r.Left; Y = $r.Top; W = $r.Width; H = $r.Height
            Visible = [W]::IsWindowVisible($h)
        })
    }
    return $true
}
[W]::EnumChildWindows($bar, $cb, [IntPtr]::Zero) | Out-Null

$tray = [W]::FindWindowEx($bar, [IntPtr]::Zero, 'TrayNotifyWnd', $null)
$trayRect = if ($tray -ne [IntPtr]::Zero) { RectOf $tray } else { $null }

# 任务栏拥有的顶层小窗（第三方球/条）
$owned = New-Object System.Collections.Generic.List[object]
$cb2 = [W+EnumProc]{
    param($h, $l)
    if ([W]::GetWindow($h, 4) -eq $bar) {
        $r = RectOf $h
        if ($r) {
            $owned.Add([pscustomobject]@{ Class = [W]::ClassOf($h); X = $r.Left; Y = $r.Top; W = $r.Width; H = $r.Height; Visible = [W]::IsWindowVisible($h) })
        }
    }
    return $true
}
[W]::EnumWindows($cb2, [IntPtr]::Zero) | Out-Null

$stuck = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3' -ErrorAction SilentlyContinue
$autoHide = $null
if ($stuck -and $stuck.Settings) {
    $autoHide = (($stuck.Settings[8] -band 0x01) -ne 0)
}
$taskbarAl = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -ErrorAction SilentlyContinue).TaskbarAl

# 空闲横向空隙：任务列表右边界 → 托盘左边界
$taskList = $children | Where-Object { $_.Class -match 'MSTaskList|MSTaskSw' } | Sort-Object { $_.X + $_.W } | Select-Object -Last 1
$gap = $null
if ($taskList -and $trayRect) {
    $gap = [pscustomobject]@{ From = ($taskList.X + $taskList.W); To = $trayRect.Left; Width = $trayRect.Left - ($taskList.X + $taskList.W) }
}

# 副屏任务栏数量
$secondary = 0
$cb3 = [W+EnumProc]{
    param($h, $l)
    if ([W]::ClassOf($h) -eq 'Shell_SecondaryTrayWnd') { $script:secondary++ }
    return $true
}
[W]::EnumWindows($cb3, [IntPtr]::Zero) | Out-Null

$result = [pscustomobject]@{
    Taskbar = $barRect
    Dpi = $dpi
    Scale = [math]::Round($dpi / 96, 2)
    Orientation = if ($barRect.Width -ge $barRect.Height) { 'horizontal' } else { 'vertical' }
    Screen = [pscustomobject]@{ Bounds = $screen.Bounds.ToString(); WorkingArea = $screen.WorkingArea.ToString() }
    AutoHide = $autoHide
    TaskbarAl = $taskbarAl
    Tray = $trayRect
    TaskList = $taskList
    Gap = $gap
    Children = $children
    OwnedTopLevel = $owned
    SecondaryTaskbars = $secondary
}

if ($Json) {
    $result | ConvertTo-Json -Depth 6
} else {
    $result | Format-List
    '--- Children ---'
    $children | Sort-Object X | Format-Table -AutoSize
    '--- Owned top-level ---'
    $owned | Format-Table -AutoSize
}
