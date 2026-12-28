# PurrNet 1.04　异步生成、完成确认与批次发送

按 [Runtime 任务表](../tools/PurrNet/RuntimeScope-eadd859.csv) 与 [代码质量标准](code-quality-standard.md) 复核 1.04 的 12 个文件。对照版本为 `eadd859`，运行环境见 [阶段 0 验收记录](purrnet-phase0-eadd859.md)。本项评审沿客户端加载、服务端确认、远端完成与退场四条路径核对状态归属。

**保留现有协议和模块划分，局部修复失败与取消时的状态清理。** 原套件 507 例通过，其中直接相关的五组共 36 例。本轮新增 7 例，五组共 43 例全部通过。行覆盖率仍采用原版数据。

## 必须维持的顺序

1. 客户端的 `AsyncSpawnCoordinator` 先预留原型中所有网络 ID，持有原型和自定义数据的副本。等待父级时保留结果，操作过期后销毁旧实例。同步到达的子对象可暂留场景根部，不能与等待异步实例化的子请求混为一谈。
2. 服务端的 `AsyncObserverTracker` 只接受已发送且玩家和事务匹配的 Ready。提升观察者之前先登记可撤销的事务。观察者回调仍可撤销 Finish。超时走同步重发，明确的失败则等可见性丢失后再允许重试。
3. [HierarchyV2](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs) 的 `CompleteSpawnWithInstance` 成功暂存列表后才登记服务端转发或客户端待确认标记。直接 Finish 使用生成作用域，缓存 Finish 使用原发送者。队列在执行完成回调前移出事务，回调退出时归还列表。L1 的本轮退场边界由层级调度负责，覆盖本轮生成回调、Host 另一侧和添加通知。
4. `SpawnPacketBatcher` 按内容合并接收者。混合批次先编码所有生成，再编码所有退场。提前发送生成时暂留退场，让相关 RPC 先发出去。同 ID 再生成前必须先发送原退场。

## 修复与验收

| 问题 | 原有影响与处理 | 新增测试 |
|---|---|---|
| 延迟 Ready | 原实现按整个事务匹配。保留该策略，在相同对象和玩家开启新事务后注入旧成功、旧失败和重复新成功。只允许一次状态通知和一个新 Finish。 | `LateReadyCannotPromoteTheSameIdentitiesInANewTransaction` |
| 加载失败 | 缺失预制体时会释放预留 ID，但缓存 Finish 可能在复用同一事务号时被重放。拒绝时清除无已暂存事务持有的完成消息，检查先到的退场已被消费。 | `MissingPrefabReleasesReservationsAndDiscardsBufferedFinishAndDespawn` |
| 父包失效 | 原来只匹配父包根 ID，依赖内部节点的请求会继续等待。失败和主动取消均按父包中所有节点筛选已在等待的请求，跳过仍被其他操作预留或已经注册的节点。 | `FailedParentPacketRejectsSpawnWaitingForANestedIdentity` |
| 未完成根对象退场 | 重放提前到达的 Finish 时，原逻辑先移除异步标记再放回列表，根对象失去取消能力。现在等待注册的根保留完整事务。直接和缓存两种完成路径共用 `TryFinish`，失效根也会清掉转发标记。 | `BufferedFinishBeforeRegistrationKeepsAsyncRootCancellable` |
| 重复包回滚 | 未获得列表的重复包曾清除原事务的取消和转发标记。现在只有取得所有权的一方能撤销。 | `DuplicateRollbackKeepsOriginalAsyncRootCancellable` |
| 挂起的退场 | 发往服务端的生成包在提前发送时抛错会丢掉暂存的退场和 ID 记录。现在在 `finally` 中恢复两者，异常仍向上传递。同 ID 再生成前只发送一次退场。 | `FailedDeferredSendKeepsHeldDespawnUntilIdReuse` |
| 批次编解码 | 以两个生成和两个退场作同版本回读，检查位数、顺序、网络 ID、非整字节自定义数据、异步标志及本地接收者字段的排除。 | `MixedBatchRoundTripPreservesPayloadOrderAndOmitsLocalTargets` |

## 逐文件结论

路径相对 [Runtime/CoreModules/HierarchyV2](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2)。原版行覆盖来自 `obj/purr-phase0/base/Coverage/Report/lcov.info`，按同一文件的多条记录合计。共 1,163 / 1,469 行，约 79.2%。无计数表示报告没有可执行行。该统计不表示设计证据覆盖率。

