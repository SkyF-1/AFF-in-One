# Read-only diagnostic for the AO bridge installation.
# Usage: powershell -ExecutionPolicy Bypass -File check-install.ps1 -GameDir "...\x64 - patched"
param(
    [string]$GameDir = 'D:\arcade-plus-0.6.11-win-x64-with-lowiro-skin\x64 - patched'
)

$ErrorActionPreference = 'Stop'

function Ok($m)   { Write-Host "[ OK ] $m" }
function Warn($m) { Write-Host "[WARN] $m" }
function Fail($m) { Write-Host "[FAIL] $m" }

function Get-PEMachine([string]$path) {
    $fs = [IO.File]::OpenRead($path)
    try {
        $br = New-Object IO.BinaryReader($fs)
        $fs.Position = 0x3C
        $pe = $br.ReadInt32()
        $fs.Position = $pe + 4
        return $br.ReadUInt16()
    } finally {
        $fs.Dispose()
    }
}

function MachineName([int]$machine) {
    if ($machine -eq 0x8664) { return 'x64' }
    if ($machine -eq 0x014C) { return 'x86' }
    if ($machine -eq 0xAA64) { return 'arm64' }
    return ('0x{0:X4}' -f $machine)
}

Write-Host "Game dir: $GameDir"
Write-Host ''

if (-not (Test-Path $GameDir)) { Fail 'game folder not found'; exit 1 }
if (-not (Test-Path (Join-Path $GameDir 'Arcade-plus.exe'))) {
    Fail 'Arcade-plus.exe not found - this is not the game root'
    $exeMachine = $null
} else {
    $exeMachine = Get-PEMachine (Join-Path $GameDir 'Arcade-plus.exe')
    Ok "Arcade-plus.exe found (architecture: $(MachineName $exeMachine))"
}

$winhttp = Join-Path $GameDir 'winhttp.dll'
if (Test-Path $winhttp) {
    $len = (Get-Item $winhttp).Length
    if ($len -lt 10000) { Fail "winhttp.dll is suspiciously small ($len bytes) - antivirus may have replaced it" }
    else {
        $winhttpMachine = Get-PEMachine $winhttp
        if ($exeMachine -and ($winhttpMachine -ne $exeMachine)) {
            Fail "ARCHITECTURE MISMATCH: game is $(MachineName $exeMachine) but winhttp.dll is $(MachineName $winhttpMachine)"
            Fail "  -> install BepInEx for $(MachineName $exeMachine) (BepInEx_win_$(MachineName $exeMachine)_*.zip)"
        } else {
            Ok "winhttp.dll present ($len bytes, $(MachineName $winhttpMachine))"
        }
    }
} else {
    Fail 'winhttp.dll missing - Doorstop is not installed next to the exe'
}

$cfg = Join-Path $GameDir 'doorstop_config.ini'
if (-not (Test-Path $cfg)) {
    Fail 'doorstop_config.ini missing'
} else {
    Ok 'doorstop_config.ini present'
    $text = Get-Content $cfg -Raw

    $enabled = $null
    $m = [regex]::Match($text, '(?im)^\s*enabled\s*=\s*(\S+)')
    if ($m.Success) { $enabled = $m.Groups[1].Value }
    if ($enabled -eq 'true') { Ok 'Doorstop enabled = true' } else { Fail "Doorstop enabled = $enabled" }

    $target = $null
    $m = [regex]::Match($text, '(?im)^\s*target_assembly\s*=\s*(.+)$')
    if ($m.Success) { $target = $m.Groups[1].Value.Trim().Trim('"') }
    if ($target) {
        $targetPath = Join-Path $GameDir $target
        if (Test-Path $targetPath) { Ok "target_assembly exists: $target" }
        else { Fail "target_assembly NOT found: $target" }
    } else {
        Fail 'target_assembly not set'
    }
}

$core = Join-Path $GameDir 'BepInEx\core'
if (-not (Test-Path $core)) {
    Fail 'BepInEx\core missing'
} else {
    Ok 'BepInEx\core present'
    $be5 = Test-Path (Join-Path $core 'BepInEx.dll')
    $be6 = Test-Path (Join-Path $core 'BepInEx.Unity.Mono.dll')
    if ($be5 -and $be6) { Warn 'both BepInEx 5 and 6 files found (mixed install?)' }
    elseif ($be5) { Ok 'BepInEx 5 detected' }
    elseif ($be6) { Ok 'BepInEx 6 (Unity Mono) detected' }
    else { Fail 'neither BepInEx.dll nor BepInEx.Unity.Mono.dll found' }
}

# BepInEx writes config and log on the first successful startup.
$configDir = Join-Path $GameDir 'BepInEx\config'
$logFile = Join-Path $GameDir 'BepInEx\LogOutput.log'
if (Test-Path $configDir) { Ok 'BepInEx\config exists (BepInEx has started at least once)' }
else { Warn 'BepInEx\config missing -> BepInEx has NEVER started in this folder' }
if (Test-Path $logFile) { Ok "LogOutput.log exists (last write $((Get-Item $logFile).LastWriteTime))" }
else { Warn 'LogOutput.log missing' }

$plugins = Join-Path $GameDir 'BepInEx\plugins'
if (-not (Test-Path $plugins)) {
    Warn 'BepInEx\plugins missing'
} else {
    $dlls = Get-ChildItem $plugins -Filter 'AFFinOne.Bridge.*.dll' -ErrorAction SilentlyContinue
    if ($dlls.Count -eq 0) {
        Warn 'our plugin DLL is not in BepInEx\plugins'
    } else {
        foreach ($dll in $dlls) {
            $bytes = [IO.File]::ReadAllBytes($dll.FullName)
            $txt = [Text.Encoding]::UTF8.GetString($bytes)
            $flavor = if ($txt.Contains('BepInEx.Unity.Mono')) { 'BepInEx6' }
                      elseif ($txt.Contains('BepInEx')) { 'BepInEx5' }
                      else { 'unknown' }
            $version = [Reflection.AssemblyName]::GetAssemblyName($dll.FullName).Version
            if ($version.Major -ne 2) {
                Fail "Incompatible bridge $($dll.Name) ($version). Install the matching AO plugin from arcade-plus-patch\dist."
            } else {
                Ok "plugin: $($dll.Name) -> $flavor ($version)"
            }
        }
    }
}

$playerLog = Join-Path $env:USERPROFILE 'AppData\LocalLow\Arcade-plus\Arcade-plus\Player.log'
if (Test-Path $playerLog) {
    Ok "Unity Player.log last write: $((Get-Item $playerLog).LastWriteTime)"
} else {
    Warn 'Unity Player.log not found (the game may not have started recently)'
}

$proc = Get-Process 'Arcade-plus' -ErrorAction SilentlyContinue
if ($proc) {
    Ok "Arcade-plus is running (PID $($proc.Id), started $($proc.StartTime))"
} else {
    Warn 'Arcade-plus is not running right now'
}

Write-Host ''
Write-Host 'Next steps:'
Write-Host '  1. Make sure you launch THIS folder''s Arcade-plus.exe.'
Write-Host '  2. If BepInEx\config never appears, the loader is not injecting.'
Write-Host '     Try BepInEx 5.4.23.5 (newest release) with AFFinOne.Bridge.BepInEx5.dll.'
Write-Host '  3. Check antivirus quarantine and Windows Defender controlled folder access.'
