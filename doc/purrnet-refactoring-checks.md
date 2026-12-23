# PurrNet 大类清单与验收用例

配合 [PurrNet 内部架构优化计划](./purrnet-state-refactoring-plan.md) 使用。统计、源码链接和对照场景以本地提交 `217e652` 为准。表中阶段表示审查和验证顺序。文中行号以基线为准，当前代码入口见 [源码导读](./purrnet-source-guide.md)，前后指标见[第一轮重构](./purrnet-refactoring-results.md)与[后续组合重构](./purrnet-composition-results.md)。

## 运行时规模与处置建议

采用 Unity 编辑器编译所用的条件符号解析 467 份运行时 C# 文件。合并同一命名空间和类型的 `partial` 声明后，228 个顶层非静态类中有 27 个直接成员合计至少 500 行。下面列出其中达到 1,000 行的全部 16 个。

| 类 | 成员行数 | 实例字段 | 自动属性 | 显式序列化字段 | 阶段 | 审查重点 |
| --- | ---: | ---: | ---: | ---: | --- | --- |
| [HierarchyV2](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs) | 3,057 | 28 | 1 | 0 | 3 | 拆出父节点变更和回滚。将生成完成列表的修改集中到一处。 |
| [NetworkRigidbodyBase](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.cs) | 2,340 | 39 | 0 | 26 | 5、6 | 分组配置后再审查物理帧调度，复用已有快照和校正模块。 |
| [NetworkIdentity](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs) | 2,258 | 36 | 9 | 11 | 1、5 | 先约束双端身份的写入。单独检查基类资源兼容。 |
| [NetworkTransformModule](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.cs) | 2,111 | 26 | 0 | 0 | 6 | 统一维护发送组和跟随者的双向关系，检查拆组后的发送基线。 |
| [NetworkManager](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs) | 1,992 | 38 | 11 | 15 | 2、5 | 集中每端模块的绑定、晋升换绑和清理。分开迁移启动和 Tick 配置。 |
| [NetworkAnimator](../Assets/3rd/PurrNet/Runtime/Components/NetworkAnimator/NetworkAnimator.cs) | 1,728 | 20 | 0 | 4 | 7 | 核对切换控制器时的参数缓存和待重放触发器，保留动画入口与 RPC 顺序。 |
| [PurrTransport](../Assets/3rd/PurrNet/Runtime/Transports/PurrTransport.cs) | 1,688 | 32 | 1 | 12 | 7 | 区分房间保留和单次连接的状态，检查连接失败、重连和关闭时的资源释放。 |
| [NetworkTransform](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs) | 1,656 | 43 | 4 | 11 | 4、6 | 单独迁移自身的配置，随后审查采样、控制权、收发和回放状态。 |
| [RollbackModule](../Assets/3rd/PurrNet/Runtime/CoreModules/ColliderRollback/RollbackModule.cs) | 1,640 | 15 | 0 | 0 | 7 | 分别核对 2D 和 3D 碰撞体的注册、历史和边界，保持单次 Tick 内的去重。 |
| [RPCModule](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCModule.cs) | 1,270 | 15 | 0 | 0 | 7 | 核对缓冲消息的场景和对象索引，保留静态 RPC 的独立生命周期。 |
| [BitPacker](../Assets/3rd/PurrNet/Runtime/BitPacker/BitPacker.cs) | 1,141 | 5 | 1 | 0 | 7 | 建议保留整体。缓冲区、游标、读取边界与复用紧密相关，作为协议对照对象。 |
| [ScenesModule](../Assets/3rd/PurrNet/Runtime/CoreModules/Scenes/ScenesModule.cs) | 1,069 | 15 | 0 | 0 | 7 | 核对场景双向映射和有序列表，复用已有操作及清理模块。 |
| [HierarchyPool](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/Pool/HierarchyPool.cs) | 1,054 | 9 | 0 | 0 | 3、7 | 验证活动场景对象与闲置对象的入队、去重和取回顺序。 |
| [RPCBatch](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCBatch.cs) | 1,040 | 24 | 0 | 0 | 7 | 核对共享组租还和索引，覆盖本地投递、即时发送和异常释放。 |
| [DeltaModule](../Assets/3rd/PurrNet/Runtime/CoreModules/DeltaModule/DeltaModule.cs) | 1,018 | 21 | 0 | 0 | 7 | 核对玩家槽位复用前的基线清理，以及键和线上哈希的对应关系。 |
| [GlobalOwnershipModule](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/GlobalOwnershipModule.cs) | 1,018 | 11 | 0 | 0 | 1、7 | 优先验证整批变更顺序。另评估待同步变更与客户端请求校验的边界。 |

