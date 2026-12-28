# PurrNet 1.03　身份登记、订阅与预测镜像

按 [Runtime 任务表](../tools/PurrNet/RuntimeScope-eadd859.csv) 和 [代码质量标准](code-quality-standard.md) 检查 `eadd859` 的 16 / 16 个文件。另沿调用链检查 [PurrDiction 镜像](../Assets/3rd/PurrDiction/Runtime/Hierarchy/PredictedNetworkMirror.cs)、手动生成入口和所有权注销，外部调用方单列。

**结论为局部修复玩家查询和镜像发布。** 手动退场允许同一实例不经池重置再生成。玩家查询必须恢复，镜像也只能公布仍然登记的组件。保留角色订阅、观察者状态、模块槽和身份注册表的分工。L1 的退场时序和 L2 的回调异常策略由层级和生成生命周期维护，R1、R2 仍在 [原评审](purrnet-assessment-eadd859.md) 的 RPC 范围内。

## 逐文件核对

前 15 行位于 [Components/NetworkIdentity](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity)，最后一行位于 [CoreModules/HierarchyV2](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2)。覆盖为阶段 0 的 `Evidence/playmode/lcov.info` 中原套件命中行 / 可覆盖行，同一路径按行号合并。总计 560 / 1,147，约 48.8%。接口没有可执行行。

| 文件 | 原覆盖 | 职责、决定与验证点 |
|---|---:|---|
| `GlobalNetworkID.cs` | 0 / 24 | 用场景和网络 ID 组成全局键。保留字段顺序，跨场景同号对象及无身份输入仍需专测。 |
| `IdentityObservers.cs` | 50 / 50 | 管理有序列表、成员索引、待确认列表租约和兄弟组件的静默标记。清除成员与重置黑白名单的时机不同，保留两种操作。 |
| `IdentitySubscriptions.cs` | 148 / 157 | 保存两侧原订阅源，Host 只分发一次 Tick。可见性刷新借用的集合在回调重入后独立释放。L2 不应重放整个角色生成，否则会重复订阅。 |
| `IPlayerEvents.cs` | — | 定义玩家、场景和 Tick 接口。由订阅测试核对调用次数和角色。 |
| `NetworkID.cs` | 33 / 45 | 玩家作用域与序号共同决定相等性。镜像用连续偏移分配组件 ID，复用还应检查对象引用和本次登记。 |
| `NetworkIdentity.Broadcasting.cs` | 35 / 127 | 对接生成代码，选择请求模块并校验出站权限。R2 涉及请求登记后的本地拒绝，留给 RPC 阶段协调发送入口。 |
| `NetworkIdentity.LOD.cs` | 0 / 28 | 查询档位和通知变化。没有 LOD 组件时返回全量档并允许发送，保留显式查询方式。缺少独立回归。 |
| `NetworkIdentity.Modules.cs` | 58 / 58 | 线协议槽包含空位，回调用紧凑列表。L1 要保证最后一侧完成退场且重置回调结束后再清理池化模块。 |
| `NetworkIdentity.RpcDispatch.cs` | 35 / 112 | 共用实例和子模块的分发流程，分别适配批次类型。保留 Host 客户端通道与接收者筛选。 |
| `NetworkIdentity.RpcValidation.cs` | 0 / 127 | 校验入站请求、转发和拒绝。R1 的普通与即时通道专项用例都涉及这一入口，原套件的覆盖数据不含专项。 |
| `NetworkIdentity.Rules.cs` | 108 / 170 | 执行规则覆盖、权限委派和观察者状态转移。成员集合和版本一起更新，退出待确认状态时核对发送次序。 |
| `NetworkIdentityRpcRouting.cs` | 18 / 18 | 按角色选择请求侧，过滤所有者和发送者。对照测试验证调用者持有的目标列表不被改写。 |
| `PlayerIdentity.cs` | 0 / 81 | 修复最后一侧退场后同一拥有者无法重新登记。按已登记的拥有者直接移出列表，保留同玩家其余实例的先后顺序。 |
| `PlayerIdentityInitializer.cs` | 0 / 25 | 启动时通过类型索引或反射清理泛型静态表。保留启动流程，关闭域重载和 AOT 构建仍需单独验证。 |
| `ReadonlyHashSet.cs` | 12 / 62 | 提供成员查询视图与集合包装，另有数组扩展。保留公开类型和视图引用。底层对象仍实现可写集合接口，调用者应经身份规则入口修改名单。 |
| `SpawnedIdentityRegistry.cs` | 63 / 63 | 维护有序登记、按 ID 查询、销毁重入保护及失败回滚。L1 需要引用匹配，旧注销不能移除使用同一 ID 的新对象。 |

