#requires -Version 7.3
# 使用游戏副本、独立端口、合成谱面和四秒静音，不连接已运行的编辑器。
# 加 -FingeringPreview 仅运行需要图形设备的手序预览测试。默认仍运行无图形会话测试。
param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$PluginPath = (Join-Path $PSScriptRoot '..\..\arcade-plus-patch\dist\AFFinOne.Bridge.BepInEx5.dll'),
    [switch]$FingeringPreview
)

$ErrorActionPreference = 'Stop'
$gameDir = (Resolve-Path -LiteralPath $GameDir).Path
$pluginPath = (Resolve-Path -LiteralPath $PluginPath).Path
$parent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
# Mono 的 Assembly.CodeBase 在某些非 ASCII 路径下会导致 DOTween 初始化失败，
# A+ 会一直保持 switchingMode。优先在可用的纯 ASCII 路径测试真实的播放切换。
if ($parent -match '[^\x00-\x7f]' -and $PSScriptRoot -notmatch '[^\x00-\x7f]') {
    $parent = (New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot '..\..\.buildcheck\unity-run')).FullName
}
$name = 'ao-session-test-' + [Guid]::NewGuid().ToString('N')
$work = [IO.Path]::Combine($parent, $name)
$process = $null
$tcp = $null

$script:sequence=0
$script:events = [Collections.Generic.List[object]]::new()
function Invoke-ChartTestRequest([string]$Method,[hashtable]$Parameters=@{},[long]$Deadline=0,[string]$Version='ao-bridge-6') {
    $script:sequence++
    $isWrite = $Method -in 'edit.transaction', 'undo', 'redo', 'clipboard.cut', 'clipboard.paste'
    if ($isWrite -and !$Parameters.ContainsKey('TransactionId')) {
        $Parameters = $Parameters + @{TransactionId=[guid]::NewGuid().ToString('N')}
    }
    $envelope=@{Id=$script:sequence;Method=$Method;Params=$Parameters;Version=$Version}
    if ($Deadline) { $envelope.DeadlineUtcMs = $Deadline }
    $msg=ConvertTo-Json -Compress -Depth 15 -InputObject $envelope
    $send.WriteLine($msg)
    for ($cycle=0; $cycle -lt 80; $cycle++) {
        $line=$recv.ReadLine()
        if(!$line){throw '临时实例中断'}
        $reply=ConvertFrom-Json -InputObject $line -Depth 22
        if($reply.Event){$script:events.Add($reply);continue}
        if($reply.Id -ne $script:sequence){throw '意外响应'}
        if (!$reply.Ok) {
            if (!$reply.ErrorCode -or $reply.ErrorArgs -isnot [array] -or
                ($isWrite -and $reply.TransactionState -cnotin 'rejected','unknown')) {
                throw "错误响应结构不完整 $line"
            }
            $fault = [InvalidOperationException]::new("$Method $($reply.ErrorCode) $($reply.Diagnostic)")
            $fault.Data['Reply'] = $reply
            throw $fault
        }
        return $reply.Result
    }
    throw '等待响应超时'
}
function Invoke-ChartFault([string]$Failure,[string]$Method,[hashtable]$Parameters) {
    $marker = Join-Path $chart 'save-test.request'
    [IO.File]::WriteAllText($marker,$Failure)
    for ($cycle=0;$cycle -lt 40 -and (Test-Path -LiteralPath $marker);$cycle++) { Start-Sleep -Milliseconds 80 }
    if (Test-Path -LiteralPath $marker) { throw '测试驱动未接收故障请求' }
    try { $null=Invoke-ChartTestRequest $Method $Parameters }
    catch {
        $reply = $_.Exception.Data['Reply']
        if ($reply.ErrorCode -cne 'EditFailed' -or $reply.TransactionState -cne 'rejected') { throw }
        return
    }
    throw "未触发预期异常 $Failure"
}
function Open-ChartTestFile([int]$Difficulty,[string]$Id,[double]$Bpm=0,[hashtable]$Extra=@{}) {
    $script:events.Clear()
    $result=Invoke-ChartTestRequest 'chart.open' (@{Folder=$chart;Difficulty=$Difficulty;ChartId=$Id;BaseBpm=$Bpm} + $Extra)
    if(!$result.Accepted){throw '未接受打开请求'}
    for ($cycle=0;$cycle -lt 65;$cycle++) {
        Start-Sleep -Milliseconds 125
        $current=Invoke-ChartTestRequest 'chart.info'
        if(!$current.Loading){return $current}
    }
    throw '加载超时'
}
function Assert-LiveCheck([string]$Name,[bool]$Ok) {
    if(!$Ok){ throw "FAIL $Name" }
    Write-Host "PASS  $Name"
}
# 辅助插件仅放在临时目录内，防止打包进正式发行版。
function Build-SaveFixture {
    $target = Join-Path $work 'save-test'
    [void](New-Item -ItemType Directory -Path $target)
    $fixture = if ($FingeringPreview) { 'FingeringFixture.cs' } else { 'SaveFixture.cs' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $fixture) -Destination $target
    $proj=@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net472</TargetFramework>
    <LangVersion>9.0</LangVersion>
    <Managed>..\Arcade-plus_Data\Managed</Managed>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="BepInEx" HintPath="..\BepInEx\core\BepInEx.dll" Private="false" />
    <Reference Include="Arcade" HintPath="$(Managed)\Arcade.dll" Private="false" />
    <Reference Include="UnityEngine" HintPath="$(Managed)\UnityEngine.dll" Private="false" />
    <Reference Include="UnityEngine.CoreModule" HintPath="$(Managed)\UnityEngine.CoreModule.dll" Private="false" />
    <Reference Include="Unity.InputSystem" HintPath="$(Managed)\Unity.InputSystem.dll" Private="false" />
  </ItemGroup>
</Project>
'@
    [IO.File]::WriteAllText((Join-Path $target 'SaveFixture.csproj'),$proj)
    dotnet build (Join-Path $target 'SaveFixture.csproj') -p:UseSharedCompilation=false -p:NuGetAudit=false --nologo -v q
    if($LASTEXITCODE -ne 0) {throw "自检插件构建失败"}
    Copy-Item -LiteralPath (Join-Path $target 'bin\Debug\net472\SaveFixture.dll') -Destination (Join-Path $work 'BepInEx\plugins') -Force
}

