# PurrNet 原评审问题复验

**截至 `0ef77d8`，原 15 项失败均在两轮独立专项中通过。** 它们对应[原评审](purrnet-assessment-eadd859.md)的 10 个问题。第 11 项 S6 是原先已通过的行为记录，改用新接口约定验收。下文区分原断言、主动迁移的约定及额外测试。结论限于列出的路径，不据此重算整个 Runtime 的质量分数。

## 对照版本与数量

在 Windows x64、Unity 2022.3.62f3 Mono 的隔离工程中，按 NUnit 的 `fullname` 对照 [基线预期](../tools/PurrNet/Expected-eadd859.csv) 和两版 XML。每行的专项各运行两次，表中列单轮数字。完整套件与专项分别运行，数量不相加。

| 验证点 | 完整套件通过 / 总数 | 专项通过 / 总数 | 原失败剩余 | 本机证据目录，路径相对 obj |
| --- | ---: | ---: | ---: | --- |
| 原版 `eadd859` | 507 / 507 | 14 / 29 | 15 | `purr-eadd859` |
| [生命周期](purrnet-phase1.md) | 540 / 540 | 17 / 30 | 13 | `purr-phase1/final` |
| [同步](purrnet-phase2-sync.md) | 577 / 577 | 25 / 30 | 5 | `purr-phase2/final-sync` |
| [RPC 与延迟位姿](purrnet-phase3-rpc.md) | 590 / 590 | 42 / 42 | 0 | `purr-phase3/final-rpc` |
| 本次核对 `0ef77d8` | 755 / 755 | 42 / 42 | 0 | `purr-pk/final-batch` |

核对 [原套件](../obj/purr-eadd859/suite.xml) 与 [本次套件](../obj/purr-pk/final-batch/suite.xml)，按[迁移表](../tools/PurrNet/Migrations.csv)替换名称后，原 507 项均可找到，新增 248 项。原 29 项专项同样无缺项，新增 1 项生命周期和 12 项本地 RPC。原 15 项失败的完整名称均未替换。

本次套件和独立 UDP 的 `source.txt` 均为 `f2e838bbe330735ec2363469f552e5b20e5a862e`，与 `git rev-parse '0ef77d8^{tree}'` 一致。打包时 `head.txt` 记录的 `548223e` 是当时的提交指针，实际测试包含导出的工作树变更。下列行号和结果固定到该批次。原始 XML、日志和构建记录存放在 Git 忽略的 `obj` 下，仓库保留[复跑说明](../tools/PurrNet/README.md)、夹具和预期清单。

## 原 15 项失败逐例核对

表内名称省略共同前缀 `PurrNet.Tests.`。最后一列给出 XML 中相应 `test-case` 的起始行号，左侧为原版 [review](../obj/purr-eadd859/review.xml) 和 [repeat](../obj/purr-eadd859/repeat.xml)，右侧为本次 [review](../obj/purr-pk/final-batch/review.xml) 和 [repeat](../obj/purr-pk/final-batch/repeat.xml)。同版两轮的对应行号一致。逐行结果都是原版两次 Failed、本次两次 Passed。

| 编号 | 专项方法及参数 | 原观察值与本次断言 | 原版 → 本次 |
| --- | --- | --- | ---: |
| L1 | `LifecycleReviewTests.DespawnInsideSpawnThenReuse` | 回池时 full 仍为真，复用漏掉共享回调。现两轮均按生成、添加、退场、移除、重置完成，入池后两个生成标志均为假。 | 81 → 44 |
| L2 | `LifecycleReviewTests.QueuedFailureDoesNotLeavePartialSpawn` | 异常后注册仍在却未完全生成。现记录一次预期异常，依次完成 A、B、C、D、spawn、added，重复刷新无重放。 | 109 → 80 |
| S1 | `SyncSendOrderReviewTests.ClearThenSetMustDispatchClearFirst` | 发送值 7，重放值 0。现发送顺序为 Clear、Set，双方均为 7。 | 348 → 337 |
| S2 | `SyncSendOrderReviewTests.ReentrantDequeueMustDispatchAfterEnqueue` | 发送端队长 0，重放后为 1。现先入队再出队，双方均为 0。 | 384 → 364 |
| S3 | `SyncReviewTests.ResetIdentityRestoresArrayContents` | 重置后首项从残留 42 恢复为 0。 | 299 → 310 |
| S3 | `SyncReviewTests.ResetIdentityRestoresInitiallyEmptyQueue` | 初始空队列重置后从残留 1 项恢复为 0 项。 | 316 → 316 |
| S3 | `SyncReviewTests.ResetIdentityRestoresInitiallyEmptySet` | 初始空集合重置后从残留 1 项恢复为 0 项。 | 329 → 322 |
| S4 | `SyncReviewTests.ReentrantWritePreservesBothOldAndNewValuePairs` | 原外层误报 0→2。现 0→1、1→2 各一次，终值 2。 | 284 → 304 |
| S5 | `SyncReviewTests.ModuleRoleMatchesParent(False,True)` | 模块原返回假，现与父对象同为真。 | 245 → 279 |
| S5 | `SyncReviewTests.ModuleRoleMatchesParent(True,False)` | 模块原返回真，现与父对象同为假。 | 258 → 285 |
| R1 | `RpcReviewTests.RegularServerRejectionForPlayerTarget` | 普通通道原已收到拒绝仍超时。现只收一次 NotObserver，任务以同一原因拒绝。 | 181 → 237 |
| R1 | `RpcReviewTests.ImmediateServerRejectionForPlayerTarget` | 即时通道原已收到拒绝仍超时。现只收一次 NotObserver，任务以同一原因拒绝。 | 147 → 221 |
| R2 | `RpcReviewTests.LocalOwnershipFailureMustNotWaitForNetworkTimeout` | 失权且未发包时原等满 1 秒超时。现批次为空，任务故障且异常不属于 TimeoutException。 | 163 → 228 |
| T1 | `DeferredPoseReviewTests.AlwaysRetainNewestAbsoluteBeforeSpawn(10,11,True)` | 先到 11 后到 10，原只剩 10，现保留 11 的绝对样本。 | 46 → 28 |
| T1 | `DeferredPoseReviewTests.AlwaysRetainNewestAbsoluteBeforeSpawn(65535,0,True)` | 回绕后先到 0 再到 65535，原只剩 65535，现保留 0 的绝对样本。 | 60 → 34 |