成员行数按直接声明的成员起止行统计，含成员内部空行和注释，不含嵌套类型。实例字段不计静态字段、常量、事件和自动属性。显式序列化字段是实例字段的子集，只统计标有 `SerializeField` 或 `SerializeReference` 的字段。只读引用也可能指向可变集合，不能用字段数直接推算业务状态数。

还要关注规模较小但状态集中的类型。优先核对 [StatisticsManager](../Assets/3rd/PurrNet/Runtime/Managers/StatisticsManager.cs) 的采样、连接质量判断与界面更新，[NTUnreliableSendStream](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformUnreliable.cs) 的发送基线与组成员关系，以及 [DeltaFanoutGrouper](../Assets/3rd/PurrNet/Runtime/CoreModules/DeltaModule/DeltaFanoutGrouper.cs) 在每轮分组后保留的状态。

## 1　身份与所有权

[NetworkIdentity](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs) 分别保存两端的网络 ID、所有者、生成标志和层级引用，共八个字段。只有所有者还由 [SceneOwnership](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/SceneOwnership.cs) 和 [HierarchyV2](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs) 直接改写。

建议让场景模块继续维护按对象和按玩家查询的两份索引，让身份对象提供明确的所有者修改操作。先收拢外部写入，再评估用两份内联状态保存双端数据。这样可以分别验证修改入口和数据布局对行为的影响。

| 现有场景 | 拆分后必须保持的行为 |
| --- | --- |
| [批量转移所有权](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/GlobalOwnershipModule.cs) | 先更新整批索引和身份状态，再刷新 RPC、发送变更，最后触发所有权回调。 |
| [客户端晋升为服务端](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs) | 重新绑定时保留并恢复服务端所有者，维持早期生成、所有权、断线和生成回调的顺序。 |
| [双端读写](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs) | SetID 同时设置两端 ID。读取 ID 时优先用服务端值，读取所有者时按当前角色选择，生成状态取双端的逻辑或。 |
| [退场](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs)与[回池](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs) | 单端退场在回调后清该端生成标志。回池清双端 ID、标志和所有者，保留原有层级引用。 |

[准备异步销毁](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs) 会清除双端 ID 和父子关联。它与单端退场、回池分开测试。避免直接将整份角色状态清零。

现有 [订阅测试](../Assets/3rd/PurrNet/Tests/NetworkIdentitySubscriptionTests.cs)覆盖 Host 和回池。先在原实现上补齐授权、转移、收回、批量父子对象、晋升和断线。每次回调记录两端的 ID、所有者、生成标志、所有者连接缓存和场景索引。候选实现必须重现这些观测结果。

## 2　连接、模块和玩家

**保留初始化顺序。** [NetworkManager 的模块装配](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs) 先创建层级工厂，再创建变换同步工厂，加入模块集合时顺序相反。认证和玩家、玩家和广播、场景和场景玩家之间也会在构造后补齐相互引用。建议分别核对构造、启用和回调的顺序，避免按类之间的引用关系直接重排。

| 场景 | 要验证的顺序与状态 |
| --- | --- |
| [普通停机](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.ModuleBindings.cs) | 清理分多帧完成时，关闭监听者仍读到 Disconnecting。普通断连保留两个广播器到下次启动。 |
| [主机迁移](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.MigrationFlow.cs) | 区分监听成功、失败以及未收到状态事件。验证原模块实例的保留、换绑、失败清理和重连后回调次数。 |
| [玩家替换连接和离线](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayersManager.cs) | 淘汰旧连接后双向查找一致。退出前能查到现有连接，退出后查不到。重连凭据独立保留。 |
| [Delta 模块选择](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs) | 两端都在时优先返回服务端模块，释放单端后仍能选择另一端。 |

