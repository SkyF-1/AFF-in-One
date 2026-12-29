# AFF in One 架构与开发约定

## 谱面所有权

Arcade-plus 是谱面、保存目标和撤销历史的唯一持有者。AO 桌面程序只传递文件位置与编辑请求。插件在 A+ 主线程使用宿主解析器和命令系统。早期 v0.3 草案中由 AO 管理 aff 文本的方案已经废弃。

| 模块 | 职责 |
| --- | --- |
| Ao.App | 编辑参数、窗口布局、操作入口、状态展示 |
| Ao.Core | 会话生命周期、受版本约束的编辑计算、统计分析和导览算法 |
| Ao.Bridge | TCP 请求与事件、V6 数据结构 |
| AoBridge.Plugin | 核对宿主谱面、分配物件 ID、验证和执行命令、管理本地剪贴板与鼠标操作 |

## 生命周期

| 生存范围 | 数据 | 失效条件 |
| --- | --- | --- |
| 用户配置 | 工作区、快捷键、首选项、编辑参数 | 用户修改或重置 |
| 连接 | TCP 客户端、轮询、事件处理 | 断线或重新连接 |
| 谱面 | 物件 ID、吸附基准、剪贴板、选择、导览和统计快照 | 工程切换、切换难度、卸载或重新载入 |
| 单次编辑 | 选择、对象数据、来源会话与版本 | 会话结束、版本冲突或用户取消 |

- 每次成功载入都会生成新的 `ChartId`。即使文件夹、难度和物件编号完全相同，也禁止沿用旧谱面的引用。保存及同谱内的撤销和重做保留身份，物件重新使用前要检查仍然存在。
- `ArcadeSession` 管理连接，`ChartSession` 表示一次连接中已确认的谱面。断线立即结束桌面端会话。重连必须重新读取宿主身份和选择。插件剪贴板只在原宿主谱面实例和所有依赖仍有效时可用。
- 预设可以保存参数、规则或独立的值副本。禁止持久化宿主对象引用、物件 ID、待提交事务或撤销命令。普通编辑不支持跨谱复制。

## 打开谱面

桌面端发送带来源身份的 `chart.open`。返回 `Accepted` 表示请求已受理。插件在加载期间拒绝其他写入，隐藏中间状态。AO 发起的打开使用下列顺序。

1. 在旧谱面仍完整时检查目标文件、音频文件和已有工程元信息。比较当前谱面与磁盘版本按同一方式序列化后的内容，单独比较音频偏移。存在差异或校验异常时停止。
2. 清理旧工程，确认旧谱已卸载，再设置新路径并调用 A+ 的工程初始化和指定难度加载步骤。跳过 `LastWorkingDifficulty` 的中间加载。
3. 核对加载事件、新实例、目录和难度。加载中途失败时解除残留内容与目标文件的关联，避免 A+ 退出时误保存。此时可能需要重新打开原工程。
4. A+ 的 `OnChartLoad` 早于难度字段更新。等待加载流程退出后，才发布最终身份和路径。桌面端收到事件后重新查询当前快照，拒绝旧连接和旧窗口任务的迟到结果。

原生 A+ 的打开流程仍由宿主控制。插件监听宿主的加载与卸载，并在观察到同一实例切换难度失败时恢复该实例已知的保存难度。不要依赖 AO 拦截所有宿主原生操作。

## 手序预览

`FingeringService` 读取 A+ 当前的 `navigation.snapshot`，在后台完成[双指分配与单颗换手复核](src/Ao.Core/Analysis/Fingering/README.md)。AO 只传递标记结果。地键、长条和实弧用物件 ID，连弧展开为每个子段，普通天键用父弧 ID 与快照中的原始下标，变宽天键用所属实弧 ID。

补丁通过 `chart.info.FingeringPreview` 声明能力。每个预览只属于发起连接、当前谱面和修改版本。开启时校验成员和编号，再生成当前皮肤的临时贴图与材质。A+ 更新长按高亮后，插件在 `LateUpdate` 同步预览。关闭、编辑、换谱、断线或显示异常时释放临时资源，恢复宿主显示。此流程不调用编辑命令，不改预制件或原始弧色。

