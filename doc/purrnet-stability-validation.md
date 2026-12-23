# PurrNet 稳定性优化与复验

**结论**　相对 `7bc77e6`，[评审报告](./purrnet-code-quality-review.md)中的 R1～R7 均已修复。第四阶段另外修复了归属通知重入、反射缓存路径不一致两项缺陷。异步处理器异常的两种应答行为已复现，统一行为需要另行决定兼容策略。

## 验收结果

Windows，Unity 2022.3.62f3，批处理 PlayMode，程序集 `PurrNet.PlayModeTests`。原始套件、评审补丁和当前套件分别在独立工程中运行。

| 验证组 | 基线 | 修复后 | 计数说明 |
| --- | --- | --- | --- |
| 保持原测试源码 | 393/393 | 393/393 | 逐项核对名称，未缺失原用例 |
| [评审边界补丁](./purrnet-review-7bc77e6/boundary-tests.patch) | 两轮均 2/9 | 两轮均 9/9 | 8 个独立用例和 1 个增强版原用例 |
| 当前完整套件 | 原有 393 项 | 427/427 | 新增 34 项。R7 增强原有用例，不单计 |
| 完整编辑器扩展与反射代码生成 | 自定义普通路径正常，转义路径漏生成，空值写入失败 | 6/6 种配置通过 | 每种独立触发编译，另核对实际写入文件及内容 |

[PlayMode 逐项对照](./purrnet-stability/playmode-results.csv)中的 `baseline2`、`boundary`、`repeat` 来自[原始结果](./purrnet-review-7bc77e6/playmode-results.csv)。`original-verified` 是未改测试，`full-burst` 是最终套件，`edge-verified-1/2` 是边界复验。空格表示该组未运行此用例。各组有重叠，不能相加。

## 第一阶段　断线与会话隔离

**R1 · 旧 RPC 悬挂。** 原先注销模块后任务仍在等待，定时器已停止。现在 [NetworkManager](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs) 在连接丢失时先结束旧会话，再排空延迟消息。[RpcRequestResponseModule](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs) 同时处理断开状态与停用通知。首次有效断开会先移出整批请求，再逐一以 `RpcTargetDisconnectedException` 结束，回调可以重入。已完成的调用保持结果，旧请求不会自动重发。

- [5 项新增测试](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.cs)覆盖状态通知先到、连接丢失先到、重复通知、回调内重启、Host 服务端独立请求、保留与释放、转服及监听失败两次后晋升。普通和立即响应、拒绝消息晚到均未完成新请求。
- 同一个管理器的两个角色共用连续的 32 位请求编号。跨进程重启、销毁并重建管理器和编号完整回绕后，协议没有额外的会话标识。断线只说明未得到结果，服务端可能已经执行过操作。

**R2 · 本地旧包串入新会话。** 原版两端依次收到 `1, 2, -1, -2`。现在 [LocalTransport](../Assets/3rd/PurrNet/Runtime/Transports/LocalTransport.cs) 在断开或停止监听的通知前清空双向队列并归还缓冲，销毁时也会清理。相同输入只收到 `2, -2`。[6 项新增测试](../Assets/3rd/PurrNet/Tests/LocalTransportSessionTests.cs)还覆盖投递期间断开、回调中重启、重复断线及缓冲恰好归还一次。

## 第二阶段　回调与异常恢复

**R3 · 广播期间退订。** [广播名单](../Assets/3rd/PurrNet/Runtime/CoreModules/Broadcast/BroadcastCallback.cs)、[基础派发](../Assets/3rd/PurrNet/Runtime/CoreModules/Broadcast/BroadcastModule.cs)和[玩家派发](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayersBroadcaster.cs)按派发开始时的列表和长度读取。派发期间删除订阅时才复制仍在读取的列表。新订阅从下一条消息起可见，嵌套派发使用当时的名单。原版漏调或越界的例子现在得到 `A1, B1, B2`。[3 项新增测试](../Assets/3rd/PurrNet/Tests/RawNetManagerLifecycleTests.cs)还覆盖删除后续订阅、追加、按来源清理和嵌套派发。

**R4 · 生成完成回调重放。** 原版两个对象的完成回调累计执行四次。现在 [SpawnCompletionQueue](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/SpawnCompletionQueue.cs) 在调用前移出当前对象，并在异常退出时保留尚未执行的对象和新工作。异常继续向外传播。相同输入只执行两次。[4 项新增测试](../Assets/3rd/PurrNet/Tests/HierarchySpawnCompletionQueueTests.cs)覆盖首、中、末位置抛错，以及取消、复用、嵌套刷新。模拟 Host 双角色完成后外部通知失败，确认通用退场回调仅运行一次，生成状态清零。

## 第三阶段　变换与复用

