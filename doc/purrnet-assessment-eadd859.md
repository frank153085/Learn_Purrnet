# PurrNet 1.27.0 代码质量评审

2026-12-28 · Codex · [评价标准](code-quality-standard.md) · [本地源码](../Assets/3rd/PurrNet/)

## 结论

**结论为需修复。** 优先处理生成回调里退场后复用失效，以及两种同步操作次序颠倒。它们都会让合法调用得到错误结果。建议保留现有模块边界，先固定回归用例，再修正各自的状态更新顺序。

| 评价单元 | 评分 | W / U / S | 证据覆盖率 | P1 / P2 / P3 | 结论 |
| --- | ---: | ---: | ---: | ---: | --- |
| L 服务端生成、退场和池化复用 | 53.0～58.0 | 100 / 5 / 53 | 95.0% | 1 / 1 / 0 | 需修复 |
| S 同步容器、变量和模块转发 | 51.0～56.0 | 100 / 5 / 51 | 95.0% | 2 / 3 / 1 | 需修复 |
| R 可等待 RPC 的失败与会话结束 | 66.0～76.0 | 100 / 10 / 66 | 90.0% | 0 / 2 / 0 | 待验证，需跨进程复验 |
| T 位姿接收、暂存和确认 | 77.0～87.0 | 100 / 10 / 77 | 90.0% | 0 / 1 / 0 | 待验证，需核对最终显示 |
| **四条流程合并评审** | **45.0～55.0** | **100 / 10 / 45** | **90.0%** | **3 / 7 / 1** | **需修复** |

P0、P4 均为 0。合并栏把四条流程视为一个评价对象，按各维度证据最严重的独立后果各评一次。不同流程的短板分布在不同维度，合并下限会低于单项下限。性能及跨流程健壮性证据不足，保留待定。**该区间只适用于样本，不能作为整个包的分数或发布判定。**

### 两组运行证据

- **原套件**　隔离工程先运行仓库原有的 `PurrNet.PlayModeTests`，507 项通过，0 失败，0 跳过。Unity Code Coverage 报告 Runtime 行覆盖率 **42.9%**（22,952 / 53,418，沿用工具显示精度）。工具没有给出有效分支分母，分支覆盖率未测。
- **专项复验**　另加 29 项测试，在两个独立 Unity 进程中各执行一次。两轮逐例结果相同，均为 **14 通过、15 失败**。其中包含正常对照与一条现有 API 行为记录。15 条失败按根因归并为 10 个问题，另有 1 个由通过的行为记录支持的维护问题。专项测试未计入原套件覆盖率。
- **为什么原套件没发现**　原套件覆盖了 `SpawnCompletionQueue.cs` 的 193 / 193 行，却没有断言回调退场后同一实例的第二次生命周期。六个同步泛型类型在报告中合计 0 / 1,935 行，实例 RPC 校验文件为 0 / 127 行。前者需要跨组件的结果断言，后两处需要补入口用例。

## 问题与复验

以下位置相对 [Runtime](../Assets/3rd/PurrNet/Runtime/)，另标 `Tests` 或 `Codegen` 的位置相对包根目录。所有问题在对照版本中已存在。每条触发路径的专项结果均重复两次，实际项目中的触发频率未采集。负责人为建议的模块维护角色。

### P1　三个关键结果错误

