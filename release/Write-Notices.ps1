#requires -Version 7.3
param(
    [Parameter(Mandatory)][string]$AssetsPath,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'

# 以发布清单为准，避免把构建工具、测试项目和其他平台的依赖算进发行包。
$assets = Get-Content -Raw -LiteralPath $AssetsPath | ConvertFrom-Json -AsHashtable
$deps = Get-Content -Raw -LiteralPath (Join-Path $OutputDirectory 'AFF in One.deps.json') |
    ConvertFrom-Json -AsHashtable
$texts = [ordered]@{}
$index = foreach ($entry in $deps.libraries.GetEnumerator()) {
    if ($entry.Value.type -eq 'project') { continue }
    $key = $entry.Key -replace '^runtimepack\.', ''
    $id, $version = $key.Split('/')
    $folder = $null
    foreach ($root in $assets.packageFolders.Keys) {
        $path = Join-Path $root $key.ToLowerInvariant()
        if (Test-Path -LiteralPath $path -PathType Container) { $folder = $path; break }
    }
    if (!$folder) { throw "找不到发布依赖的 NuGet 缓存目录 $key" }
    $spec = Join-Path $folder ($id.ToLowerInvariant() + '.nuspec')
    $meta = ([xml](Get-Content -Raw -LiteralPath $spec)).package.metadata
    $license = $meta.license.InnerText
    $credit = $meta['copyright']?.InnerText ?? $meta.authors
    $label = if ($meta.license.type -eq 'file') { 'see license below' } else { $license }
    "$id $version  ($label)"
    "  $credit"
    "  https://www.nuget.org/packages/$key"

    $files = @(Get-ChildItem -LiteralPath $folder -File | Where-Object {
        $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)(\.txt)?$'
    })
    # 部分 NuGet 包只提供 SPDX 标识。随仓库保留对应原文，离线打包时无需访问网络。
    if (!$files.Count) {
        if ($license -notin 'MIT', 'Apache-2.0') {
            throw "请核对 $key 的许可并补充许可原文 $license"
        }
        $files = @(Get-Item -LiteralPath (Join-Path $PSScriptRoot "licenses/$license.txt"))
    }
    if ($id -eq 'Avalonia.Fonts.Inter') {
        $files += Get-Item -LiteralPath (Join-Path $PSScriptRoot 'licenses/Inter-OFL.txt')
    }
    foreach ($file in $files) {
        # SkiaSharp 和 HarfBuzzSharp 的多个包附带相同声明，只保留一份原文。
        $hash = (Get-FileHash -LiteralPath $file.FullName).Hash
        if (!$texts.Contains($hash)) {
            $texts[$hash] = @{ Packages = @(); File = $file }
        }
        $texts[$hash].Packages += $id
    }
}

$sections = foreach ($item in $texts.Values) {
    ''
    '------------------------------------------------------------------------'
    $item.Packages -join ', '
    ''
    Get-Content -Raw -LiteralPath $item.File.FullName
}
@('AFF in One — Third-party notices', '') + $index + $sections |
    Set-Content -LiteralPath (Join-Path $OutputDirectory 'THIRD-PARTY-NOTICES.txt') -Encoding utf8
