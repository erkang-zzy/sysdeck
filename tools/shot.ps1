param([string]$Out = "$env:TEMP\sysdeck-taskbar\shot.png")
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class DpiFix {
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
}
"@
# -4 = PER_MONITOR_AWARE_V2，拿物理像素，避免 125% 缩放只截到左上角
[DpiFix]::SetThreadDpiAwarenessContext([IntPtr](-4)) | Out-Null
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp = New-Object Drawing.Bitmap $b.Width, $b.Height
$g = [Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($b.X, $b.Y, 0, 0, $bmp.Size)
$dir = Split-Path -Parent $Out
if (!(Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
$bmp.Save($Out, [Drawing.Imaging.ImageFormat]::Png)
"size=$($bmp.Width)x$($bmp.Height)"
"bottom-left=" + $bmp.GetPixel(300, $b.Height - 12) + "  bottom-right=" + $bmp.GetPixel($b.Width - 400, $b.Height - 12)
$bmp.Dispose(); $g.Dispose()
