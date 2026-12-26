#requires -Version 7.3
# 在独立进程中测量插件的查询本身，排除 Unity 渲染、网络和谱面文件读写。
param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$PluginPath = (Join-Path $PSScriptRoot '..\..\arcade-plus-patch\dist\AFFinOne.Bridge.BepInEx5.dll')
)

$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDir 'Arcade-plus_Data\Managed'
foreach ($assembly in @('UnityEngine.CoreModule','UnityEngine.UIModule','UnityEngine.UI','Unity.InputSystem','Arcade','Newtonsoft.Json')) {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $managed "$assembly.dll"))
}
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $PluginPath).Path)
$chart = [Arcade.Gameplay.Chart.ArcChart]::new([Arcade.Aff.RawAffChart]::new())
$bridge = [AFFinOne.AoBridge.BridgeCore]::new($null, 0)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$id = $bridge.GetType().GetField('chartId', $flags).GetValue($bridge)
$query = $bridge.GetType().GetMethod('BuildQueryPage', $flags)
$codec = $bridge.GetType().Assembly.GetType('AFFinOne.AoBridge.AffObjectCodec')
$all = $codec.GetMethod('AllObjects').CreateDelegate([Func[Arcade.Gameplay.Chart.ArcChart,Collections.Generic.IEnumerable[object]]])
$alive = $codec.GetMethod('IsAlive').CreateDelegate([Func[object,Arcade.Gameplay.Chart.ArcChart,bool]])
# 两条路径共用同一套枚举和成员检查，仅对比旧路径多出的逐项线性查找。
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
public static class QueryScan {
    public static int Count<T>(T chart, Func<T,IEnumerable<object>> all, Func<object,T,bool> alive, bool recheck) {
        int count = 0;
        foreach (object item in all(chart)) if (!recheck || alive(item, chart)) count++;
        return count;
    }
}
'@
$argsJson = [Newtonsoft.Json.Linq.JObject]::Parse(('{"ChartId":"' + $id + '","Kinds":["arc"],"Limit":100}'))

foreach ($size in @(2000,8000)) {
    $chart.Arcs.Clear()
    while ($chart.Arcs.Count -lt $size) {
        $arc = [Arcade.Gameplay.Chart.ArcArc]::new()
        $arc.Timing = $size - $chart.Arcs.Count
        $arc.EndTiming = $arc.Timing + 1
        $chart.Arcs.Add($arc)
    }
    $before, $after = foreach ($recheck in @($true,$false)) {
        $samples = foreach ($round in 0..10) {
            $watch = [Diagnostics.Stopwatch]::StartNew()
            $count = [QueryScan]::Count($chart, $all, $alive, $recheck)
            $watch.Stop()
            if ($count -ne $size) { throw '枚举结果数量有误' }
            if ($round -ge 2) { $watch.Elapsed.TotalMilliseconds }
        }
        ($samples | Sort-Object)[4]
    }
    Write-Output ('INFO  {0} 条 Arc 仅枚举，逐项复查 {1:N3} ms，单次扫描 {2:N3} ms' -f $size, $before, $after)
    $elapsed = foreach ($round in 0..10) {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $page = $query.Invoke($bridge, @($chart,$argsJson))
        $watch.Stop()
        if ($page['Objects'].Count -ne 100 -or !$page['Next'] -or
            [int]$page['Objects'][0]['Timing'] -ne 1) { throw '查询页内容错误' }
        if ($round -ge 2) { $watch.Elapsed.TotalMilliseconds }
    }
    $median = ($elapsed | Sort-Object)[4]
    Write-Output ('PASS  {0} 条 Arc 查询首 100 条，9 轮中位数 {1:N2} ms' -f $size, $median)
}