**L1　生成回调立即退场会污染下一次复用。** [SpawnLifecycle.cs 第 108～136 行](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.SpawnLifecycle.cs#L108) · [HierarchyV2.cs 第 2289～2298 行](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L2289) · [ResetIdentity 第 817～859 行](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L817)

- 在 LocalTransport 服务端，池化对象第一次进入共享 `OnSpawned()` 时调用自身 `Despawn()`。退场已重置并回池，旧的生成调用继续递增计数，随后发出添加事件。实测事件为 `spawn → removed → reset → added`，池内同时出现 `isSpawned=false`、`isFullySpawned=true`。
- 从实际池中取回同一实例再生成、退场，只收到 `added → removed → reset`。正常对照两轮都收到 `spawn → added → despawn → removed → reset`。依赖共享回调的初始化和清理都会漏掉，继续复用有风险。
- **层级与对象池维护者**应让本次生成完成前的退场请求延后执行，或在用户回调返回时核对生成代次并中止过期工作。保留[回调内尚未完全生成的约定](../Assets/3rd/PurrNet/Tests/NetworkIdentitySpawnLifecycleTests.cs#L113)。验收要求池内两个生成标志为假，移除后无迟到添加，同实例复用时共享回调各一次。专项用例 `DespawnInsideSpawnThenReuse`。

**S1　数组先清空再赋值，观察者按相反顺序处理。** [SyncArray.cs 第 152～185 行](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncArray.cs#L152) · [Clear 第 360～369 行](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncArray.cs#L360) · [刷新及接收第 510～616 行](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncArray.cs#L510)

- 初始 `[9]`，同一次发送间隔内执行 `Clear()`、`array[0] = 7`、`OnTick()`。清空进入待发队列，索引赋值立即发送。主机记录的调用顺序为 `SendSetToAll → SendClearToAll`，发送端为 **7**，独立接收处理器重放后为 **0**。在赋值前先刷新，双方均为 7。可靠有序通道会保留错误的发送顺序。
- **同步模块维护者**应统一写操作的先后关系。短期可在立即发送前处理更早的待发变更，明确是否允许提前刷新。验收覆盖零和非零发送间隔、连续清空、改长度及再次赋值，最终值相同且符合约定的发送间隔。专项用例 `ClearThenSetMustDispatchClearFirst`。

**S2　入队事件内立即出队，两端队列长度不同。** [SyncQueue.cs 第 103～143 行](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncQueue.cs#L103) · [接收第 287～326 行](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncQueue.cs#L287)

- 空队列 `Enqueue(42)`，入队通知中调用 `Dequeue()`。外层入队尚未登记发送，内层出队先发。实测 `SendDequeueToAll → SendEnqueueToAll`。接收处理器先对空队列忽略出队，再保留 42。发送端长度 **0**，重放后长度 **1**。普通顺序入队、出队的对照结果均为 0。
- **同步模块维护者**应先确定变更顺序，再允许回调嵌套写入。保持本地可见值和通知次数，验证出队、清空、二次入队后内容与顺序完全一致。专项用例 `ReentrantDequeueMustDispatchAfterEnqueue`。

S1、S2 使用真实主机、一个本地观察者和 `Statistics.sentRpcs` 记录分派顺序，用本例已知参数在独立模块上调用 IL 生成后保留的原接收方法。已验证分派顺序与接收逻辑的组合结果。独立客户端、套接字传输以及后续快照能否自动纠正仍需实测。

### P2　七个可恢复或影响受限的问题

| 编号与定位 | 触发条件、实测与影响 | 处置、建议负责人和验收 |
| --- | --- | --- |
| L2 [完成队列 108～125](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/SpawnCompletionQueue.cs#L108)、[排队回调 108～112](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.SpawnLifecycle.cs#L108) | 首个 `QueueOnSpawned` 回调抛异常。队列事先移除了当前对象，只重排未处理项。再执行两次 `PostNetworkMessages`，对象仍已注册、已生成、未完全生成，第二个回调和添加事件均未发生。原[单测](../Assets/3rd/PurrNet/Tests/NetworkIdentitySpawnLifecycleTests.cs#L98)手动触发第二次生成，生产路径缺少这一步。 | 层级维护者明确异常策略，继续完成剩余动作或撤销注册。下次刷新后无半完成对象，已执行的角色回调和订阅不重复。现状需要显式清理。 |
| S3 [队列 28](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncQueue.cs#L28)、[集合 297](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncHashset.cs#L297)、[数组 501](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncArray.cs#L501) | 在已注册的模块上写入 42 后调用 `ResetIdentity()`。队列和集合计数仍为 1，数组第 0 项仍为 42。列表、字典和变量恢复初值。三个重置函数没有恢复数据，下一次初始化可能沿用旧值。测到重置入口，未测远端收到旧值。 | 同步模块维护者按[回池用途](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/NetworkModule.cs#L394)明确初始快照。空初值和预制体非空初值各复用两次，内容、长度、待发队列与新实例一致。 |
| S4 [SyncVar 457～471](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncVar.cs#L457) | 从 0 改为 1，在 `onChanged(1)` 内改为 2。第二类事件在外层返回后重读当前值，得到 `1→2` 和 `0→2`，遗漏 `0→1`。最终数值正确，依赖变化量的监听器会多算。 | 同步模块维护者在调用外部代码前捕获本次新旧值。验证两个真实变化各一次，允许嵌套通知先返回。 |
| S5 [NetworkModule 113～114](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/NetworkModule.cs#L113)、[NetworkIdentity 343](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L343) | 同名重载转发时将两个布尔参数对调。在已绑定、未生成的模块上，`(false,true)` 父对象返回真而模块返回假，`(true,false)` 相反。同值组合通过。未找到 Runtime 内的直接业务调用，不推断线上权限后果。 | 模块 API 维护者用具名实参按原序转发。四种组合都应与父对象一致，并补主机、拥有者和非拥有者对照。 |
| R1 [实例校验 215～221](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.RpcValidation.cs#L215)、[应答匹配 254～267](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs#L254)、[拒绝 331～385](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs#L331) | 请求目标为玩家，服务端判定目标没有观察对象。普通和即时通道都收到了恰好一次 `NotObserver`，请求却在 1 秒后报超时。直接拒绝不带目标玩家的 sender，客户端按服务器身份匹配不到请求。以服务器为目标的对照能立即返回拒绝。 | RPC 维护者区分服务端直接拒绝和目标转发拒绝，保持成功回包的来源匹配。两通道各得到一次正确的 `RpcRejectedException`，无回复的对照仍超时。 |
| R2 [生成代码 2705、2865](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs#L2705)、[发送校验 154、215～222](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.Broadcasting.cs#L154)、[超时 516～545](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs#L516) | 用客户端角色替身调用真实生成的、要求所有权的异步 ServerRpc。非拥有者在本地已记录拒绝，批次为空，返回的 Task 仍等满 1 秒才报超时。原因是先登记请求，再调用无返回值的发送入口。调用方难区分本地失败与网络丢失。 | Codegen 与 RPC 维护者协调预校验或失败注销。验收要求本地失败及时结束、未发送、无遗留请求，正常请求及断线取消保持原语义。 |
| T1 [接收窗口 18～66](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NTReceiveAcks.cs#L18)、[暂存 395～439](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.Receiver.cs#L395)、[重放 539](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.Receiver.cs#L539) | 对象尚未生成，先到 tick 11 再到 10。两个序号均被接收窗口记录，但暂存只剩 10。回绕时先到 0 再到 65535，只剩 65535。绝对样本到达即清空列表，后置排序无法恢复被删的新样本。只证实暂存丢失，未量到显示偏差。 | Transform 维护者复用考虑回绕的 tick 和同 tick 顺序比较，仅淘汰被覆盖的样本。正序、逆序、回绕、同 tick 和后续增量都应能从最新有效基线重放。 |

### P3　一个接口维护问题

**S6**　[SyncList.cs 第 91～92 行](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncList.cs#L91)的 `list` 和 `ToList()` 暴露内部列表。实测 `ToList().Add(7)` 后原列表计数变成 1，通知为 0，绕过正常写入和排队。[ToDictionary](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncDictionary.cs#L359) 则返回副本。现有 [StateMachine](../Assets/3rd/PurrNet/Runtime/Components/NetworkStateMachine/StateMachine.cs#L321) 保存返回的引用，直接改成复制可能破坏调用方行为。建议同步 API 维护者明确区分只读实时视图和独立快照，先迁移内部调用。验收时快照写入不影响源列表，状态机仍能观察后续更新。此项记录接口取舍，没有假定旧 API 承诺复制。

### 关键状态由谁维护

| 状态组 | 写入口和失效点 | 需要一起维护的约束 | 对照证据 |
| --- | --- | --- | --- |
| L 角色标志、共享计数、完成队列 | `IdentityRoleState.Bind` 设角色，`NotifySpawn/NotifyDespawn` 调计数，`FlushLocal` 移除队列项，`ResetIdentity` 清理 | 回池即结束这一轮，旧回调不能再提交计数或发添加事件 | L1、L2，正常对照 `NormalDespawnThenReuse` |
| S 数据、待发变更、事件参数 | 容器写方法、`QueueChange`、`OnTick` 和 `OnPoolReset` | 每次本地变更必须有确定的发送次序和本次事件参数。刷新清待发项，回池恢复初值 | S1～S4，顺序出入队、强制先刷新和列表复位对照 |
| R 请求与回复会话 | `NewRequest` 登记，`TryTakeRequest`、超时和断线摘除，`InvalidateReplies` 终止旧会话 | 每个请求有且只有一个终态。迟到回复不能完成新会话的任务 | R1、R2，[断线与迁服回归](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.RpcSessions.cs#L34) |
| T 每玩家的接收窗口、暂存体 | `MarkReceived` 标记，`RememberUnknown` 暂存，重放、过期或退役时归还 | 允许接受窗口内乱序，但已接收的新样本不能被旧样本覆盖。借用缓冲只能归还一次 | T1，[离场与迁服回归](../Assets/3rd/PurrNet/Tests/NetworkTransformReceiveStreamTests.cs#L196) |

## 评分依据

按标准默认权重，表中每格为等级和贡献分。A、B、C、D、E 对应 1、0.8、0.6、0.4、0，问号表示缺少决定性证据。无排除维度。W 为适用权重，U 为问号的权重之和，S 为已得分。这里 W 均为 100，区间为 S 到 S+U，证据覆盖率为 (100−U)%。P 级和指标超限次数均不另行扣分。

| 维度 | 权重 | L | S | R | T | 合并 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 功能正确性与可靠性 | 20 | E 0 | E 0 | C 12 | B 16 | E 0 |
| 架构设计与模块化 | 15 | C 9 | B 12 | C 9 | A 15 | C 9 |
| 职责划分与内聚性 | 15 | B 12 | C 9 | A 15 | B 12 | C 9 |
| 状态管理与生命周期 | 10 | C 6 | C 6 | B 8 | A 10 | C 6 |
| 耦合度与依赖管理 | 10 | B 8 | C 6 | C 6 | B 8 | C 6 |
| 可读性与复杂度 | 10 | B 8 | B 8 | B 8 | B 8 | B 8 |
| 可维护性与扩展性 | 5 | C 3 | C 3 | C 3 | C 3 | C 3 |
| 可测试性 | 5 | B 4 | B 4 | A 5 | A 5 | B 4 |
| 性能与资源管理 | 5 | ? | ? | ? | ? | ? |
| 安全性与健壮性 | 5 | C 3 | C 3 | ? | ? | ? |

### 为什么这样评

| 维度 | 能决定等级的证据及具体影响 |
| --- | --- |
| 正确性 | L1 使同实例下一轮基本回调失效，S1 在无丢包条件下仍得到错误终值。R1、R2 的失败语义需要发送、校验和请求完成逻辑共同修改。T1 可在暂存策略局部修正。 |
| 架构 | L 的完成队列、身份回调、层级通知分别决定何时完成，L2 需协调重试边界。S 已有统一注册与 RPC 分派，数组内部存在即时与延迟两条策略，改变发送间隔需要检查两者。R 的登记与失败责任横跨生成代码和 Runtime。T 的窗口、读取器、接收器职责可分别测试，替换暂存策略不需要修改发送端。 |
| 职责 | L 的 `Despawn` 同时决定广播、注销和回池，调整退场时机需读完整分支。S 各容器各自维护数据、通知、排期与初始状态，S3 表明同一重置规则已有分歧。R 的请求端与迟到回复隔离，见 [Replies 20～59](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.Replies.cs#L20)。T 的 `Receiver` 同时管理反馈、缓存和表现采样，局部阅读需区分三种时钟。 |
| 状态 | L1 还造成回池后计数与角色标志矛盾。S3 留下旧数据。R2 使本可立即回收的请求保留到超时，但 [EndSession 和 OnPlayerLeft](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs#L183) 在执行续体前先移除旧请求。T 按玩家退役流，退出刷新后释放借用缓冲，离场和迁服用例均通过。 |
| 耦合 | L 的角色布尔值必须沿层级正确传递，现有[订阅源记录](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/IdentitySubscriptions.cs#L113)避免迁服时向新来源退订。S6 使改变集合返回语义要协调状态机。R2 的 IL 生成逻辑依赖 `void SendRPC` 的隐式成功约定。T 的接收器通过外层模块读取场景和查找器，单测要建立层级查找环境。 |
| 可读性 | L 的角色生成与共享生成有独立调用时序，队列注释和身份注释要对读。S5 的相邻同型布尔参数已实际传反。R 的 `TryTakeRequest` 组合目标可空、发送者可空和服务器特例，R1 的失败来源难以追踪。T1 的“更早”没有在清空点区分到达次序和采样次序。 |
| 维护性 | L 的新失败出口需核对队列移除、角色订阅和层级事件。S 的 Tick 订阅、清理和初值恢复分布在多种容器。R 的成功与拒绝转发分别位于请求模块第 279～298、331～351 行，调整来源语义需核对两条通道。T 的实时解码与延迟重放共享读姿态函数，但保留、排序及写历史仍有多个规则点。 |
| 可测试性 | L 的现有单测能测队列和角色，组合验证需要真实回池。S 的值级测试容易单独运行，验证分派仍依赖主机、统计与 IL 生成方法。R 的现有会话夹具可对照迟到回复、断线、拒绝、真正超时。T 可用固定序号和 tick 驱动，与墙钟无关。 |
| 性能与资源 | 未提供目标负载和预算。本次带覆盖率运行耗时不适合估算帧预算，四项均留空。 |
| 健壮性 | L2 证实异常后没有完成或回滚。S2、S4 证实可重入通知会破坏发送次序或事件参数。R、T 已有局部断线、乱序、失败恢复证据，跨端并发和连接切换缺少完整验收，合并评审保留问号。 |

## 范围、测量口径与遗漏

- 受评版本 `eadd85982737`，对照父提交 `2f5aa285f50d`。两者的 `Assets/3rd/PurrNet` Git 子树均为 `0d2b23f77439013771ced13da9deda1198fc39cf`。HEAD 只删除文档。包版本以本地 [package.json](../Assets/3rd/PurrNet/package.json) 为准，不推及其他上游发行包。
- 选样依据为近期改动（`2f5aa28`、`c035e27` 涉及生成、RPC 和位姿接收）、公共 API 影响和原测试空白。验收基准取自现有测试、源码注释和可观测行为，包括同一代次只完成一次、复用恢复初值、同序写入结果相同、拒绝与超时可区分、乱序不丢更新。未另设发布门槛。
- Windows 10 x64，Unity 2022.3.62f3，Editor / Mono，C# 9，Test Framework 1.4.6、Code Coverage 1.2.6。独立工程使用本地包缓存和原 ProjectSettings，包含 Runtime、Codegen、Tests、Mathematics、Essentials 等所需依赖和精简资源。已逐字节比对原有 Runtime 503、Tests 78、Codegen 25 个 C# 文件。本次没有构建完整游戏、Player 或 IL2CPP，也没有运行独立网络客户端。

| 范围 | 本次实际覆盖 |
| --- | --- |
| 包内 C# 文件 | 795 个。Runtime 503，Tests 78，Codegen 25，Editor 74，Tools 3，Examples 1，Addons 30（含测试 3），Essentials 78（含外部源码 65），Externals 3。 |
| 生产代码 | Runtime 静态扫描 503 / 503，物理文件 102,446 行。沿调用链人工核对 38 / 503 个文件的相关实现，约 7.6%。包含方法级抽查，其余 465 个文件未逐项定性。 |
| 测试与工具 | Tests 原程序集运行全部 507 例。人工重点核对 10 / 78 个原测试文件及夹具。Codegen 追到 1 / 25 个文件中的请求登记和发送。Editor、Tools、Examples 无独立评分。 |
| 生成与外部依赖 | IL 后处理结果在 PlayMode 中运行，未作为手写源码计算指标。外部库、Addons、Essentials、PurrDiction 和游戏项目不独立评分。未全面审查序列化、物理、动画、可见性、场景切换及各实际传输实现。 |

下表按文件归属统计原套件的 LCOV 可执行行，重复命中同一文件同一行只计一次。人工范围与测试覆盖率分别计数。上文六种泛型**类型**的覆盖与整份源文件的覆盖分母不同，源文件还包含辅助类型。

| 样本 | 人工核对的 Runtime 文件 | 原套件覆盖行 / 可覆盖行 | 专项通过 / 执行 |
| --- | ---: | ---: | ---: |
| L | 10 | 2,448 / 4,191（58.4%） | 1 / 3 |
| S | 8 | 27 / 2,853（0.9%） | 10 / 18 |
| R | 14 | 891 / 1,766（50.5%） | 2 / 5 |
| T | 6 | 1,539 / 2,688（57.3%） | 1 / 3 |

### 量化预警

PowerShell 7.7.0、Roslyn 5.9.0，使用本轮隔离工程生成的 `PurrNet.Runtime.rsp` 引用与宏。503 个文件语义编译诊断为 0 个错误。合并 partial，按直接成员物理行去重并排除嵌套类型声明。894 个类、结构体和接口中，32 个超过 500 行，42 个普通方法数超过 30，8 个实例字段数超过 20，109 个 CBO 超过 10，30 个继承深度超过 4。CBO 统计能绑定到 Runtime 源码的显式类型和成员引用，DIT 按类基类边数排除 object。

5,575 个有实现的普通方法中，89 个超过 60 行，207 个 CC 超过 10，141 个认知复杂度估值超过 15，109 个显式参数超过 5，37 个嵌套超过 3 层，合并去重后 314 个命中至少一项。CC 从 1 起，计分支、循环、catch、三元、非默认 case 或 switch 臂、`&&`、`||`、`??`，跳过局部函数及匿名函数体。认知估值按控制结构嵌套、else、逻辑运算符连续段和 goto 计分。连续 10 个有效代码行且至少 60 个完全相同的词法单元为重复窗口，去重后 1,243 / 76,840 行，约 1.6%。

| 类型 | 合并声明数 | 成员 LOC | 方法 / 实例字段 | CBO | 方法连通组 |
| --- | ---: | ---: | ---: | ---: | ---: |
| HierarchyV2 | 4 | 2,514 | 102 / 25 | 64 | 2 |
| NetworkIdentity | 8 | 2,013 | 159 / 25 | 65 | 14 |
| NetworkManager | 11 | 1,770 | 135 / 34 | 89 | 18 |
| NetworkTransformModule | 10 | 1,470 | 61 / 21 | 57 | 2 |
| RpcRequestResponseModule | 2 | 606 | 47 / 6 | 35 | 2 |
| SyncArray&lt;T&gt; | 1 | 547 | 52 / 11 | 16 | 5 |

连通组为 LCOM4 的近似变体，按实例方法共享本类型字段、属性或调用相连，未穿透访问器。只用来定位需要一起阅读的状态。例子是 `HierarchyV2.Despawn` 有 134 行、CC 24，而 L1 真正的跨回调写入点 `NotifySpawn` 只有 53 行、CC 9。单看超限清单会漏掉根因。上述数字没有直接折算分数。

## 修复顺序和复验决策

| 范围 | 保留现状的代价 | 首选局部修改与可量化收益 | 何时考虑结构调整 |
| --- | --- | --- | --- |
| L1、L2 | 使用者自行延迟退场、捕获异常，仍依赖隐式时序 | 层级维护者优先收紧完成边界。池内残留标志、迟到添加和半完成对象均降为 0。保留原有 Host 双角色和共享回调顺序。 | 若局部修正仍需多处清理，集中管理本轮生成的完成、取消和回滚。验证多角色再入，成本高于局部修正。 |
| S1、S2，其次 S3～S6 | 业务方需手动刷新或限制回调，既有数据可能分歧 | 同步维护者先修顺序，两组重放分别由 7/0、0/1 变为 7/7、0/0。再统一复位约定，确认重入事件数对及四种参数组合。 | 多个容器仍需复制排期逻辑时，再提取共享队列。保留旧接口兼容，比较每 tick 分配、发送次数和字节数。 |
| R1、R2 | 已知失败仍等待超时，日志难以指导重试 | RPC 与 Codegen 维护者分别验证拒绝归属和未发请求的完成。三个专项失败降为 0，真实超时对照保持通过。 | 先保持现有协议格式。若需统一发送结果类型，先验证旧包读写、生成器重新编译和旧会话迟到回复。 |
| T1 | 新样本被删，可能要等后续更新纠正 | Transform 维护者在保留策略处处理乱序，两组逆序样本均保留最新 tick。验证缓冲退出后释放一次。 | 只有容量和顺序规则仍冲突时才换缓存结构，对比积压量、重放耗时与回池次数。 |

**复验安排**　修复合入前，由各模块维护者在相同配置复跑原 507 例及专项用例。先核对正常对照，再验证预期失败消失。S6 为行为记录，若有意迁移接口，应同步调整断言并保留旧调用方兼容测试。另由集成测试负责人用独立服务端和两客户端验证 S1、S2、R1、T1，记录实际数据、异常类型、事件次数、最终位姿和收敛时间。固定人数、对象数、tick 率与网络条件后多轮对比中位数、P95、分配和峰值内存，预算由目标项目确认。若回调次序、旧协议或原对照回归，应撤回对应变更，保留复验用例。此次仅评审，修复后结果与复验日期待定。

**本机证据**　工作区 `obj/purr-eadd859/` 下的 `suite.xml`、`Coverage/Report/Summary.md` 为原套件记录，`review.xml`、`repeat.xml` 为两次专项结果，`scope-coverage.csv` 标记逐文件抽样与行数。证据包另含四份专项测试源码、类型与方法明细、扫描器及复验说明。文件位于 Git 忽略的构建目录。
