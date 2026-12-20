param([int]$X = 820, [int]$Y = 18, [int]$HoverX = 870, [int]$HoverY = 46)

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class MenuProbe
{
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, UIntPtr e);
    [DllImport("user32.dll")] public static extern void keybd_event(byte k, byte s, uint f, UIntPtr e);

    public static void RClick(int x, int y)
    {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(80);
        mouse_event(0x0008, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x0010, 0, 0, 0, UIntPtr.Zero);
    }

    public static void Move(int x, int y) { SetCursorPos(x, y); }

    public static void SendEsc()
    {
        keybd_event(0x1B, 0, 0, UIntPtr.Zero);
        keybd_event(0x1B, 0, 2, UIntPtr.Zero);
    }
}
'@

$log = Join-Path $env:LOCALAPPDATA 'SysDeck\menu-time.log'
Remove-Item $log -ErrorAction SilentlyContinue

[MenuProbe]::RClick($X, $Y)
Start-Sleep -Milliseconds 400
[MenuProbe]::Move($HoverX, $HoverY)
Start-Sleep -Milliseconds 900
[MenuProbe]::SendEsc()
Start-Sleep -Milliseconds 400

if (Test-Path $log) { Get-Content $log } else { '没有记录（menu-time.on 标记不在？）' }
