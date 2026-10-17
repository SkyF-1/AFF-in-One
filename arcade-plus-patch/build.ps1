# Build the AO bridge plugin (PowerShell 5.1 compatible, ASCII only).
param(
    [ValidateSet('BE5', 'BE6')]
    [string]$Flavor = 'BE5',
    [string]$GameDir = 'D:\arcade-plus-0.6.11-win-x64-with-lowiro-skin\x64',
    [string]$BepInExDir = ''
)

$ErrorActionPreference = 'Stop'

if (-not $BepInExDir) {
    $BepInExDir = Join-Path $GameDir 'BepInEx\core'
}

$hasBe5 = Test-Path (Join-Path $BepInExDir 'BepInEx.dll')
$hasBe6 = Test-Path (Join-Path $BepInExDir 'BepInEx.Unity.Mono.dll')

if ((-not $hasBe5) -and (-not $hasBe6)) {
    throw "BepInEx assemblies not found in '$BepInExDir'. Extract BepInEx into the game folder or pass -BepInExDir."
}

$out = Join-Path $PSScriptRoot "bin\$Flavor"
$project = Join-Path $PSScriptRoot 'src\AoBridge.Plugin.csproj'

$dotnetArgs = @(
    'build', $project,
    '-c', 'Release',
    '--nologo',
    "-p:Flavor=$Flavor",
    "-p:GameDir=$GameDir",
    "-p:BepInExDir=$BepInExDir",
    "-p:OutputPath=$out"
)

& dotnet @dotnetArgs
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

if ($Flavor -eq 'BE6') {
    $dllName = 'AFFinOne.Bridge.BepInEx6.dll'
} else {
    $dllName = 'AFFinOne.Bridge.BepInEx5.dll'
}

$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
Copy-Item (Join-Path $out $dllName) (Join-Path $dist $dllName) -Force

Write-Host ''
Write-Host "Built: $(Join-Path $dist $dllName)"
Write-Host "Copy it to: $(Join-Path $GameDir 'BepInEx\plugins')"
