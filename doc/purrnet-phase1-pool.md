# PurrNet 1.05　层级、换父与池化复用

按 [Runtime 任务表](../tools/PurrNet/RuntimeScope-eadd859.csv) 复核 1.05 的 16 个文件，采用 [代码质量标准](code-quality-standard.md) 的设计审查口径。[原评审](purrnet-assessment-eadd859.md) 的 L1 涉及生成未完成时退场，故同时核对 1.01 的调度逻辑。

**结论为保留现有池与层级的分工，修复点在层级调度。** 同一轮生成中，Host 的两侧回调与添加通知必须先完成。退场请求在本轮结束时执行，随后每个身份只注销、重置一次，每个可复用的 GameObject 只归还一次。零预热首次借用有独立缺陷，见文末。

## 生命周期边界

1. [HierarchyV2.Lifecycle.cs](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.Lifecycle.cs) 收集回调期间的退场请求。父请求排在已请求退场的子对象之前。子请求保留到注销，以便同一回调把子对象移到别处时依然能执行。注销时取消对应请求，执行前再核对身份、网络 ID 和注册记录。
2. [HierarchyV2.cs](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs) 按每个物体的首个身份遍历网络子树，收集同物体上的所有身份。外层退场需要先补完待生成对象时，也将补完期间的新请求纳入当前批次。退场通知、注销和池化重置都发生在实际归还之前。
3. [HierarchyPool.Pieces.cs](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/Pool/HierarchyPool.Pieces.cs) 在禁用和换父完成后才把对象放入闲置队列。成员集合能拦截重复入队，但看不到早先的重复回调。因此验收同时核对事件顺序、注册表、角色状态、池计数和再次借出的对象引用。

## 逐文件结论

路径相对 [Runtime/CoreModules](../Assets/3rd/PurrNet/Runtime/CoreModules)。覆盖列为 `eadd859` 原 PlayMode 套件的已覆盖行数 / 可覆盖行数，按任务表与 `obj/purr-eadd859/scope-coverage.csv` 的 `RuntimeFile` 关联。合计 976 / 1,727，约 56.5%。该数字仅用于定位验证空白。

| 文件 | 覆盖 | 结论与依据 |
|---|---:|---|
| `Hierarchy/HierarchyAction.cs` | 0 / 91 | 保留旧动作、枚举与批次布局。阶段 0 类型清单仍有 `HierarchyAction`、`HierarchyActionBatch` 和 `HierarchyActionType`，删除会改变协议清单。 |
| `Hierarchy/HierarchyHistory.cs` | 0 / 235 | 暂保留公开类型。在 Assets 的 C# 源码中未发现外部构造点。其动作压缩使用静态临时列表，不应接入新的退场调度。移除前需确认外部依赖。 |
| `Hierarchy/PurrNetGameObjectUtils.cs` | 30 / 43 | 保留创建通知与 Unity 激活辅助方法。同步实例化也会发创建通知，现有仅限编辑器的注释需校正。临时激活可执行用户代码，不宜在这里处理退场去重。 |
| `HierarchyV2/ChangeParentPacket.cs` | 0 / 3 | 保留场景、子对象、可空父 ID、路径及世界坐标选项的顺序。权限与目标校验由接收端执行。 |
| `HierarchyV2/HierarchyV2.ParentChanges.cs` | 140 / 151 | 保留权限、场景与循环父链校验。先通知同物体上的身份，再更新首身份索引。新增用例验证换父后的实际回收归属。 |
| `HierarchyV2/HierarchyV2.ScenePrototypes.cs` | 104 / 186 | 保留默认原型的捕获、恢复与释放职责。Host 另一侧已完成初始化时跳过重复捕获。临时非池化构建通过 finally 释放临时池。 |
| `HierarchyV2/NetworkPoolManager.cs` | 35 / 47 | 保留按提供者管理的全局池和按 SceneID 管理的场景池。移除场景时一并清理对应原型，新增同编号跨作用域验证。 |
| `HierarchyV2/Pool/GameObjectFrameworkPiece.cs` | 16 / 57 | 保留节点布局和局部变换。手工构造时可传空路径，而比较和格式化直接读长度，需另测空路径的契约。 |
| `HierarchyV2/Pool/GameObjectPrototype.cs` | 21 / 39 | 保留框架列表单独复制、只读路径共享的约定。克隆将节点空路径规范化为空数组。调用方仍需分别释放各自拥有的框架。 |
| `HierarchyV2/Pool/GameObjectRuntimePair.cs` | 0 / 8 | 暂保留公开值类型。未找到外部调用，复制后仍引用同一子列表，使用时应由一个持有者释放。 |
| `HierarchyV2/Pool/HierarchyPool.cs` | 416 / 616 | 保留网络子树与真实 Transform 分开遍历，保护仍在生成中的独立子对象。原型节点按广度优先排列，自定义序列化按深度优先排列。零预热单列处理。 |
| `HierarchyV2/Pool/HierarchyPool.Pieces.cs` | 158 / 171 | 保留闲置队列的先进先出顺序、失效项跳过与成员去重。场景对账先处理深层节点，已认领子对象可脱离未认领的父对象。 |
| `HierarchyV2/Pool/PrefabPieceID.cs` | 10 / 16 | 保留含作用域的预制体 ID 与组件索引组合，相等判断和哈希均使用两者。 |
| `HierarchyV2/Pool/TransformIdentityPair.cs` | 4 / 19 | 保留首身份与 Transform 配对。可见性检查遍历同物体所有身份并包含待生效观察者。 |
| `HierarchyV2/SceneSpawnReconcilePacket.cs` | 0 / 3 | 保留单个 SceneID 字段。客户端只对匹配场景执行对账，服务端忽略。 |
| `HierarchyV2/SpawnPrototypeCache.cs` | 42 / 42 | 保留每次发送批次的借用规则。首包拥有原件，后续可见性一致的包借用同一克隆，批次结束时缓存释放克隆和列表。可见性不同则重新捕获。 |