## 添加编辑功能

1. 从 `ArcadeSession.CaptureEditAsync` 取得一次 `EditSnapshot`。计算期间保留来源 `ChartSession`、`ChartId` 和 `Revision`。
2. 对象、子物件分页、节拍网格和基准查询必须逐次核对该快照。任何一页过期或缺失都取消编辑。查询结果不能覆盖本次操作的来源版本。
3. 只用该快照计算完整操作列表。交给 `ApplyTransactionAsync` 一次提交，插件在主线程再次检查身份、基础版本和活动操作。一次编辑进入一次 A+ 撤销记录。
4. 界面队列、统计任务和导览回调必须验证所属会话。新增谱面缓存时补齐失效路径。禁止依据文件名或裸物件编号恢复引用。
5. 新的写接口必须要求 `ChartId`。基于旧数据计算的请求还要核对版本。依赖原选择的替换操作同时核对 `ExpectedIds`。握手和能力检查通过后才能进入会话。

## 事务执行与撤销

- `AffTransactionPlanner` 在本次请求内按顺序推演字段、时间组、父弧和成员关系。级联删除只处理仍在该父级中的物件。禁止重复删除和引用已经删除的物件。提交前按最终状态检查 Hold 时长、Arc 起止顺序和 ArcTap 所属范围。零时长 Arc 保留原有语义。
- `AffEditCommand` 将 AO 事务、AO 剪切和粘贴分别作为一条 A+ 命令执行。列表操作在执行时记位置，排序也有逆操作。失败时从已经开始的步骤回退，随后重建受影响的显示与选择。撤销中断时恢复已撤销的部分。补偿失败会报告 `RollbackFailed`，需要在 A+ 核对数据。
- `AoClipboard` 先克隆、校验并归一化所选物件，剪切还需完成删除事务，随后才替换剪贴板。粘贴命令的目标选择仅含本次副本，撤销使用命令记录的原选择。
- `WindowShortcuts` 在导览框选和剪贴板编辑完成后才转发依赖选择的原生按键，保留按下和释放的顺序。播放、试听和已按下键的释放无需等待。A+ 返回前台时，`FocusModifiers` 仅补齐 Unity 漏报的 Windows 修饰键。
- A+ 0.6.11 在回调之后才把新命令压入历史，撤销或重做则先弹出命令。AO 提交时若宿主回调抛错，会撤回已经执行的命令。通过桥接撤销或重做 AO 命令时，异常路径使用宿主的 `undo` 和 `redo` 链表恢复被弹出的记录。升级宿主需复核私有字段和调用顺序。原生命令、鼠标拖动和原生快捷键仍服从宿主的执行机制。
- `ObjectIdentityMap` 使用弱引用。物件在谱面或撤销历史中仍有持有者时保持原 ID。读取 ID 时必须再核对当前谱面成员，不能用对象尚未回收来推断它还在谱面中。

## 业务状态与界面语言

- 会话状态、编辑权限、快捷键冲突和操作路由只依赖枚举、稳定 ID 或业务对象。内置布局使用 `LayoutPreset`，自定义布局按用户保存的名称单独查找。相同的显示名称可以对应不同对象。
- `Ao.Core` 返回带参数的 `EditError`，通过 `SessionNotice` 发布会话通知。`Ao.App` 的 `EditMessages` 和 `BridgeText` 在显示时根据当前语言生成文案。新增错误需覆盖错误源、结构化传递、界面映射和测试。不要解析 `Exception.Message`、按钮文字、占位符或翻译结果。
- 谱面库的展示标题独立于源曲名和 `title_localized`。SLST 表单只编辑 `en` 项，不把其他语言的回退标题写入英文字段。协议、AFF 和 JSON 数值不依赖显示语言。

### 界面语言

