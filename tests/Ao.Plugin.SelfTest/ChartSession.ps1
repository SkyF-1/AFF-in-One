#requires -Version 7.3
# 仅在独立 pwsh 进程内运行。不启动 Unity，不连接编辑器，不接收真实谱面路径。
param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$PluginPath = (Join-Path $PSScriptRoot '..\..\arcade-plus-patch\dist\AFFinOne.Bridge.BepInEx5.dll')
)

$ErrorActionPreference = 'Stop'
$PluginPath = (Resolve-Path -LiteralPath $PluginPath).Path
$managed = Join-Path $gameDir 'Arcade-plus_Data\Managed'
foreach ($assembly in @('UnityEngine.CoreModule','UnityEngine.UIModule','UnityEngine.UI','Unity.InputSystem','Arcade')) {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $managed "$assembly.dll"))
}
$plugin = [Reflection.Assembly]::LoadFrom($pluginPath)
$guard = $plugin.GetType('AFFinOne.AoBridge.ChartOpenGuard')
$gameType = [Arcade.Gameplay.ArcGameplayManager]
$game = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($gameType)
$gameType.GetProperty('Instance').GetSetMethod($true).Invoke($null,@($game))
# 解析语法错误时关闭 Unity 原生日志。测试使用纯托管的计时点、Arc 和时间组。
[UnityEngine.Debug]::unityLogger.logEnabled = $false
$static = [Reflection.BindingFlags]'Static,NonPublic'
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
$clipboard = $plugin.GetType('AFFinOne.AoBridge.AoClipboard')
$store = $clipboard.GetMethod('Store', $static)
$canPaste = $clipboard.GetMethod('CanPaste', $static)
$read = $guard.GetMethod('ReadChart', $static)
$requireSaved = $guard.GetMethod('RequireSaved', $static)
$bridge = [AFFinOne.AoBridge.BridgeCore]::new($null, 0)
$bridgeType = $bridge.GetType()
$load = $bridgeType.GetMethod('OnChartLoad', $instance)
$sync = $bridgeType.GetMethod('SyncChartSession', $instance)
$identity = $bridgeType.GetField('chartId', $instance)
$dispatch = $bridgeType.GetMethod('Dispatch', $instance)
$project = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject([Arcade.Compose.AdeProjectManager])
$projectType = [Arcade.Compose.AdeProjectManager]
$difficulty = $projectType.GetProperty('CurrentDifficulty')
$projectType.GetProperty('Instance').GetSetMethod($true).Invoke($null, @($project))

function Assert-ChartCondition([string]$Name, [bool]$Condition) {
    if (!$Condition) { throw "FAIL  $Name" }
    Write-Output "PASS  $Name"
}

function Assert-ChartRejected([string]$Name, [scriptblock]$Action, [string]$Reason) {
    try { $null = & $Action }
    catch {
        if ($_.Exception.Message -notmatch $Reason -and $_.Exception.GetBaseException().Message -notmatch $Reason) { throw }
        Write-Output "PASS  $Name"
        return
    }
    throw "FAIL  $Name"
}

