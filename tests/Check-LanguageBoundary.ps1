#requires -Version 7.3
# 快速检查常见的文案反向依赖。行为仍由 Bridge、App 和插件自检验证。
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$paths = @('src', 'arcade-plus-patch/src') | ForEach-Object { Join-Path $root $_ }
$rules = [ordered]@{
    '解析诊断文本' = '\b(?:Message|Diagnostic|Error|StatusText)\s*\??\.\s*(?:Contains|StartsWith|EndsWith|IndexOf|Equals|Split|Substring)\s*\('
    '按显示文案分支' = '\b(?:Message|Diagnostic|StatusText|DisplayName|Header|Content|Label)\s*(?:==|!=|is)\s*"'
    '按错误说明或状态文字分支' = '\b(?:Message|Diagnostic|StatusText)\s+switch\b'
    '按翻译结果分支' = '\b(?:Loc|PluginText)\.(?:Get|Format)\([^()]*\)\s*(?:(?:==|!=)|(?:is|switch)\b|\.(?:Equals|Contains|StartsWith|EndsWith|IndexOf)\()'
    '按中文常量分支' = '(?:==|!=|\bis\s+|\bcase\s+|\.(?:Equals|Contains|StartsWith|EndsWith)\s*\()\s*"[^"\r\n]*\p{IsCJKUnifiedIdeographs}'
}
$files = @(Get-ChildItem -LiteralPath $paths -Recurse -File -Filter '*.cs' |
    Where-Object { $_.FullName -notmatch '[\\/](?:bin|obj)[\\/]' })
if (!$files.Count) { throw '未找到 AO 和补丁源码' }
$violations = foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($root, $file.FullName)
    $lineNumber = 0
    foreach ($line in [IO.File]::ReadLines($file.FullName)) {
        $lineNumber++
        if ($line -match '^\s*(?://|$)') { continue }
        foreach ($rule in $rules.GetEnumerator()) {
            if ($line -match $rule.Value) {
                "$relative($lineNumber) $($rule.Key)  $($line.Trim())"
            }
        }
    }
}
if ($violations) { throw ($violations -join [Environment]::NewLine) }
Write-Output "PASS  已检查 $($files.Count) 个源文件的语言依赖"

function Read-LanguageStrings([string]$Path) {
    $table = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $doc = [Text.Json.JsonDocument]::Parse([IO.File]::ReadAllText($Path))
    try {
        foreach ($item in $doc.RootElement.EnumerateObject()) {
            $value = $item.Value.GetString()
            if ([string]::IsNullOrWhiteSpace($value)) { throw "空文案 $Path $($item.Name)" }
            if (!$table.TryAdd($item.Name, $value)) { throw "重复文案键 $Path $($item.Name)" }
        }
    } finally { $doc.Dispose() }
    return $table
}

function Get-FormatArguments([string]$Text) {
    ([regex]::Matches($Text, '\{\d+(?:,[^}:]+)?(?::[^}]+)?\}').Value | Sort-Object -CaseSensitive) -join '|'
}

# 译文可以重排参数，但参数编号、数量和格式必须与基准语言一致。
foreach ($pack in @('src/Ao.Core/Localization/Languages', 'arcade-plus-patch/src/Languages')) {
    $dir = Join-Path $root $pack
    $base = Read-LanguageStrings (Join-Path $dir 'zh-Hans.json')
    $languages = @(Get-ChildItem -LiteralPath $dir -File -Filter '*.json' | Sort-Object BaseName)
    if ('en' -cnotin $languages.BaseName) { throw "$pack 缺少英文资源" }
    if ($pack.StartsWith('src/')) {
        $desktopLanguages = $languages.BaseName
        if (!$base.ContainsKey('Language.NativeName')) { throw "$pack 缺少语言名称" }
    } elseif (Compare-Object $desktopLanguages $languages.BaseName -CaseSensitive) {
        throw '桌面端与插件支持的语言不一致'
    }
    foreach ($language in $languages) {
        if ($language.BaseName -ceq 'zh-Hans') { continue }
        $text = Read-LanguageStrings $language.FullName
        if ($base.Count -ne $text.Count) { throw "$pack $language 资源数量不同" }
        foreach ($key in $base.Keys) {
            if (!$text.ContainsKey($key)) { throw "$pack $language 缺少文案 $key" }
            if ($language.BaseName -ceq 'en' -and $text[$key] -match '\p{IsCJKUnifiedIdeographs}') {
                throw "$pack 英文资源仍含中文 $key"
            }
            if ((Get-FormatArguments $base[$key]) -cne (Get-FormatArguments $text[$key])) {
                throw "$pack $language 格式参数不一致 $key"
            }
        }
    }
    $source = if ($pack.StartsWith('src/')) { $paths[0] } else { $paths[1] }
    $code = Get-ChildItem -LiteralPath $source -File -Recurse | Where-Object {
        $_.Extension -in '.cs', '.axaml' -and $_.FullName -notmatch '[\\/](?:bin|obj)[\\/]'
    }
    foreach ($file in $code) {
        $content = [IO.File]::ReadAllText($file.FullName)
        foreach ($ref in [regex]::Matches($content, '(?:\b(?:Loc|PluginText)\.(?:Get|Format)\("|DynamicResource Text\.)([\w.]+)')) {
            if (!$base.ContainsKey($ref.Groups[1].Value)) { throw "$($file.Name) 缺少资源 $($ref.Groups[1].Value)" }
        }
    }
    Write-Output "PASS  $pack 的 $($base.Count) 组文案、占位符及资源引用 ($($languages.BaseName -join ', '))"
}
