# PurrNet 第一轮架构重构与验证记录

以 `217e652` 为起点，运行时代码和测试截至 `6d56dff`。变更限于 PurrNet 的 Runtime、Tests 和本目录文档。现有预制体、场景、共享配置和 PurrDiction 均未修改。可对照 [实施计划](./purrnet-state-refactoring-plan.md)、[基线清单](./purrnet-refactoring-checks.md) 与 [当前源码导读](./purrnet-source-guide.md) 阅读。

后续的[组合重构与验证](./purrnet-composition-results.md) 补齐了场景、层级、WebRTC、动画、RPC 缓存和变换确认的覆盖。下文“保留”指本轮结束时的决定。

## 哪些状态有了明确的归属

以 Unity 编辑器相同的编译符号解析源码。合并同一类型的全部 partial 声明，计算直接成员的代码行和实例字段，不计嵌套类型、委托声明、静态字段、常量、事件和自动属性。下表列出主类直接承担的工作量。提取后的对象仍然保存必要的数据，字段数减少不代表内存占用按比例减少。

| 类 | 成员行数 | 直接字段数 | 新的修改入口和保留的约束 |
| --- | ---: | ---: | --- |
| NetworkIdentity | 2,258 → 2,196 | 36 → 27 | [每端身份](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/IdentityRoleState.cs) 保存 ID、所有者、生成标志和层级。场景通过 `SetOwnerForRole` 写值，批量转移仍在索引更新后回调。[模块注册表](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.Modules.cs) 分开管理 RPC 槽位和回调列表。 |
| NetworkManager | 1,992 → 1,814 | 38 → 35 | [角色装配](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.ModuleAssembly.cs) 按原顺序构造、注册和晋升。[角色绑定](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.ModuleBindings.cs) 管理认证监听、差量模块和清理，普通断线保留原广播引用。 |
| PlayersManager | 691 → 629 | 23 → 20 | [连接索引](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayerConnectionIndex.cs) 维护两个方向的映射、在场列表和历史。离线前通知能看到旧连接。发送期间可能重入，发送后重新查询。 |
| HierarchyV2 | 3,057 → 2,825 | 28 → 28 | [父节点处理](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.ParentChanges.cs) 独立处理本地改动、远端验证与下一轮回滚。保留晋升后的实时角色和 RPC 刷新时点。 |
| SpawnCompletionQueue | 233 → 231 | 11 → 10 | [生成完成队列](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/SpawnCompletionQueue.cs) 独占完成列表。异步事务仅能入队和撤销。单次撤销删除一个匹配项，异常重试跳过成功组。 |
| NetworkTransform | 1,656 → 1,475 | 43 → 36 | [策略选择](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransformStrategyState.cs)、[采样与父节点缓存](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransformSendState.cs)、[插值通道](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.Interpolation.cs) 分开维护。切换策略不清空插值队列。 |
| NetworkTransformModule | 2,111 → 1,913 | 26 → 24 | [发送组](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.SendGroups.cs) 管理双向索引。普通组长退出时由首个跟随者接管，其余成员逆序转交。全局组保留各自的确认窗口与差异记录。 |
| NetworkRigidbodyBase | 2,340 → 2,321 | 39 → 37 | [校正状态](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/RigidbodyCorrectionState.cs) 管理策略资源及每个刚体独有的实例。重置计时器不会丢失策略。物理帧调度与校正算法保持原样。 |

表中 8 个主类共减少 27 个直接字段，直接成员减少 934 行。按 Git 差异统计，计入提取出的类型后，Runtime 的 C# 源码净增 227 行。达到 1,000 行的类仍有 16 个。保留同一生命周期内紧密耦合的逻辑，后续优先关注仍有多条写入路径的场景索引。

身份模块有两种不同的清理语义。最后一端普通退场会清空列表和空槽说明，保留下一编号。回池和下一次重新注册才重置编号。空声明仍占 RPC 槽位，不参加回调。详见 [注册表回归测试](../Assets/3rd/PurrNet/Tests/NetworkIdentityModuleRegistryTests.cs)。

## 配置兼容性决定

