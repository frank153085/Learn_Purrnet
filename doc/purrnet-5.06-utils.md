# PurrNet 5.06　类型发现、事件与数学接口

按 [Runtime 清单](../tools/PurrNet/RuntimeScope-eadd859.csv) 检查 29 个文件，修改其中 6 个。现有类型标识、RPC 签名、IL 注入入口和 Inspector 字段保持不变。验证时应对照编译后的注册和协议清单，避免只依据源码签名判断兼容性。

## 类型发现与稳定标识

[PlayerIdentityInitializer](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/PlayerIdentityInitializer.cs) 与 [PurrDiction 模块注册](../Assets/3rd/PurrDiction/Runtime/Core/PredictedModuleTypeRegistration.cs) 都先判断程序集是否可能依赖目标程序集，再读生成索引或反射类型。后者还会对具体模块调用 Hasher.PrepareType。

旧筛选为每一个起点分别建立访问集并递归遍历。现在反向建立引用者列表，从目标、同名歧义、读取异常和缺失依赖出发，一次性标记所有依赖方。闭合且无法到达目标的环仍被过滤。多次遇到同一个程序集对象仅处理一次，两个不同对象同名仍保守保留。读取名称失败的程序集本身也留作候选。按程序集及引用边数计，遍历预期为线性时间，额外空间也随图大小增长。调用方依旧按原始加载顺序使用候选集合。

对象层级标识继续按节点名、组件数、有效组件全名、孩子数和子节点顺序生成文本。每棵树复用一个 StringBuilder 和一份组件列表，在递归进入子节点前已消费完父节点列表。类型标识继续取全名和程序集简单名称，字符串逐 UTF-16 单元计算。测试固定旧数值，未调整注册冲突处理，未清空联测进程中的全局注册表。

## 逐文件决定

