$exe = 'E:\豆包工作模式保存\SysDeck\src\SysDeck\bin\Release\net48\SysDeck.exe'
Stop-Process -Name SysDeck -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1
Start-Process $exe
Start-Sleep -Seconds 15
$log = 'E:\豆包工作模式保存\SysDeck\tools\mem-soak.log'
"t(s) WS(MB) Private(MB) CPU(s)" | Set-Content -LiteralPath $log -Encoding UTF8
$p = Get-Process SysDeck
$cpu0 = $p.TotalProcessorTime.TotalSeconds
for ($i = 1; $i -le 12; $i++) {
    $p.Refresh()
    $ws = [math]::Round($p.WorkingSet64 / 1MB, 1)
    $pv = [math]::Round($p.PrivateMemorySize64 / 1MB, 1)
    $cpu = [math]::Round($p.TotalProcessorTime.TotalSeconds, 1)
    ("{0} {1} {2} {3}" -f ($i * 30), $ws, $pv, $cpu) | Add-Content -LiteralPath $log -Encoding UTF8
    Start-Sleep -Seconds 30
}