- `preferences.json` 的 `appearance.language` 保存 `system`、`zh-Hans` 或 `en`。缺省或无法识别时跟随系统，中文显示语言使用简体中文，其余使用英语。只切换文案资源，保持进程文化、文件路径和格式不变。
- 桌面资源位于 `src/Ao.Core/Localization/Languages/`，插件资源位于 `arcade-plus-patch/src/Languages/`。两者均嵌入程序集。AXAML 通过 `{DynamicResource Text.资源键}` 引用，C# 使用 `Loc.Get` 或 `Loc.Format`。资源键保持稳定，译文可以重新排列编号参数。
- 首选项保存成功后更新动态资源，并通知已打开的窗口刷新显示属性。编辑项和统计节点保存资源键，历史日志保留记录时的语言。曲名显示优先使用对应的 `title_localized` 项，缺失时沿用原有回退规则。
- 新增语言时，在上述两个资源目录放入同名的 BCP 47 语言文件，例如 `ja.json`。桌面资源的 `Language.NativeName` 填语言自称。重新编译后会自动发现语言包，并在首选项中提供该语言。
- 修改文案后运行 `pwsh -File tests/Check-LanguageBoundary.ps1` 检查语言边界、键集合、占位符和资源引用。桌面自检还覆盖语言切换、当前选区、浮窗、设置持久化以及插件配置。

## 桥接协议

桌面端与补丁配套使用 `ao-bridge-6`。每个请求包含顶层 `Version`。桌面端先校验 `ping.Version`，再要求 `chart.info` 声明 `SessionIsolation`、`TransactionReceipts`、`BatchChildren` 和 `FingeringPreview`。版本或能力不符立即断开。补丁在入队前拒绝版本不符的请求。

| 载体 | 机器读取的字段 |
| --- | --- |
| 失败响应、失败事件的 `Data` | `ErrorCode` 传共享枚举名，`ErrorArgs` 传按错误码规定排序的字符串数组。可选 `Diagnostic` 仅供排障 |
| 事务失败响应 | `TransactionState` 为 `rejected` 或 `unknown` |
| `edit.status` 回执 | `State` 为 `committed`、`rejected` 或 `unknown`。已提交时带 `Result`，失败时沿用相同错误码和参数 |
| `shortcuts.configure` | `UiLanguage` 为已解析的显示语言，用于插件提示和命令名。`Bindings` 使用稳定动作 ID。连接、重连及保存设置时同步 |
| `pointer.complete` | `ErrorCode` 决定成败，`DisplayMessage` 只用于 A+ 的提示框 |

`BridgeErrorCode` 和 `TransactionState` 定义在 `src/Ao.Bridge/BridgeErrorCode.cs`，补丁项目链接同一源文件。`RollbackFailed` 与 `HistoryChanged` 均表示结果不确定。状态缺失、与错误码矛盾或回执缺少提交结果时，禁止将写入当成明确拒绝或成功。暂停编辑并核对当前谱面。启动时打开上次谱面只对明确的 `EditorNotReady` 和 `ChartLoading` 重试。已发送但结果不明的打开请求不得重发。

## 请求、回执与恢复

1. 桌面端给请求附加 `DeadlineUtcMs`。插件在主线程开始执行前检查过期时间，已开始的命令执行到完成或回滚。
2. `edit.transaction`、`clipboard.cut`、`clipboard.paste`、`undo` 和 `redo` 使用独立的 `TransactionId`。插件用当前谱面的编号、方法和参数判重。相同请求返回原结果，编号冲突则拒绝。回执只在内存中保留，最多 64 条，大事务按操作与返回物件数提前淘汰旧回执。切换谱面即清空。
3. 桌面端不会自动重发写请求。发送后失去响应时用 `edit.status` 查询 `ChartId` 与 `TransactionId`。结果为 `committed`、`rejected` 或 `unknown`。断线只暂存核对所需的地址与编号，重连到同一宿主和同一谱面实例才继续核对。缺少回执时提示人工核对。已提交后的选择刷新失败只影响同步状态。
4. 选择同步失败时暂停编辑。持续失败会重建连接。意外断线按 0.5、1、2、4 秒间隔尝试重连，手动断开或退出取消自动重连。成功后创建新的桌面端谱面会话，重新推送快捷键和剪贴板偏好。
5. 主线程排队最多 128 个请求，每帧最多启动 8 个请求，累计用时到 4 毫秒后暂停取下一条。单条命令可能超过该预算。每个连接独立发送只读 JSON 快照，积压超过 32 条时关闭该连接。工作线程禁止读取 Unity 对象。