## 3　层级、生成和回池

[HierarchyV2 的父节点变更与回滚](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs) 涉及约 240 行逻辑，其中用于记录待回滚对象的集合只有一份。评估收益时应检查本地修改、远端修改和权限失败是否能在一处读完，并保留[每轮消息处理前的回滚时机](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs)。

[层级构造函数](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs) 把同一个完成列表交给 [AsyncObserverTracker](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/AsyncObserverTracker.cs) 和 [SpawnCompletionQueue](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/SpawnCompletionQueue.cs)。建议由一个内部队列管理列表，向就绪事务提供入队和撤销操作，向发送方提供本轮范围与提交操作。保留事务和本地回调各自的职责，避免两个组件互相持有。

| 场景 | 预期结果 |
| --- | --- |
| 本地、远端、越权或跨场景改父节点 | 逐条对比父子关联、权限判定、回滚时机、日志与 RPC 刷新顺序。 |
| 可见性回调中回池并立即复用 | 旧 Tick 不进入新实例生命周期。新增的可见性检查留在下一轮。 |
| 发送第二组时抛错 | 已成功返回的首组不重发。保留失败组、后续组和回调里追加的任务。回收每份临时列表一次。 |
| 回调内清理、撤销、重入发送 | 保留仍有效的普通任务和新任务，清掉失效的异步任务。重试不重复调用 OnSpawnSent。 |
| 同一收件人出现多次 | 保留原有顺序及次数。仅收件人列表完全相同的相邻组能够合批。 |

对照 [PostNetworkMessages](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs) 的调用顺序，特别是 OnSpawnSent、RPC 刷新、预完成事件、FinishSpawn、最后的本地生成回调。发送进度以调用成功返回为界，无法据此判定底层抛错前是否已部分投递。

## 4　变换同步配置试点

[NetworkTransform](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs) 在当前编辑器配置下有 11 个专属序列化字段。建议沿用原有分区，将同步内容 4 项、插值与缓冲 4 项、权限与同步时机 3 项分别组合。关闭 3D 物理时没有角色控制器选项，共 10 项。迁移样本可用 [Player.prefab](../Assets/Demos/Simple/Player.prefab)，其中关闭了缩放和父节点同步，两项都与代码初始值不同。

位置与旋转的坐标系、缩放开关会影响[完整状态包](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs)和[差量包](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs)的读写分支。保留原有编辑限制，交叉验证旧版写新版读、新版写旧版读，比较包位数、读完后的位置及还原的状态。覆盖关闭同步、本地坐标、世界坐标、父节点和绝对坐标。

保留 `PurrLock`、缓冲大小下限和各项初始值。分别验证在启用组件前赋值、切换插值时机和更换控制者。检查帧订阅次数、流重置次数、Inspector 修改引发的 RPC 及接收端结果。

## 5　配置推广与迁移检查

[ArenaLobby](../Assets/Demos/Arena/Scenes/ArenaLobby.unity) 和 [WeaponRange](../Assets/Demos/Arena/Scenes/WeaponRange.unity) 都设为每秒 30 次网络 Tick，[SampleScene](../Assets/Demos/Simple/SampleScene.unity) 设为 20 次。三个场景已引用同一份网络规则和可见性规则，但各自保存 Tick 频率。两个值相同的场景，迁移后也应能独立调整。

**沿用 Unity 预制体的继承和局部覆盖。** 组件直接保存分组后的参数。场景中的传输和认证组件仍由各自的管理器引用。现有网络规则、可见性规则、预制体列表和刚体策略资源保持原来的共享关系。

### 配置与运行状态的分工建议

| 组件 | 可按职责组合的参数 | 仍由单个实例持有 |
| --- | --- | --- |
| NetworkManager | 启动选项、Tick 频率与每帧上限、消息发送策略 | 场景里的传输组件和认证组件、当前角色的模块绑定、运行时可见性规则副本 |
| NetworkTransform | 同步内容、插值与缓冲、权限与同步时机 | 当前策略、每个对象的收发历史、回放进度和帧订阅 |
| NetworkRigidbodyBase | 权限与父节点、插值与预测、位置和旋转校正、静止判定与发送阈值 | 物理组件引用、当前校正实例、待处理瞬移和历史快照 |