$folder = [IO.Directory]::CreateTempSubdirectory('ao-chart-session-').FullName
$good = [IO.Path]::Combine($folder, '2.aff')
$bad = [IO.Path]::Combine($folder, '3.aff')
$audio = [IO.Path]::Combine($folder, 'base.ogg')
try {
    $goodContent = "AudioOffset:0`n-`ntiming(0,120.00,4.00);`ntiminggroup(noinput){arc(100,500,0.00,1.00,s,0.00,1.00,0,none,false);};`n"
    $badContent = "AudioOffset:0`n-`narc("
    [IO.File]::WriteAllText($good, $goodContent)
    [IO.File]::WriteAllText($bad, $badContent)
    [IO.File]::WriteAllBytes($audio, [byte[]]::new(0))
    $first = $read.Invoke($null, @($good))
    $second = $read.Invoke($null, @($good))
    $projectType.GetProperty('CurrentProjectFolder').SetValue($project, $folder)
    $difficulty.SetValue($project, 2)
    $game.Chart = $first
    $load.Invoke($bridge, @())
    $sync.Invoke($bridge, @())
    $firstId = $identity.GetValue($bridge)

    $notes = [Arcade.Gameplay.Chart.ArcNote[]]@($first.Arcs[0])
    $count = $store.Invoke($null, @($first, $notes))
    Assert-ChartCondition '来源谱面可以反复粘贴' ($count -eq 1 -and $canPaste.Invoke($null, @($first)))
    Assert-ChartCondition '组号相同也不能跨谱粘贴' (!$canPaste.Invoke($null, @($second)))
    $empty = [Arcade.Gameplay.Chart.ArcNote[]]@()
    $mixed = [Arcade.Gameplay.Chart.ArcNote[]]@($first.Arcs[0], $second.Arcs[0])
    Assert-ChartCondition '空选择不能覆盖上一次复制' ($store.Invoke($null, @($first, $empty)) -eq 0 -and $canPaste.Invoke($null, @($first)))
    Assert-ChartCondition '部分物件失效时保留原剪贴板' ($store.Invoke($null, @($second, $mixed)) -eq 0 -and $canPaste.Invoke($null, @($first)))
    $group = $first.TimingGroups[0]
    $first.TimingGroups.Clear()
    Assert-ChartCondition '同谱删除时间组后禁用粘贴' (!$canPaste.Invoke($null, @($first)))
    $first.TimingGroups.Add($group)
    $requireSaved.Invoke($null, @($first, 0, $good))
    $sync.Invoke($bridge, @())
    Assert-ChartCondition '保存检查不重置会话或剪贴板' ($identity.GetValue($bridge) -eq $firstId -and $canPaste.Invoke($null, @($first)))
    Assert-ChartRejected '单独改变音频偏移也会拦截切换' { $requireSaved.Invoke($null, @($first, 25, $good)) } '磁盘内容不同'
    $first.Arcs[0].XStart = 0.5
    $loadTarget = $bridgeType.GetMethod('LoadTarget', $instance)
    Assert-ChartRejected '未保存的 Arc 修改不会被丢弃' { $requireSaved.Invoke($null, @($first, 0, $good)) } '磁盘内容不同'
    $first.Arcs[0].XStart = 0
    Assert-ChartRejected '目标语法错误在清理工程前被拒绝' { $loadTarget.Invoke($bridge, @($project, $folder, 3)) } '谱面解析失败'
    Assert-ChartCondition '失败后原谱面、难度和两个文件保持原样' (
        [object]::ReferenceEquals($game.Chart, $first) -and $difficulty.GetValue($project) -eq 2 -and
        [IO.File]::ReadAllText($good) -ceq $goodContent -and [IO.File]::ReadAllText($bad) -ceq $badContent)

    # 同时刻多个物件的列表顺序影响宿主序列化，撤销和重做必须逐引用还原。
    $map=[Activator]::CreateInstance($plugin.GetType('AFFinOne.AoBridge.ObjectIdentityMap'))
    $planner=$plugin.GetType('AFFinOne.AoBridge.AffTransactionPlanner').GetMethod('Plan')
    $events=@(1..3 | ForEach-Object {
        $camera=[Arcade.Gameplay.Chart.ArcCamera]::new()
        $camera.Timing=100
        $first.Cameras.Add($camera)
        [void]$map.EnsureId($camera)
        $camera
    })
    function New-OfflineCommand([string]$Operations) {
        $ops=[Newtonsoft.Json.Linq.JArray]::Parse($Operations)
        return $planner.Invoke($null,@($first,$map,$ops,$null)).Command
    }
    $cmd=New-OfflineCommand '[{"Op":"delete","Id":1},{"Op":"delete","Id":2}]'
    $cmd.Do()
    Assert-ChartCondition '批量删除同时间相机' ($first.Cameras.Count -eq 1 -and $first.Cameras[0] -eq $events[2])
    $cmd.Undo()
    $cmd.Do()
    $cmd.Undo()
    Assert-ChartCondition '多次撤销重做精确恢复顺序和 ID' (($first.Cameras | ForEach-Object {$map.EnsureId($_)}) -join ',' -eq '1,2,3')
    $cmd=New-OfflineCommand '[{"Op":"update","Id":1,"Changes":{"Timing":200}},{"Op":"delete","Id":2}]'
    $cmd.Do()
    $cmd.Undo()
    Assert-ChartCondition '更新引发排序后撤销仍恢复同时间顺序' (($first.Cameras | ForEach-Object {$map.EnsureId($_)}) -join ',' -eq '1,2,3')
    Assert-ChartRejected '重复删除在更改前失败' { New-OfflineCommand '[{"Op":"delete","Id":1},{"Op":"delete","Id":1}]' } 'deleted'
    Assert-ChartRejected '删除后修改在更改前失败' { New-OfflineCommand '[{"Op":"delete","Id":1},{"Op":"update","Id":1,"Changes":{"Timing":5}}]' } 'deleted'
    Assert-ChartCondition '规划失败不改动宿主' ($first.Cameras.Count -eq 3 -and $first.Cameras[0].Timing -eq 100)
    $first.Cameras.Clear()

    # 模拟先写入字段再抛错和撤销中途抛错。不依赖 Unity 图形环境。
    $probe=@{A=0;B=0;C=0;FailDo=$true;FailUndo=$false}
    $mutation=$plugin.GetType('AFFinOne.AoBridge.Mutation')
    $steps=[Activator]::CreateInstance([Collections.Generic.List[int]].GetGenericTypeDefinition().MakeGenericType($mutation))
    $steps.Add([Activator]::CreateInstance($mutation,@([Action]{$probe.A=1},[Action]{$probe.A=0})))
    $steps.Add([Activator]::CreateInstance($mutation,@(
        [Action]{$probe.B=1; if ($probe.FailDo) {throw 'apply-fault'}},
        [Action]{$probe.B=0; if ($probe.FailUndo) {throw 'undo-fault'}}
    )))
    $steps.Add([Activator]::CreateInstance($mutation,@([Action]{$probe.C=1},[Action]{$probe.C=0})))
    $refresh=[Activator]::CreateInstance($plugin.GetType('AFFinOne.AoBridge.EditRefresh'))
    $cmd=[Activator]::CreateInstance($plugin.GetType('AFFinOne.AoBridge.AffEditCommand'),@($first,$steps,$null,$null,$refresh,'test'))
    Assert-ChartRejected '正向写入一半后抛错' { $cmd.Do() } 'apply-fault'
    Assert-ChartCondition '已开始但未完成的步骤也会回滚' (!$probe.A -and !$probe.B -and !$probe.C)
    $probe.FailDo=$false
    $cmd.Do()
    $probe.FailUndo=$true
    Assert-ChartRejected '逆向写入一半后抛错' { $cmd.Undo() } 'undo-fault'
    Assert-ChartCondition '失败撤销恢复执行后的完整状态' ($probe.A -and $probe.B -and $probe.C)
    $probe.FailUndo=$false
    $cmd.Undo()
    Assert-ChartCondition '补偿后仍能正常撤销' (!$probe.A -and !$probe.B -and !$probe.C)
    $probe.FailDo=$true
    $probe.FailUndo=$true
    Assert-ChartRejected '回滚自身失败有明确错误' { $cmd.Do() } 'rollback_failed'
    Assert-ChartCondition '单个回滚异常不会阻断其他步骤恢复' (!$probe.A -and !$probe.B -and !$probe.C)

    $game.Chart = $second
    $load.Invoke($bridge, @())
    $sync.Invoke($bridge, @())
    Assert-ChartCondition '同路径重载清空剪贴板并更换身份' (
        $identity.GetValue($bridge) -ne $firstId -and $clipboard.GetProperty('IsEmpty').GetValue($null))
    $stale = [Newtonsoft.Json.Linq.JObject]::Parse(('{"ChartId":"' + $firstId + '"}'))
    foreach ($method in @('undo', 'redo', 'selection.set', 'selection.range', 'shortcuts.forward', 'edit.transaction', 'pointer.tool', 'clipboard.paste')) {
        Assert-ChartRejected "插件拒绝旧谱面请求 $method" { $dispatch.Invoke($bridge, @($null, $method, $stale, $false)) } 'chart_changed'
    }
    Assert-ChartRejected '拒绝无身份的写入' {
        $dispatch.Invoke($bridge, @($null, 'undo', [Newtonsoft.Json.Linq.JObject]::new(), $false))
    } 'chart_changed'
}
finally {
    foreach ($path in @($good, $bad, $audio)) {
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    Remove-Item -LiteralPath $folder
}
