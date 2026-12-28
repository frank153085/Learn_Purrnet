# PurrNet 阶段 3 第一批验收

2026-12-28 · Windows x64 · Unity 2022.3.62f3 Mono · [原评审](purrnet-assessment-eadd859.md) · [阶段 2 第一批](purrnet-phase2-sync.md) · [复跑命令](../tools/PurrNet/README.md)

按本轮指定顺序，先将阶段 2 的 2.01～2.09 提交为 `35f0fc4`，随后提前实施阶段 3 的 3.01～3.03。R1、R2、T1 的五个原始失败用例均已通过。阶段 2 尚余 22 个文件的评审与里程碑 A。阶段 3 的 3.04～3.07 及里程碑 B 仍未验收。

## 调用方须知

有返回值的 RPC 被拒绝时现在可以立即完成。调用端按 `RpcRejectedException.error` 处理权限或观察关系错误。未绑定时返回失败的任务，参数准备失败时保留原异常。准备阶段抛出的 `OperationCanceledException` 按既有失败通道送达，Task 状态为 Faulted。真正没有收到回复时仍由超时逻辑结束请求。

更新时需要一起编译 Codegen、Runtime 和使用该框架的 RPC 调用程序集，才能让调用方使用新的本地失败处理。旧客户端可以继续按原协议通信。旧版生成的调用代码不会自动获得提前结束请求的行为。

## 实施与验证

### 3.01　服务端拒绝和回复配对

[请求表](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.cs) 和[回环回复](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RpcRequestResponseModule.Replies.cs) 按实际回复者匹配成功响应和转发拒绝。客户端仅在收到服务端直接发出的校验拒绝时，允许按请求 ID 结束以玩家为目标的调用。这一分支要求没有转发目标、没有代发玩家，且错误属于转发前可能出现的校验失败。处理器异常仍需匹配请求目标。

[5 项新增回归](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.RpcRejections.cs) 覆盖普通和即时直拒、转发来源与目的地、服务器回环以及重连后的过期拒绝。原专项验证普通和即时通道均得到 `NotObserver`，无回复对照仍超时。

### 3.02　本地未发送的请求

- [生成器](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs) 让有返回值的调用携带原请求句柄。登记失败时跳过构包，序列化或预处理抛错时走故障处理并归还当前缓冲。异步准备时把句柄随发送状态保存。[准备助手](../Assets/3rd/PurrNet/Runtime/BitPacker/AsyncPackableHelper.cs) 在异步故障、取消或准备期间会话结束时放弃发送并释放缓冲。
- [身份校验](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.Broadcasting.cs)、[分派](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.RpcDispatch.cs)、[子模块](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/NetworkModule.cs) 和[静态入口](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCModule.cs) 反馈发送结果。请求表在执行续体前先摘除请求，同时匹配登记表、请求 ID 和完成对象。旧句柄不能结束碰巧复用编号的新任务。
- [12 项隔离专项](../tools/PurrNet/CurrentCases/RpcLocalSendReviewTests.cs.txt) 使用真实生成的 RPC。失权时普通和即时发送数均为 0，未遗留请求。合法子模块请求的普通和即时批次各发 1 份。异步跨帧时还观测到时钟同步广播 `TickManagerRequestLocalTick`，按包类型单独记录。测试另覆盖无绑定调用、静态调用、Host 成功回复、协程、准备阶段三种故障、断线及同步续体。通过 Mono.Cecil 核对生成代码，两个 void 对照仍调用原入口，结果见证据包的 `metrics/rpc-il.csv`。当前工程未启用 UniTask。

### 3.03　延迟生成时的位姿重放

[接收端](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.Receiver.cs) 继续由 [NTReceiveAcks.cs](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NTReceiveAcks.cs) 维护包序窗口。[暂存队列](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformUnreliable.cs) 按支持 16 位回绕的 tick 及同 tick 内展开的包序排列。旧绝对样本不会覆盖新绝对样本。迟到但有效的基线仅替换更早的数据，保留后续增量。缓冲限 12 条、16,384 位，压缩时更新位偏移，重放使用独立读取游标。

[8 项新增回归](../Assets/3rd/PurrNet/Tests/NetworkTransformDeferredPoseTests.cs) 包含正序、逆序、同 tick、回绕、容量、非字节对齐压缩与 900 次空闲刷新后的过期。延迟生成用例把实际编码的三份位姿交给客户端接收模块，重借同一物体。正序及逆序的历史、最新读取值和插值结束后的显示位置均到达 x = 23，误差小于 0.01。这个场景由 Unity 进程内夹具驱动，独立 UDP 乱序场景则使用已生成对象。

## 验收结果

| 检查 | 35f0fc4 | 本批 |
|---|---:|---:|
| 完整 PlayMode | 577 / 577 | 590 / 590 |
| 两轮专项，每轮 | 25 / 30 | 42 / 42 |
| 原专项剩余失败 | 5 | 0 |
| Runtime 行覆盖 | 26,118 / 53,793，48.6% | 26,473 / 53,894，49.1% |

62 项定向测试与上表有重叠。专项单独运行，未计入覆盖。比较器按名称核对 507 项原套件、29 项原专项、[迁移清单](../tools/PurrNet/Migrations.csv) 和阶段 2 的通过项。新增 RPC 夹具只装入专项工程，避免夹具自身的 RPC 成为运行时基线的一部分。