**R5 · 插值范围冲突。** [缓冲策略](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransformStrategyState.cs)在关闭自适应时保留按 Tick 频率推导的上限。仅当推导值低于下限时，取配置上限与下限中的较大值。[Interpolated](../Assets/3rd/PurrNet/Runtime/Interpolation/Interpolated.cs)为新样本预留空间，缩容时保留最新样本并从当前显示值继续插值。

| Tick | 配置 | 修复前 | 修复后 |
| --- | --- | --- | --- |
| 30 Hz | 1～2 | 1～10 | 1～10 |
| 30 Hz | 11～16 | 11～10，第 11 个样本抛错 | 11～16 |
| 60 Hz | 11～16 | 11～18 | 11～18 |
| 30 Hz | 10～16 | 10～10，满队列时可能追加到 11 | 10～10，连续写入不越界 |

[10 项缓冲测试](../Assets/3rd/PurrNet/Tests/NetworkTransformUpdateTests.cs)包含下限 1、9、10、11，配置颠倒、边播边收、连续 32 次写入以及缩容。[新增收包用例](../Assets/3rd/PurrNet/Tests/NetworkLifecycleIntegrationTests.cs)通过模拟传输投递真实编码的变换包，在策略切换与回池前后各检查 32 个序号。

**R6 · 清除位置转换器后同步。** [NetworkTransform](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs)按显式转换器、默认转换器、原同步坐标依次选择。切换时从当前姿态重新采样，清除旧坐标帧的插值、捕获历史和编码缓存，保留收包顺序。[插值通道](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.Interpolation.cs)与[发送状态](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransformSendState.cs)保证下一轮采样仍能识别变化。[4 项新增测试](../Assets/3rd/PurrNet/Tests/NetworkTransformHandoffTests.cs)验证清空后 `ForceSync()` 正常、同 Tick 重新编码、默认回退、父节点变化、新旧包顺序及旋转缩放连续性。

**R7 · 回池后残留远端控制权。** 删除[控制状态](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.ControlState.cs)中的重复连接标志，远端控制判断直接读取身份对象的 `hasConnectedOwner`。[增强的集成用例](../Assets/3rd/PurrNet/Tests/NetworkLifecycleIntegrationTests.cs)让原玩家暂作普通观察者，确认无所有者期间标志为假，且共享包计数增长、对应发送组含该对象。重新赋权后可以继续接收远端姿态。

## 第四阶段　三条线索

### 归属重连通知已修复

原版在第一个重连通知中给第三个对象赋权会抛出 `InvalidOperationException`。[GlobalOwnershipModule](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/GlobalOwnershipModule.cs)在场景加载与玩家重新加入时复用池化列表，通知前复查身份和当前所有者。[新增测试](../Assets/3rd/PurrNet/Tests/NetworkIdentityOwnershipTests.cs)先记录不修改归属时的顺序，再核对新增赋权时两个原对象顺序一致、各执行一次，每轮场景结束通知一次。第三轮转移尚未通知的对象，确认旧所有者状态没有被写回。

### 异步 RPC 失败需兼容性专项评估

[应答入口](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs)在无返回值任务抛错后仍发送空应答，有返回值任务只记录异常。[独立探针](./purrnet-stability/RpcSemanticsProbe.cs.txt)在同一 Host 上登记四个请求，统一超时 1 秒，处理器先异步让出执行权，再成功或抛错。通过真实 LocalTransport 接收应答。以下为[单次对照记录](./purrnet-stability/rpc-results.txt)，两版均无拒绝包。

| 处理器 | 调用方结果，两版一致 | 应答次数及载荷 | 原版 / 当前耗时 |
| --- | --- | --- | --- |
| `Task` 成功 | 成功 | 1 次，0 B | 29.0 / 27.8 ms |
| `Task<int>` 成功 | 返回 73 | 1 次，4 B | 27.7 / 26.8 ms |
| `Task` 延迟抛错 | 仍成功 | 1 次，0 B | 27.6 / 26.8 ms |
| `Task<int>` 延迟抛错 | `TimeoutException` | 0 次 | 1023.1 / 1022.3 ms |

本轮保留这项行为。把成功或超时改成明确拒绝会改变调用方的异常分支、补偿和重试时机。后续可考虑显式启用新的失败应答约定，并核对旧客户端收到新拒绝类型后的处理。还需覆盖混合版本、转发、完整织入调用和 UniTask。探针直接调用织入器使用的应答入口。

### 编辑器与生成器路径已修复

[编辑器设置](../Assets/3rd/PurrNet/Editor/Settings/PurrNetSettings.cs)与[缓存写入入口](../Assets/3rd/PurrNet/Editor/NetworkReflectionInspector.cs)对缺省、空串和 `null` 使用 `Assets/PurrNet/ReflectionRPCTargets.txt`。[生成器设置](../Assets/3rd/PurrNet/Codegen/CodegenSettings.cs)使用已有 JSON 反序列化入口。[后处理器](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs)复用已解析的配置，其他引用目录按项目去重后查找。

