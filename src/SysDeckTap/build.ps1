# 编译 SysDeckTap.dll（x64）。不建 vcxproj：先把 VsDevCmd 的环境变量吸进当前进程，再直接调 cl。
param(
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$out = Join-Path $here 'bin'
$vsdev = 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\Tools\VsDevCmd.bat'
if (-not (Test-Path $vsdev)) { throw "找不到 VsDevCmd：$vsdev" }

# 吸环境（cmd 里的 set 输出按当前代码页，用 OEM 解）
$envDump = & cmd /c "`"$vsdev`" -arch=x64 -no_logo >nul 2>&1 && set"
$envDump = & cmd /c "chcp 65001 >nul && `"$vsdev`" -arch=x64 -no_logo >nul 2>&1 && set"
foreach ($line in $envDump) {
    $i = $line.IndexOf('=')
    if ($i -le 0) { continue }
    $name = $line.Substring(0, $i)
    $value = $line.Substring($i + 1)
    if ($name -match '^[A-Za-z_][A-Za-z0-9_]*$') {
        Set-Item -Path "Env:$name" -Value $value -ErrorAction SilentlyContinue
    }
}
if (-not $env:VCToolsInstallDir) { throw 'VsDevCmd 环境没吸进来（VCToolsInstallDir 为空）' }

New-Item -ItemType Directory -Force -Path $out | Out-Null
if ($Clean) { Get-ChildItem $out -File | Remove-Item -Force -ErrorAction SilentlyContinue }

Push-Location $here
try {
    & cl.exe /nologo /W3 /EHsc /O2 /MD /LD /utf-8 /std:c++17 `
        SysDeckTap.cpp `
        "/Fe:$out\SysDeckTap.dll" `
        "/Fo:$out\" `
        /link /DEF:SysDeckTap.def /MACHINE:X64 /SUBSYSTEM:WINDOWS ole32.lib oleaut32.lib user32.lib kernel32.lib runtimeobject.lib
    if ($LASTEXITCODE -ne 0) { throw "cl 退出码 $LASTEXITCODE" }
}
finally { Pop-Location }

$dll = Join-Path $out 'SysDeckTap.dll'
if (-not (Test-Path $dll)) { throw '没生成 DLL' }
Get-Item $dll | Select-Object FullName, @{n='KB';e={[math]::Round($_.Length/1KB)}}, LastWriteTime
