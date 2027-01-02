#requires -Version 7.3
# 只对本次构建解压出的目录运行。使用全新配置，不加载用户的自动启动与最近工程设置。
param(
    [Parameter(Mandatory)][string] $AppDirectory,
    [Parameter(Mandatory)][string] $Version,
    [Parameter(Mandatory)][string] $ConfigDirectory
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $ConfigDirectory) { throw '启动测试需要全新的配置目录。' }
foreach ($file in 'AFF in One.exe','AFF in One.dll','Ao.Core.dll','Ao.Bridge.dll','hostfxr.dll',
    'coreclr.dll','libSkiaSharp.dll','libHarfBuzzSharp.dll','LICENSE','THIRD-PARTY-NOTICES.txt',
    '使用说明.txt','Skins/Refraction.aoskin','Arcade-plus 补丁/AFFinOne.Bridge.BepInEx5.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $AppDirectory $file) -PathType Leaf)) { throw "缺少发行文件 $file" }
}
$unexpected = Get-ChildItem -LiteralPath $AppDirectory -Force -Recurse | Where-Object {
    $_.Name -in 'config','portable.marker','BepInEx','BepInEx.dll','winhttp.dll','Arcade.dll','Arcade-plus.exe',
        'SaveFixture.dll','FingeringFixture.dll','preferences.json','workspace.json','recent-charts.json' -or
    $_.Extension -in '.pdb','.log','.db','.aff' -or $_.Name -like 'UnityEngine*.dll'
}
if ($unexpected) { throw "发行包中存在额外文件 $($unexpected.Name -join ', ')" }
$exe = Get-Item -LiteralPath (Join-Path $AppDirectory 'AFF in One.exe')
if ($exe.VersionInfo.ProductVersion.Split('+')[0] -ne $Version) { throw 'EXE 版本与发行版本不一致。' }
$deps = Get-Content -Raw -LiteralPath "$AppDirectory/AFF in One.deps.json" | ConvertFrom-Json -AsHashtable
if (!$deps.runtimeTarget.name.EndsWith('/win-x64')) { throw '预期目标平台 win-x64。' }

$previous = $env:AO_CONFIG_DIR
try {
    $env:AO_CONFIG_DIR = $ConfigDirectory
    $process = Start-Process -FilePath $exe.FullName -WorkingDirectory $AppDirectory -WindowStyle Hidden -PassThru
    try {
        $timeout = [Diagnostics.Stopwatch]::StartNew()
        while (!$process.HasExited -and $process.MainWindowHandle -eq 0 -and $timeout.Elapsed.TotalSeconds -lt 30) {
            Start-Sleep -Milliseconds 200
            $process.Refresh()
        }
        if ($process.HasExited -or $process.MainWindowHandle -eq 0 -or !$process.Responding) { throw 'AO 主窗口启动失败。' }
        $runtime = $process.Modules | Where-Object ModuleName -eq 'coreclr.dll'
        if ($runtime.FileName -ne (Join-Path $AppDirectory 'coreclr.dll')) { throw 'AO 未使用包内运行时。' }
        if (!$process.CloseMainWindow() -or !$process.WaitForExit(15000) -or $process.ExitCode -ne 0) {
            throw 'AO 未能正常退出。'
        }
    } finally {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
} finally { $env:AO_CONFIG_DIR = $previous }
Write-Output "PASS  已从 ZIP 启动 AO $Version，确认加载包内运行时并正常退出。"