## 大谱面处理

- 批量查询每批最多 1024 条父弧，按 `ParentIds` 分页取回子物件。游标、父弧归属、重复 ID 或版本异常会阻止提交。
- 主线程单次请求中，直接枚举宿主列表时避免再次逐项查找。批量解析外部 ID 时建立临时成员索引。计时点归属按需建立反向索引。不同请求之间不复用这些索引。
- 一般弧修改仅重建受影响的弧。弧连接与判定继续调用 A+ 的原生算法，宿主的弧关系计算仍可能占据较长的单帧时间。计时点与时间组变化保留完整重建。

## 回归验证

在仓库根目录构建并运行独立自检。插件验证需要本机 Arcade-plus 0.6.11 和 BepInEx 5，环境变量 `AO_GAME_DIR` 指向含游戏可执行文件的目录。

```powershell
pwsh -NoProfile -File .\tests\Check-LanguageBoundary.ps1
dotnet build "AFF in One.sln"
dotnet run --project tests/Ao.Core.SelfTest
dotnet run --project tests/Ao.Bridge.SelfTest
dotnet run --project tests/Ao.App.SmokeTest
dotnet run --project tests/Ao.PointerTool.SelfTest
.\arcade-plus-patch\build.ps1 -GameDir $env:AO_GAME_DIR
pwsh -NoProfile -File .\tests\Ao.Plugin.SelfTest\ChartSession.ps1 -GameDir $env:AO_GAME_DIR
pwsh -NoProfile -File .\tests\Ao.Plugin.SelfTest\QueryPerformance.ps1 -GameDir $env:AO_GAME_DIR
pwsh -NoProfile -File .\tests\Ao.Plugin.SelfTest\UnitySession.ps1 -GameDir $env:AO_GAME_DIR
pwsh -NoProfile -File .\tests\Ao.Plugin.SelfTest\UnitySession.ps1 -GameDir $env:AO_GAME_DIR -FingeringPreview
```

`-FingeringPreview` 只运行手序预览测试，需要可用的图形设备。它在临时 A+ 副本中加载合成谱面，核对实际渲染对象、双色贴图、原生高亮、关闭与断线还原。测试驱动 `FingeringFixture` 仅编译到副本中。

三个插件自检都需要 PowerShell 7.3 或以上版本。`QueryPerformance.ps1` 对比两种枚举方式并单独测量首屏查询，统计预热后九次运行的中位数。`ChartSession.ps1` 使用真实托管 DLL 离线检查。`UnitySession.ps1` 创建临时游戏副本和测试工程，使用独立端口无窗口启动 A+，验证打开、编辑、撤销、重做、换谱、回执、原生保存与退出自动保存。测试会在临时副本中注入选择回调和命令入栈回调异常。测试用的 `SaveFixture` 只编译到临时副本，禁止随正式插件发布。

无界面测试会为临时副本补充键盘和鼠标设备，验证原生段落选择、按住播放、试听回退、切换播放和异常失联释放。Mono 在部分非 ASCII 目录下无法初始化播放器动画，遇到这种临时目录时，脚本优先使用仓库内的 `.buildcheck/unity-run`。若日志显示完成自动保存后在 `mono_domain_free` 崩溃，脚本会报告警告并独立核对谱面文件及备份。发布前还需在有界面的测试工程中验证鼠标拖动和切分取消。
