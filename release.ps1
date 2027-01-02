#requires -Version 7.3
<#
.SYNOPSIS
构建并验证本地 Windows x64 发行包。不会提交代码、创建标签或上传。
.EXAMPLE
pwsh -NoProfile -File ./release.ps1 -Version 0.1.0 -GameDir 'D:\Arcade-plus'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')]
    [string] $Version,
    [string] $GameDir = $env:AO_GAME_DIR,
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw '请在 64 位 Windows PowerShell 7 中打包。' }
$Version = $Version.TrimStart('v', 'V')
$zipName = "AFF-in-One-v$Version-win-x64.zip"
if (!$OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot "publish/v$Version" }
$out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw "输出目录已存在。请指定新的 -OutputDirectory，避免覆盖旧包。$out" }

if (!$GameDir) {
    # 沿用本地自检工程的默认安装位置。其它机器设置 AO_GAME_DIR 即可。
    $project = [xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'tests/Ao.PointerTool.SelfTest/Ao.PointerTool.SelfTest.csproj'))
    $GameDir = $project.Project.PropertyGroup.GameDir.InnerText
}
foreach ($file in 'Arcade-plus.exe','Arcade-plus_Data/Managed/Arcade.dll','BepInEx/core/BepInEx.dll','winhttp.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $GameDir $file) -PathType Leaf)) {
        throw "请用 -GameDir 或 AO_GAME_DIR 指定已安装 BepInEx 5 的 A+ 0.6.11 目录，缺少 $file"
    }
}
$GameDir = (Get-Item -LiteralPath $GameDir).FullName.TrimEnd('\')

function Invoke-ReleaseStep([string]$Command, [string[]]$Arguments) {
    Write-Host ">>> $Command $($Arguments -join ' ')"
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command 退出码 $LASTEXITCODE，停止打包。" }
}

# 只读已编译程序集的常量，不加载 A+、Unity 或 BepInEx 到打包进程。
function Read-StringConstant([string]$Dll, [string]$TypeName, [string]$FieldName) {
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($Dll))
    try {
        $reader = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        foreach ($handle in $reader.TypeDefinitions) {
            $type = $reader.GetTypeDefinition($handle)
            if ($reader.GetString($type.Name) -cne $TypeName) { continue }
            foreach ($member in $type.GetFields()) {
                $field = $reader.GetFieldDefinition($member)
                if ($reader.GetString($field.Name) -cne $FieldName) { continue }
                $value = $reader.GetConstant($field.GetDefaultValue())
                return [Text.Encoding]::Unicode.GetString($reader.GetBlobBytes($value.Value))
            }
        }
        throw "找不到 $TypeName.$FieldName ($Dll)"
    } finally { $pe.Dispose() }
}

function Expand-ReleaseTemplate([string]$Name, [hashtable]$Values) {
    $body = Get-Content -LiteralPath (Join-Path $PSScriptRoot "release/$Name") -Raw
    foreach ($key in $Values.Keys) { $body = $body.Replace("{{$key}}", $Values[$key]) }
    if ($body -match '\{\{[^}]+\}\}') { throw "$Name 中有未替换的字段 $($Matches[0])" }
    return $body
}