[void](New-Item -ItemType Directory -Path $work)
try {
    foreach ($dir in @('BepInEx','BepInEx\plugins','BepInEx\patchers','Background','Skin','chart')) { [void](New-Item -ItemType Directory -Path (Join-Path $work $dir)) }
    foreach ($item in @('Arcade-plus.exe','UnityPlayer.dll','winhttp.dll','doorstop_config.ini','MonoBleedingEdge','Arcade-plus_Data','D3D12','BepInEx\core')) {
        Copy-Item -LiteralPath (Join-Path $gameDir $item) -Destination (Join-Path $work $item) -Recurse
    }
    Copy-Item -LiteralPath $pluginPath -Destination (Join-Path $work 'BepInEx\plugins')
    $chart = Join-Path $work 'chart'
    $affA="AudioOffset:0`n-`ntiming(0,120.00,4.00);`n(125,1);`ntiminggroup(noinput){timing(0,120.00,4.00);arc(250,1250,0.00,1.00,s,0.00,1.00,0,none,false);};`n"
    if ($FingeringPreview) {
        # 旧版 A+ 配置在启动时会被迁移并删除。避免本次副本触发用户旧配置迁移。
        $legacyDir = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Arcade'
        foreach ($legacyName in @('Preferences.json','Grid.json','Skin.json','Sound.json','OBS.json')) {
            if (Test-Path -LiteralPath (Join-Path $legacyDir $legacyName)) {
                throw "检测到 A+ 旧配置 $legacyName，为避免原生迁移而停止启动测试副本。"
            }
        }
        $affA = @'
AudioOffset:0
-
timing(0,120.00,4.00);
(125,1);
hold(400,900,4);
arc(250,1350,0.25,0.75,s,0.60,0.60,0,none,true)[arctap(800),arctap(1100)];
arc(1000,1450,0.25,0.75,s,0.20,0.80,0,none,false);
arc(1650,1650,0.20,0.80,s,0.60,0.60,3,none,false);
arc(1750,2150,0.50,0.50,s,0.50,0.50,0,base_wav,true)[arctap(1950)];
'@
    }
    $affB="AudioOffset:0`n-`ntiming(0,150.00,4.00);`n(155,2);`ntiminggroup(noinput){timing(0,150.00,4.00);arc(400,1000,1.00,0.00,s,1.00,0.00,1,none,false);};`n"
    [IO.File]::WriteAllText((Join-Path $chart '2.aff'),$affA)
    [IO.File]::WriteAllText((Join-Path $chart '3.aff'),$affB)
    [IO.File]::WriteAllText((Join-Path $chart '4.aff'),"AudioOffset:0`n-`narc(")
    $writer = [IO.BinaryWriter]::new([IO.File]::Open((Join-Path $chart 'base.wav'),[IO.FileMode]::CreateNew))
    try {
        $n = 44100*4*4
        $writer.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
        $writer.Write([int]($n+36))
        $writer.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
        $writer.Write([int]16)
        $writer.Write([short]1)
        $writer.Write([short]2)
        $writer.Write([int]44100)
        $writer.Write([int]176400)
        $writer.Write([short]4)
        $writer.Write([short]16)
        $writer.Write([Text.Encoding]::ASCII.GetBytes('data'))
        $writer.Write([int]$n)
        $writer.Write([byte[]]::new($n))
    } finally { $writer.Dispose() }

    Build-SaveFixture
    $exe = Join-Path $work 'Arcade-plus.exe'
    $reserve = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $reserve.Start()
    $port = $reserve.LocalEndpoint.Port
    $reserve.Stop()
    $unityArgs = @('-batchmode','-silent-crashes','-logFile','unity-test.log',"--ao-bridge=$port")
    if ($FingeringPreview) { $unityArgs += @('-screen-fullscreen','0','-screen-width','800','-screen-height','450') }
    else { $unityArgs += '-nographics' }
    $process=Start-Process -FilePath $exe -ArgumentList $unityArgs -WorkingDirectory $work -WindowStyle Hidden -PassThru

    if ($FingeringPreview) {
        # 端口预留与 Unity 启动之间存在空隙。只在副本自己的日志确认监听成功后才建立连接。
        $bridgeLog = Join-Path $work 'BepInEx\LogOutput.log'
        $listening = $false
        for ($attempt=0; $attempt -lt 200 -and !$process.HasExited; $attempt++) {
            if ((Test-Path -LiteralPath $bridgeLog) -and
                (Select-String -LiteralPath $bridgeLog -Pattern "bridge listening on 127\.0\.0\.1:$port\s*$" -Quiet)) {
                $listening = $true
                break
            }
            Start-Sleep -Milliseconds 150
        }
        Assert-LiveCheck '本次图形测试副本已取得专用桥接端口' $listening
    }

    for ($attempt=0;$attempt -lt 65;$attempt++) {
        if($process.HasExited){throw "测试实例已退出 $($process.ExitCode)"}
        $tcp=[Net.Sockets.TcpClient]::new()
        try { $task = $tcp.ConnectAsync([Net.IPAddress]::Loopback,$port); if($task.Wait(350) -and $tcp.Connected){break} } catch [AggregateException] {}
        Start-Sleep -Milliseconds 280
        if ($tcp.Connected) {break}
        $tcp.Dispose()
    }
    if(!$tcp.Connected){ throw '无法连接隔离实例' }
    $tcp.ReceiveTimeout=12000
    $recv=[IO.StreamReader]::new($tcp.GetStream(),[Text.Encoding]::UTF8)
    $send=[IO.StreamWriter]::new($tcp.GetStream(),[Text.UTF8Encoding]::new($false))
    $send.AutoFlush=$true
    $rejected = $false
    try { $null = Invoke-ChartTestRequest 'undo' -Version 'unrecognized' }
    catch {
        $reply = $_.Exception.Data['Reply']
        $rejected = $reply.ErrorCode -ceq 'ProtocolMismatch' -and $reply.ErrorArgs[0] -ceq 'ao-bridge-6' -and
            $reply.TransactionState -ceq 'rejected'
    }
    Assert-LiveCheck '协议版本不匹配的写入在分派前被拒绝' $rejected
    for ($attempt=0;$attempt -lt 50;$attempt++) {
        $ping=Invoke-ChartTestRequest 'ping'
        if($ping.Ready){break}
        Start-Sleep -Milliseconds 200
    }
    if (!$ping.Ready){throw 'Unity 尚未就绪'}
    Assert-LiveCheck '握手版本与当前协议一致' ($ping.Version -ceq 'ao-bridge-6')
    $info=Invoke-ChartTestRequest 'chart.info'
    Assert-LiveCheck '隔离实例空载并声明会话保护' ($info.SessionIsolation -and !$info.ChartLoaded)
    if ($FingeringPreview) {
        . (Join-Path $PSScriptRoot 'FingeringPreview.ps1')
        Invoke-FingeringPreviewChecks
        # 交由 finally 结束本次副本，避免触发 A+ 原生退出时回写用户 PlayerPrefs。
        return
    }

    $hash = (Get-FileHash -LiteralPath (Join-Path $chart '4.aff')).Hash
    $first = Open-ChartTestFile 2 $info.ChartId 100
    $projectFile = Join-Path $chart 'Arcade\Project.arcade'
    Assert-LiveCheck '新工程保存显式 100 BPM' ((Get-Content -LiteralPath $projectFile -Raw | ConvertFrom-Json).BaseBpm -eq 100)
    Assert-LiveCheck '载入 2.aff 和 4 秒音频' ($first.ChartLoaded -and $first.Difficulty -eq 2 -and $first.ChartLength -eq 4000)
    $range = @{ChartId=$first.ChartId;BaseRevision=$first.Revision;From=125;To=500;Append=$false}
    $notes = Invoke-ChartTestRequest 'selection.range' $range
    Assert-LiveCheck '段落包含边界 Tap，排除跨界 Arc' ($notes.Objects.Count -eq 1 -and $notes.Objects[0].Timing -eq 125)
    $range.Append=$true; $range.From=250; $range.To=1250
    $notes = Invoke-ChartTestRequest 'selection.range' $range
    Assert-LiveCheck '追加完整 Arc 不变更谱面版本' ($notes.Objects.Count -eq 2 -and $notes.Revision -eq $first.Revision)
    $null = Invoke-ChartTestRequest 'shortcuts.configure' @{ UiLanguage='en'; Bindings=@() }
    $afterLanguage = Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck '同步英文界面保留谱面、选区和版本' ($afterLanguage.ChartId -eq $first.ChartId -and
        $afterLanguage.Revision -eq $notes.Revision -and
        ($afterLanguage.Objects.Id -join ',') -eq ($notes.Objects.Id -join ','))
    $range.BaseRevision--
    $rejected=$false
    try { $null=Invoke-ChartTestRequest 'selection.range' $range } catch { $rejected=$_.Exception.Data['Reply'].ErrorCode -ceq 'StaleRevision' }
    Assert-LiveCheck '过期的框选不清除选择' ($rejected -and (Invoke-ChartTestRequest 'selection.get').Objects.Count -eq 2)
    $modifiers=Join-Path $chart 'modifiers.done'
    [IO.File]::WriteAllText((Join-Path $chart 'save-test.request'),'focus-modifiers')
    for ($cycle=0;$cycle -lt 40 -and !(Test-Path -LiteralPath $modifiers);$cycle++) { Start-Sleep -Milliseconds 80 }
    Assert-LiveCheck '返回前台时 A+ 的追加选择和段落选择即时识别修饰键，逐个松开后没有残留' ([IO.File]::ReadAllText($modifiers) -eq 'ok')
    $hotkeys=(Invoke-ChartTestRequest 'shortcuts.native').NativeShortcuts
    function Invoke-NativeKey([string]$Action, [string]$Kind) {
        $binding=$hotkeys | Where-Object Action -eq $Action | Select-Object -First 1
        if (!$binding) {throw "找不到 $Action ，当前绑定数 $($hotkeys.Count)"}
        $null=Invoke-ChartTestRequest 'shortcuts.forward' @{ChartId=$first.ChartId;Kind=$Kind;Action=$binding.Action;Key=$binding.Key;Shift=$binding.Shift;Ctrl=$binding.Ctrl;Alt=$binding.Alt}
        Start-Sleep -Milliseconds 100
        Invoke-ChartTestRequest 'navigation.state'
    }
    $null = Invoke-ChartTestRequest 'navigation.seek' @{ChartId=$first.ChartId;Timing=500}
    $playing=Invoke-NativeKey 'Play When Holding' 'down'
    $paused=Invoke-NativeKey 'Play When Holding' 'up'
    Assert-LiveCheck '按住播放，释放停在当前位置' ($playing.Playing -and !$paused.Playing -and $paused.Timing -ge $playing.Timing)
    $preview=Invoke-NativeKey 'Preview When Holding' 'down'
    $backTo=Invoke-NativeKey 'Preview When Holding' 'up'
    Assert-LiveCheck '按住试听，松开回到原位' ($preview.Playing -and !$backTo.Playing -and [Math]::Abs($backTo.Timing-$paused.Timing) -lt 20)
    $heldKey=Invoke-NativeKey 'Play When Holding' 'down'
    $released=Invoke-NativeKey 'Play When Holding' 'reset'
    Assert-LiveCheck '失焦清空后停止按住播放' ($heldKey.Playing -and !$released.Playing)
    $null=Invoke-NativeKey 'Play Or Pause' 'down'
    $started=Invoke-NativeKey 'Play Or Pause' 'up'
    # A+ 在进入播放器的过渡动画结束前忽略第二次切换。
    Start-Sleep -Milliseconds 850
    $null=Invoke-NativeKey 'Play Or Pause' 'down'
    $stopped=Invoke-NativeKey 'Play Or Pause' 'up'
    Assert-LiveCheck '两次 Enter 原生动作各触发一次，松键不重复触发' ([IO.File]::ReadAllText((Join-Path $chart 'toggle-playback.txt')) -eq '11')
    Assert-LiveCheck 'Enter 松开保持播放，再次按下停止' ($started.Playing -and !$stopped.Playing)
    $rejected=$false
    try {
        $null=Invoke-ChartTestRequest 'shortcuts.forward' @{ChartId=$first.ChartId;Kind='down';Action='Play When Holding';Key='Unbound';Ctrl=$false;Shift=$false;Alt=$false}
    } catch { $rejected=$_.Exception.Data['Reply'].ErrorCode -ceq 'ShortcutChanged' }
    Assert-LiveCheck '拒绝与当前生效快捷键不一致的请求' $rejected
    $null=Invoke-ChartTestRequest 'navigation.seek' @{ChartId=$first.ChartId;Timing=100}
    $null=Invoke-NativeKey 'Play When Holding' 'down'
    Start-Sleep -Milliseconds 850
    $null=Invoke-NativeKey 'Play When Holding' 'keep'
    Start-Sleep -Milliseconds 750
    $stillHeld=Invoke-ChartTestRequest 'navigation.state'
    Start-Sleep -Milliseconds 900
    $expired=Invoke-ChartTestRequest 'navigation.state'
    Assert-LiveCheck '按住期间续期，客户端失去响应后自动停播' ($stillHeld.Playing -and !$expired.Playing -and $expired.Timing -lt 3900)
    $scope=@{ChartId=$first.ChartId}
    $null=Invoke-ChartTestRequest 'clipboard.configure' @{Mode='clipboard'}
    $source=Invoke-ChartTestRequest 'selection.range' @{ChartId=$first.ChartId;BaseRevision=$first.Revision;From=0;To=200;Append=$false}
    $original=$source.Ids[0]
    $copy=Invoke-ChartTestRequest 'clipboard.copy' $scope
    $selected=Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck '复制保留原选择' ($copy.Count -eq 1 -and $selected.Ids.Count -eq 1 -and $selected.Ids[0] -eq $original)
    $null=Invoke-ChartTestRequest 'navigation.seek' @{ChartId=$first.ChartId;Timing=500}
    $null=Invoke-ChartTestRequest 'clipboard.paste' $scope
    $selected=Invoke-ChartTestRequest 'selection.get'
    $duplicate=$selected.Ids[0]
    Assert-LiveCheck '粘贴只选中本次副本' ($selected.Ids.Count -eq 1 -and $duplicate -ne $original -and $selected.Objects[0].Timing -eq 500)
    $null=Invoke-NativeKey 'Mirror' 'down'
    $null=Invoke-NativeKey 'Mirror' 'up'
    $mirrored=Invoke-ChartTestRequest 'objects.get' @{ChartId=$first.ChartId;Ids=@($original,$duplicate)}
    Assert-LiveCheck '原生镜像只移动副本，原物件仍在一轨' ($mirrored.Objects[0].Data.Track -eq 1 -and $mirrored.Objects[1].Data.Track -eq 4)
    $null=Invoke-ChartTestRequest 'undo' $scope
    $null=Invoke-ChartTestRequest 'undo' $scope
    $selected=Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck '撤销粘贴恢复粘贴前的选择' ($selected.Ids.Count -eq 1 -and $selected.Ids[0] -eq $original)
    $null=Invoke-ChartTestRequest 'redo' $scope
    $selected=Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck '重做粘贴只重选副本' ($selected.Ids.Count -eq 1 -and $selected.Ids[0] -eq $duplicate)
    $null=Invoke-ChartTestRequest 'navigation.seek' @{ChartId=$first.ChartId;Timing=800}
    $null=Invoke-ChartTestRequest 'clipboard.paste' $scope
    $selected=Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck '连续粘贴后仅最新一批被选中' ($selected.Ids.Count -eq 1 -and $selected.Objects[0].Timing -eq 800)
    $null=Invoke-ChartTestRequest 'undo' $scope
    $null=Invoke-ChartTestRequest 'undo' $scope

    $other=Invoke-ChartTestRequest 'objects.query' @{ChartId=$first.ChartId;Kinds=@('arc')}
    $otherId=$other.Objects[0].Id
    $null=Invoke-ChartTestRequest 'selection.set' @{ChartId=$first.ChartId;BaseRevision=$other.Revision;Ids=@($otherId)}
    Invoke-ChartFault 'registration-fault' 'clipboard.cut' @{ChartId=$first.ChartId;TransactionId='cut-fault'}
    Invoke-ChartFault 'selection-fault' 'clipboard.paste' @{ChartId=$first.ChartId;TransactionId='paste-fault'}
    $selected=Invoke-ChartTestRequest 'selection.get'
    $taps=Invoke-ChartTestRequest 'objects.query' @{ChartId=$first.ChartId;Kinds=@('tap')}
    Assert-LiveCheck '剪切或粘贴异常不改变谱面与选择' ($taps.Objects.Count -eq 1 -and $selected.Ids.Count -eq 1 -and $selected.Ids[0] -eq $otherId)
    $null=Invoke-ChartTestRequest 'clipboard.paste' $scope
    $selected=Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck '剪切失败仍能粘贴此前的 Tap，粘贴不追加无关选择' ($selected.Ids.Count -eq 1 -and $selected.Objects[0].Kind -eq 'tap')
    $null=Invoke-ChartTestRequest 'undo' $scope
    $cut=Invoke-ChartTestRequest 'clipboard.cut' $scope
    $emptyCopy=Invoke-ChartTestRequest 'clipboard.copy' $scope
    $emptyCut=Invoke-ChartTestRequest 'clipboard.cut' $scope
    $remaining=Invoke-ChartTestRequest 'objects.query' @{ChartId=$first.ChartId;Kinds=@('arc')}
    Assert-LiveCheck '空复制和空剪切都不隐式撤销剪切' ($cut.Count -eq 1 -and $emptyCopy.Count -eq 0 -and $emptyCut.Count -eq 0 -and $remaining.Objects.Count -eq 0)
    $null=Invoke-ChartTestRequest 'clipboard.paste' $scope
    $selected=Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck '误按复制和剪切后仍能粘贴刚剪下的 Arc' ($selected.Ids.Count -eq 1 -and $selected.Objects[0].Kind -eq 'arc' -and $selected.Objects[0].Timing -eq 800)
    $null=Invoke-ChartTestRequest 'undo' $scope
    $null=Invoke-ChartTestRequest 'undo' $scope
    $selected=Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck '无效复制和剪切不占用撤销栈' ($selected.Ids.Count -eq 1 -and $selected.Ids[0] -eq $otherId)
    $null=Invoke-ChartTestRequest 'clipboard.configure' @{Mode='native'}
    $arcs = Invoke-ChartTestRequest 'objects.query' @{ChartId=$first.ChartId;Kinds=@('arc')}
    $arc = $arcs.Objects[0]
    Assert-LiveCheck '读取带组 Arc' ($arc.Timing -eq 250 -and $null -ne $arc.TimingGroupId)
    Assert-LiveCheck '插件支持批量子物件与事务回执' ($first.TransactionReceipts -and $first.BatchChildren)
    $testId=$first.ChartId
    $payload=@{ChartId=$testId;TransactionId='expired';BaseRevision=$arcs.Revision;Operations=@(@{Op='delete';Id=$arc.Id})}
    $blocked=$false
    try { $null=Invoke-ChartTestRequest 'edit.transaction' $payload 1 } catch { if($_.Exception.Data['Reply'].ErrorCode -ceq 'RequestExpired'){$blocked=$true}else{throw} }
    $status=Invoke-ChartTestRequest 'edit.status' @{ChartId=$testId;TransactionId='expired'}
    Assert-LiveCheck '过期排队命令不执行并可查拒绝回执' ($blocked -and $status.State -ceq 'rejected' -and $status.ErrorCode -ceq 'RequestExpired')
    $invalid = @{ChartId=$testId;TransactionId='missing-object';BaseRevision=$arcs.Revision;Operations=@(@{Op='delete';Id=-1})}
    foreach ($attempt in 1..2) {
        $blocked = $false
        try { $null = Invoke-ChartTestRequest 'edit.transaction' $invalid }
        catch {
            $reply = $_.Exception.Data['Reply']
            $blocked = $reply.ErrorCode -ceq 'ObjectNotFound' -and $reply.ErrorArgs[0] -ceq '-1' -and
                $reply.TransactionState -ceq 'rejected'
        }
        Assert-LiveCheck "失败响应保留错误码、参数及拒绝状态，第 $attempt 次" $blocked
    }
    $status = Invoke-ChartTestRequest 'edit.status' @{ChartId=$testId;TransactionId='missing-object'}
    Assert-LiveCheck '回执与直接失败响应一致' ($status.State -ceq 'rejected' -and
        $status.ErrorCode -ceq 'ObjectNotFound' -and $status.ErrorArgs[0] -ceq '-1')

    $payload.TransactionId='create'
    $payload.Operations=@(
        @{Op='create';Kind='arc';ClientRef='b';Timing=100;EndTiming=800;Data=@{XStart=0;XEnd=1;YStart=0;YEnd=1;LineType='true'}},
        @{Op='create';Kind='arctap';ClientRef='n';ParentRef='b';Timing=500;Data=@{}},
        @{Op='create';Kind='arctap';ClientRef='m';ParentId=$arc.Id;Timing=700;Data=@{}}
    )
    $created=Invoke-ChartTestRequest 'edit.transaction' $payload
    $parentArcId=($created.Created | Where-Object ClientRef -eq 'b').Id
    $query=@{ChartId=$testId;ParentIds=@($arc.Id,$parentArcId);Kinds=@('arctap');Limit=1}
    $page=Invoke-ChartTestRequest 'objects.query' $query
    $query.After=$page.Next
    $last=Invoke-ChartTestRequest 'objects.query' $query
    $child=$page.Objects[0].Id
    Assert-LiveCheck '多父弧查询按游标完整返回两页' ($page.Objects[0].ParentId -eq $parentArcId -and $last.Objects[0].ParentId -eq $arc.Id -and !$last.Next)
    $multi=@{ChartId=$testId;TransactionId='bad-range';BaseRevision=$created.Revision;Operations=@(@{Op='update';Id=$parentArcId;Changes=@{EndTiming=400}})}
    $blocked=$false
    try { $null=Invoke-ChartTestRequest 'edit.transaction' $multi } catch { if($_.Exception.Data['Reply'].ErrorCode -ceq 'ArcTapOutOfRange'){$blocked=$true}else{throw} }
    Assert-LiveCheck '拒绝遗留越界子物件的父弧修改' $blocked
    $multi.TransactionId='move'
    $multi.Operations+=@(
        @{Op='move';Id=$child;ParentId=$arc.Id},
        @{Op='update';Id=$arc.Id;Changes=@{Data=@{XStart=0.6}}},
        @{Op='update';Id=$arc.Id;Changes=@{Data=@{YEnd=0.4}}},
        @{Op='delete';Id=$parentArcId}
    )
    $moved=Invoke-ChartTestRequest 'edit.transaction' $multi
    $arcResult=($moved.Upserted | Where-Object Id -eq $arc.Id).Data
    Assert-LiveCheck '连续更新保留两项改动，换父后可删除原父弧' ($arcResult.XStart -eq 0.6 -and $arcResult.YEnd -eq 0.4 -and $moved.DeletedIds.Count -eq 1)
    $again=Invoke-ChartTestRequest 'edit.transaction' $payload
    $current=Invoke-ChartTestRequest 'chart.info'
    Assert-LiveCheck '隔一笔重送相同事务不再入栈' ($again.Revision -eq $created.Revision -and $current.Revision -eq $moved.Revision)
    $blocked=$false
    try { $null=Invoke-ChartTestRequest 'undo' @{ChartId=$testId;TransactionId='move'} } catch { if($_.Exception.Data['Reply'].ErrorCode -ceq 'TransactionConflict'){$blocked=$true}else{throw} }
    Assert-LiveCheck '同一编号不能挪作另一种操作' $blocked
    $undoArgs=@{ChartId=$testId;TransactionId='undo-move'}
    $null=Invoke-ChartTestRequest 'undo' $undoArgs
    $null=Invoke-ChartTestRequest 'undo' $undoArgs
    $restored=Invoke-ChartTestRequest 'objects.get' @{ChartId=$testId;Ids=@($parentArcId,$child,$arc.Id)}
    Assert-LiveCheck '撤销只生效一次，原 ID、父弧和字段恢复' ($restored.Objects.Count -eq 3 -and $restored.Objects[1].ParentId -eq $parentArcId -and $restored.Objects[2].Data.XStart -eq 0)
    $null=Invoke-ChartTestRequest 'redo' @{ChartId=$testId}
    $redone=Invoke-ChartTestRequest 'objects.get' @{ChartId=$testId;Ids=@($parentArcId,$child)}
    Assert-LiveCheck '重做再次移动子物件且原父弧已删除' ($redone.MissingIds[0] -eq $parentArcId -and $redone.Objects[0].ParentId -eq $arc.Id)
    $null=Invoke-ChartTestRequest 'undo' @{ChartId=$testId}
    $restored=Invoke-ChartTestRequest 'selection.get'
    $null=Invoke-ChartTestRequest 'selection.set' @{ChartId=$testId;BaseRevision=$restored.Revision;Ids=@($parentArcId,$child)}
    $copied=Invoke-ChartTestRequest 'clipboard.copy' $scope
    $pasted=Invoke-ChartTestRequest 'clipboard.paste' $scope
    $selected=Invoke-ChartTestRequest 'selection.get'
    $newArc=$selected.Objects | Where-Object Kind -eq 'arc'
    $newChild=$selected.Objects | Where-Object Kind -eq 'arctap'
    Assert-LiveCheck '父弧和子物件只粘贴一次，选中的 ArcTap 属于新 Arc' ($copied.Count -eq 2 -and $pasted.Count -eq 2 -and $selected.Ids.Count -eq 2 -and $newArc.Id -ne $parentArcId -and $newChild.Id -ne $child -and $newChild.ParentId -eq $newArc.Id)
    $null=Invoke-ChartTestRequest 'undo' $scope
    $null=Invoke-ChartTestRequest 'undo' @{ChartId=$testId}
    $arcs=Invoke-ChartTestRequest 'objects.query' @{ChartId=$testId;Kinds=@('arc')}
    $selection = Invoke-ChartTestRequest 'selection.set' @{ChartId=$first.ChartId;BaseRevision=$arcs.Revision;Ids=@($arc.Id)}
    $copy = Invoke-ChartTestRequest 'clipboard.copy' @{ChartId=$first.ChartId}
    Assert-LiveCheck '可复制当前谱面的时间组物件' ($copy.Count -eq 1)
    $edit = @{ChartId=$first.ChartId;BaseRevision=$arcs.Revision;TransactionId=[guid]::NewGuid().ToString('N');Operations=@(@{Op='update';Id=$arc.Id;ExpectedKind='arc';Changes=@{Data=@{XStart=0.35}}});Selection=@{Mode='preserve'}}
    foreach ($failureKind in @('selection-fault','registration-fault')) {
        Invoke-ChartFault $failureKind 'edit.transaction' $edit
        $afterFault=Invoke-ChartTestRequest 'selection.get'
        Assert-LiveCheck "宿主回调失败后恢复字段和原选择 $failureKind" ($afterFault.Objects.Count -eq 1 -and $afterFault.Objects[0].Id -eq $arc.Id -and $afterFault.Objects[0].Data.XStart -eq 0)
        $edit.TransactionId=[guid]::NewGuid().ToString('N')
        $edit.BaseRevision=$afterFault.Revision
    }
    $applied=Invoke-ChartTestRequest 'edit.transaction' $edit
    Assert-LiveCheck 'A+ 已修改谱面' ($applied.Revision -gt $first.Revision)
    $edit.TransactionId=[guid]::NewGuid().ToString('N')
    $oldRejected=$false
    try { $null=Invoke-ChartTestRequest 'edit.transaction' $edit }catch{if($_.Exception.Data['Reply'].ErrorCode -ceq 'StaleRevision'){$oldRejected=$true}else{throw}}
    Assert-LiveCheck '版本过期的写入在插件端被拒绝' $oldRejected
    $held=Open-ChartTestFile 3 $first.ChartId
    Assert-LiveCheck '当前谱面有未保存修改时保留原谱和难度' ($held.ChartId -eq $first.ChartId -and $held.Difficulty -eq 2 -and ($events.Data.ErrorCode -ccontains 'UnsavedChanges'))
    Invoke-ChartFault 'selection-fault' 'undo' @{ChartId=$held.ChartId;TransactionId='undo-fault'}
    $afterFault=Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck '撤销刷新失败时恢复编辑结果和原选择' ($afterFault.Objects[0].Data.XStart -eq 0.35)
    $null=Invoke-ChartTestRequest 'undo' @{ChartId=$held.ChartId}
    $undone=Invoke-ChartTestRequest 'objects.get' @{ChartId=$first.ChartId;Ids=@($arc.Id)}
    Assert-LiveCheck '打开失败后仍能撤销原修改' ($undone.Objects[0].Data.XStart -eq 0)
    Invoke-ChartFault 'selection-fault' 'redo' @{ChartId=$held.ChartId;TransactionId='redo-fault'}
    $null=Invoke-ChartTestRequest 'redo' @{ChartId=$held.ChartId}
    $afterRedo=Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck '重做失败后原历史记录仍可重做' ($afterRedo.Objects[0].Data.XStart -eq 0.35)
    $null=Invoke-ChartTestRequest 'undo' @{ChartId=$held.ChartId}
    $cut=Invoke-ChartTestRequest 'clipboard.cut' @{ChartId=$held.ChartId;TransactionId='cut'}
    $afterCut=Invoke-ChartTestRequest 'objects.get' @{ChartId=$held.ChartId;Ids=@($arc.Id)}
    $null=Invoke-ChartTestRequest 'undo' @{ChartId=$held.ChartId}
    $afterUndo=Invoke-ChartTestRequest 'selection.get'
    Assert-LiveCheck 'AO 剪切可一次撤销并恢复同一物件及选择' ($cut.Count -eq 1 -and $afterCut.MissingIds[0] -eq $arc.Id -and $afterUndo.Ids[0] -eq $arc.Id)
    $pasted=Invoke-ChartTestRequest 'clipboard.paste' @{ChartId=$held.ChartId}
    Assert-LiveCheck '撤销后保留当前剪贴板' ($pasted.Count -eq 1)
    $null=Invoke-ChartTestRequest 'undo' @{ChartId=$held.ChartId}
    $second = Open-ChartTestFile 3 $first.ChartId 164
    Assert-LiveCheck '不覆盖用户明确设置的 100 BPM' ((Get-Content -LiteralPath $projectFile -Raw | ConvertFrom-Json).BaseBpm -eq 100)
    Assert-LiveCheck '切换到 3.aff 且只发布一次正确难度' ($second.Difficulty -eq 3 -and $second.ChartId -ne $first.ChartId -and @($events | Where-Object { $_.Event -eq 'chart.reloaded' -and $_.Data.Difficulty -eq 3 }).Count -eq 1 -and @($events | Where-Object { $_.Event -eq 'chart.reloaded' }).Count -eq 1)
    $status=Invoke-ChartTestRequest 'edit.status' @{ChartId=$second.ChartId;TransactionId='create'}
    Assert-LiveCheck '切换难度后旧回执失效' ($status.State -eq 'unknown')
    $pasted=Invoke-ChartTestRequest 'clipboard.paste' @{ChartId=$second.ChartId}
    Assert-LiveCheck '跨难度清空 AO 剪贴板' ($pasted.Count -eq 0)
    $oldRejected=$false
    try { $null=Invoke-ChartTestRequest 'undo' @{ChartId=$first.ChartId} }catch{if($_.Exception.Data['Reply'].ErrorCode -ceq 'ChartChanged'){$oldRejected=$true}else{throw}}
    Assert-LiveCheck '旧谱面的撤销请求被拒绝' $oldRejected
    $failure=Open-ChartTestFile 4 $second.ChartId
    $verify=Invoke-ChartTestRequest 'objects.query' @{ChartId=$second.ChartId;Kinds=@('arc')}
    Assert-LiveCheck '4.aff 损坏时旧谱与保存难度均保持 3' ($failure.ChartId -eq $second.ChartId -and $failure.Difficulty -eq 3 -and $verify.Objects[0].Timing -eq 400 -and ($events.Data.ErrorCode -ccontains 'ChartParseFailed'))
    Assert-LiveCheck '损坏目标文件未被写入' ((Get-FileHash -LiteralPath (Join-Path $chart '4.aff')).Hash -eq $hash)
    $reload = Open-ChartTestFile 3 $second.ChartId
    Assert-LiveCheck '同一文件重载分配新身份' ($reload.ChartId -ne $second.ChartId -and $reload.Difficulty -eq 3)
    $back = Open-ChartTestFile 2 $reload.ChartId
    Assert-LiveCheck '返回 2.aff 仍是独立会话' ($back.ChartId -ne $first.ChartId -and $back.Difficulty -eq 2)
    $arcs = Invoke-ChartTestRequest 'objects.query' @{ChartId=$back.ChartId;Kinds=@('arc')}
    $selection=Invoke-ChartTestRequest 'selection.set' @{ChartId=$back.ChartId;BaseRevision=$arcs.Revision;Ids=@($arcs.Objects[0].Id)}
    $copy = Invoke-ChartTestRequest 'clipboard.copy' @{ChartId=$back.ChartId}
    $edit = @{ChartId=$back.ChartId;BaseRevision=$arcs.Revision;TransactionId=[guid]::NewGuid().ToString('N');Operations=@(@{Op='update';Id=$arcs.Objects[0].Id;ExpectedKind='arc';Changes=@{Data=@{XStart=0.35}}});Selection=@{Mode='preserve'}}
    $null=Invoke-ChartTestRequest 'edit.transaction' $edit
    $signal = Join-Path $chart 'save-test.request'
    $done = Join-Path $chart 'save-test.done'
    [IO.File]::WriteAllText($signal, 'save')
    for ($cycle=0;$cycle -lt 40 -and !(Test-Path -LiteralPath $done);$cycle++){Start-Sleep -Milliseconds 110}
    $saved=Invoke-ChartTestRequest 'chart.info'
    Assert-LiveCheck '原生保存修改后保留 ChartId' ($saved.ChartId -eq $back.ChartId -and (Test-Path -LiteralPath $done) -and [IO.File]::ReadAllText((Join-Path $chart '2.aff')).Contains('0.35'))
    $pasted=Invoke-ChartTestRequest 'clipboard.paste' @{ChartId=$saved.ChartId}
    Assert-LiveCheck '原生保存保留剪贴板' ($pasted.Count -eq 1)
    $null=Invoke-ChartTestRequest 'undo' @{ChartId=$saved.ChartId}
    $last = Open-ChartTestFile 3 $saved.ChartId
    Assert-LiveCheck '保存过的谱面仍可正常切换' ($last.Difficulty -eq 3)
    $failure=Open-ChartTestFile 4 $last.ChartId
    Assert-LiveCheck '损坏目标依然被拦截' ($failure.ChartId -eq $last.ChartId -and $failure.Difficulty -eq 3)
    $changed = Open-ChartTestFile 3 $last.ChartId 163.5 @{ReplaceBpm=100;SeparateAudio=$false}
    Assert-LiveCheck '确认后同步小数 BPM' ((Get-Content -LiteralPath $projectFile -Raw | ConvertFrom-Json).BaseBpm -eq 163.5)
    Copy-Item -LiteralPath (Join-Path $chart 'base.wav') -Destination (Join-Path $chart '3.wav')
    $independent = Open-ChartTestFile 3 $changed.ChartId 195
    $meta = Get-Content -LiteralPath $projectFile -Raw | ConvertFrom-Json
    Assert-LiveCheck '独立音频只补当前难度的 BPM' ($meta.Difficulties[3].BaseBpm -eq 195 -and $meta.BaseBpm -eq 163.5 -and $independent.SeparateAudio)
    $changedAgain = Open-ChartTestFile 3 $independent.ChartId 120 @{ReplaceBpm=163.5;SeparateAudio=$false}
    $meta = Get-Content -LiteralPath $projectFile -Raw | ConvertFrom-Json
    Assert-LiveCheck '音频来源已切换时跳过过期的覆盖请求' ($meta.Difficulties[3].BaseBpm -eq 195 -and $meta.BaseBpm -eq 163.5)
    [IO.File]::WriteAllText($signal, 'quit')
    $ended=$process.WaitForExit(15000)
    Assert-LiveCheck '原生退出自动保存的是 3.aff' ($ended -and @(Get-ChildItem -LiteralPath (Join-Path $chart 'Arcade\Backup') -File -Filter '3_*.aff').Count -gt 0 -and [IO.File]::ReadAllText((Join-Path $chart '3.aff')).Contains('400,1000'))
    Assert-LiveCheck '退出后 4.aff 内容仍未改动' ($hash -eq (Get-FileHash -LiteralPath (Join-Path $chart '4.aff')).Hash)

    $unityLog = Join-Path $work 'unity-test.log'
    $errors = Select-String -LiteralPath $unityLog -Pattern '^\w+Exception:' -Context 0,4
    foreach ($err in $errors) {
        if ($err.Context.PostContext -match 'AFFinOne\.AoBridge') { throw "AO 运行时异常 $err" }
    }
    if ($process.ExitCode -ne 0) {
        $log = [IO.File]::ReadAllText((Join-Path $work 'unity-test.log'))
        if ($log -match 'saved project when exit' -and $log -match 'mono_domain_free' -and $log -match 'mono_jit_cleanup') {
            Write-Warning '谱面和备份已验证。Unity 保存后在 Mono 清理阶段异常退出。'
        } else { throw "Unity 退出码 $($process.ExitCode)" }
    }
}
catch {
    foreach ($file in @('unity-test.log', 'BepInEx\LogOutput.log')) {
        $path = Join-Path $work $file
        if (Test-Path -LiteralPath $path) { Get-Content -LiteralPath $path -Tail 12 }
    }
    throw
}
finally {
    if ($tcp) { $tcp.Dispose() }
    if ($process) {
        if (!$process.HasExited) {
            Stop-Process -InputObject $process -Force
            [void]$process.WaitForExit(5000)
        }
        $process.Dispose()
    }
    # 只清理本次测试创建的临时副本，拒绝意外路径和重解析点。
    $created = Get-Item -LiteralPath $work
    if ($created.Parent.FullName -ne $parent -or $created.Name -ne $name -or
        ($created.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "临时目录验证失败，已跳过清理。$work"
    }
    Remove-Item -LiteralPath $created.FullName -Recurse -Force
}
