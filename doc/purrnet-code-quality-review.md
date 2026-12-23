# PurrNet 代码质量评审

**结论为需修复。** 在提交 `7bc77e6` 的隔离副本中，仓库原有的 PurrNet PlayMode 测试 **393/393 通过**。另选 9 个边界场景，独立运行两轮，每轮均为 **7 项失败、2 项对照通过**。这 7 项中，2 项建议按 P1 处理，5 项按 P2 处理。优先解决断线后 RPC 等待不结束、重连后收到上一连接的本地消息。

原套件和补测回答的问题不同。补测刻意选取可能出错的输入，其中一项给原用例增加断言。不能据此计算产品故障率，也不能把两批测试简单相加。

[评价标准](./code-quality-standard.md) · [逐例结果](./purrnet-review-7bc77e6/playmode-results.csv) · [仅用于复验的测试补丁](./purrnet-review-7bc77e6/boundary-tests.patch) · [类型统计](./purrnet-review-7bc77e6/runtime-types.csv) · [需复查的方法](./purrnet-review-7bc77e6/flagged-methods.csv)

## 1. 七项可复现的问题

以下编号同时用于评分与复验。级别依据已观察到的后果及恢复难度确定。未确认这些问题由哪次历史提交引入。

### R1 · P1 · 客户端停止后，未完成的 RPC 超过期限仍在等待

**实测。** 在已连接的本地 Host 上，向客户端请求模块登记一条目标为服务器、无应答的请求，0.1 秒超时能正常触发。随后登记 0.2 秒超时的同类请求，立即停止客户端。确认断开后再等待 0.7 秒，任务状态仍为 `WaitingForActivation`。测试从请求登记层进入，未发送真实远端 RPC。