[实测记录](./purrnet-stability/editor-results.csv)含普通路径与等价转义路径的原版对照。原版对 `Assets/\u0053tability/Targets.txt` 漏生成，编辑器写入空串、`null` 时分别抛出参数异常。修复后普通自定义、转义、缺字段的旧配置、显式默认、空串、`null` 六组均生成目标字段，对照类型均未生成。样例 `SetValue` 和 `SendValue` 的 RPC 编号仍为 0 和 1。没有更改配置键或网络包格式。

## 高频路径对照

[探针源码](./purrnet-stability/StabilityPerfTests.cs.txt)与[分轮样本](./purrnet-stability/samples.csv)。每组 5 轮，每轮预热 300 批、采样 3,000 批，每批 64 次。下表是各轮中位数和各轮 P95 分别再取中位数，单位为微秒每批。字节数按每轮 192,000 次统计，分配取当前线程托管分配增量。

| 路径 | 中位耗时，原版 → 当前 | P95，原版 → 当前 | 每轮载荷，两版相同 | 每轮托管分配 |
| --- | --- | --- | --- | --- |
| 整数广播收包，4 个回调 | 45.8 → 47.0（+2.6%） | 48.1 → 50.0（+4.0%） | 1,536,000 B | 均 0 B |
| 移动对象采样、绝对编解码与插值 | 226.7 → 231.2（+2.0%） | 234.6 → 240.9（+2.7%） | 2,971,500 B | 均 0 B |

初版广播快照的中位耗时由 47.0 增至 51.1 μs（+8.7%），超过 5% 复测线。只调整广播名单的遍历与释放方式后，以相反顺序运行修复版与原版，结果见表，低于中位 5% 和 P95 10% 的复测线。样本中 `Base-1/Core-1` 保留首轮数据，`Base-2/Core-2` 是修改后的对照。变换位置校验和两版均为 8,411,924。

这些数字只覆盖 Editor 中稳定订阅和单个运动对象的指定路径。派发期间退订时可能复制列表。载荷不包含传输层包头、重发或带宽竞争。未复测独立 Player、IL2CPP、跨机弱网、千对象多观察者负载及所有第三方传输。

## 复验与回退

1. 以同一 Unity 版本创建独立副本，保留项目依赖、PurrNet Runtime、Codegen、Essentials、默认配置、测试所需场景与资源。完整套件包含仓库的 `Addons/Mathematics`，为 `double3` 提供打包器。测试命令参数为 `-batchmode -nographics -runTests -testPlatform PlayMode -assemblyNames PurrNet.PlayModeTests -testResults <结果文件>`。
2. 未改测试组用基线 Tests 配当前生产代码。边界组另取基线 Tests 并应用原评审补丁，传入 `-testFilter "ReviewProbe;ServerHandsOffReconnectsAndRespawnsTheSameTransformBeforeShutdown"`。完整组用当前 Tests，不叠加评审补丁。
3. 性能与异步行为探针仅在额外副本运行。将对应 `.cs.txt` 复制到 PurrNet 的 Tests 目录并去掉 `.txt` 扩展名，筛选 `StabilityPerfTests;RpcSemanticsProbe`。对照组用相同探针和原版 Runtime，分开启动 Unity。
4. 编辑器实验只在一次性副本运行，会写配置及测试缓存。保留完整 Editor，避免依赖指向其他项目的 `Library`。将[设置探针](./purrnet-stability/SettingsCheck.cs.txt)放入 `Assets/Editor/SettingsCheck.cs`，[示例类型](./purrnet-stability/ProbeIdentity.cs.txt)放入 `Assets/StableFixture/ProbeIdentity.cs`，同目录程序集定义为 `{"name":"StableFixture","references":["PurrNet.Runtime"]}`。每组将配置写入 `ProjectSettings/PurrNetSettings.asset`，目标文件仅写 `StableFixture.OnlyInCache`。自定义组在默认文件写入 `StableFixture.Other` 作反向对照。每轮更新示例源码触发重新编译，以 `-batchmode -nographics -quit -executeMethod SettingsCheck.Run` 启动并核对日志。
5. 回退时以各节对应的生产改动及测试为单位。R1 的管理器和请求模块、R3 的两条广播路径与名单、配置的编辑器与生成器应各自成组。R5～R7 共用 `NetworkTransform.cs`，分别按范围计算、坐标切换、控制权判断选择代码块。先复验对应场景，再跑完整套件。保留原评审补丁，以便独立验证回退后重新出现的现象。

本轮未进行大类拆分或其他架构重构。