| 文件 | 决定与依据 |
| --- | --- |
| AutoMath/IMath.cs | 保留 Add、Negate、Scale 三个默认抛错入口，防止缺少实现时返回伪造结果。用直接实现自类型接口的测试结构体验证编译后注入。 |
| Utils/ApplicationConstants.cs | 保留向 Essentials 常量表转发的兼容入口，避免维护第二份状态。 |
| Utils/ApplicationContext.cs | 初始化先移除上次退出订阅再添加，重复初始化只触发一次。保留专用服务端、纯客户端、批处理与编辑器判断。 |
| Utils/AssemblyDependencyScope.cs | 反向遍历替代逐起点递归。空槽跳过，同一对象重复出现不会触发同名歧义。 |
| Utils/BypassLoggingException.cs | 保留共享哨兵和异常类型。该对象适合标识跳过日志，不能依靠其堆栈追踪多次抛出历史。 |
| Utils/ClonesContext.cs | 保留编辑器重解析点检测、路径推断和缓存。关闭编辑器条件时保持非克隆结果。 |
| Utils/ComponentExtensions.cs | 保留组件索引和越界回退。Unity 2022.3 已提供优先匹配的原生实例方法，越界会抛错。测试显式调用本地扩展以核对其返回 null 的约定，Reference 的原生入口仍捕获读取失败。 |
| Utils/ContributorAttribute.cs | 保留可重复使用的作者姓名和链接元数据。 |
| Utils/CourtesyOfAttribute.cs | 保留独立的致谢标记与构造参数，避免混同贡献者标签。 |
| Utils/DerivedTypeDiscovery.cs | 保留 GeneratedByIL 标记、静态方法及返回类型验证。索引缺失、失效或执行失败时交回调用方反射。 |
| Utils/DontRecordAttribute.cs | 保留程序集、类型、字段和方法的录制排除标记，维持生成器识别范围。 |
| Utils/GameObjectHasher.cs | 每棵树共用缓冲区，减少逐节点的数组和字符串构建器分配。继续按原顺序处理，保留缺失组件的计数规则。 |
| Utils/Hasher.cs | 保留 object 注册入口、类型缓存、合成规则和诊断扫描。新增固定样本测试，不修改注册生命周期。 |
| Utils/PurrAction.cs | 保留调用前计数快照、延迟压缩及句柄失配时的监听者查找。嵌套分发可见新订阅，外层本轮不会追加调用。异常继续传播，finally 恢复调用深度。 |
| Utils/PurrButtonAttribute.cs | 保留 Preserve 及 PURR_CONTEXT_BUTTONS 分支，兼容现有按钮与上下文菜单。 |
| Utils/PurrCompilerFlags.cs | 保留 UsedByIL 标注的本地执行边界方法。空方法体是生成器识别点。 |
| Utils/PurrDocsAttribute.cs | 保留文档路径及编辑器 IMGUI、UI Toolkit 两种绘制路径。 |
| Utils/PurrLockAttribute.cs | 保留运行中锁定和预制体资产例外。 |
| Utils/PurrLogger.cs | 保留 UsedByIL 日志与异常入口、调用文件名和颜色格式，维持既有日志断言。 |
| Utils/PurrMetadata.cs | 保留编辑器从 package.json 查版本，玩家构建使用预置版本的差异。 |
| Utils/PurrObjectId.cs | 保留 Unity 6000.3 前后的实例 ID 与 EntityId 适配，供本地资源索引使用。 |
| Utils/PurrOnGUI.cs | 保留延迟创建的共用 OnGUI 分发器及子系统重置。调用方仍需配对订阅与退订。 |
| Utils/PurrReadOnlyAttribute.cs | 保留只读字段及 SyncTimer 的专用绘制器，不迁移序列化字段。 |
| Utils/PurrSceneAttribute.cs | 保留字段级 Scene 资产约束标记。 |
| Utils/PurrSceneInfo.cs | 保留场景根对象的序列化列表，避免更改已有场景绑定或顺序。 |
| Utils/Reference.cs | 未生成时仅保存本地引用。已生成服务端发送前保存当前引用，让后加入的观察者获取相同对象。维持 Transform 与 PackedInt 及原 RPC 权限。空包装器的隐式转换返回 null。 |
| Utils/UnityLatestUpdate.cs | 当前批次尚未消费完时拒绝嵌套交换队列，重新等待的回调保留到下次更新。子系统重置时清空两份列表。保留 ASAP 优先级和相同优先级下的先入先出。 |
| Utils/UnityUpdate.cs | 保留早期更新、晚更新的执行序与启动时清空订阅，避免跨会话保留回调。 |
| Utils/UnityWebRequestExtensions.cs | 移除将 Unity 原生等待器反射强转为自定义接口的分支。C# 优先匹配可用的实例方法，扩展方法被调用时始终返回本地适配器。 |

## 验收、限制与回退

- [UtilityLifecycleTests](../Assets/3rd/PurrNet/Tests/UtilityLifecycleTests.cs) 有 9 项。覆盖嵌套订阅和压缩、回调抛错后恢复、下一帧队列重入、极端优先级、空串和非 ASCII 标识、层级顺序、依赖环和未知依赖、索引回退、未生成组件引用，以及数学注入的负数、零、溢出、NaN 和跳过整数字段。
- [PostProcessor](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs) 在 UNITY_MONO_CECIL 下识别 IMath 接口，由 [GenerateAutoMathProcessor](../Assets/3rd/PurrNet/Codegen/GenerateAutoMathProcessor.cs) 对满足条件的值类型补齐缺失方法。只读字段与 Int16、Int32、Int64 保留输入值。测试探针仅在测试程序集编译，未声明打包或 RPC 注册。PurrDiction 的 IPredictedData 继承该接口，预测模块使用加法、取反和缩放，完整预测链及裁剪构建需单独验证。
- 未实测全部 Unity 版本、UNITY_WEB 请求、编辑器绘制器、无域重载、IL2CPP 和专用服务端与晚加入玩家的端到端通信。依赖图的内存开销及深层对象树的递归栈仍应结合实际项目测量。
- 回退时程序集筛选、对象层级文本构造、退出订阅、更新队列、组件引用和 Web 请求适配器可以独立恢复。同步移除对应测试，完全回退时连同 .meta 一并撤回。恢复后重跑测试、检查生成类型注册和 RPC 清单，并对照既有标识样本，无需迁移线上数据。