**原因与影响。** [请求模块](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs#L160)停用时仅解绑，离线处理又跳过服务器目标。超时依赖 [FixedUpdate](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs#L516)。普通断线会[注销模块](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.ModuleBindings.cs#L85)，并[清空定时回调](../Assets/3rd/PurrNet/Runtime/Managers/ModulesCollection.cs#L289)。等待者失去正常超时路径，依赖它结束的流程可能一直停住。

**修复与验收。** 普通停机先摘下待处理请求，再逐一失败或取消，防止完成回调重入。保留迁移中的客户端模块时单独处理。验证普通断线、重连、迟到响应与迁移，每条请求只结束一次，新会话不能完成旧请求。

### R2 · P1 · LocalTransport 在重连后投递旧连接的数据

**实测。** 同一传输实例双向各发送值 1，收包前断开并重连，再双向各发送值 2，最后调用一次 `ReceiveMessages`。用正负号区分接收端，预期 `[2, -2]`，两次均收到 `[1, 2, -1, -2]`。只确认传输回调跨会话投递，未证明业务层接受了旧数据，也未将结论扩展至 UDP 或 WebSocket。

**原因与影响。** [两个待收队列](../Assets/3rd/PurrNet/Runtime/Transports/LocalTransport.cs#L67)随组件存在，[断开连接](../Assets/3rd/PurrNet/Runtime/Transports/LocalTransport.cs#L126)没有清空它们，[接收循环](../Assets/3rd/PurrNet/Runtime/Transports/LocalTransport.cs#L175)也不区分连接代次。复用同一组件时，新连接可能收到上一轮的操作。

**修复与验收。** 为断开、停止监听和重连规定同一会话边界。在可能触发重连的回调前隔离旧队列，逐个归还旧缓冲。检查两种方向、回调内重连、连续启停。旧包零投递，新包仅投递一次，池中借出的缓冲均有归还记录。

### R3 · P2 · 广播回调退订自身时，下一位订阅者漏收

**实测。** 依次注册 A、B，A 在收到第一条消息时退订自身。发送两条消息，预期 `A1、B1、B2`，实得 `A1、B2`。日志同时记录了 `BroadcastModule.cs:661` 的索引越界。

[退订逻辑](../Assets/3rd/PurrNet/Runtime/CoreModules/Broadcast/BroadcastModule.cs#L631)直接删除当前列表项，[派发循环](../Assets/3rd/PurrNet/Runtime/CoreModules/Broadcast/BroadcastModule.cs#L649)仍使用旧长度。建议明确定义本轮订阅集合，延迟修改或使用可复用快照。补测退订自身、删除后续项、新增订阅和嵌套派发。另查 [PlayersBroadcaster](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayersBroadcaster.cs#L83) 的实时列表遍历，该路径只做了静态检查。

### R4 · P2 · 生成完成回调抛错后，已处理项被再次派发

**实测。** 放入两个对象，第二次完成回调抛一次异常。保持两者存活，不取消、不重新入队，再刷新两次。预期总共调用 2 次，实际调用 4 次。仓库[已有异常用例](../Assets/3rd/PurrNet/Tests/HierarchySpawnCompletionQueueTests.cs#L457)在抛错后显式取消，覆盖的是另一条恢复路径。

[FlushLocal](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/SpawnCompletionQueue.cs#L87)先交换双缓冲，循环成功结束才清空。抛错留下整批对象，后续交换将它们重新送回待处理队列。生产路径在[触发生成后通知外部订阅者](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L2289)，重复完成可能影响[生成与退场计数](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.SpawnLifecycle.cs#L136)。本次已复现队列重放，未实测最终退场遗漏。

建议分清已完成、抛错和未处理项，隔离单个回调失败。避免简单清空整批而丢掉后续对象。补测首项、中间项和末项抛错，检查其余项不漏发、已完成项不重复、退场后计数归零。

### R5 · P2 · 关闭自适应同步后，缓冲上限可能小于下限

**实测。** 使用实际的策略和插值类，在 30 Hz、关闭自适应、配置最小 11 最大 16 时，有效范围变成 11～10。按每次加入后推进一个 Tick 的顺序，第 11 个样本触发 `ArgumentOutOfRangeException`。30 Hz 配置 1～2、60 Hz 配置 11～16 两个对照均通过 32 个样本。

[初始通道](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.Interpolation.cs#L29)使用两项配置，[应用策略时](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs#L216)只传入下限。[关闭自适应的分支](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransformStrategyState.cs#L37)重新计算上限，导致 [Add](../Assets/3rd/PurrNet/Runtime/Interpolation/Interpolated.cs#L74) 以负数删除元素。测试直接组合策略与通道，未模拟完整远端收包。

建议在一个入口确定配置与 Tick 推导值的优先级，保证 `1 ≤ min ≤ max`。对初次生成、运行时切换和复用使用同一规则，同时验证缓冲有界与延迟可接受。

### R6 · P2 · 运行时移除坐标转换器后，强制同步出现空引用

**实测。** 无父节点的本地控制对象带转换器生成，首次 `ForceSync()` 成功。调用 `SetPositionTransform(null)` 后再次强制同步，在 [BuildTransformData](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs#L768) 抛出 `NullReferenceException`。

[设置入口](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs#L256)修改转换器引用，坐标系标志仍沿用旧值。若支持运行时切换，应同时刷新有效转换器、坐标系、缓存和待发送基线。若仅允许生成前设置，应在入口明确拒绝不支持的操作。复验有值转空、空转有值、父节点变化及默认回退。

### R7 · P2 · 回池后对象已无所有者，远端控制标志仍为真

**实测。** 在[原有重连与复用用例](../Assets/3rd/PurrNet/Tests/NetworkLifecycleIntegrationTests.cs#L121)重新赋权前增加断言。复用后 `owner == null`、`hasConnectedOwner == false` 均成立，但 `HasRemoteController == true`。原用例随即重新赋权，因此正常通过。

[ControlState](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.ControlState.cs#L12)生成时刷新本地控制权，退场只重置生成标记，独立的连接缓存可能保留旧值。[共享发送判断](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.GlobalFanout.cs#L271)会依据该值排除对象。本次证实标志不一致，未测出流量损失或权限错误。

建议从一处读取控制权事实，或在生成和退场时按角色同步缓存。复用后延迟重新赋权，分别确认共享发送资格和后续接管仍正确。

## 2. 按十个维度评分

评分单元按容易出错的关键操作划分。A 为消息派发与断线，B 为生成完成与归属通知，C 为变换同步与回池。每格使用[五级标准](./code-quality-standard.md#scoring)，按已证实的最严重影响定级。三条流程的范围与性能证据不同，分别给分。它们不能代表整个包的平均质量。

| 维度 | 权重 | A 消息与断线 | B 生成与归属 | C 变换与回池 | 评级依据 |
| --- | ---: | :---: | :---: | :---: | --- |
| 功能正确性与可靠性 | 20 | E | C | C | A 的会话隔离与请求终结两项基本约定失效。B 的异常恢复会重放已完成项。C 的可配置边界和运行时切换需要跨入口协调 |
| 架构设计与模块化 | 15 | B | B | B | 程序集依赖方向清楚。A 的停机协调、B 的生成批次恢复、C 的策略参数决策各有可局部收拢的边界 |
| 职责划分与内聚性 | 15 | B | C | C | A 已区分批处理、请求与传输，错误完成策略仍分散。B 的层级入口同时承担生成、观察者与销毁协调。C 的缓冲初始化和策略覆盖各自决策 |
| 状态管理与生命周期 | 10 | D | C | C | A 的请求、队列与订阅列表分别缺少退出或变更规则。B 双缓冲在异常后保留已处理项。C 连接、坐标系派生状态未同步失效 |
| 耦合度与依赖管理 | 10 | C | B | B | A 的静态 RPC 依赖全局管理器、运行角色与生成代码。B 的完成委托可替换，异常契约不清。C 的转换器可注入，切换时机缺少约束 |
| 可读性与复杂度 | 10 | C | C | C | 静态发送、销毁清理和变换解码分别混合多阶段决策。见下节方法级证据 |
| 可维护性与扩展性 | 5 | C | B | C | A 的多种返回类型要求同步维护完成语义。B 可在队列内集中调整已处理项。C 的多个失效入口需保持等价 |
| 可测试性 | 5 | B | B | B | 三条流程均可复用已有夹具。A 需等待实时时钟，B 需另测未取消路径，C 需在重新赋权前增加断言 |
| 性能与资源管理 | 5 | ? | ? | A | A 缺少断线积压与派发负载对照，B 缺少异常恢复时的资源曲线。C 只对下述既有同步压力场景评级 |
| 安全性与健壮性 | 5 | ? | ? | ? | 未执行系统性的权限、并发与故障隔离验证，已有异常另外登记，不推定安全结论 |

| 评价单元 | 适用权重 W | 待验证 U | 已得分 S | 总分区间 | 证据覆盖率 | 处置 |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| A 消息与断线 | 100 | 10 | 47 | 47～57 | 90% | 两项 P1，先修复再复验 |
| B 生成与归属 | 100 | 10 | 61 | 61～71 | 90% | 修正异常恢复，补验证归属回调 |
| C 变换与回池 | 100 | 5 | 65 | 65～70 | 95% | 修正三个状态切换边界，复验性能 |

每维按权重乘以 A/B/C/D/E 对应的 1、0.8、0.6、0.4、0 计分。区间上限含全部待验证权重。A 的正确性按请求终结与会话隔离评判，E 只描述这些受测约定。P 级和预警数不重复扣分。证据覆盖率表示已能评级的权重比例，与代码行覆盖率无关。

### 性能证据的边界

本次重算了[历史 180 组数据](./purrnet-round4-samples.csv)，没有重新运行性能基准。[当时的运行时版本](./purrnet-round4-validation.md#L278) `4072a88` 与本次 `7bc77e6` 的 Runtime 目录 Git 树相同。36 个负载各 5 轮，分别取两版的中位耗时和 P95 的五轮中位数再比较。

20 个变换同步负载中，最大增幅均出现在 1,000 个移动对象、8 名观察者的场景。中位耗时从 1,342.2 增至 1,393.2 微秒（+3.80%），P95 从 1,625.0 增至 1,688.1 微秒（+3.88%），低于[既有复测线](./purrnet-next-optimization-plan.md)的 5% 和 10%。这组证据只支持相应负载下的相对性能。它没有覆盖 R7 重新赋权前的短暂窗口，也无法保证其他设备上的绝对帧预算。

## 3. 大类、变量与复杂度

**最值得关注的是同一条规则有几个写入口。** `LocalTransport` 仅有 4 个直接实例字段，`SpawnCompletionQueue` 有 10 个，两者均低于字段预警值，却分别复现 R2、R4。`BitPacker` 有 1,141 行、仅 5 个字段，[此前抽取游标的原型](./purrnet-round4-validation.md#L56)还出现耗时回退。建议首先按状态失效和失败恢复问题安排改动。

### 量化分析

限定 Runtime，类型统计按顶层非静态类 228 个，方法统计按所有层次、含静态类型及结构体的 5,513 个有实现的普通方法。各项超线会重叠。

| 指标 | 本次结果 | 解读 |
| --- | --- | --- |
| 类型 LOC | >500 行 27 个，其中 >1,000 行 11 个 | 合并分文件声明后统计 |
| 方法数 NOM | >30 个方法的类 35 个 | 公开转发与业务决策需分开看 |
| 实例字段 NOF | >20 个字段的类 7 个 | 与 >500 行合并去重后共 28 个类 |
| 继承深度 DIT | >4 层的类 30 个 | 包含引擎基类，不能据此要求取消继承 |
| 类型耦合度 CBO | >10 个依赖的类 64 个 | 仅统计 Runtime 内其他源类型，含嵌套类型 |
| 内聚度 | 69 个类出现多个方法组 | 采用下述连通分组近似值，需人工排除转发与工具方法 |
| 方法长度 | >60 行 93 个 | 含方法内空行、注释及签名 |
| 圈复杂度 CC | >10 的方法 207 个 | 大型平面分派和深层业务嵌套需区别处置 |
| 认知复杂度近似值 Flow | >15 的方法 142 个 | 本地简化规则，不能直接与其他扫描器分数比较 |
| 参数个数 | >5 个的方法 111 个 | 关注相邻同类型参数和含义不明的布尔参数 |
| 控制流嵌套 | >3 层的方法 41 个 | 五项方法预警合并去重，共 316 个方法 |
| 重复率 | 1,495 / 76,715 行，约 1.95% | 按严格匹配，改名或改变行布局后不再命中，不能排除语义重复 |

### 典型类的取舍

| 类型 | 分文件声明 | 行数 | 字段（含显式序列化） | 方法 | CBO | 建议 |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| [HierarchyV2](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L2271) | 3 | 2,583 | 25（0） | 99 | 63 | 先修完成队列。保留生成、消息刷新和观察者通知顺序 |
| [NetworkIdentity](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs) | 8 | 2,052 | 25（11） | 159 | 67 | 核对 Host 双角色生成计数和派生类的所有权缓存，防止同一事实重复维护 |
| [NetworkRigidbodyBase](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.cs#L586) | 6 | 2,013 | 19（9） | 147 | 45 | 把纠偏判定做成可独立验证的计算，保留物理应用顺序。未发现必须整体拆分的证据 |
| [NetworkManager](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs) | 11 | 1,770 | 33（15） | 134 | 88 | 配置占 15 个字段。审查普通断线、保留客户端与迁移三种停机契约 |
| [PurrTransport](../Assets/3rd/PurrNet/Runtime/Transports/PurrTransport.cs) | 6 | 1,650 | 31（12） | 94 | 51 | 区分配置、端点与在线状态。R2 只涉及 LocalTransport |
| [NetworkTransformModule](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.cs) | 10 | 1,464 | 21（0） | 59 | 55 | 保留槽位和确认窗口的共同约束，补基线失效入口的等价测试 |
| [NetworkTransform](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs) | 6 | 1,384 | 26（3） | 99 | 53 | 优先修 R5～R7，收拢配置推导与失效规则 |

### 复杂度高的方法，处理顺序不同

- [RPCModule.SendStaticRPC](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCModule.cs#L203) 为 154 行、CC 42、嵌套 7 层。为 Host、服务端、客户端与不同目标组合建立路由表测试，先分离无副作用的选路决策，保留发包和统计顺序。
- [HierarchyV2.CleanupDestroyedIdentity](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L2782) 为 105 行、CC 33。先列出注销、回调与资源归还的先后约束，用重复销毁和回调重入验证。
- [接收端 Decode](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.Receiver.cs#L51) 为 156 行、CC 42。可分离记录解析与失效判断，保留未提交时恢复确认窗口、归还租借列表的统一出口。
- [动画 Apply 与 Serialize](../Assets/3rd/PurrNet/Runtime/Components/NetworkAnimator/NetAnimatorAction.cs#L1043) 的 CC 都是 53，嵌套仅 1 层。优先验证动作种类与读写映射完整性，避免为压低复杂度增加多层转发。

## 4. 架构与维护性补查

**值得保留的设计**

- 解析包内 25 份程序集定义，按名称和 GUID 解析到 32 条包内显式依赖，拓扑排序覆盖 25 个节点，未见声明环。[运行时](../Assets/3rd/PurrNet/Runtime/PurrNet.Runtime.asmdef)不反向依赖编辑器。此结果不包含反射、静态全局对象或运行时注册形成的耦合。
- [TransportBinding](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.TransportBinding.cs#L17)保存订阅时实际使用的传输实例，解绑时使用同一实例。[切换传输与保留客户端](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.cs#L607)、[旧连接延迟断开](../Assets/3rd/PurrNet/Tests/PlayersManagerReconnectTests.cs#L103)在本次原套件中通过。该做法值得复用于请求与连接的绑定。
- [NTSendSlots](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NTSendSlots.cs#L37)统一扩展同槽位数组，维护自适应样本引用计数。[旧确认与槽位复用用例](../Assets/3rd/PurrNet/Tests/NetworkTransformSlotLifecycleTests.cs#L160)通过。拆开这些数组反而会增加同步更新点。

**以下是静态审查线索，未计入七项补测失败。**

| 位置 | 观察与风险 | 下一步验证 |
| --- | --- | --- |
| [场景重新加载](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/GlobalOwnershipModule.cs#L280) | 直接枚举[可变归属集合](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/SceneOwnership.cs#L50)并回调业务代码。[玩家重新加入](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/GlobalOwnershipModule.cs#L338)则先复制集合。两处重入语义不同 | 在第一个重连通知内赋予另一对象所有权，检查剩余对象和场景结束通知是否照常执行 |
| [无返回值任务](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs#L658)与[泛型任务](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs#L823) | 处理器抛错时，前者记录日志并发空响应，后者只记录日志。调用方看到的完成语义可能不同 | 使用相同的异步异常分别测试两种签名，先约定传输确认与业务成功各自的含义 |
| [编辑器设置](../Assets/3rd/PurrNet/Editor/Settings/PurrNetSettings.cs#L24)与[代码生成器](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs#L5772) | 前者反序列化 JSON，后者手工截取同一配置中的路径。转义字符和缺省值可能导致路径分歧 | 对同一份含转义、空值及自定义目录的配置，比较实际读取路径。可复用[已有设置读取入口](../Assets/3rd/PurrNet/Codegen/CodegenSettings.cs#L17) |

## 5. 修复顺序与验收

| 顺序 | 建议修改的最小范围 | 通过条件 | 需要防止的回归 |
| --- | --- | --- | --- |
| 1 | R1 请求模块终结逻辑，R2 本地传输会话队列，分开修改 | 两个故障用例转绿。补充请求只完成一次、回调内重连、双向旧消息丢弃和缓冲归还断言 | 迁移保留的请求被误取消，新会话的包被清空 |
| 2 | R3 广播派发，R4 生成完成队列 | 首轮 A 与 B 各收到一次，次轮只有 B。一个生成回调失败时既不重放也不遗漏其他对象 | 嵌套派发、订阅顺序、热路径分配、Host 双端生成次数 |
| 3 | R5 缓冲策略，R6 坐标系切换，R7 复用时控制权刷新 | 三个故障场景与两个对照全部通过。新增真正收包与延迟赋权场景 | 旧确认误用、可见跳变、带宽和尾延迟上升 |
| 4 | 再评估大类和静态线索 | 比较同一需求所改位置、跨类写入点、重复清理路径及测试准备成本。给出采用或保留理由 | 为降低指标而增加转发层、破坏回调与发包顺序 |

按可独立验证的改动逐项复验，最终在不带补丁的副本重跑原套件，并在带补丁的副本重跑边界场景。遇到原有行为回退或性能超出约定时，先定位并撤回对应改动。负责人和交付日期由维护团队安排。

## 6. 范围、证据与复验方法

**版本与覆盖。** 评审对象为 `Assets/3rd/PurrNet`，包清单为 1.27.0，以仓库提交 `7bc77e68602881b9fbbc3098b3da3c16422e6d2c` 为准。仅评估该副本，不向其他版本外推。

| 层次 | 实际覆盖 | 限制 |
| --- | --- | --- |
| 包结构 | 789 份 C# 文件按目录清点，25/25 份程序集定义检查内部依赖 | 未逐行人工审阅全包 |
| Runtime | 500/500 份 C# 文件做语法和语义统计。人工重点审查消息、生成归属与变换复用 3 条流程 | 只采用当前 Editor 的条件编译路径。没有把静态扫描覆盖率作为测试覆盖率 |
| Tests | 75/75 份测试源文件与副本逐文件校验。原 `PurrNet.PlayModeTests` 393 项通过，无跳过 | 未采集行覆盖率与分支覆盖率。隔离工程额外的预测探针未纳入 |
| 其余 214 份 | Editor 74、Codegen 25、Essentials 78、Addons 30、Tools 3、Externals 3、Examples 1 | 抽查设置读取、生成和依赖边界。未单独评价所有插件、外部库及示例 |
| 运行环境 | Windows，Unity 2022.3.62f3，隔离副本启用 2D、3D、动画，使用本地传输和模拟连接 | 未覆盖真实公网、跨设备、WebGL、各第三方传输服务或独立安全评估。游戏业务和 PurrDiction 不在评分范围内 |

**测试复验。** 本次对照使用独立 Unity 工程。Runtime、Tests、Codegen 的 C# 源码和程序集定义与提交一致，完整编辑器扩展和部分插件未装入隔离工程。主工作区的生产代码与测试保持原样。

1. 在未加补丁的隔离工程运行 PlayMode，程序集选择 `PurrNet.PlayModeTests`。结果表中的 `baseline2` 是原套件成功运行记录。首次启动在解析本地包时退出，未执行测试，补齐进程环境后成功。
2. 仅在一次性副本应用[补丁](./purrnet-review-7bc77e6/boundary-tests.patch)。它在 3 个夹具中新增共 8 个参数展开后的场景，并给第 4 个夹具的原用例增加 2 条断言。没有更改运行时代码。
3. 选择名称包含 `ReviewProbe` 的用例及 `ServerHandsOffReconnectsAndRespawnsTheSameTransformBeforeShutdown`，分两次启动运行。结果表的 `boundary` 和 `repeat` 分别记录两次结果。断言失败时查看 Diagnosis 列。R3 可另查 Unity 日志中的 `BroadcastModule.TriggerCallback`。

**度量口径。** 使用 Roslyn 5.9、C# 9 和隔离工程的 `PurrNet.Runtime.rsp` 定义与引用，500 个语法树语义编译诊断无错误。CSV 中 Source 为 Runtime 下的相对路径与行号，分文件类型指向按路径排序后的首份声明。

- 类型表共 887 行，含类、结构体、接口及嵌套类型，不含枚举和委托。筛选 `Category = Class` 对应 228 个顶层非静态类。LOC 为直接成员占用物理行的并集，含成员内部空行和注释，不计嵌套类型。Fields 不含静态、常量、自动属性后备字段与事件。Serialized 只统计显式序列化标注，不等于全部可序列化字段。
- CBO 统计同一编译内显式引用的其他类型及成员的声明类型，按类型原定义去重。DIT 从直接基类计数，不含 `System.Object`。Groups 按实例方法共享字段、属性或调用关系形成的连通分组估算，未把构造器、静态方法及访问器作为独立节点。
- 方法表只导出超出任一预警值的 316 个方法。CC 以 1 为起点，分支、循环、非默认分派、捕获、条件表达式、短路与空合并运算各加 1。Depth 将连续的 else-if 视为同层。Flow 按控制结构及其嵌套层数累加，另计 else、else-if、连续逻辑运算段和 goto，不含局部函数及匿名函数体。该项是简化估算。
- 重复率对有效语法标记按起始行分组，剔除空行、注释和未启用分支。滑动窗口为连续 10 个有效行且至少 60 个标记，内容和分行完全相同才算重复。命中行按文件和行号去重。
