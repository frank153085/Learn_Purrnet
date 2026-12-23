# PurrNet 组合重构与验证

本轮从 `4679043` 继续[上一轮重构](./purrnet-refactoring-results.md)，运行时截至 `37e561e`。变更范围限于 PurrNet 的运行时、测试和 `doc`。PurrDiction、预制体、场景和共享资源保持原样。原有组件依旧使用之前的序列化字段路径，原因见[旧资源兼容性试验](./purrnet-refactoring-results.md#配置兼容性决定)。

## 状态现在由谁维护

按相同的 Unity Editor 编译符号解析 C#。合并每个类的全部 partial 声明，统计直接成员行数与实例字段，排除嵌套类型、委托声明、静态字段和常量。事件与自动属性不计入字段。五个主类的直接字段合计 102 → 80，成员行数 8,805 → 7,494。按 Git 对全部运行时 C# 文件的物理行统计，增加 1,797 行、删除 1,582 行，净增 215 行。拆出的组件承担了原来的存储和操作，直接字段减少不能用于推算内存节省。

| 主类 | 成员行数 | 直接字段 | 组合后的修改入口 |
| --- | ---: | ---: | --- |
| HierarchyV2 | 2,825 → 2,583 | 28 → 25 | [ScenePrototypes](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.ScenePrototypes.cs) 连接场景池与预制体池，保存初始原型，恢复父节点、同级顺序和位姿。对象池仍由 NetworkPoolManager 管理。 |
| NetworkTransformModule | 1,913 → 1,574 | 24 → 23 | [BaselineAdoption](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.BaselineAdoption.cs) 管理确认掩码、延迟样本和基线采纳。共享发包与修复仍由 [GlobalFanout](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.GlobalFanout.cs) 执行。 |
| NetworkAnimator | 1,728 → 1,298 | 20 → 11 | [ParameterState](../Assets/3rd/PurrNet/Runtime/Components/NetworkAnimator/NetworkAnimatorReflection.cs#L41) 管理过滤、标量、层权重和待回放触发器。[AnimatorParameterLayout](../Assets/3rd/PurrNet/Runtime/Components/NetworkAnimator/AnimatorParameterLayout.cs) 负责当前控制器的参数索引。 |
| RPCModule | 1,270 → 1,092 | 15 → 10 | [RPCReplayBuffer](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCReplayBuffer.cs) 统一更新键、顺序和内容，按身份或场景释放缓冲流。权限判断与发包保留在 RPCModule。 |
| ScenesModule | 1,069 → 947 | 15 → 11 | [SceneRegistry](../Assets/3rd/PurrNet/Runtime/CoreModules/Scenes/ScenesModule.Registry.cs) 同步维护场景状态、反向查询、遍历顺序、动作标记和编号分配。 |

[PurrTransport 的 WebRTC 会话](../Assets/3rd/PurrNet/Runtime/Transports/WebRtc/PurrTransport.WebRtc.cs#L336) 也做了调整。单条会话直接接收连接、信令、数据、失败与断开回调。连接决策有待定、中继、直连三种状态，失败单独记录，因为本地失败后仍要等中继给出决定。WebRtcSessions 管理当前会话和过期事件过滤。该变更发生在嵌套类型中，外层 PurrTransport 仍有 1,688 行直接成员和 32 个直接字段。

## 易受影响的行为

| 时机 | 旧行为及回归入口 |
| --- | --- |
| 换场景 ID 或断线 | [场景操作测试](../Assets/3rd/PurrNet/Tests/ScenesModuleOperationsTests.cs) 检查冲突移除和回调所见的映射。普通移除、迁移与最终断线清理有不同语义。断线清理只清空状态表，原有反向索引和顺序仍可查询。 |
| 生成、回池与再次清理 | [场景原型测试](../Assets/3rd/PurrNet/Tests/HierarchyScenePrototypeTests.cs) 检查子身份只注册一次、跳过不参与的根对象、过滤其他场景的协调包，且重复清理不会再次覆盖已恢复的位姿。迁移时仍跳过默认恢复。 |
| WebRTC 断线重入 | [会话测试](../Assets/3rd/PurrNet/Tests/PurrTransportWebRtcTests.cs) 检查清理时先移除旧注册，断开回调里建立的新会话仍有效。保留原有异常传播顺序，多端清理时如果一个对端的 Disconnect 抛错，后续断开仍可能被跳过。 |
| 动画停用和控制器切换 | [动画参数测试](../Assets/3rd/PurrNet/Tests/NetworkAnimatorParameterTests.cs) 使用 Editor 临时控制器。重新绑定 Animator 清除待回放状态，只更换控制器则保留。恢复时先应用参数和层，同一触发器最后一次设置或重置生效。 |
| RPC 多目标、覆盖与移除 | [回放测试](../Assets/3rd/PurrNet/Tests/RPCBatchDeliveryTests.cs) 通过实际 RPCBatch 编解码验证。先冲刷应发送的生成消息，再检查 bufferLast。相同键仅改内容，保留首次调用的包头、签名和位置。静态缓存不随场景卸载。 |
| 变换确认与丢包 | [ACK 测试](../Assets/3rd/PurrNet/Tests/NetworkTransformAckTests.cs) 覆盖序号回绕、重复与迟到确认、代际限制、共享对象释放和分组变化。没有新延迟样本时沿用上次延迟。 |

## 验证范围

- Unity 2022.3.62f3 隔离工程。每组新增用例先在对应模块改动前验证，再验证重构结果。常规 PlayMode 测试从 241 项增至 262 项，最终在 `b3355a6` 通过全部用例。原有对象池订阅、重复注册与发送异常重试用例一并执行。
- 新旧程序集对照的 8,149 条签名记录一致，其中包括 240 条显式序列化字段记录和 170 条 RPC 记录。旧版和新版相互解码变换、父节点及生成完成消息，编码相同，共 161,330 位，占 20,167 字节。
- 另有 6 项 Unity 探针对照采样、RPC、刚体、观察者位姿、共享发送和编码。7 份结果共 2,206,366 字节，与上一轮保留的原始基线一致。
- 独立品控分别与 `4679043` 对照。场景注册表的 11,931 条操作和回调记录、RPC 的 1,035 批共 11,536 条解码消息，以及确认与基线采纳的 144 组场景共 864 次快照均逐字节相同。RPC 使用真实编解码和测试发送端。场景查询和确认测试替代了部分原生 Unity 对象与调用，未经过真实网络。
- 对照编译覆盖 Player、精简 Player、WebGL、精简 WebGL、模拟网络，以及启用 Addressables 的 Editor、Player 和 WebGL。两版均无编译错误。精简配置保留同一条 UnityProxy 未使用事件警告。此项不含浏览器运行、真实 WebRTC 协商或线上 Addressables 加载。
- 另做一次无动画依赖的编译检查。同时去除 `UNITY_ANIMATION` 及 UnityEngine.AnimationModule 引用，原版在菜单属性和 GetAvatarRoot 上报错。现已限定菜单属性的命名空间，并仅在动画可用时编译 Animator 扩展。移除依赖后运行时编译通过，启用动画时接口和序列化内容保持一致。

## Windows Player 性能

使用 Unity 2022.3.62f3、Windows x64、Mono 后端，分别从 `4679043` 和 `d0bc061` 的运行时构建播放器，交替运行 5 组。每组先预热 300 轮，再采样 3,000 轮。记录每组的中位耗时和第 95 百分位数，跨组再取中位数。场景查询和单观察者分发采用下述专项复测结果。

RPC 负载反复覆盖 64 位内容。场景查询先由场景查 ID，再按 ID 查状态，每八次包含一次未命中。变换分发交错移动对象、改变可见性并模拟丢包。动画使用同一份控制器，预先构造动作批次。表中单位为微秒，单元格按 **中位数旧 → 新 / P95 旧 → 新** 排列。

| 每轮操作 | 100 个对象或查询 | 1,000 个对象或查询 |
| --- | ---: | ---: |
| RPC 单目标 | 16.0 → 16.0 / 16.4 → 16.3 | 164.2 → 164.2 / 170.6 → 170.9 |
| 子模块 RPC 单目标 | 16.1 → 16.1 / 16.7 → 16.5 | 165.1 → 166.6 / 170.9 → 175.7 |
| RPC 8 目标 | 158.5 → 105.6 / 164.3 → 108.3 | 1646.4 → 1098.5 / 1843.4 → 1238.9 |
| 场景双向查询 | 2.1 → 1.9 / 2.2 → 2.1 | 20.4 → 19.0 / 22.6 → 21.6 |
| 变换分发，1 位观察者 | 35.1 → 33.7 / 39.8 → 38.1 | 387.0 → 399.3 / 467.6 → 481.5 |
| 变换分发，8 位观察者 | 44.1 → 42.7 / 59.9 → 58.7 | 462.0 → 444.2 / 571.1 → 546.7 |
| 动画停用时写参数 | 12.9 → 13.2 / 13.3 → 13.6 | 135.8 → 138.6 / 141.0 → 143.6 |
| 动画缓存读取 | 15.3 → 15.4 / 15.6 → 15.7 | 157.2 → 159.7 / 165.5 → 165.2 |
| 动画停用时接收批次 | 147.8 → 147.5 / 153.2 → 159.8 | 1622.1 → 1604.8 / 1935.4 → 1794.3 |
| 动画活动时接收批次 | 156.1 → 155.9 / 163.4 → 161.8 | 1683.7 → 1666.9 / 1924.1 → 1885.9 |

**复测与取舍**

- **场景查询。** 1,000 次查询初测中位数 20.5 → 21.7 微秒，增加 5.9%。5 组专项复测每组采样 30,000 轮，20.4 → 21.7 微秒，仍增加 6.4%，P95 增加 25.2%。给两处字典查询加内联提示后，重建候选播放器，交替复测 7 组，每组 30,000 轮，中位数 20.4 → 19.0 微秒。
- **变换分发。** 1,000 个对象、单观察者初测中位数 399.3 → 430.8 微秒，增加 7.9%。原版各次结果也有波动。用相同播放器单独运行 7 组，中位数增加 3.2%，P95 增加 3.0%，未持续超过计划中的 5% 与 10% 复测阈值。
- **多目标 RPC。** 同一条调用的所有目标共用一次身份列表查找，仍分别写入目标键。1,000 个对象、8 个目标的中位耗时下降约 33.3%。这个数字仅反映缓冲写入。
- **分配与校验。** 独立品控复算了 48 份 CSV 中的 131 对记录，20 个负载对应的结果校验值全部一致。上述测量区间内各项计时线程的托管分配均为 0 字节。测试工程、二进制对照和计时日志保存在本机忽略目录 `obj`，常规回归用例已纳入 PurrNet 测试程序集。

## 保留的边界

- 同一统计口径下仍有 15 个类直接成员达到 1,000 行，17 个类直接字段达到 20 个。这里统计的是整个 PurrNet Runtime。两个集合有交集。
- HierarchyV2 仍是最大的协调类。处理可见性变化时需要共同安排观察者事件、RPC 冲刷、异步等待和生成消息。接收生成还依赖身份登记、回调及完成通知是否已消费。继续把这段顺序移走需要频繁回调宿主，并让回滚时机更难检查。
- NetworkRigidbodyBase 的 37 个字段有 26 个显式序列化。改为嵌套存储会改变旧资源的覆盖路径。NetworkIdentity 与 NetworkManager 也沿用现有共享配置和脚本默认引用。
- WebRTC、场景注册与动画的差异体现在何时清理。保持各自的生命周期规则。真实公网协商、跨平台帧率、集中生成时所有池的峰值以及逐观察者带宽尚未测量。性能数据仅适用于表中路径。
