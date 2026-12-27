#requires -Version 7.3
# 只打包已知文件。AO 导入时会再验证清单内容。
param(
    [string] $Source = (Join-Path $PSScriptRoot 'Refraction'),
    [string] $Preview,
    [string] $Output
)

$ErrorActionPreference = 'Stop'
$Source = (Resolve-Path -LiteralPath $Source).Path
$manifest = Join-Path $Source 'skin.json'
$metadata = Get-Content -LiteralPath $manifest -Raw -Encoding utf8 | ConvertFrom-Json
if ($metadata.schemaVersion -ne 1 -or !$metadata.id) { throw 'skin.json 格式不正确。' }
if (!$Output) {
    $Output = Join-Path $PSScriptRoot "dist/$([IO.Path]::GetFileName($Source)).aoskin"
}
if ([IO.Path]::GetExtension($Output) -ne '.aoskin') { throw '输出文件扩展名应为 .aoskin。' }
if (!$Preview -and (Test-Path -LiteralPath (Join-Path $Source 'preview.png'))) {
    $Preview = Join-Path $Source 'preview.png'
}
$files = [ordered]@{ 'skin.json' = $manifest }
if ($Preview) { $files['preview.png'] = (Resolve-Path -LiteralPath $Preview).Path }

$buffer = [IO.MemoryStream]::new()
try {
    $zip = [IO.Compression.ZipArchive]::new($buffer, 'Create', $true)
    try {
        foreach ($name in $files.Keys) {
            $data = [IO.File]::ReadAllBytes($files[$name])
            $limit = if ($name -eq 'skin.json') { 1MB } else { 2MB }
            if ($data.Length -gt $limit) { throw "$name 过大，最多 $limit 字节。" }
            $entry = $zip.CreateEntry($name)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $stream = $entry.Open()
            try { $stream.Write($data, 0, $data.Length) } finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
    $target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    [IO.File]::WriteAllBytes($target, $buffer.ToArray())
    Get-Item -LiteralPath $target | Select-Object FullName, Length
} finally { $buffer.Dispose() }
