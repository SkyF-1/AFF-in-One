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

function Assert-ChartRejected([string]$Name, [scriptblock]$Action, [string]$Code, [string]$State='Rejected') {
    try { $null = & $Action }
    catch {
        $fault = $_.Exception
        while ($fault -and $fault.GetType().FullName -ne 'AFFinOne.AoBridge.BridgeFault') { $fault = $fault.InnerException }
        if (!$fault -or $fault.Failure.Code.ToString() -cne $Code -or $fault.Failure.State.ToString() -cne $State) { throw }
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
    $getText = $plugin.GetType('AFFinOne.AoBridge.PluginText').GetMethod('Get', $static)
    foreach ($lang in @('en', 'zh-Hans')) {
        $config = [Newtonsoft.Json.Linq.JObject]::Parse(('{"UiLanguage":"' + $lang + '","Bindings":[]}'))
        $null = $dispatch.Invoke($bridge, @($null, 'shortcuts.configure', $config, $false))
        $expected = if ($lang -ceq 'en') { 'Split failed' } else { '切分失败' }
        Assert-ChartCondition "插件从桥接设置切换到 $lang" ($getText.Invoke($null, @('SplitFailed')) -ceq $expected)
    }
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
    Assert-ChartRejected '单独改变音频偏移也会拦截切换' { $requireSaved.Invoke($null, @($first, 25, $good)) } 'UnsavedChanges'
    $first.Arcs[0].XStart = 0.5
    $loadTarget = $bridgeType.GetMethod('LoadTarget', $instance)
    Assert-ChartRejected '未保存的 Arc 修改不会被丢弃' { $requireSaved.Invoke($null, @($first, 0, $good)) } 'UnsavedChanges'
    $first.Arcs[0].XStart = 0
    Assert-ChartRejected '目标语法错误在清理工程前被拒绝' { $loadTarget.Invoke($bridge, @($project, $folder, 3)) } 'ChartParseFailed'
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
    Assert-ChartRejected '重复删除在更改前失败' { New-OfflineCommand '[{"Op":"delete","Id":1},{"Op":"delete","Id":1}]' } 'ObjectNotFound'
    Assert-ChartRejected '删除后修改在更改前失败' { New-OfflineCommand '[{"Op":"delete","Id":1},{"Op":"update","Id":1,"Changes":{"Timing":5}}]' } 'ObjectNotFound'
    Assert-ChartCondition '规划失败不改动宿主' ($first.Cameras.Count -eq 3 -and $first.Cameras[0].Timing -eq 100)
    $first.Cameras.Clear()

    # 模拟先写入字段再抛错和撤销中途抛错。不依赖 Unity 图形环境。
    $probe=@{A=0;B=0;C=0;FailDo=$true;FailUndo=$false}
    $mutation=$plugin.GetType('AFFinOne.AoBridge.Mutation')
    $steps=[Activator]::CreateInstance([Collections.Generic.List[int]].GetGenericTypeDefinition().MakeGenericType($mutation))
    $steps.Add([Activator]::CreateInstance($mutation,@([Action]{$probe.A=1},[Action]{$probe.A=0})))
    $steps.Add([Activator]::CreateInstance($mutation,@(
        [Action]{$probe.B=1; if ($probe.FailDo) {throw 'rollback_failed: misleading diagnostic'}},
        [Action]{$probe.B=0; if ($probe.FailUndo) {throw 'undo-fault'}}
    )))
    $steps.Add([Activator]::CreateInstance($mutation,@([Action]{$probe.C=1},[Action]{$probe.C=0})))
    $refresh=[Activator]::CreateInstance($plugin.GetType('AFFinOne.AoBridge.EditRefresh'))
    $cmd=[Activator]::CreateInstance($plugin.GetType('AFFinOne.AoBridge.AffEditCommand'),@($first,$steps,$null,$null,$refresh,'test'))
    Assert-ChartRejected '回滚成功，诊断文本中的旧前缀不会改变拒绝状态' { $cmd.Do() } 'EditFailed'
    Assert-ChartCondition '已开始但未完成的步骤也会回滚' (!$probe.A -and !$probe.B -and !$probe.C)
    $probe.FailDo=$false
    $cmd.Do()
    $probe.FailUndo=$true
    Assert-ChartRejected '逆向写入一半后抛错' { $cmd.Undo() } 'EditFailed'
    Assert-ChartCondition '失败撤销恢复执行后的完整状态' ($probe.A -and $probe.B -and $probe.C)
    $probe.FailUndo=$false
    $cmd.Undo()
    Assert-ChartCondition '补偿后仍能正常撤销' (!$probe.A -and !$probe.B -and !$probe.C)
    $probe.FailDo=$true
    $probe.FailUndo=$true
    Assert-ChartRejected '回滚自身失败有明确错误' { $cmd.Do() } 'RollbackFailed' 'Unknown'
    Assert-ChartCondition '单个回滚异常不会阻断其他步骤恢复' (!$probe.A -and !$probe.B -and !$probe.C)

    $receipts = [Activator]::CreateInstance($plugin.GetType('AFFinOne.AoBridge.TransactionReceipts'))
    $request = [Newtonsoft.Json.Linq.JObject]::Parse('{"TransactionId":"rollback"}')
    $probe.Runs = 0
    $run = [Func[Newtonsoft.Json.Linq.JObject]]{ $probe.Runs++; $cmd.Do(); return [Newtonsoft.Json.Linq.JObject]::new() }
    Assert-ChartRejected '回滚失败透传错误码与未知结果' { $receipts.Execute('edit.transaction', $request, $run) } 'RollbackFailed' 'Unknown'
    $probe.FailDo = $false
    Assert-ChartRejected '同一事务重送仍然报告未知结果' { $receipts.Execute('edit.transaction', $request, $run) } 'RollbackFailed' 'Unknown'
    $receipt = $receipts.Status($firstId, 'rollback')
    Assert-ChartCondition '重送没有执行第二次，回执含错误码和参数' (
        $probe.Runs -eq 1 -and [string]$receipt['State'] -ceq 'unknown' -and
        [string]$receipt['ErrorCode'] -ceq 'RollbackFailed' -and $receipt['ErrorArgs'] -is [Newtonsoft.Json.Linq.JArray] -and $receipt['ErrorArgs'].Count -eq 0)

    # 宿主异常包装、任意诊断语言和未分类异常都不能掩盖不确定的写入。
    $historyRequest = [Newtonsoft.Json.Linq.JObject]::Parse('{"TransactionId":"history"}')
    $historyError = $plugin.GetType('AFFinOne.AoBridge.BridgeFault').GetMethod('Unconfirmed').Invoke(
        $null, @([Ao.Bridge.BridgeErrorCode]::HistoryChanged, [InvalidOperationException]::new('履歴を確認してください')))
    $changed = [Func[Newtonsoft.Json.Linq.JObject]]{ throw [InvalidOperationException]::new('wrapper', $historyError) }
    Assert-ChartRejected '宿主包装异常不丢失历史变更状态' { $receipts.Execute('undo', $historyRequest, $changed) } 'HistoryChanged' 'Unknown'
    $historyReceipt = $receipts.Status($firstId, 'history')
    Assert-ChartCondition '原样保留诊断消息但不以它判断历史状态' (
        [string]$historyReceipt['Diagnostic'] -ceq '履歴を確認してください' -and
        [string]$historyReceipt['ErrorCode'] -ceq 'HistoryChanged' -and [string]$historyReceipt['State'] -ceq 'unknown')
    $uncertainRequest = [Newtonsoft.Json.Linq.JObject]::Parse('{"TransactionId":"unknown"}')
    $uncertain = [Func[Newtonsoft.Json.Linq.JObject]]{ throw [InvalidOperationException]::new('unexpected') }
    Assert-ChartRejected '无法确认执行阶段的宿主异常保留未知结果' {
        $receipts.Execute('redo', $uncertainRequest, $uncertain)
    } 'ResultUnconfirmed' 'Unknown'
    $missing = [Newtonsoft.Json.Linq.JObject]::new()
    Assert-ChartRejected '缺少事务编号时不能执行写入' { $receipts.Execute('undo', $missing, $run) } 'InvalidRequest'
    Assert-ChartCondition '无事务编号的写入没有执行' ($probe.Runs -eq 1)

    $game.Chart = $second
    $load.Invoke($bridge, @())
    $sync.Invoke($bridge, @())
    Assert-ChartCondition '同路径重载清空剪贴板并更换身份' (
        $identity.GetValue($bridge) -ne $firstId -and $clipboard.GetProperty('IsEmpty').GetValue($null))
    $stale = [Newtonsoft.Json.Linq.JObject]::Parse(('{"ChartId":"' + $firstId + '"}'))
    foreach ($method in @('undo', 'redo', 'selection.set', 'selection.range', 'shortcuts.forward', 'edit.transaction', 'pointer.tool', 'clipboard.paste')) {
        Assert-ChartRejected "插件拒绝旧谱面请求 $method" { $dispatch.Invoke($bridge, @($null, $method, $stale, $false)) } 'ChartChanged'
    }
    Assert-ChartRejected '拒绝无身份的写入' {
        $dispatch.Invoke($bridge, @($null, 'undo', [Newtonsoft.Json.Linq.JObject]::new(), $false))
    } 'ChartChanged'
}
finally {
    foreach ($path in @($good, $bad, $audio)) {
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    Remove-Item -LiteralPath $folder
}