两轮协议采集结果一致，和 `eadd859` 的[六表比较](../obj/purr-phase3/game-rpc/compatibility.json) 差异均为 0。共核对 179 条 RPC、539 条类型、1,554 条字段、8 条槽位、19 条资源和 15 条编码样本。PlayMode、协议和 UDP 工程使用相同的 PurrNet 源码清单。

| UDP 服务端 | 客户端 A、B | 条件 | 两端数组首值 / 队列长度 | 首次生成到记录结果，秒 A / B |
|---|---|---|---|---|
| 旧 | 新、新 | 正常 | 0 / 1，复现旧发送顺序 | 0.55 / 0.54 |
| 新 | 旧、旧 | 正常 | 7 / 0 | 4.42 / 9.31 |
| 新 | 新、新 | 正常 | 7 / 0 | 0.59 / 0.59 |
| 新 | 旧、新 | 模拟弱网 | 7 / 0 | 1.49 / 1.33 |
| 新 | 新、新 | 受控位姿乱序 | 7 / 0 | 0.83 / 0.86 |

五组均通过 RPC、位姿、断线重连、退场和复用检查。时间按每个客户端自己的日志计算，包含等待本轮操作结束、队列通知和显示位置进入 x = 7 ± 0.02 的时间，不能直接当作 RPC 往返耗时。

新服务端配旧客户端的首次耗时明显偏长。客户端 B 从生成到第 2 次回复用时 0.251 秒，随后等待观察结果 9.059 秒。当时还有 Unity 检查在并行运行。所有检查和性能采样结束后固定两名旧客户端，按本批 → 阶段 2 → 本批串行复测。A / B 用时依次为 0.49 / 0.49、0.54 / 0.53、0.48 / 0.49 秒。三轮均得到 7 / 0，横坐标均为 7。首次等待未复现，现有日志不能判断是哪个等待条件最后满足，保留首轮记录。

## 性能及维护成本

对比同一台机器上相同夹具的 Windows Player。单个对象、两个观察者、20 Hz、每 tick 一次数组写入。B 重连后预热 20 个 tick，采样 300 个 tick。正常与模拟弱网各 3 轮，表中为每列的中位数。详细轮次与工作集峰值见证据包。

| 网络 | 版本 | Hz | tick P50 / P95 毫秒 | 发送 / 接收包 | 发送 / 接收字节 |
|---|---|---:|---:|---:|---:|
| 正常 | 阶段 2 | 20.004 | 0.0577 / 0.0785 | 988 / 694 | 32,788 / 34,263 |
| 正常 | 本批 | 20.002 | 0.0606 / 0.0810 | 989 / 681 | 36,107 / 36,511 |
| 模拟弱网 | 阶段 2 | 20.000 | 0.0589 / 0.0787 | 1,703 / 683 | 67,607 / 33,897 |
| 模拟弱网 | 本批 | 19.996 | 0.0636 / 0.0852 | 1,624 / 678 | 64,359 / 33,454 |

本批 6 轮的 Mono 主线程分配计数增量均为 0，可靠发送队列在采样点的峰值与末值均为 2 个包。此窗口只覆盖已生成对象的稳定发送，不能据此推断异步参数准备、拒绝或延迟生成缓冲压缩的分配和耗时。

首轮比较中正常网络和弱网 P95 分别增加 2.5 和 6.5 微秒。另在弱网按阶段 2 → 本批 → 本批 → 阶段 2 交替复测，各 300 个 tick。P50 依次为 62.6、67.5、62.1、58.2 微秒，P95 为 80.9、83.4、84.6、83.7 微秒。两组范围有重叠，本批第二次的 P95 仍高于两轮对照。各轮频率均在 19.997～20.004 Hz，无法据此确定固定开销。里程碑 B 应将高频请求、拒绝与延迟重放分别施压，复查这一差异。

Roslyn 扫描 504 个 Runtime 文件，语义编译错误为 0。按原扫描器计数，`TryTakeRequest` 圈复杂度从 8 降至 6，`HandleRpcRejection` 从 8 升至 15，主要增加了拒绝来源及转发目的地的条件。暂存职责移入 `NTUnknownWait` 后，`RememberUnknown` 从 42 行缩至 15 行，暂存类型从 4 行增至 75 行。新逻辑的维护成本集中在容量淘汰和有效位偏移。

### 后续与回退

- 后续优先核对 3.04 的批次与重放释放、3.05 的广播和增量确认。3.06～3.07 继续覆盖位姿修复、换父和播放。里程碑 B 需联合跨端场景和 Arena Release 扩展验收。保留阶段 2 的 2.10～2.18 待办。
- R1 的来源匹配和回环入口需一起回退。R2 的发送入口、请求表、异步准备助手与生成器一起回退并重编调用程序集。T1 的采样元数据、缓冲维护和重放读取一起恢复。冻结用例与协议基线保留。
- [本机证据包](../obj/purr-phase3/PurrNet-phase3-rpc.zip) 保存原始 XML、协议表、源码摘要、静态度量、LCOV、UDP 记录及复测数据。构建产物和证据保存在 Git 忽略目录。
