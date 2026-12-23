# PurrNet 第四轮架构优化计划

让维护者排查一次对象退出、控制权交接或回池时，能迅速找到谁持有状态、谁能修改它、失败后由谁清理。优先用组合减少核心类直接管理的状态和跨模块写入。

## 已确定的范围

- **全部 22 个类逐一重新设计并验证。** 以提交 `098fe5f` 的清单为准。每类都要制作可运行原型，与原实现比较后决定是否采用。
- 仅优化 PurrNet。保持原有功能、网络包格式、RPC 和生命周期回调顺序。仓库内的 PurrDiction 和业务代码无需修改。
- **优先新架构，放弃外部旧项目的兼容性要求。** 允许调整组件内分组配置的存储结构。保留仓库内共享资源、有效配置值和覆盖关系。
- **允许有条件地重设公开 C# 接口。** 需要明确的架构收益，且仓库内的全部适配都能在 PurrNet 内完成。外部项目可能需要修改源码。
- 先验证行为，再评估可读性和性能。沿用[整体重构计划](./purrnet-state-refactoring-plan.md)的复测标准，放弃持续显著降低性能的拆分。
- 由独立 Agent 复核。资源允许时可以并行，性能测量单独运行。Usage 剩余保持在 50% 及以上。
- 每个阶段交付后，更新 `doc` 下的整体计划，记录完成情况、验收证据与尚未验证的范围。

## 现有基线

[第三轮验收记录](./purrnet-stage-validation.md)显示，运行时仍有 14 个类的直接成员达到 1,000 行，17 个类有至少 20 个实例字段，两项都达到的有 9 个。上轮 281 项 PlayMode 测试通过。后续比较继续区分运行时状态和 Unity 序列化字段。

## 第四轮分阶段实施计划