## 验收对照

原套件的四组关联测试共 19 例通过。阶段 1 的定向 PlayMode 运行通过 130 / 130，其中下列五组的 19 例原测试与 7 例新增测试全部通过。随后 `HierarchySpawnReentrancyTests` 又增加 1 例直接销毁，最终在 [完整套件](../obj/purr-phase1/final/suite.xml) 中五组共 27 例通过。

| 场景 | 用例或证据 | 可识别的错误 |
|---|---|---|
| 重入回池、失效项、作用域隔离 | [HierarchyPoolPieceTests](../Assets/3rd/PurrNet/Tests/HierarchyPoolPieceTests.cs) 原 6 例 | 过早发布、顺序颠倒、重复借出、场景池误取全局副本、未认领的临时对象泄漏 |
| 本地及远端换父 | [HierarchyParentChangeTests](../Assets/3rd/PurrNet/Tests/HierarchyParentChangeTests.cs) 原 4 例 | 兄弟组件顺序或首身份索引错误，越权回滚重复，跨场景、无效父对象未被拒绝 |
| 默认场景及对账 | [HierarchyScenePrototypeTests](../Assets/3rd/PurrNet/Tests/HierarchyScenePrototypeTests.cs) 原 3 例 | 跳过标记失效、子对象注册两次、默认父与位姿恢复多次、客户端对错误场景执行对账 |
| 批次原型所有权 | [HierarchySpawnPrototypeCacheTests](../Assets/3rd/PurrNet/Tests/HierarchySpawnPrototypeCacheTests.cs) 原 6 例 | 可见性不同却共用原型，借用方提前释放缓存，失败捕获占用缓存键 |
| 同轮退场与真实复用 | [HierarchySpawnReentrancyTests](../Assets/3rd/PurrNet/Tests/HierarchySpawnReentrancyTests.cs) 新增 6 例 | Host 任一侧未完成、重复请求、外层补生成引起二次退场、同帧复用丢失共享回调、父子与多身份重复归还、换父导致子请求丢失、直接销毁后仍补发生成回调 |
| 换父后恢复 | 新增 `ReparentedChildRetiresWithNewParentAndReturnsToOriginalSlotOnCleanup` | 旧父退场误收子对象，新父退场漏收，清理后原槽位、子索引或分片计数错误 |
| 场景释放 | 新增 `SceneShutdownEvictsScopedPrototypeAndPreservesSameIndexGlobalPiece` | 禁用层级后场景池或原型仍存，卸载场景后同编号全局对象无法按引用再次取回 |

**实测边界。** [阶段 0 UDP 对照](purrnet-phase0-eadd859.md) 的预热数为 1。`obj/purr-phase0/Evidence/udp/measure/normal-1/server.log` 中服务端实例 `-118` 先后使用 `Server:0` 和 `Server:3`，两轮各退场并重置一次。客户端 A 有两轮，客户端 B 因重连多一轮。实例号只能在同一进程中比较。该夹具覆盖单个物体的普通复用，父子交叠退场由新增测试验证。场景测试显式调用层级的 Enable 和 Disable，再请求 Unity 卸载场景，未覆盖远端卸载消息或迁服。没有新增性能对照，也未用原套件的通过情况推断新旧版本互通。

## 待办　零预热同步实例化

预制体与池维护者应单独处理 `pooled=true`、`warmupCount=0` 的首次借用。早期 UDP 运行的 `obj/purr-phase0/net/normal/server.log` 第 29～44 行中，服务端 `-118` 退场并重置后再次生成得到 `-126`，同实例断言失败。该记录证明两次实例化未复用，尚未测量长时间循环的内存增长。

[HierarchyPool.Warmup](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/Pool/HierarchyPool.cs#L126) 在预热次数为零时不创建原型。[UnityProxy.OnPreInstantiate](../Assets/3rd/PurrNet/Runtime/UnityProxy/UnityProxy.cs#L53) 未命中原型时直接实例化，即使池中已有归还的分片也不会走重建路径。直接改用 `TryGetOrCreatePrefabPrototype` 会额外实例化并销毁一个副本，可能多执行一次 Unity 初始化回调。本次保留现有预热与原型捕获行为。

后续应固定预热数 0 和 1 做对照。启动时核对闲置数，连续三轮同步生成、退场并检查同实例复用、子节点路径、激活次数和闲置队列长度。另测带父对象的首次生成、全局与场景同编号预制体及异步绕过池的路径，确保按需捕获不会把首次实例的临时状态写入后续原型。
