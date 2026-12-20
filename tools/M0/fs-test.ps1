Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$f = New-Object System.Windows.Forms.Form
$f.FormBorderStyle = 'None'
$f.StartPosition = 'Manual'
$f.Bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$f.BackColor = [System.Drawing.Color]::FromArgb(30, 32, 38)
$f.TopMost = $false
$t = New-Object System.Windows.Forms.Timer
$t.Interval = 12000
$t.Add_Tick({
    $t.Stop()
    $f.Close()
})
$f.Add_Shown({
    $f.Activate()
    $t.Start()
})
[void]$f.ShowDialog()