## 两处修复的行为边界

1. **玩家查询。** 原来的角色退场会移除静态表中的实例，但登记缓存一直保留到池重置。[手动退场](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs) 允许跳过池重置，下一轮相同拥有者会被误判为已登记。现在 [PlayerIdentity](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/PlayerIdentity.cs) 统一更新登记与缓存。角色回调执行时本侧标志尚未清除，因此检查另一侧是否仍在运行。最后一侧退出、销毁或池重置时清理。
2. **镜像发布。** 一片中的组件先全部登记，再赋主，最后逐个完成生成。回调可能撤销当前片、移除先前已完成的组件，甚至用原实例和原 ID 重建。镜像用该轮组件数组区分登记，暂时监听注销事件，并在发布前复核各组件的角色、ID 和注册引用。只有整片有效才写入已生成表并添加 Host 观察者。取消或桥接失败时只撤销本轮仍持有的登记。预测对象继续由 PurrDiction 管理，手动退场不会将其交给普通预制体池。

## 测试映射与局限

阶段 0 的 `Evidence/playmode/suite.xml` 中，下列八组共 59 项通过。原专项与重复专项均能重现 L1、L2、R1 的两条通道及 R2。

阶段 1 最终 [候选套件](../obj/purr-phase1/final/suite.xml) 共 540 项通过，含下面新增的 10 项。按相同口径汇总 [候选覆盖数据](../obj/purr-phase1/final/Coverage/Report/lcov.info)，这 16 个 Runtime 文件命中 633 / 1,140 行，约 55.5%，其中 `PlayerIdentity.cs` 为 49 / 74 行。覆盖统计不含 PurrDiction 程序集。

| 对照 | 断言与边界 |
|---|---|
| [NetworkIdentityObserverTests](../Assets/3rd/PurrNet/Tests/NetworkIdentityObserverTests.cs) 6 项、[HierarchyObserverRemovalTests](../Assets/3rd/PurrNet/Tests/HierarchyObserverRemovalTests.cs) 15 项 | 待确认转正、版本、租约归还、重复退场、替换登记和独立 Host 角色 |
| [NetworkIdentitySubscriptionTests](../Assets/3rd/PurrNet/Tests/NetworkIdentitySubscriptionTests.cs) 10 项、[NetworkIdentitySpawnLifecycleTests](../Assets/3rd/PurrNet/Tests/NetworkIdentitySpawnLifecycleTests.cs) 6 项 | Host 单次分发、重入、退订和共享回调次序。L2 将原排队动作失败后手动重试的预期改为记录异常并继续 |
| [NetworkIdentityModuleRegistryTests](../Assets/3rd/PurrNet/Tests/NetworkIdentityModuleRegistryTests.cs) 4 项、[SpawnedIdentityRegistryTests](../Assets/3rd/PurrNet/Tests/SpawnedIdentityRegistryTests.cs) 3 项 | 空槽占号、重置时机、重复 ID 回滚、压缩后保序 |
| [NetworkIdentityOwnershipTests](../Assets/3rd/PurrNet/Tests/NetworkIdentityOwnershipTests.cs) 11 项、[NetworkIdentityRpcRoutingTests](../Assets/3rd/PurrNet/Tests/NetworkIdentityRpcRoutingTests.cs) 中同名类 4 项 | 双角色拥有者、迁服、角色路由、过滤和列表所有权 |
| 新增 [PlayerIdentityLifecycleTests](../Assets/3rd/PurrNet/Tests/PlayerIdentityLifecycleTests.cs) 4 项 | 真实 Host 连续两次复用实例、ID 和拥有者，多实例首位顺序，以及服务端或客户端先退场两种情况 |
| 新增 [PredictedNetworkMirrorTests](../Assets/3rd/PurrDiction/Runtime/Tests/PredictedNetworkMirrorTests.cs) 6 项 | 首组件或次组件回调请求退场、整片取消、同实例同 ID 替换。生成监听者异常须记录一次，后续监听者继续、整片发布后正常注销。另由桥接替身在第二个组件完成前抛出内部异常，验证两项登记都被撤销 |

镜像测试使用 LocalTransport 服务端、真实手动层级和两个组件，以机器人加入 Host 观察者集合。测试关闭预测世界初始化，尚未覆盖客户端验证帧、实际回滚窗口、迁服期间的镜像切换或跨进程 RPC。相关结论限于本地登记与清理。阶段 0 的容量样本没有单独测量镜像登记开销。
