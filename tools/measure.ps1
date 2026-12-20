param([string]$exe, [string]$label = "")
Stop-Process -Name SysDeck -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1
Start-Process $exe
Start-Sleep -Seconds 15
$ws = @(); $pv = @()
for ($i = 0; $i -lt 5; $i++) {
    $p = Get-Process SysDeck
    $ws += [math]::Round($p.WorkingSet64 / 1MB, 1)
    $pv += [math]::Round($p.PrivateMemorySize64 / 1MB, 1)
    Start-Sleep -Milliseconds 700
}
$wsSorted = $ws | Sort-Object
$pvSorted = $pv | Sort-Object
"{0}: WS median {1} MB (min {2} max {3})  Private median {4} MB" -f $label, $wsSorted[2], $wsSorted[0], $wsSorted[4], $pvSorted[2]