| 文件 | 已覆盖 / 可覆盖 | 决定与依据 |
|---|---:|---|
| `AsyncNetworkShapeValidator.cs` | 124 / 132 | 保留布局缓存和逐预制体抑制重复诊断的规则。组件顺序、非激活子节点、名称路径和数量均有反例。 |
| `AsyncObserverTracker.cs` | 271 / 286 | 保留待确认、已确认和正在发送的划分。确认与取消的竞争已有测试，本轮补同对象新事务的迟到 Ready。 |
| `AsyncSpawnCoordinator.cs` | 282 / 375 | 修复拒绝路径的旧 Finish 和嵌套父 ID 依赖。保留操作实例校验、复制数据和父级注册后继续完成的流程。 |
| `AsyncSpawnReadyPacket.cs` | 无计数 | 保留场景、事务、成功标志。由协调器产生、层级检查场景、观察者跟踪器校验发送者。 |
| `DespawnPacket.cs` | 无计数 | 保留场景、根 ID 和异步销毁标志。阶段 0 有全量、变化增量、未变化增量三组字节对照。 |
| `FinishSpawnPacket.cs` | 0 / 6 | 保留单包和批量格式。相邻的完成队列测试核对可撤销期限、失败重试与接收者顺序，单独的线格式仍依赖互通验证。 |
| `HierarchyFactory.cs` | 76 / 139 | 保留按场景创建和拆除层级、转接事件与角色迁移的职责。场景切换时检查异步任务清理，迁服期间的真实网络回执仍需联测。 |
| `PendingSpawnQueue.cs` | 155 / 158 | 统一完成时的列表所有权和释放路径，保护异步取消和转发标记。保留只撤销异步根、子对象退场时幸存者继续完成的约定。 |
| `SpawnID.cs` | 16 / 19 | 本地相等判断包含 target，线路比较只含序号和 scope。保留两种比较，新增混合批次回读。 |
| `SpawnPacket.cs` | 7 / 45 | 保留借用原型与拥有副本两种释放规则，继续排除本地缓存和借用标记。原始预制体查找分支的覆盖仍有限。 |
| `SpawnPacketBatch.cs` | 12 / 65 | 保留生成和退场分别按前一项编码增量、解码时校验长度及复制可变内容的规则。补实际编解码。 |
| `SpawnPacketBatcher.cs` | 220 / 244 | 修复提前发送异常时的退场恢复。保留面向客户端的分组失败隔离与延后断开、面向服务端的异常传播以及 Host 视图所有权。 |

## 用例与证据边界

| 测试夹具 | 原版通过 | 本轮新增 | 另行核对的既有断言 |
|---|---:|---:|---|
| [HierarchyAsyncShapeTests](../Assets/3rd/PurrNet/Tests/HierarchyAsyncShapeTests.cs) | 5 | 0 | 布局变化始终拒绝，同一预制体只记录一次诊断。 |
| [HierarchyAsyncObserverTrackerTests](../Assets/3rd/PurrNet/Tests/HierarchyAsyncObserverTrackerTests.cs) | 9 | 1 | 错误发送者、超时与明确失败的不同恢复方式、提升中取消和异常退出。 |
| [HierarchyAsyncSpawnCoordinatorTests](../Assets/3rd/PurrNet/Tests/HierarchyAsyncSpawnCoordinatorTests.cs) | 7 | 2 | 延迟回复顺序、等待父级、已占用 ID 回滚。扩充 `CancellingRootFailsItsDependantAndDiscardsBufferedFinishBeforeIdReuse`，同时核对根和依赖请求的旧 Finish。 |
| [HierarchyPendingSpawnQueueTests](../Assets/3rd/PurrNet/Tests/HierarchyPendingSpawnQueueTests.cs) | 9 | 2 | 回调抛错时不恢复已取出的事务，退场回放前分离原批次。补验重复回滚保留原转发标记，已销毁根不遗留转发标记。 |
| [HierarchySpawnPacketBatcherTests](../Assets/3rd/PurrNet/Tests/HierarchySpawnPacketBatcherTests.cs) | 6 | 2 | 按内容分组、延后断开失败组、借用原型、仅退场批次、同 ID 重用顺序。 |

**本轮实测。** `obj/purr-phase1/fast/next.xml` 记录 2026-12-28 的 PlayMode 定向运行，130 例全部通过，无跳过。上表五组分别通过 5、10、9、11、8 例。已核对隔离工程的 12 个 Runtime 文件和 5 个夹具与本轮工作树内容一致。相邻 [HierarchySpawnCompletionQueueTests](../Assets/3rd/PurrNet/Tests/HierarchySpawnCompletionQueueTests.cs) 的 23 例也通过，未重复计入这 43 例。

阶段 0 的 `Evidence/protocol/first/fields.tsv` 记录上述网络类型的字段及标记，`samples.tsv` 中只有 `despawn` 直接属于本任务。新混合批次测试验证同版本回读。新旧版本双向通信、真实 Addressables 异步加载失败、跨场景迁服与高并发取消的耗时，均需各自的运行证据。

回退时将 `PendingSpawnQueue` 的标记所有权与 `HierarchyV2.CompleteSpawnWithInstance` 的转发登记时机一同核对。父包依赖处理、提前发送失败恢复可分别回退，保留对应回归用例诊断风险。无需修改客户端数据、预制体配置或协议版本。