## 修复位置与补充验证

### 生命周期 L1、L2

- **L1**　[HierarchyV2](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L2032) 在生成期间登记退场请求。[生命周期批次](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.Lifecycle.cs#L51)合并重复请求，最外层完成后同帧排空，处理前复核身份和注册关系。[重入测试](../Assets/3rd/PurrNet/Tests/HierarchySpawnReentrancyTests.cs)覆盖同帧复用、Host 双角色、父子请求重叠和回调中换父。
- **L2**　[DrainPendingSpawns](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.SpawnLifecycle.cs#L91)逐项捕获并记录异常，继续运行剩余动作及新排入的动作。共享生成回调仍在完全生成标记生效前执行。[当前专项](../tools/PurrNet/CurrentCases/LifecycleReviewTests.cs.txt#L106)增加 `QueuedDespawnAfterFailureCompletesOnceThenReuses`，同时验证抛错、退场和真实回池复用。

### 同步 S1～S6

- **S1**　[CommitChange](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncArray.cs#L242)统一排入清空、改长和赋值操作，保留当次参数。零间隔的立即操作排空旧项，有间隔时按 tick 刷新。新观察者加入可提前向原观察者刷新，再发送新快照。[数组回归](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.SyncArray.cs)覆盖间隔重计、连续改长、批量加入和失权。
- **S2**　[SyncQueue](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncQueue.cs#L120)完成本地变更后先分派再通知。[队列回归](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.SyncQueueAndSet.cs)补测嵌套出队、清空和再次入队。S1、S2 的[专项](../tools/PurrNet/CurrentCases/SyncReviewTests.cs.txt#L144)记录主机分派，再在独立模块重放接收处理器，跨进程结果另列于下。
- **S3**　[数组](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncArray.cs#L523)、[队列](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncQueue.cs#L29)、[集合](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncHashset.cs#L320)在回池时恢复初始内容并清理旧监听。数组还取消待发项、恢复长度和计时状态。[数组复位](../Assets/3rd/PurrNet/Tests/SyncArrayPoolTests.cs)及[队列与集合复位](../Assets/3rd/PurrNet/Tests/SyncQueueAndSetPoolTests.cs)各有四种组合，覆盖构造与反序列化、空与非空初值、连续两轮重置。
- **S4**　[SyncVar](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncVar.cs#L459)在第一次通知前保存本次新值。原专项断言变化对的集合，[新增测试](../Assets/3rd/PurrNet/Tests/SyncVarTests.cs)进一步断言嵌套通知先完成，普通连续写入按顺序完成。
- **S5**　[NetworkModule.IsController](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/NetworkModule.cs#L148)按名称转交权限和角色参数。[模块测试](../Assets/3rd/PurrNet/Tests/NetworkIdentityModuleRegistryTests.cs#L86)覆盖全部四种组合，[Host 换主](../Assets/3rd/PurrNet/Tests/NetworkIdentityOwnershipTests.cs#L120)覆盖本地、机器人再回到本地。
- **S6**　[SyncList.list](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncList.cs#L95)提供只读实时视图，`ToList()` 返回独立浅拷贝。[状态机](../Assets/3rd/PurrNet/Runtime/Components/NetworkStateMachine/StateMachine.cs#L25)从同步列表读取实时状态。[视图及状态机回归](../Assets/3rd/PurrNet/Tests/SyncListStateMachineTests.cs)覆盖快照、反序列化、复用和索引变化。外部代码应通过同步列表方法写入，引用类型元素仍由两个容器共享。

### RPC 与延迟位姿 R1、R2、T1

- **R1**　[HandleRpcRejection](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs#L352)只对客户端收到的服务端直拒放宽目标匹配，要求没有代发玩家和转发目的地，且错误属于转发前校验失败。成功回复、转发拒绝及处理器错误仍需匹配来源。[拒绝回归](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.RpcRejections.cs)验证两条通道、错误来源、目的地、回环与旧请求隔离。原无回复对照仍产生超时。
- **R2**　[生成器](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs#L2788)给有返回值的调用传入请求句柄。[SendRequestRPC](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.Broadcasting.cs#L151)反馈发送结果，[FailLocal](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs#L574)先按请求 ID 和完成对象摘除待办，再结束任务。[补充专项](../tools/PurrNet/CurrentCases/RpcLocalSendReviewTests.cs.txt#L177)验证身份和子模块同步失权时立即得到 `RpcRejectedException(RequireOwnership)`，两类批次发送数和遗留请求均为 0，并覆盖异步准备、取消、协程和旧句柄。需一起重编生成器、Runtime 和调用程序集。该批未启用 UniTask。
- **T1**　[接收模块](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.Receiver.cs#L392)把未知对象样本交给 [NTUnknownWait.Remember](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformUnreliable.cs#L403)，按可回绕的 tick 及同 tick 展开的包序排列。迟到的绝对样本只淘汰更早的值，保留后续增量。[补充回归](../Assets/3rd/PurrNet/Tests/NetworkTransformDeferredPoseTests.cs)验证同 tick、容量压缩、过期归还，以及延迟生成后正逆序重放。后两例均检查接收历史、最新读取位置和插值后的显示位置，目标 x 为 23，容差 0.01。

## 断言迁移与证据边界

- **登记的名称迁移共两项。** L2 的套件用例从 `QueuedExceptionLeavesTheRemainingWorkForTheNextSpawnAttempt` 改为 [QueuedExceptionLogsOnceAndDrainsInOrderBeforeSharedSpawn](../Assets/3rd/PurrNet/Tests/NetworkIdentitySpawnLifecycleTests.cs#L100)，对应两版 suite.xml 第 1241、1836 行。S6 从 `CharacterizeToListAliasWithoutNotification` 改为 [ToListSnapshotDoesNotMutateSource](../tools/PurrNet/CurrentCases/SyncReviewTests.cs.txt#L309)，对应两版 review.xml 第 203、328 行。前者记录旧别名，后者验证修改副本不影响源，正常写入通知一次且视图更新。
- **L1、L2 的专项仍用原名，断言已加强。** 对比[冻结夹具](../tools/PurrNet/ReviewCases/LifecycleReviewTests.cs.txt)和[当前夹具](../tools/PurrNet/CurrentCases/LifecycleReviewTests.cs.txt)，L1 增加第一轮顺序、注册和回池数检查。L2 原先允许完成生成或完全回滚，当前要求记录异常后在当轮排空队列并完成生成，后续刷新不得重复执行。
- **R、T 原断言未迁移。** [RpcReviewTests](../tools/PurrNet/ReviewCases/RpcReviewTests.cs.txt) 与 [DeferredPoseReviewTests](../tools/PurrNet/ReviewCases/DeferredPoseReviewTests.cs.txt) 从原评审到[本次夹具清单](../obj/purr-pk/final-batch/review-fixtures.csv)的归一化 SHA-256 一致，分别以 `55F989F62573` 和 `20DD482DE711` 开头。原 5 项 RPC 与 3 项位姿测试均保留。R2 原断言仅排除超时，确切错误码和立即结束由新增专项验证。T1 原断言检查最新包序 8、确认位图 1 和最新绝对样本，显示位置由新增套件验证。
- **跨进程复验区分发送端和接收端。** [独立 UDP 记录](../obj/purr-pk/udp-batch/)每组一台服务端、两个客户端。旧服配新客户端时，两端均读到数组首值 0、队长 1。新服配旧客户端、新客户端、混版模拟弱网及新版受控乱序时，两端均为 7、0。同步错序需更新写入端。每组的 `a.csv`、`b.csv` 记录数组、队列和位置，三个 `.pass` 文件均为 ok。
- **仍需区分失败和成功场景。** [UDP 探针](../tools/PurrNet/Udp/UdpProbe.cs.txt#L223)检查成功 RPC、已生成对象位姿、重连及复用。[受控乱序日志](../obj/purr-pk/udp-batch/reorder/a.log)记录 A 端先交付 tick 73 再交付 72，A、B 的 x 分别为 6.9806 和 6.9838，均落在 7 ± 0.02 内。这里未在独立客户端复现 R1 的直接拒绝、R2 的本地失权或 T1 的生成前暂存。相应结论分别来自 LocalTransport、客户端角色替身配真实生成代码、进程内接收与显示夹具。
