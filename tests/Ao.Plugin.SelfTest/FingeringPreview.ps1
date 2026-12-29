# 由 UnitySession.ps1 -FingeringPreview 加载，复用其临时谱面和专用连接。
function Assert-PreviewStage([string]$Stage, [string]$Description) {
    $prefix = Join-Path $chart "preview-$Stage"
    [IO.File]::WriteAllText("$prefix.request", '')
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        if ($process.HasExited) { throw "图形测试副本意外退出 $($process.ExitCode)" }
        if (Test-Path -LiteralPath "$prefix.done") {
            $message = [IO.File]::ReadAllText("$prefix.done")
            if ($message -ne 'ok') { throw "FAIL  $Description  $message" }
            Write-Host "PASS  $Description"
            return
        }
        Start-Sleep -Milliseconds 100
    }
    throw "图形测试驱动未完成 $Stage"
}

function Invoke-FingeringPreviewChecks {
    Assert-LiveCheck 'A+ 补丁声明手序预览能力' $info.FingeringPreview
    $file = Join-Path $chart '2.aff'
    $hash = (Get-FileHash -LiteralPath $file).Hash
    $loaded = Open-ChartTestFile 2 $info.ChartId 120
    Assert-LiveCheck '载入本次合成谱及四秒静音' ($loaded.ChartLoaded -and $loaded.ChartLength -eq 4000 -and $loaded.AffPath -eq $file)
    $snapshot = Invoke-ChartTestRequest 'navigation.snapshot'
    $id = $snapshot.ChartId
    $tap = $snapshot.Notes | Where-Object Kind -eq 'tap'
    $hold = $snapshot.Notes | Where-Object Kind -eq 'hold'
    $trace = $snapshot.Notes | Where-Object Timing -eq 250
    $arc = $snapshot.Notes | Where-Object Timing -eq 1000
    $wide = $snapshot.Notes | Where-Object Timing -eq 1650
    $fx = $snapshot.Notes | Where-Object Timing -eq 1750
    Assert-LiveCheck '快照包含六个父物件、两个有序天键、变宽天键和 FX 天键' (
        $id -eq $loaded.ChartId -and $snapshot.Notes.Count -eq 6 -and $tap -and $hold -and
        $trace.ArcTaps.Count -eq 2 -and $trace.ArcTaps[1] -eq 1100 -and $arc.Color -eq 0 -and $wide.Color -eq 3 -and
        $fx.Sfx -and $fx.ArcTaps[0] -eq 1950)
    $null = Invoke-ChartTestRequest 'navigation.seek' @{ChartId=$id; Timing=0}
    Assert-PreviewStage 'baseline' '记录真实图形设备上的原始 Sprite、材质、主贴图及弧色'
    $request = @{
        ChartId=$id; BaseRevision=$snapshot.Revision; Enabled=$true
        Notes=@(
            @{Id=$tap.Id; ArcTapIndex=-1; Color=1}
            @{Id=$hold.Id; ArcTapIndex=-1; Color=2}
            @{Id=$trace.Id; ArcTapIndex=1; Color=3}
            @{Id=$arc.Id; ArcTapIndex=-1; Color=2}
            @{Id=$wide.Id; ArcTapIndex=-1; Color=1}
            @{Id=$fx.Id; ArcTapIndex=0; Color=3}
        )
    }
    $enabled = Invoke-ChartTestRequest 'fingering.preview' $request
    Assert-LiveCheck '开启手序预览并返回六个着色对象' ($enabled.Enabled -and $enabled.Count -eq 6)
    $stale = $request.Clone()
    $stale.BaseRevision++
    $rejected = $false
    try { $null = Invoke-ChartTestRequest 'fingering.preview' $stale }
    catch { if ($_.Exception.Data['Reply'].ErrorCode -cne 'StaleRevision') { throw }; $rejected = $true }
    Assert-LiveCheck '拒绝版本不匹配的手序' $rejected
    Assert-PreviewStage 'active' '普通天键与 FX 天键两层贴图均呈双色，未选中的同弧天键保持原材质'
    Assert-PreviewStage 'reskinned' '预览中使用 A+ 原生接口切换地键皮肤，手序贴图随之更新'
    $null = Invoke-ChartTestRequest 'navigation.seek' @{ChartId=$id; Timing=550}
    Assert-PreviewStage 'highlight' '原生判定触发长条高亮后仍使用手序贴图'
    $closed = Invoke-ChartTestRequest 'fingering.preview' @{ChartId=$id; Enabled=$false}
    Assert-LiveCheck '关闭预览后着色数归零' (!$closed.Enabled -and $closed.Count -eq 0)
    Assert-PreviewStage 'closed' '关闭后恢复长条高亮、最新地键皮肤、天键及 FX 双层材质和实弧颜色'
    $null = Invoke-ChartTestRequest 'navigation.seek' @{ChartId=$id; Timing=0}
    $null = Invoke-ChartTestRequest 'fingering.preview' $request
    Assert-PreviewStage 'reapplied' '同一谱面再次开启预览'
    $after = Invoke-ChartTestRequest 'chart.info'
    Assert-LiveCheck '预览未改变谱面身份、版本或谱面文件' (
        $after.ChartId -eq $id -and $after.Revision -eq $snapshot.Revision -and
        (Get-FileHash -LiteralPath $file).Hash -eq $hash)
    $tcp.Dispose()
    Assert-PreviewStage 'disconnected' '主动断开预览连接后由插件自动恢复所有原件'
}