$scratch = Join-Path $PSScriptRoot '.buildcheck'
$name = 'release-' + [guid]::NewGuid().ToString('N')
$work = [IO.Directory]::CreateDirectory((Join-Path $scratch $name)).FullName
$build = Join-Path $work 'build'
$app = Join-Path $work 'AFF in One'
$pluginName = 'AFFinOne.Bridge.BepInEx5.dll'
$plugin = Join-Path $app "Arcade-plus 补丁/$pluginName"
$zip = Join-Path $work $zipName
$common = @('-c','Release','--artifacts-path',$build,'--nologo','-m:1')
Push-Location -LiteralPath $PSScriptRoot
try {
    Invoke-ReleaseStep pwsh @('-NoProfile','-File','tests/Check-LanguageBoundary.ps1')
    Invoke-ReleaseStep dotnet (@('build','AFF in One.sln',"-p:Version=$Version") + $common)
    Invoke-ReleaseStep dotnet (@('build','tests/Ao.PointerTool.SelfTest',"-p:GameDir=$GameDir") + $common)
    foreach ($test in 'Ao.Core.SelfTest','Ao.Bridge.SelfTest','Ao.PointerTool.SelfTest','Ao.App.SmokeTest') {
        Invoke-ReleaseStep dotnet @("$build/bin/$test/release/$test.dll")
    }

    Invoke-ReleaseStep dotnet (@('publish','src/Ao.App/AFF in One.App.csproj','-r','win-x64',
        '--self-contained','true',"-p:Version=$Version",'-p:DebugType=None','-p:DebugSymbols=false',
        '-p:GenerateDocumentationFile=false','-o',$app) + $common)
    & ./release/Write-Notices.ps1 -AssetsPath "$build/obj/AFF in One.App/project.assets.json" -OutputDirectory $app
    Copy-Item -LiteralPath 'LICENSE' -Destination $app
    & ./skins/Pack.ps1 -Output "$app/Skins/Refraction.aoskin"

    # 只取新生成的插件 DLL。保留仓库 dist 原样，也不复制宿主的依赖。
    Invoke-ReleaseStep dotnet (@('build','arcade-plus-patch/src/AoBridge.Plugin.csproj',
        '-p:Flavor=BE5',"-p:GameDir=$GameDir",'-o',"$work/plugin") + $common)
    [void][IO.Directory]::CreateDirectory((Split-Path $plugin))
    Copy-Item -LiteralPath "$work/plugin/$pluginName" -Destination $plugin
    $protocol = Read-StringConstant "$app/Ao.Bridge.dll" Wire Version
    $bridgeVersion = Read-StringConstant $plugin AoBridgePlugin PluginVersion
    if ($protocol -cne (Read-StringConstant $plugin BridgeCore ProtocolVersion)) { throw 'AO 与插件协议不一致。' }
    if ([Reflection.AssemblyName]::GetAssemblyName($plugin).Version.ToString(3) -ne $bridgeVersion) {
        throw '插件程序集版本与 BepInEx 注册版本不一致。'
    }
    $values = @{ VERSION=$Version; BRIDGE_VERSION=$bridgeVersion; PROTOCOL=$protocol; ZIP=$zipName }
    Expand-ReleaseTemplate '使用说明.txt' $values | Set-Content -LiteralPath "$app/使用说明.txt" -Encoding utf8BOM -NoNewline

    [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, 'Optimal', $true, [Text.Encoding]::UTF8)
    $unpack = Join-Path $work 'unpacked'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $unpack)
    $unpackedApp = Join-Path $unpack 'AFF in One'
    & ./release/Test-Application.ps1 -AppDirectory $unpackedApp -Version $Version -ConfigDirectory "$work/config"
    Invoke-ReleaseStep dotnet @("$build/bin/Ao.App.SmokeTest/release/Ao.App.SmokeTest.dll",
        '--skin-only', "$unpackedApp/Skins/Refraction.aoskin")
    $pluginArgs = @('-GameDir',$GameDir,'-PluginPath',"$unpackedApp/Arcade-plus 补丁/$pluginName")
    # Unity 的副本及原生诊断都使用本次打包的临时目录，避免用户目录中的非 ASCII 路径。
    $previousTemp, $previousTmp = $env:TEMP, $env:TMP
    try {
        if ($work -notmatch '[^\x00-\x7f]') { $env:TEMP = $env:TMP = $work }
        foreach ($test in 'ChartSession','QueryPerformance','UnitySession') {
            Invoke-ReleaseStep pwsh (@('-NoProfile','-File',"tests/Ao.Plugin.SelfTest/$test.ps1") + $pluginArgs)
        }
        Invoke-ReleaseStep pwsh (@('-NoProfile','-File','tests/Ao.Plugin.SelfTest/UnitySession.ps1','-FingeringPreview') + $pluginArgs)
    } finally {
        $env:TEMP = $previousTemp
        $env:TMP = $previousTmp
    }

    $values.SHA256 = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $notes = Expand-ReleaseTemplate 'ReleaseNotes.md' $values
    # 验证完成后才生成对外文件。发布目录不放构建中间产物和测试数据。
    $null = New-Item -ItemType Directory -Path $out
    $notes | Set-Content -LiteralPath "$out/ReleaseNotes.md" -Encoding utf8 -NoNewline
    "$($values.SHA256)  $zipName" | Set-Content -LiteralPath "$out/$zipName.sha256" -Encoding ascii
    [IO.File]::Move($zip, (Join-Path $out $zipName))
    Write-Host "本地发行包已验证，AO $Version，插件 $bridgeVersion，协议 $protocol"
    Get-ChildItem -LiteralPath $out | Select-Object FullName,Length
} finally {
    Pop-Location
    $dir = Get-Item -LiteralPath $work
    if ($dir.Parent.FullName -ne $scratch -or $dir.Name -ne $name -or
        ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "跳过清理异常目录 $work" }
    Remove-Item -LiteralPath $dir.FullName -Recurse -Force
}