建议让配置组提供已有参数，行为模块继续负责校验和执行。插值缓冲、历史记录和当前控制权随实例变化，保留独立的生命周期。热路径应避免引入每帧配置复制和额外分配。

### 需保留的行为

- **启动设置。** [NetworkManager.tickRate](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs) 会校验正值，运行中的传输层也会限制修改。配置重组后仍走原有校验。
- **运行时修改。** [NetworkTransform.adaptiveSyncLevel](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs) 的代码赋值仅影响本地实例。对象生成后，在播放模式中通过 Inspector 改动该值会走 RPC。两种入口需要分别验证。
- **实例隔离。** [刚体纠正策略](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.cs) 可以引用配置资产，同时每个刚体独立创建和释放执行实例。保留这种边界，避免一个对象重置时清掉另一个对象的运行状态。

### 迁移验收建议

1. **记录旧值和引用。** 按组件记录字段路径、实际值和预制体覆盖关系。[最小示例场景](../Assets/3rd/PurrNet/Examples/PurrnetMinimalSetup.unity) 缺少部分较新的字段，且其预制体列表引用在当前仓库中未找到相同 GUID 的资源。需在 Unity 中核实迁移前的读取结果，保留既有引用，避免自行替换。
2. **验证新旧格式。** 可用 [Player.prefab 的变换配置](../Assets/Demos/Simple/Player.prefab) 作为独立样本。仓库现有 255 条预制体覆盖路径均为 Unity 内建属性，仍需构造含网络字段覆盖的预制体变体和场景实例。保存后重开，验证值、继承、撤销覆盖和重复迁移。
3. **检查编辑入口。** 核对 [NetworkManagerInspector](../Assets/3rd/PurrNet/Editor/NetworkManagerInspector.cs) 和 [NetworkIdentityInspector](../Assets/3rd/PurrNet/Editor/NetworkIdentityInspector.cs) 的字段路径，同时测试新加组件能否读取 [脚本默认引用](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs.meta)。验证 [旧字段名 `_clientAuth`](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs) 和 [插值时机测试](../Assets/3rd/PurrNet/Tests/NetworkTransformUpdateTests.cs) 中的路径。
4. **保持 PurrDiction 边界。** [PredictionManager](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.cs) 继承 NetworkIdentity，[示例场景](../Assets/3rd/PurrDiction/Examples/SimpleSetup.unity) 还保存 NetworkManager 配置。建议在 PurrNet 一侧保留对这些旧数据的读取能力，验证时不重写 PurrDiction 的代码或资源。
5. **验证实例生命周期。** 检查组件启用前通过代码设置的值、回池后应保留的参数和应清理的临时引用。用两个引用同一规则或策略资源的对象验证运行时状态相互独立。

## 6　运行时同步和物理

- **变换收发。** 在控制权、父节点或观察者变化时比对采样值、接收历史、插值和回放。保留已有收发状态和更新订阅模块。新增抽取须减少跨模块写入。
- **分组发送。** 检查[跟随者脱离与重新加入](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.cs)、组长退出、可见性分叉、确认丢失、重复包及延迟包。比对双向成员关系、各玩家的增量基线、修复包与缓冲区租还次数，避免额外复制整组历史。
- **刚体同步。** 复用[现有的快照、发送与校正模块](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.cs)。分开验证 2D 和 3D、父节点切换、软父级、控制者变更、瞬移与静止恢复。比对逐帧输入和输出，保留[自动插值延迟](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.cs)随 Tick 频率取下限的规则。校正设置和通过网络同步的刚体质量、阻力等物理参数需分别验证。

## 7　整体验收

与主计划中的性能标准和原始基线对照。检查[模块注册入口](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs)和[生成的初始化入口](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs)仍可按名称找到。保持刚体嵌套枚举 [BufferSampleModeKind](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.cs) 的完整类型名，生成的序列化器会引用它。复核最终公开接口、RPC 签名、序列化迁移清单、跨版本包和回调顺序。

每个候选都记录原始问题、修改前后状态写入点、验证依据、性能差异以及采用或保留现状的理由。明细表中只做审查的项目也应给出结论。