**阶段 0 至 8 已完成本地验收。** 逐类验证 22/22，采用 20，BitPacker 与 HierarchyV2 保留原实现。ByteData.Duplicate 的切片偏移已单独修复。见[组合复验与未测范围](./purrnet-round4-validation.md#阶段-8-组合复验)、[分组配置路径](./purrnet-round4-validation.md#配置路径对照)和[逐类结果](./purrnet-round4-validation.md#22-个目标类的最终复查)。

先用资源索引和统计计时验证组合能否减少跨类写入，再稳定底层编码、传输和管理器。这样排查对象回池或控制权交接时，可以分别核对消息、连接和身份状态。各阶段按表中顺序验证，回退只涉及出错的改动和依赖它的后续改动。

| 阶段 | 原型与实施顺序 | 交付结果与关键验收 | 可独立回退的范围 |
| --- | --- | --- | --- |
| 0 建立对照（已完成） | 无生产代码改动 | 固定 `098fe5f`、Unity 版本、编译符号、资源副本和输入。重跑全套测试，保存逐观察者消息、事件顺序及性能波动。先复现下文三项回归用例。 | 测试或数据不能稳定复现时先修正对照，暂缓受影响的原型。 |
| 1 资源与统计（已采用 2/2） | `NetworkAssets`、`StatisticsManager` 可并行 | 用重复 ID 和资源重载验证索引一致性。另测 Host 两种启动顺序、采样窗口和恢复计时。先评估运行时组合，再单独试验资源生成配置。 | 索引、生成配置和采样计时分开验证。配置失败可保留已通过的索引。 |
| 2 编码与消息（已采用 3/4） | 先 `BitPacker`，再分两路验证 `DeltaModule` 和 `RPCBatch` → `RPCModule` | 用新旧读写器交叉读写相同输入。检查非对齐边界、槽位复用、批次重入和同帧发送。拆分后仍须经过真实批次，保留[本地嵌套投递断言](../Assets/3rd/PurrNet/Tests/RPCBatchDeliveryTests.cs#L150)。 | 游标、差量索引可分别撤回。批次布局若影响调度，先撤调度再撤布局。 |
| 3 传输（已采用 3/3） | `UDPTransport`、`WebTransport` 分别验证，再做 `PurrTransport` | 用本地双端核对连接查询、重复关闭、超时与回调内重连。核对 [PurrTransport 使用的通道映射](../Assets/3rd/PurrNet/Runtime/Transports/PurrTransport.cs#L1621)、短帧和认证次序。复跑统计订阅。 | 按传输实现分别撤回。共用通道映射有差异时先恢复映射并重测依赖方。 |
| 4 管理器与玩家（已采用 3/3） | `RawNetManager`、`NetworkManager` 分开验证，再做 `PlayersManager` | 区分两种管理器各自的订阅与 Tick 规则。覆盖离线换层、[监听失败后晋升](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.cs#L448)、旧连接迟到和凭据恢复。复跑阶段 1 的统计与阶段 2 的同帧发送。 | 分别恢复精简管理器绑定、完整管理器绑定或玩家索引。保留通过验证的传输实现。 |
| 5 身份、退场与归属（已采用 2/3） | `NetworkIdentity` → `HierarchyV2` → `GlobalOwnershipModule`，串行 | 每步复跑回池、退场和异常重试。核对[授权和转移在首次回调前更新整批索引，移除按对象处理](../Assets/3rd/PurrNet/Tests/NetworkIdentityOwnershipTests.cs#L240)。核对生成后的模块编号、空槽和派生回调。 | 身份状态、退场通知和待处理归属请求分别留存对照点。联动异常按依赖逆序撤回。 |
| 6 变换同步（已采用 3/3） | `NTUnreliableSendStream` → `NetworkTransformModule` → `NetworkTransform`，串行 | 已核对[双端退场、晋升和迟到确认](../Assets/3rd/PurrNet/Tests/NetworkTransformRegistrationTests.cs#L42)。已验证交接、丢包修复、样本归还和逐观察者消息。组件配置和仓库预制体已同步迁移。 | 配置与运行时交接分开验证。槽位、数组和确认窗口若互相依赖，按相反顺序恢复到最近通过点。 |
| 7 物理与动画（已采用 4/4） | 两路分别为 `NetworkRigidbodyBase` → `RollbackModule` 和 `NetworkBones` → `NetworkAnimator` | 已验证 2D、3D 校正与恢复，回滚命中次序与去重，骨骼重建、动画触发与控制器替换。合并后复跑父子关系变化、控制权转移和回池重生。 | 刚体配置和校正分别回退。回滚索引、骨骼缓冲、动画动作队列各自保留独立对照。 |
| 8 综合复验（已完成本地验收） | 全部 22 类 | PlayMode 395/395。已核对配置、程序集、编译组合、完整消息与性能。隔离预测探针检查同帧批次与补帧后的一次校正。 | 跨进程对照使用本地文件交换。公网中继、真实 WebRTC、浏览器及 IL2CPP 运行仍未验证。 |

### 阶段 0 先固定哪些行为

使用[项目指定的 Unity 版本](../ProjectSettings/ProjectVersion.txt#L1)在隔离工程运行。上轮 281 项通过是历史记录。先记录本轮基线实际通过、失败和跳过的用例，再对原版和候选版运行同一批新增用例。

| 回归用例 | 操作与必须保留的行为 |
| --- | --- |
| [回池订阅](../Assets/3rd/PurrNet/Tests/NetworkIdentitySubscriptionTests.cs#L321) | 触发玩家和场景回调，回池后再次触发，复用后再触发。旧对象不再响应，新生命周期每次只响应一次。另测回调内回池并立即复用。 |
| [重复订阅](../Assets/3rd/PurrNet/Tests/NetworkIdentitySubscriptionTests.cs#L126) | 同一 Tick 多次更新可见性，只保留一次临时注册。刷新前回池、单端退出和重生后核对两端回调次数。广播接口的重复订阅和单次退订按各自原行为验证。 |
| [发送异常重试](../Assets/3rd/PurrNet/Tests/HierarchySpawnCompletionQueueTests.cs#L189) | 让生成完成通知的中间组发送失败，回调内追加新任务。已成功组不重发，失败和未发送组保留原接收者并先于新任务重试。再检查撤销、清理和临时列表归还次数。 |

**补测安排。** 阶段 0 先建立通用输入和记录方式。资源扫描、UDP 与 Web 传输、精简管理器、回滚和骨骼同步各补直接用例。位流补边界测试，差量补旧确认与槽位复用。具体用例最迟在对应类改动前先跑原实现。私有布局改变时可调整测试接入点，保留外部可观察结果的断言。

### Agent 分工与交付

| 角色 | 负责的工作 | 并行边界 |
| --- | --- | --- |
| 主 Agent | 固定基线，负责阶段 5、6 的串行改动，统一集成、执行对照、更新两份计划。 | 同一文件、场景或预制体只交给一个 Agent 修改。代码生成和配置迁移串行执行。 |
| 实现 Agent A、B | 表中可并行的两路分别交给 A、B，各自负责原型和测试。串行阶段可并行准备下一项用例或梳理调用关系。 | 不同时改同一条状态写入路径。分别对照上一个通过点后再集成。资源不足时缩减并行度。 |
| 独立品控 Agent | 独立复查差异、异常和重入路径、资源改动、公开接口、性能样本及遗漏的场景。 | 不编写被审查的实现。结论列出证据和未验证项，发现行为差异时阻止采用。 |

**逐类判断是否采用。** 先记录状态的创建者、写入者、清理时机和失败恢复方式，再做一个能运行的组合原型。分开比较宿主类和新协作者，记录直接字段、序列化字段、跨类写入点、重复清理分支和新增对象分配。仅把多组可变字段搬进一个公共容器的方案不予采用。

**复查仍然庞大的类。** 每阶段合并所有 partial 重新统计，也检查新增协作者。对仍达 1,000 行或 20 个实例字段的类，标出剩余职责和共享写入点。若还有可独立创建、清理和验证的状态，继续做下一项小范围原型。若状态必须在同一时刻更新、拆分只增加转发或实测性能超线，记录保留理由。行数和字段数用来发现问题，验收看职责和实际行为。

**回退与续做。** 每个可独立验证的改动保留可重现的版本、输入和结果。若放弃原型，沿用通过验证的原实现继续下游工作。涉及序列化时先恢复本批资源，再撤回对应读取逻辑、编辑器和字段映射，重新打开副本核验。每批开始、增加并行任务和长耗时验证前检查 Usage。预计会触及 50% 下限时提前停止，记录通过点、未验证的类、待跑用例和下一步。

### 各阶段怎样复验和更新进度

1. **功能与协议。** 先跑受影响用例，阶段交付前跑完整 PlayMode 测试。对比生成后的接口、序列化字段、模块顺序与 RPC，逐项解释允许的变更。固定对象 ID、发送时机和丢包输入，按 Tick、接收者、频道、顺序及完整字节比较消息，避免[不同进程选择不同对象](./purrnet-stage-validation.md#L90)。涉及配置时执行下文的资源检查。阶段 2、4、8 均需检查 PurrDiction 同帧发送，无法执行时标为待验证。每阶段确认 PurrDiction 零改写。
2. **构建与运行。** 变更条件编译路径时立即检查对应配置，阶段 8 覆盖[上轮编译组合](./purrnet-stage-validation.md#L32)，包括精简版、WebGL、模拟网络、Addressables 开关和禁用动画。分别报告编译、本地模拟、跨进程实测和真实 WebRTC 协商。关键运行环境缺失时，相关原型保留为待验证。
3. **性能。** 固定设备、构建后端、场景和输入，单独交替测量 `098fe5f`、上一通过点和候选版。适用的同步路径按 100 和 1,000 个对象分别配 1 和 8 个观察者，覆盖静止、移动、集中回池和丢包恢复。每种负载测 5 组，每组预热 300 Tick、采样 3,000 Tick。记录中位耗时、P95、稳态分配、池占用峰值和逐观察者包数与字节数。索引重建、资源加载等按相同数据量单独计时。按下表阈值复测，避免多次小幅回退累积。
4. **阶段记录。** 每次交付在[整体重构计划](./purrnet-state-refactoring-plan.md)增加或更新第四轮进度，保留前三轮结论。同步更新本文进度和逐类结论，列出版本、字段及写入点变化、接口差异、功能和性能证据、品控结果、回退理由与未测范围。

**完成条件。** 22 个类均有原型实测记录，采用数与验证后保留原实现数之和为 22，待验证为 0。所有采用项须通过组合复验与独立品控。缺少关键结果时只报告已交付部分。

## 每类怎样验收

**每类至少验证一个可运行的替代实现。** 同一流程可以共用测试场景，每个类仍要能单独说明哪项职责被移交、哪些写入点减少、结果怎样验证。无论采用还是放弃原型，都保留证据和理由。只有静态审查、缺少关键运行条件或尚未验证的类，继续列为待验证。

| 判断依据 | 对照内容 |
| --- | --- |
| 正确性 | 在 `098fe5f`、上一通过点和原型上，用相同输入记录状态、事件顺序、异常恢复和资源归还。涉及网络时核对目标、顺序和完整消息，涉及资源时核对读值、覆盖和共享关系。行为变化阻止合入。 |
| 公开接口 | 逐类记录旧签名、新签名、架构收益、受影响的调用方及验证结果。无法确认仓库内全部依赖时保留原接口。 |
| 可读性 | 合并所有 partial 后比较职责、跨类写入点、重复清理逻辑和追踪一条流程需阅读的位置。分列显式序列化字段和其余实例字段。仅移动文件或增加转发不计作收益。 |
| 性能 | 对受影响的路径交替测量。沿用原计划，中位耗时增加超过 5% 或 P95 增加超过 10%，且差异超出基线波动时复测。复测仍超线或新增持续分配则放弃该原型。 |
| 结论 | 逐类记录采用原型、验证后保留原实现或待验证。独立品控核对结果。每次阶段交付分别列出已验证、实际采用和待验证的类数。 |

## 22 个类的原型设计提案

下列六组按业务关联划分，便于追踪跨类写入。表内为原始提案和基线规模，采纳情况见[逐阶段验收记录](./purrnet-round4-validation.md)。成员行数按合并全部 partial 后的直接成员统计，实例字段数包含显式序列化字段。

### 对象退出与所有权

| 类 | 成员行数 / 实例字段 | 原型拟承担的职责 | 关键对照 |
| --- | ---: | --- | --- |
| [HierarchyV2](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L1491) | 2,583 / 25 | 将待派发通知的撤销和移除回调交给同一组件，各入口保留发包决策。 | 比较可见性丢失、手动移除、销毁和异步取消的回调与退场顺序。 |
| [NetworkIdentity](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L1216) | 2,196 / 27 | 组合早期生成标志和生成计数，保留双端身份与模块注册表的现有职责。 | 比较 Host 单端退场、晋升、再次生成及回池时标志、订阅和回调次数。 |
| [GlobalOwnershipModule](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/GlobalOwnershipModule.cs#L953) | 1,018 / 11 | 将等待对象生成的归属请求交给独立队列，与待发送的归属变化分开。 | 核对超时、请求上限、对象迟到时的处理和整批通知顺序。 |

### 控制权交接与变换同步

| 类 | 成员行数 / 实例字段 | 原型拟承担的职责 | 关键对照 |
| --- | ---: | --- | --- |
| [NetworkTransform](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs#L369) | 1,475 / 36 | 组合控制权缓存与交接操作，协调已有的发送、接收和回放状态。 | 覆盖接管、断线、重连和迟到包，比较姿态、代次和历史。 |
| [NetworkTransformModule](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.cs#L1097) | 1,574 / 23 | 让注册表统一维护对象列表、槽位和空闲索引。保留现有发送组与确认处理。 | 比较 Host 单端退出、跟随者拆组、旧确认和槽位复用时的逐观察者消息。 |
| [NTUnreliableSendStream](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformUnreliable.cs#L295) | 97 / 23 | 统一处理同一槽位上多组数组的扩容、重置和释放，继续使用连续数组。 | 核对自适应样本引用计数、发送基线和确认窗口，检查每 Tick 分配。 |

### 消息编码与派发

| 类 | 成员行数 / 实例字段 | 原型拟承担的职责 | 关键对照 |
| --- | ---: | --- | --- |
| [RPCBatch](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCBatch.cs#L241) | 1,040 / 24 | 组合共享组成员、反向索引和空闲栈的更新操作。 | 比较最后两名成员拆组、分频道刷新、嵌套本地投递和归还次数。 |
| [RPCModule](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCModule.cs#L112) | 1,092 / 10 | 将普通和即时批次的调度、刷新标志和重入保护交给同一组件，复用重放缓存。 | 核对强制发送次数、重放次序、转服清空与停机释放的差异。 |
| [DeltaModule](../Assets/3rd/PurrNet/Runtime/CoreModules/DeltaModule/DeltaModule.cs#L312) | 1,018 / 21 | 集中管理玩家槽位、发送键索引和最近访问缓存。 | 旧确认不得作用于新玩家。比较离线、槽位复用、停机时的遍历与清理。 |
| [BitPacker](../Assets/3rd/PurrNet/Runtime/BitPacker/BitPacker.cs#L155) | 1,141 / 5 | 把游标与读区间检查组合成内联值类型，缓冲区的租借与归还留在原类。 | 对照非零偏移、非字节对齐、越界异常、释放外部引用和逐位读写耗时。 |

### 刚体、骨骼、动画与回滚

| 类 | 成员行数 / 实例字段 | 原型拟承担的职责 | 关键对照 |
| --- | ---: | --- | --- |
| [NetworkRigidbodyBase](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.cs#L715) | 2,104 / 36 | 扩展已有校正状态，收拢静止纠偏和旋转恢复的计时与判定。 | 对照 2D、3D 临界值、瞬移和策略回调，核对重置后仍需保留的状态。 |
| [RollbackModule](../Assets/3rd/PurrNet/Runtime/CoreModules/ColliderRollback/RollbackModule.cs#L237) | 1,640 / 15 | 分别组合两种物理系统的碰撞体、历史和边界索引，保留共享去重。 | 比较中间项失效、重复注册、同 Tick 去重、历史命中顺序和分配。 |
| [NetworkBones](../Assets/3rd/PurrNet/Runtime/Components/NetworkBones/NetworkBones.cs#L64) | 491 / 22 | 组合骨骼顺序、骨骼信息和三组插值数组的装配与释放。 | 核对额外骨骼去重、重生、启停定位、分片及警告次数。 |
| [NetworkAnimator](../Assets/3rd/PurrNet/Runtime/Components/NetworkAnimator/NetworkAnimatorLogic.cs#L276) | 1,298 / 11 | 组合池化动作队列与批末去重，保留公开动画转发方法。 | 核对同键交错、触发器顺序、控制器切换及清池时机。 |

### 连接、玩家与传输

| 类 | 成员行数 / 实例字段 | 原型拟承担的职责 | 关键对照 |
| --- | ---: | --- | --- |
| [NetworkManager](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L345) | 1,814 / 35 | 集中管理传输层的四个事件绑定、解绑和外部更新回调。 | 核对初始化前赋值、离线换层、旧订阅解除、保留客户端和晋升限制。 |
| [RawNetManager](../Assets/3rd/PurrNet/Runtime/Managers/RawNetManager.cs#L319) | 398 / 20 | 按端组合 Tick、广播绑定和清理标志，保持原有订阅语义。 | 核对重复订阅、单次退订、双端 Tick、Host 网络推进次数与清理顺序。 |
| [PlayersManager](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayersManager.cs#L121) | 629 / 20 | 将重连凭据的四张双向映射交给同一索引管理，在线名单独立维护。 | 比较重连恢复、转服、旧连接迟到和玩家 ID 复用。 |
| [PurrTransport](../Assets/3rd/PurrNet/Runtime/Transports/PurrTransport.cs#L1768) | 1,688 / 32 | 组合 Pipe 模式、认证 ID 与帧解析，复用已有的会话与中继组件。 | 检查短帧、认证完成通知、主动关闭和被动断开。真实 WebRTC 协商单列结果。 |
| [UDPTransport](../Assets/3rd/PurrNet/Runtime/Transports/UDPTransport.cs#L354) | 555 / 20 | 统一管理服务端连接列表、Peer 双向索引和编号。 | 比较连接和断线回调内查询、迟到事件、重新监听与两种更新方式。 |
| [WebTransport](../Assets/3rd/PurrNet/Runtime/Transports/WebTransport.cs#L214) | 457 / 22 | 组合客户端收包计时、超时和主动关闭状态，两端共用心跳时钟。 | 检查心跳仅续期、主动关闭与超时同时发生、回调内重连和断线原因消费。 |

### 资源与统计

| 类 | 成员行数 / 实例字段 | 原型拟承担的职责 | 关键对照 |
| --- | ---: | --- | --- |
| [NetworkAssets](../Assets/3rd/PurrNet/Runtime/Components/NetworkAssets/NetworkAssets.cs#L57) | 490 / 22 | 将 7 张运行时查询表及告警去重交给同一索引组件，保留烘焙资源。 | 比较刷新与重载、同名歧义、重复 ID、告警次数和外部持有的只读视图。 |
| [StatisticsManager](../Assets/3rd/PurrNet/Runtime/Managers/StatisticsManager.cs#L226) | 499 / 31 | 组合按连接维护的采样计时，保留估计器与原有订阅时机。 | 对照 Host 两种启动顺序、单端退出、低 Tick 和超时恢复时的统计与事件。 |

## 两条需要先固定行为的流程

**观察者退出。** [失去可见性](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L1491)与[手动移除](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L2666)都涉及取消待派发通知、触发身份回调和通知层级，但执行次序有差异。

| 情况 | 现有顺序 | 需要比较的结果 |
| --- | --- | --- |
| 失去可见性，玩家仍在场景中 | 对符合条件的对象触发移除通知，按需刷新 RPC，随后发送退场消息。 | 回调顺序、静默和未确认对象过滤、发包次数。 |
| 手动移除并取消异步生成 | 先对取消的根对象发送退场消息，再通知已确认移除的对象。 | 根对象与子对象是否重复通知、临时列表是否只归还一次。 |

实际试验中，共用观察者移除通知的原型未通过性能复测，已保留原入口和 AsyncObserverTracker。详见[阶段 5 记录](./purrnet-round4-validation.md#阶段-5-综合结论)。

**控制权交接。** [定向状态](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs#L614)在控制端也可能更新接收代次，同时保留当前姿态。[不可靠状态](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs#L1428)遇到控制端会直接跳过。已验证接管、断线、恢复、迟到包、代次及历史，见[连续回归](../Assets/3rd/PurrNet/Tests/NetworkLifecycleIntegrationTests.cs)。

## 新配置如何保留仓库内的行为

外部旧项目可以自行适配。第四轮允许重新设计组件内的序列化结构，无需为仓库外的旧资源保留所有历史字段路径或提供通用迁移器。仓库内保留现有共享资源、脚本 GUID、有效配置值及预制体变体和场景实例的覆盖关系。PurrDiction 的代码和资源只读。

### 分组配置提案

- **NetworkTransform** 按同步通道、插值与缓冲、控制权与发送时机分组。每个设置只有一个可写来源。保留代码设置 `adaptiveSyncLevel` 与运行时 Inspector 编辑各自的同步行为。
- **NetworkRigidbodyBase** 的 36 个实例字段中有 26 个显式序列化字段。将校正和恢复配置与运行时计时分开。用两个刚体引用同一策略资产，只切换其中一个的策略和控制权，检查另一对象的配置与状态。分别覆盖 2D 和 3D。

### 迁移与验收提案

| 检查对象 | 原型必须证明的结果 |
| --- | --- |
| 仓库内的 PurrNet 配置 | [Player.prefab](../Assets/Demos/Simple/Player.prefab#L63) 的缩放和父节点同步均关闭，插值掩码为 255。[上轮试验](./purrnet-refactoring-results.md#配置兼容性决定)中未迁移的副本变为两项开启、掩码 7。本轮已同步迁移并验证 15 组取值与覆盖记录，详见[配置路径对照](./purrnet-round4-validation.md#配置路径对照)。 |
| PurrDiction 只读场景 | [SimpleSetup](../Assets/3rd/PurrDiction/Examples/SimpleSetup.unity#L786) 直接保存 NetworkManager、WebTransport、UDPTransport、StatisticsManager 和 PurrTransport 配置。逐组件对照 30 Hz、传输引用、端口 5001 和 8800 等值。另查 [PredictionManager](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.cs#L21) 继承的 [NetworkIdentity 字段](../Assets/3rd/PurrDiction/Examples/SimpleSetup.unity#L649)。对仍需读取的路径保留原字段或在 PurrNet 内适配。 |
| PurrDiction 运行时 | [已知缺失引用](./purrnet-stage-validation.md#L50) 原样记录，检查零新增缺失。另在隔离测试环境中于初始化前提供有效依赖，注明替代项。比较 Host 与客户端的补帧、单次校正、回池重生和[同帧发送顺序](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.ServerSending.cs#L39)。只读加载通过不能证明预测玩法通过。 |
| Inspector 和代码生成 | 核对[管理器属性路径](../Assets/3rd/PurrNet/Editor/NetworkManagerInspector.Settings.cs#L19)、[脚本默认引用](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs.meta#L6)、[身份组件的原字段名](../Assets/3rd/PurrNet/Editor/NetworkIdentityInspector.cs#L46)和[测试反射路径](../Assets/3rd/PurrNet/Tests/NetworkTransformUpdateTests.cs#L97)。[代码生成器](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs#L5078)直接扫描模块字段，避免将这些字段随配置嵌套。对照生成后的模块编号、RPC 和消息字节。 |

## 公开 C# 接口的调整条件

逐个成员判断。只有下列两项同时成立，才允许更改公开字段、属性或方法签名。

1. **能证明架构收益。** 对照原型，指出哪一项状态由谁统一管理、哪些重复写入或跨模块依赖被消除。如果收益仅限于改名、减少宿主类的字段计数或改变文件布局，则保留原签名。
2. **仓库内的适配全部在 PurrNet 完成。** 检查运行时、编辑器、测试、生成代码、反射和 Unity 序列化引用。仓库内其他调用方必须能原样编译并保持行为。需要修改 PurrDiction 或业务代码时，保留它们依赖的接口。

| 实例 | 如何判断 |
| --- | --- |
| 可尝试重设的字段 | [NetworkAssets.autoGenerate](../Assets/3rd/PurrNet/Runtime/Components/NetworkAssets/NetworkAssets.cs#L18) 由[资源编辑器](../Assets/3rd/PurrNet/Editor/NetworkAssets/NetworkAssetEditor.cs#L88)通过 `ref` 修改，[资源扫描器](../Assets/3rd/PurrNet/Editor/AssetScanning/UnifiedAssetPostprocessor.cs#L94)也会读取。普通同名属性无法承接原有的引用传参。若分组能让生成配置统一管理，原型需同步适配编辑器，验证开关保存、重载和自动扫描结果。 |
| 必须保留的调用 | [PurrDiction 发送预测帧](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.ServerSending.cs#L56)后先调用 [FlushBatchedRPCs()](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1482)，再调用 [RequestSendFlushThisFrame()](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1362)。保留调用方式，并验证批次刷新顺序和实际发送帧，防止多一帧延迟。 |

## 范围外

- 不修改 PurrDiction 的代码和资源，不为外部旧项目开发通用迁移工具。