在独立 Unity 工程把 NetworkTransform 的 11 个字段试分为三组。直接用新结构加载旧 [Player.prefab](../Assets/Demos/Simple/Player.prefab#L60)，缩放和父节点同步均由关闭变成开启，插值掩码从 255 变成 7。Unity 无法自动把旧根字段绑定到嵌套路径。

离线改写 5 个文本资源后，对照示例、基础预制体、变体、嵌套、场景实例与新建对象共 9 组样本。11 个字段值和局部覆盖标记在保存重开后均相同，第二次扫描为零改动。该方法要求所有旧资源在首次保存前完成迁移，无法保护未迁移的外部项目。因此保留原路径，按同步通道、插值、权限与时机组织 Inspector。刚体另分插值与预测、校正、强制对齐及停滞恢复。管理器保留脚本默认引用，身份对象保留生成器字段与已有规则资源。

## 正确性证据

- Unity 2022.3.62f3 独立工程中，PurrNet PlayMode 基线 205 项，最终 241 项，全部通过。新增 36 项覆盖授权与批量转移、连接替换、角色保留、回池、重复注册、异步撤销、策略切换、可见性分组和模块空槽等。
- 比对基线和最终程序集的 8,149 条签名记录，含 240 个显式序列化字段和 170 个 RPC。允许的元数据差异为刚体的三个 Inspector 分组标题属性，字段名、类型与 RPC 签名一致。
- 两个隔离 Unity 工程在默认配置及示例同步选项下各生成 512 组变换、改父节点与生成完成消息。含绝对包、差量包和 Tick 回绕。基线读新版、新版读基线均通过，两个输出均为 161,330 位，20,167 字节完全一致。
- 另外 7 份变换捕获、分组分发、包处理、观察者回放、刚体和 RPC 记录合计 2,206,366 字节，与基线逐字节一致。探针随私有字段布局调整初始化入口，保留原输入和记录逻辑。
- 独立品控在插值内联前的 `7ff8385` 上用 Mono 完成 11 组行为差分。包含 21,600 次角色及所有权操作、10,000 次玩家操作、5,000 轮完成队列序列、4,282 次注入发送异常以及 260 组注册表生命周期。原生依赖用替身模拟，结果单独统计。
- 8 种条件编译配置在两个版本均通过。覆盖 Player、精简 Player、WebGL、精简 WebGL、模拟网络和启用 Addressables 的 Editor、Player、WebGL。两个精简配置各保留原有的 `UnityProxy.onAsyncInstantiateCompleted` 未使用事件警告。WebGL 和 Addressables 只做编译检查。

## 性能与取舍

Windows Mono Player 在独立工程交替运行各阶段前后版本。每轮预热 300 Tick，再测 3,000 Tick。下表取 5 轮的中位数，单位为每 Tick 微秒，P95 表示单轮耗时的第 95 百分位数。最后一行是同一负载额外 8 轮的复测。身份、采样和发送组分别对照各自拆分前后的版本，插值回放对照本轮基线和最终代码。各项均按当前线程计量稳态托管分配。

| 工作负载 | 中位耗时，原版 → 改版 | P95，原版 → 改版 |
| --- | ---: | ---: |
| 1,000 个身份，每个重复读取双端状态 8 次 | 64.3 → 59.8 | 78.1 → 73.6 |
| 1,000 个身份，每次轮换其中八分之一的所有权 | 23.2 → 23.4 | 24.1 → 24.9 |
| 1,000 个静止变换采样 | 87.5 → 87.5 | 125.3 → 124.6 |
| 1,000 个持续移动的变换采样 | 542.4 → 528.5 | 614.5 → 618.5 |
| 1,000 个变换，连续插值与周期性重置 | 1,454.5 → 1,455.4 | 1,569.9 → 1,608.2 |
| 100 个变换，1 个观察者 | 34.2 → 33.7 | 38.6 → 38.4 |
| 100 个变换，8 个观察者 | 43.2 → 43.2 | 58.7 → 58.5 |
| 1,000 个变换，1 个观察者 | 400.5 → 390.5 | 475.9 → 471.2 |
| 1,000 个变换，8 个观察者 | 430.2 → 449.4 | 540.9 → 571.1 |
| 1,000 个变换，8 个观察者，单独复测 | 450.3 → 439.1 | 578.0 → 558.2 |

第一版双端状态布局在高频读取中慢约 11% 至 13%。为高频访问器增加内联提示后再测，未观察到持续下降。首次插值回放在 1,000 个对象下慢 2.8%，为三个通道的采样入口及写入方法增加内联提示后，复测中位耗时差约 0.1%。

发送组用例中，部分对象持续移动，周期性切换可见性并模拟确认缺失。跨进程的哈希差异会改变自适应刷新时机，因此只在测试端选取等编码宽度、刷新节奏一致的 ID。两版各组发送校验值均相同。重负载首次约慢 4.5%，单独复测未重现，不能据此宣称整体提速。

表中各项测得的稳态托管分配均为零。 未测真实公网延迟、完整游戏帧率、所有对象池的峰值和逐观察者带宽。性能数据适用于列出的路径。临时对照工程和探针保留在本机忽略目录 `obj`，提交内容包含 PurrNet 回归测试。

## 其余模块的审查结论

| 模块 | 决定与依据 |
| --- | --- |
| NetworkAnimator、PurrTransport | 保留。动画控制器更换和待重放触发器的清理时点不同。房间保留、WebRTC 双端释放与 UDP 停机也有不同的时序。 |
| RollbackModule、HierarchyPool | 保留。回滚依赖同 Tick 去重和 2D、3D 的紧凑索引。对象池依赖父子深度和活动集合，未发现值得引入新遍历的独立职责。 |
| RPCModule、RPCBatch | 保留。静态 RPC 与场景缓存有不同寿命，批处理已有独立的本地投递和接收者缓存。 |
| BitPacker、DeltaModule、DeltaFanoutGrouper | 保留。读写游标、边界和复用紧密相关。差量槽位释放前需要同步清除键与查找缓存，分组列表在轮次结束时已集中归还。 |
| GlobalOwnershipModule、StatisticsManager | 保留。整批授权、写值、发包和回调有严格次序，本轮已收口身份写入。统计采样和展示已有独立实现。 |
| ScenesModule | 保留，列为后续候选。场景失效、角色迁移、普通移除及终止清理对有序列表和索引的处理不同。应先记录同场景更换 ID、同 ID 更换场景及卸载回调，再评估合并。 |

## 仍需留意的原有边界

- 自定义刚体策略在释放回调中再次写入策略资源，可能递归释放。本轮保留旧实例在回调中可见的顺序，没有改变重入语义。
- 关闭自适应同步且 Tick 频率极低时，计算出的缓冲上限可能小于用户指定下限。改变校验或自动截断会改变现有行为，需要单独决定。
- 父节点变更在 Unity 层抛错时，临时忽略标志沿用原实现的恢复路径。异常后的标志恢复需要独立验证。
