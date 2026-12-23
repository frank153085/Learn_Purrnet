# PurrNet 第四轮验收记录

[分阶段计划](./purrnet-next-optimization-plan.md) · [整体进度](./purrnet-state-refactoring-plan.md)

## 阶段 0 基线

基线为 `098fe5f`。核对两份隔离工程和该提交，测试工程的 535 份运行时及测试源码、播放器的 481 份运行时源码相符。Unity 2022.3.62f3 在独立工程运行，工程外保留编译参数、基线程序集、5 个场景、Player 预制体和管理器脚本默认引用的副本。

| 检查 | 实测结果 |
| --- | --- |
| 原有 PlayMode | 281/281 通过，无跳过。覆盖对象池订阅清理、重复可见性注册、发送失败跳过成功组和重试保留接收者。 |
| [资源索引](../Assets/3rd/PurrNet/Tests/NetworkAssetsIndexTests.cs) | 6 个新增用例。检查链接成环、只读视图、重复持久 ID、稀疏编号、旧烘焙、别名及告警去重。使用内存对象与克隆，未覆盖编辑器自动扫描及磁盘重导。 |
| [统计生命周期](../Assets/3rd/PurrNet/Tests/StatisticsLifecycleTests.cs) | 3 个新增用例。使用 LocalTransport 检查低 Tick 主机、重连预热、先启动客户端、禁用与销毁、后挂载和停收后恢复。品控要求按目标对象核对订阅，强化后原版 290/290 通过，无跳过。 |
| 逐观察者消息 | 原版 Windows Mono Player 双进程对齐对象 ID 与发送时机。静止、移动、丢包、可见性切换、控制权转移分别覆盖 100 和 1,000 个对象、1 和 8 个观察者。每项预热 300 Tick 后采集 3,000 Tick。20 组共 90 行记录，正式采集 405,359 条、212,864,500 字节。含预热和记录头的完整文件均为 240,822,844 字节，内容校验相同。 |
| 性能波动 | 基线播放器独立运行 6 次，覆盖统计采样、重置和 100、1,000 个资源的查询及重建。每个负载预热 300 轮后记录 3,000 轮。实际取舍使用后续交替对照。 |

本机 `obj/purr-check/UnityTests` 下的 `r4Clean.xml` 和 `r4Stage0Direct.xml` 分别对应原版和补测版。`obj/purr-check/R4Evidence` 的 `baseline`、`baseAll`、`baseNoise` 保存输入与结果。这些目录受 Git 忽略。两次进程的对象 ID 由当次对齐决定，跨轮次需重新对齐。同步消息对照没有覆盖真实登录、外网协商和远端物理解算。

## 阶段 1 资源与统计

**采用两个运行时原型。** 按 Unity Editor 的编译符号合并所有 partial，仅统计宿主直接成员。字段不含自动属性、事件和静态成员。下列变化反映职责转移，不用于推断总内存变化。

| 类 | 成员行数 | 直接字段 | 状态归属与验证 |
| --- | ---: | ---: | --- |
| [NetworkAssets](../Assets/3rd/PurrNet/Runtime/Components/NetworkAssets/NetworkAssets.cs) | 490 → 323 | 22 → 13 | [NetworkAssetIndex](../Assets/3rd/PurrNet/Runtime/Components/NetworkAssets/NetworkAssetIndex.cs) 管理 7 张表、2 组告警和编号上界。烘焙加载和即时刷新共用登记逻辑，保留各自的稀疏 ID、错误和去重规则。原地清空字典，使旧视图继续有效。单独验证 290/290 通过。 |
| [StatisticsManager](../Assets/3rd/PurrNet/Runtime/Managers/StatisticsManager.cs) | 499 → 489 | 31 → 26 | [ClientProbeSchedule](../Assets/3rd/PurrNet/Runtime/Managers/ClientProbeSchedule.cs) 负责发送期限、连接起点、丢包序号和确认窗口。TickManager 只在连接事件内读取。Ping 在发送成功后记时，丢包探测在发送前登记序号。收包停滞计时由管理器保留。新增 [5 个固定时钟用例](../Assets/3rd/PurrNet/Tests/StatisticsSamplingTests.cs#L8)，合计 295/295 通过，无跳过。 |

两个协作者均为不可序列化的内联值类型。原有公开成员、序列化字段和网络协议未调整。品控复核了原地更新、告警上下文、临界频率、订阅解绑和发送时序。统计仍有 13 个显式序列化字段，配置由当前 Inspector 和 PurrDiction 示例持有。其余字段包括两端广播订阅与独立估计器。订阅销毁、单端退出和禁用时的清理条件不同，未合并这些路径。回退统计原型时一并撤回依赖新类型的 5 个测试，阶段 0 的 9 个用例可继续使用。

### 先后试过的方案

- **收包时间是否并入探测调度。** 第一版合并了收包时间。对照上一通过点、原版分别测 5 组，512 次收包和质量更新的中位耗时均从 11.2 增至 11.8 微秒，增加 5.36%。放弃这个版本。第二版保留独立收包时间，与上一通过点交替测 7 组，中位从 11.2 降至 10.8 微秒，P95 从 11.8 降至 11.3 微秒。
- **生成设置是否嵌套。** 在隔离工程创建两个文本资源，先用原路径扫描、保存、重开、强制重导和再次扫描。编号、持久 ID、字典视图与落盘内容一致。随后将自动生成、目录、无目录回退和启用类型组合到嵌套配置，试验中新建的分组样本也通过重开和重复扫描。未迁移样本的目录丢失，回退开关从关闭变为开启，类型数从 1 变为 0。该试验只验证存储和扫描，未适配完整 Inspector。分组仍需同样的写入入口，还要适配编辑器引用传参和属性路径，缺少足够的职责收益，保留原设置。外部旧项目兼容性不作为否决条件。

### 性能与兼容性

Windows Mono Player 每组预热 300 轮，采样 3,000 轮。表内为 5 组原版与最终版交替对照的中位数，单位为每轮微秒。资源查询每轮遍历全部资源，核对数字 ID、对象、持久 ID 与反向查询。重建单独计时。结果校验值均一致。

| 负载 | 中位耗时 | P95 |
| --- | ---: | ---: |
| 客户端收包与质量更新 512 次 | 11.2 → 10.9 | 11.5 → 11.2 |
| 统计重置 64 次 | 20.6 → 20.8 | 20.7 → 21.0 |
| 100 个资源查询 | 6.7 → 6.7 | 7.0 → 6.9 |
| 100 个资源重建 | 43.0 → 43.0 | 188.9 → 186.7 |
| 1,000 个资源查询 | 66.3 → 65.8 | 69.3 → 67.7 |
| 1,000 个资源重建 | 424.0 → 423.4 | 751.3 → 737.5 |

`GC.GetAllocatedBytesForCurrentThread` 在已知会创建临时集合的重建路径也返回零。另以暂停 GC 时的托管堆增量交叉检查，原版和候选版的采样、重置、查询各重复 1,024 轮，两次均无可见堆增长。正对照申请 1 MiB 数组时观察到 1,052,672 字节增量。重建 1,000 个资源 32 轮，两版均有约 5.2 MB 堆增量。这里报告可见堆变化，不能据此证明每次调用严格零分配。

Mono.Cecil 对照生成后的 8,149 条签名（含 240 项显式序列化字段和 170 项 RPC）一致。原版和最终版逐观察者消息重跑阶段 0 的 20 组，含预热 446,453 条，完整记录同为 240,822,844 字节，SHA-256 均为 `a252c8e981c8324a2bcf13638064c9684911eb2e32b59dc8e4e8711323042b43`。仅在本机 Windows Mono、Unity Editor 及隔离场景中验证。条件编译组合和实际外网运行另列。

本机 `obj/purr-check/R4Evidence` 下的 `indexAB`、`statsAB`、`stage1AB`、`sendAB`、`r4FinalAB`、`alloc-v1` 与 `r4SendTrace` 分别保留单项、初版、修订后和综合对照。

## 阶段 2 编码与消息

### BitPacker 保留原实现

将模式、游标、读区间起止位置交给内联结构的原型，宿主直接成员从 1,141 行变为 1,075 行，字段从 5 个变为 2 个。原型与恢复后的原版均通过 308 项 PlayMode 测试，涵盖 [9 项位流边界](../Assets/3rd/PurrNet/Tests/BitPackerCursorTests.cs) 和 [4 项差量槽位](../Assets/3rd/PurrNet/Tests/DeltaSlotLifecycleTests.cs)。品控补查了非零偏移复制和共享数组的非对齐复制。新旧读写器互读变换、父节点和生成完成消息，161,330 位、20,167 字节一致。

**放弃原因是可重复的性能下降。** 同一 Windows Mono Player 测试代码每轮写入再读取 1,024 个值。先交替运行 5 组，再独立复测 7 组。下表为复测每轮微秒数。

| 位数 | 中位耗时 | 增幅 | P95 | 增幅 |
| --- | ---: | ---: | ---: | ---: |
| 1 | 8.2 → 8.5 | 3.66% | 8.4 → 8.7 | 3.57% |
| 13 | 8.3 → 8.5 | 2.41% | 8.4 → 8.7 | 3.57% |
| 32 | 7.3 → 8.5 | 16.44% | 7.4 → 8.7 | 17.57% |
| 64 | 7.1 → 8.2 | 15.49% | 7.2 → 8.3 | 15.28% |

32 和 64 位读写在首次测试中位耗时也分别上升 16.44% 和 15.49%。原型移出源码树，保留全部回归用例。原型、首次对照和复测分别留在本机 `R4Evidence/rejectedCursor`、`cursorAB`、`cursorRepeat`。

### DeltaModule 发送索引

[两个内联索引](../Assets/3rd/PurrNet/Runtime/CoreModules/DeltaModule/DeltaModule.SenderIndexes.cs)分别维护玩家槽位和发送键。回收槽位前清除各键上的确认和丢失下限。空闲栈为空时，在线槽位连续，下个编号可由映射数量得出。主键和线上键共用状态，由主键索引统一释放。直接成员 1,018 → 956 行，字段 21 → 14。独立品控复核了缓存失效和释放顺序。

308/308 项通过，生成后 8,149 条签名一致。4 项新测试覆盖不同连接 ID 下的迟到确认、槽位复用、扩容、历史过期和晋升时重建。未模拟复用相同连接 ID 的旧包、跨进程晋升和停机时全部待发确认的回收。

Windows Mono Player 每轮对 16 个键写入 128 次，5 组交替测量。单接收者中位 18.9 → 19.3 微秒，P95 为 19.9 → 20.2 微秒。8 个接收者中位 20.5 → 21.1 微秒，P95 为 21.6 → 22.4 微秒。最大增幅分别为 2.93% 与 3.70%。数据见本机 `R4Evidence/deltaAB`。

### RPCBatch 与 RPCModule

采用两个原型。按阶段 1 相同口径，宿主直接成员和字段分别有以下变化。

| 类 | 成员行数 | 字段 | 集中的写入与保留的职责 |
| --- | ---: | ---: | --- |
| [RPCBatch](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCBatch.cs) | 1,040 → 802 | 24 → 19 | [SharedGroups](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCBatch.SharedGroups.cs) 统一维护成员、反向索引、空闲栈和频道压缩时的重映射。宿主负责逐包编码和发送。 |
| [RPCModule](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCModule.cs) | 1,092 → 1,035 | 10 → 7 | [RPCDispatch](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCDispatch.cs) 选择发送批次，记录即时通道接收状态和强制发送请求，按原顺序刷新。原有重放缓存、校验和不同 RPC 签名的入口仍保留。继续拆这些入口只会增加转发和分散校验。 |

**行为。** [回归用例](../Assets/3rd/PurrNet/Tests/RPCBatchDeliveryTests.cs)覆盖地址列表原地修改、拆组、按频道刷新、重入、晋升与转服清空。品控发现两个接收者会走直接投递，故拆组用例从 3 名接收者开始，先后拆出两名，检查另一频道刷新后的数量和复用。即时请求只作用于不可靠频道。原型和原版都先刷新普通批次，强制发送标志只消费一次。

**预测发送。** 隔离工程引入未修改的 PurrDiction 运行时和代码生成副本。Host 登录后模拟一个非本地接收者，暂停常规 Tick，给预测管理器提供已就绪的帧。通过实际的 `FlushPendingServerFrames` 和生成的 RPC，确认同一渲染帧按顺序生成 `RPCBatchPacket` 并调用 `ITransport.SendMessages`，模拟、回放和无新帧时不重发。原版、差量改动后和两个 RPC 原型的最终版均通过，记录的 26 字节批次相同。该用例验证至发送接口，未运行完整世界模拟、远端解码或公网链路。

**性能。** 8 个接收者、24 条 13 位载荷，计时前逐条解码核对，计时内核对接收者和投递次数，每轮排空本地传输队列。先对两个原型分别交替测 5 组，再与初始运行时做 5 组对照。下表为初始和阶段 2 最终运行时的每轮微秒数。原始记录在本机 `rpcAB`、`rpcDispatch`、`rpcCombined` 和 `r4RpcAll`。

| 8 个接收者 | 中位耗时 | P95 |
| --- | ---: | ---: |
| 逐人投递 | 26.8 → 26.8 | 27.7 → 27.6 |
| 共享批次 | 7.1 → 7.1 | 7.4 → 7.4 |
| 逐步拆组 | 20.1 → 20.3 | 20.9 → 21.2 |
| 分频道刷新 | 10.9 → 10.9 | 11.3 → 11.3 |

### 阶段 2 综合结论

4 个原型均已运行，采用 3 个，位流恢复原版。初始运行时 308/308，候选版 313/313（含阶段 1 新增的 5 项调度内部测试），均含独立预测发送探针。对照用例仅适配私有测试接入点。8,149 条签名一致。与初始播放器对齐重跑完整消息，20 组共 446,453 条，完整记录 240,822,844 字节，内容校验相同。详见本机 `r4OriginalShared.xml`、`r4DispatchFinal.xml` 和 `R4Evidence/r4RpcTrace`。

## 阶段 3 传输

**阶段 3 发现，阶段 5 后已[单独修复](#切片复制修复)。** [ByteData.Duplicate()](../Assets/3rd/PurrNet/Runtime/Transports/Interface/ITransport.cs#L54) 复制长度时从数组第 0 字节开始，忽略非零 `offset`。UDP 回环测试最初用它保存回调数据，期望 `07 00` 时得到 `00 07`。测试已改为在回调内复制 `data.span`，以便独立检查传输层实际提供的字节。当时仅调整测试取样，后续按单独授权修改复制逻辑并重新运行回环。

### 阶段 3 综合结论

采用三项组合。下表的字段按显式序列化及其余实例字段分别计数。三个协作者均为内嵌值类型，未为每条消息创建会话对象。签名对照仍为 8,149 条一致，含 240 个序列化字段和 170 个 RPC。

| 宿主 | 成员行数 | 序列化 / 其余字段 | 状态归属和恢复时机 |
| --- | ---: | --- | --- |
| [UDPTransport](../Assets/3rd/PurrNet/Runtime/Transports/UDPServerConnections.cs) | 555 → 525 | 7 / 13 → 7 / 9 | 四个集合及编号交给 UDPServerConnections。连接前建索引，离开前移除。停服先通知再原地清空，两个清理入口复用 Clear，保留外部持有的集合。 |
| [WebTransport](../Assets/3rd/PurrNet/Runtime/Transports/WebTransportHeartbeat.cs) | 457 → 435 | 11 / 11 → 11 / 8 | 两个时钟及两个关闭标记合并为两个时间戳和一个可空原因。超时仅消费一次，主动关闭一直阻止发送，建立新客户端时恢复。共享发包时钟跨客户端重建保留。 |
| [PurrTransport](../Assets/3rd/PurrNet/Runtime/Transports/PurrTransport.PipeSession.cs) | 1,688 → 1,650 | 12 / 20 → 12 / 19 | PipeSession 独占模式和认证 ID，统一读取小端 ID、校验长度和投递切片。被动断线保留 ID，主动关闭先清会话再关通道。状态回调可同步关闭并影响随后通知的 ID。 |

**回归。** 与阶段 2 的 `4c5ed6b` 比较，加入 20 项用例后双方均 333/333，无跳过。分步 UDP、Web、Pipe 均通过当时的 331 项。品控发现初版测试只直接进入收包入口，后补两项从 ConnectAsPipe 启动并绑定本地 UDP 端口的模式切换测试，在两端版本重跑。覆盖以下路径。

- [UDP 回环](../Assets/3rd/PurrNet/Tests/UDPTransportLifecycleTests.cs)在手动和线程模式分别连接三次，核对非零偏移、双向字节、事件内索引、重复关闭、重新监听后迟到的旧 Peer 和通道值。
- [Web 回调](../Assets/3rd/PurrNet/Tests/WebTransportLifecycleTests.cs)通过实际 SimpleWeb 委托投递心跳、超时和关闭，在断线回调内重建客户端。没有建立真实的 WebSocket 网络会话。
- [Pipe 认证](../Assets/3rd/PurrNet/Tests/PurrTransportPipeTests.cs)使用本地端口和注入的中继帧，覆盖短帧、拒绝、主动与被动断开、认证回调重入和原数组切片。没有连接外部中继或运行真实 WebRTC 协商、浏览器联调。
- 对齐初始 `098fe5f` 播放器复验 20 组同步场景。正式 405,359 包、212,864,500 字节。含预热的完整记录 240,822,844 字节及逐观察者顺序一致。该对照验证上层同步输出，真实 UDP 收发由独立回环用例覆盖。

**性能。** Windows Mono，每轮 256 次操作，预热 300 轮，采样 3,000 轮。分别交替测 5 组，Pipe 复测和集成对照各 7 组。表内为阶段 2 与阶段 3 最终版的每轮微秒数。各组校验和一致，线程分配计数均为零，该 Mono 计数器单独不足以证明零分配。

| 负载 | 中位耗时 | P95 |
| --- | ---: | ---: |
| UDP 真实连接与缺失连接交替查询 MTU、往返时间及映射 | 11.4 → 11.4 | 12.1 → 12.4 |
| Web 客户端收包及超时检查 | 17.4 → 18.0 | 17.9 → 18.2 |
| Pipe 已认证数据帧解析与回调 | 4.0 → 3.9 | 4.0 → 3.9 |

UDP 单项 P95 首测 +6.78%、复测 −4.96%。Web 单项中位 +2.87%、P95 +3.35%。Pipe 首测 +5.13% / +25%，原候选复测为 +2.5% / +7.5%。对收包入口请求内联后两项均为 −2.5%，采用内联版。原始记录在本机 `R4Evidence` 下的 `udpAB`、`udpAgain`、`webAB`、`pipeAB`、`pipeRepeated`、`pipeInline`、`transportInline` 和 `r4TransportTrace`。测试记录为 `r4TransportBaseFinal.xml` 和 `r4TransportFinal.xml`。

**仍然较大的宿主。** PurrTransport 仍有 31 个字段。12 个是资源配置，另有双端通道、中继房间、NAT、WebRTC 及 Pipe 等已有独立组件。UDP 模式和中继端点由两端选路与 NAT 共用，在线名单由中继、直连和离线流程共同更新。再按发送端拆开会产生两份可写状态。暂保留统一路由与通知入口，后续若调整配置需单独复验 PurrDiction 场景和 Inspector。

## 阶段 4 管理器与玩家

采用 3 个类的原型。起点为阶段 3 的 `797067b`。先单独验证完整管理器，再加精简管理器，最后接入玩家凭据索引。独立品控复核两种 Tick 规则、迁移限制、断线原因、订阅和凭据冲突。

| 宿主 | 成员行数 | 序列化 / 其余字段 | 归属和时机 |
| --- | ---: | --- | --- |
| [NetworkManager](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.TransportBinding.cs) | 1,814 → 1,770 | 15 / 20 → 15 / 18 | TransportBinding 保存赋值时取得的 ITransport 和订阅状态，集中对称管理四个事件及 externalPump。运行中和保留客户端时的换层防护仍在宿主。再用 [ClientDisconnectState](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.HostMigration.cs) 同时保留本地停止与被踢事实，先取出并清空，再退出迁移和通知用户。 |
| [RawNetManager](../Assets/3rd/PurrNet/Runtime/Managers/RawNetManager.RoleBindings.cs) | 398 → 270 | 5 / 15 → 5 / 6 | 服务端和客户端各一份 RoleBindings，含六项模块、订阅、Tick 和清理状态。按引用选择一端，换绑时先解除旧 Tick 的三项回调，再挂接并按原顺序重放订阅。Host 只在服务端 Tick 驱动网络。 |
| [PlayersManager](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayerReconnectIndex.cs) | 629 → 555 | 0 / 20 → 0 / 16 | PlayerReconnectIndex 独占四张凭据映射及转服待回归名单。保留首次凭据匹配回填、冲突时保护后登记者、连续转服去重。在线连接仍由原名单管理。 |

**行为核对。** 三次分步各 343/343。根据品控意见补上客户端先启动的分支，并把单次移交扩展为连续两次。补测后的阶段 3 对照和最终版均 344/344，无跳过。详见本机 `r4ManagersBaseFinal.xml`、`r4ManagersInline.xml`。

- [完整管理器](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.cs)逐一核对四个事件中属于该管理器的委托数、外部更新回调、重复赋值、离线替换和迁移保留。复跑监听失败再晋升、停止与被踢同时发生、统计订阅和预测发送。隔离的 PurrDiction 发送探针与原版仍为相同的 26 字节，未覆盖跨进程预测接收和校正。
- [精简管理器](../Assets/3rd/PurrNet/Tests/RawNetManagerLifecycleTests.cs)核对客户端先启动、服务端接管、重复订阅仅退一次、Host 收发、同帧多次刷新及重启换绑。原版停机回调为空，清理标志未开启，旧 Tick 和广播模块持续到下次注册。本轮保留此行为。测试直接投递到 BroadcastModule，原版未自动把传输收包接给它。
- [玩家重连](../Assets/3rd/PurrNet/Tests/PlayersManagerReconnectTests.cs)使用本地认证和合成凭据，覆盖在线替换、迟到断线、晋升、连续移交与相同凭据摘要的覆盖顺序。未执行远端多客户端认证。
- 8,149 条签名一致。Unity Windows Mono 构建成功。另用同一播放器的 Roslyn 引用检查 WebGL、WebGL 客户端、模拟网络、关闭动画、客户端五种条件符号，均编译通过。未执行浏览器或 IL2CPP。阶段 4 重新对齐初始版与候选版的对象 ID，20 组正式 405,359 包、213,004,298 字节，含预热共 240,977,184 字节，双方逐字节一致。不同轮次重新分配 ID，字节总数只在同一次配对内比较。

**性能复测。** 短采样下 Raw Tick 中位数一度 +5.36%，玩家查询 P95 一度 +12.5%。将 Tick 入口改为直接快照两端是否已连接，仍在回调前读完两端。玩家查询入口和索引方法请求内联。复测 9 组后再测 7 组，短样本的 Tick 中位数分别 +3.64% 和 +5.45%，离线绑定 P95 分别 +2.47% 和 +12.20%。为区分计时波动与累计成本，以同一套长采样重新构建 `098fe5f` 和最终候选，交替测 7 组，预热 300 轮后各采样 3,000 轮。下表单位为每轮微秒。

| 负载 | 中位耗时 | P95 |
| --- | ---: | ---: |
| 1,024 对精简管理器 Host Tick | 44.2 → 44.3 | 46.7 → 47.4 |
| 32 次离线重新绑定 | 29.6 → 29.9 | 195.1 → 196.8 |
| 4,096 次双端状态与更新回调查询 | 38.7 → 37.9 | 43.4 → 41.1 |
| 4,096 次玩家凭据命中与未命中 | 81.5 → 80.7 | 89.1 → 85.2 |

长采样未复现超线。传输层与初始版同测 7 组，三项中位变化 −3.39% 至 +3.45%，P95 变化 −2.5% 至 +4.55%。关闭 GC 后重复两次测量，每次 1,024 轮。Tick、状态、凭据、三项传输热路径两版堆增量均为 0，阳性对照可见 1,052,672 字节。离线换层涉及委托分配，累计堆增量 37,650,432 → 37,646,336 字节，换层后的对照受垃圾回收影响。详见本机 `R4Evidence` 下的 `mgrBind`、`mgrRaw`、`mgrPlayers`、`mgrFull`、`mgrInline`、`mgrInlineCheck`、`mgrLong`、`transOrig`、`s4GC` 及 `r4ManagersTrace`。

**再次检查大类。** NetworkManager 仍有 33 个字段。其中 15 个关联场景或资源。双端模块集合、模块绑定和共享消息泵分别负责生命周期、常用模块及事件、实际收发。迁移过程中客户端模块可以保留，服务端模块会重建，两端仍须共享发送时钟。保留这三处边界，避免复制模块集合或为每个角色另建发送时钟。

## 阶段 5 身份、退场与归属

起点为阶段 4 的 `cd91c53`。按对象生命周期顺序分别验证，保留订阅、控制权更新和发包决策的原始时机。

### 双端生成

[NetworkIdentity](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs) 直接成员 2,196 → 2,052 行，11 个显式序列化字段不变，其余 16 → 14。[SpawnLifecycle](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.SpawnLifecycle.cs) 内嵌保存早期回调标记、完整生成计数及延迟队列。角色回调每次执行，共享生成回调在首次完成前执行。退出任一端先减计数并重开早期回调，最后一端退出后才清模块。回池仍在原先的两个时点分别清空队列与早期标志，保留订阅清理的顺序。

[新增 6 例](../Assets/3rd/PurrNet/Tests/NetworkIdentitySpawnLifecycleTests.cs)对照双端回调、单端退出后重生、队列嵌套与异常、回池和晋升。前后均 350/350，8,149 条签名一致。独立复核确认生成后的嵌套类型仍为私有。对照 `r4SpawnBaseFull.xml`、`r4SpawnCandidate.xml` 和 `R4Evidence/spawnAB`。每轮遍历 100 或 1,000 个对象，分别排队、双端生成、客户端退出和身份重置。交替 5 组，每组预热 300 轮后采样 3,000 轮。

| 每轮负载 | 中位微秒 | P95 微秒 |
| --- | ---: | ---: |
| 100 个对象 | 36.1 → 36.7 | 37.8 → 37.7 |
| 1,000 个对象 | 364.0 → 368.6 | 402.9 → 404.5 |

身份仍负责 Unity 生命周期、双端身份、订阅入口和代码生成器要求的模块注册。角色的可见性标志需要在退场回调后更新，不能与回调前变化的已生成计数合并。

### 观察者撤销

[观察者移除用例](../Assets/3rd/PurrNet/Tests/HierarchyObserverRemovalTests.cs)从手动移除和可见性变化进入。先取消当前玩家和对象的过期待发通知，再通知身份，最后读取层级事件的当前订阅者。验证身份回调内更换订阅、重新加入、嵌套排空、重复移除，以及其他玩家的通知保留。对照 352/352。异步取消和销毁仍依靠既有用例与八处调用点的独立静态检查。

第一个原型用代理事件转发，改变了公开访问器的编译器标记，已撤销。第二个原型保留原事件并增加转发委托，无待发通知时的移除中位数两次均 +5.63%，也已撤销。第三个原型用直接调用，将撤销和身份通知放在 ObserverEventBatch，层级在回调返回后读取事件。只请求外层入口内联时中位数 +18.31%。再请求内外两层内联后仍为 +14.08%，P95 +13.89%。撤销两个生产文件的改动，保留原有八处通知逻辑和测试。与 `098fe5f` 对照 [HierarchyV2](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs) 和 [ObserverEventBatch](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/ObserverEventBatch.cs) 均无差异。前者仍为 2,583 行、25 个非序列化字段，继续共用原有的可见性状态和发包流程。

本机 `R4Evidence` 的 `observerBench`、`observerDispatch`、`observerDispatchAgain`、`observerInline`、`pendingFinal` 保存了对照结果。在无待发事件的路径中，每轮 256 次移除，直接调用的两次中位数分别为 7.1 → 8.4 微秒、7.1 → 8.1 微秒。恢复后复测中位数为 7.1 → 7.1 微秒。

### 待生成对象的归属请求

[GlobalOwnershipModule](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/GlobalOwnershipModule.cs) 直接成员 1,018 → 969 行，仍为 11 个非序列化字段。原有列表替换为[内嵌队列](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/GlobalOwnershipModule.PendingQueue.cs)，集中决定接收、按场景和对象取消、超时及何时重试，保留现有列表容量和顺序。队列只存单个对象请求的值，不延长池化消息列表的寿命。待发送的每玩家归属变化、权限复查、刷新批次和中继仍由原模块处理。

[归属请求用例](../Assets/3rd/PurrNet/Tests/OwnershipPendingRequestTests.cs)通过本地 Host 的广播入口投递编码消息，手动生成迟到对象。核对队列总数达到 1,024 时拒收新的客户端请求、释放名额、超过 5 秒才失效、授权再移除、同一 ID 的批量取消、重入时当轮可处理追加请求。品控复核了先出队再回调、二次鉴权与先刷新再转发的顺序。补测请求入队后发起者离开场景，迟到的对象未被授权。对照测试使用原归属队列和当时的层级候选，最终版使用新队列和恢复后的原层级。未做真实公网异步收发。

等待对象重试使用空的层级索引。100 条待处理请求的 9 组复测中位数和 P95 均不变。1,000 条首测中位 +2.31%，P95 +12.77%，复测中位 13.1 → 13.2 微秒，P95 13.7 → 13.9 微秒，未再超线。对象迟到后的应用和丢弃由功能测试覆盖。见本机 `R4Evidence/s5Final` 及 `R4Evidence/s5Repeat`。

### 阶段 5 综合结论

3 项已验证，采用 2 项。最后一次原归属队列对照为 `r4OwnerBasePlus.xml`，最终组合为 `r4Stage5Final.xml`，两次均 358/358，无跳过。观察者逻辑恢复后，生成程序集的 8,149 条签名、240 个序列化字段和 170 个 RPC 与初始版一致。隔离的预测发送探针仍为相同的 26 字节。 Windows Mono 播放器构建成功，另按阶段 4 的方法复验五组条件编译，全部通过。

与初始版 `098fe5f` 对齐的 20 个场景中，正式 405,359 包、212,958,192 字节。含预热合计 446,453 包，240,925,868 字节，逐观察者记录和完整消息均一致。见本机 `R4Evidence/r4Stage5Trace`。本阶段没有变更公开接口、场景、预制体或 PurrDiction 文件。

**阶段 5 结束时的进度。** 当时已核验 15/22，采用 13，位流和层级两项保留原实现。Usage 剩余 61% 时收尾，预留 60% 下限。下次从阶段 6 的 [NTUnreliableSendStream](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformUnreliable.cs#L295) 开始。先固定槽位复用、迟到确认、样本引用计数和数组归还基线，再改运行时。阶段 7 和阶段 8 尚未实施。

## 切片复制修复

阶段 5 之后单独修复 [ByteData.Duplicate](../Assets/3rd/PurrNet/Runtime/Transports/Interface/ITransport.cs#L54)。复制从源数组的 `offset` 开始，长度仍为 `length`，结果持有独立数组并从 0 开始。有效空切片、无效默认值的异常及原有签名保持不变。

[直接与通用复制测试](../Assets/3rd/PurrNet/Tests/ByteDataDuplicateTests.cs)覆盖整个数组、前缀、中间、尾部、末端空切片、源数组被复用和注册的 PurrCopy。UDP 双模式回环也恢复为实际调用 Duplicate。修复前 12 项定向用例中 4 项失败，分别为两个非零偏移及两种 UDP 回环。修复后补齐两项边界测试，完整 PlayMode 365/365 通过，含预测探针。见本机 `r5SliceBefore.xml` 和 `r5SliceFixed.xml`。这是单独授权的行为修复，未计入 22 项架构原型。

## 阶段 6 变换同步

以 `579ac82` 为本阶段起点，`2397752` 单独保存运行时组合，再验证嵌套配置。以下行数只计直接成员，字段只计显式实例字段。拆出的协作者仍在同一条调用链，行数下降不代表全部代码量下降。

| 类 | 直接成员行数 / 字段 | 责任边界 |
| --- | --- | --- |
| NTUnreliableSendStream | 97 / 23 → 57 / 17 | [NTSendSlots](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NTSendSlots.cs) 按注册槽位统一扩容、换样本、复制跟随者和撤销例外。确认窗口及代次覆盖留在各自发送流。 |
| NetworkTransformModule | 1,574 / 23 → 1,464 / 21 | [TransformRegistry](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.TransformRegistry.cs) 同时维护按网络 ID 排序的遍历表、稳定槽位和空闲栈。退场分两步，清理在途发送前不能重用槽位。 |
| NetworkTransform | 1,475 / 36 → 1,418 / 34 → 1,384 / 26 | [ControlState](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.ControlState.cs) 管理本地控制、已连接的所有者和生成状态。换主先刷新再升代，断线先升代再刷新。配置独立分为三组。 |

### 行为与资源

- [槽位测试](../Assets/3rd/PurrNet/Tests/NetworkTransformSlotLifecycleTests.cs)覆盖延迟启用历史基线、16 → 32 → 73 扩容、样本复用、迟到确认和 LIFO 复用。[交接测试](../Assets/3rd/PurrNet/Tests/NetworkTransformHandoffTests.cs)分别断言解压后的远端位置和未经压缩的本地位置，覆盖控制端接管、重连、切换远端和代次回绕。
- 含阶段 7 的先行用例时，原实现、槽位和注册表各 391/391。隔离工程增加补帧探针后运行时和配置版各 392/392，无跳过。补帧探针初版退出时取反射重载有歧义，修正为无参方法后重跑通过。隔离 Host 客户端路径注入一条完整权威帧，推进 3 Tick 并回放 3 次，刚体恢复和累计校正各一次，速度从 0 到 6。另一个探针仍在同帧发送 26 字节。未通过独立客户端、真实抖动或物理步进复验预测玩法。
- [配置](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.Settings.cs)把同步通道、插值缓冲、控制权和时序的 11 个值分入 `_channels`、`_buffer`、`_authority`。仓库内仅 [Player.prefab](../Assets/Demos/Simple/Player.prefab#L60) 直接引用这个脚本，已同步改写这 11 个值。无对应旧路径的实例覆盖。两次独立 Editor 验证的 15 行取值与覆盖记录一致，含变体保存重开、实例撤销重做、部分及全部还原、模型和控制器引用。缩放及父节点同步均关闭，插值掩码保持 255。外部旧项目需要迁移，旧字段不能自动映射到嵌套路径。
- 编织后保留全部公开签名和 170 个 RPC。显式标注序列化的字段 240 → 232，差异仅为旧的 11 个字段替换为 3 个组入口，组内由 Unity 序列化公开值字段。独立品控核对了调用顺序、稳定槽位、弱网迟到确认、字段默认值及编织后的类型可见性。

### 阶段 6 综合结论

将第四轮起点与运行时组合、运行时组合与配置版分别配对。每对校准对象 ID 后运行 20 种负载，覆盖 100/1,000 个对象、1/8 名观察者、静止、移动、丢包、可见性切换和控制权变更。两对各自的 90 条统计、完整字节和顺序相同。每次含预热 41,094 个包，正式 405,359 个包、212,864,500 字节。未确认槽位峰值 43，单观察者同时持有列表 / 条目峰值 10 / 1,744，共享组峰值 38 / 3,205。

- Windows Mono 播放器，300 Tick 预热、3,000 Tick 正式计时，5 次交替运行取中位。槽位单独对照 1,000 对象 × 8 观察者可见性切换，中位耗时 +1.45%，P95 −0.02%。加入注册表后，100 对象 × 8 观察者的 120,634 个正式包与上一版逐字节相同。
- 最终组合对照 `579ac82` 时，20 组中 18 组中位耗时变化 −2.51% 至 +1.11%，P95 变化 −2.26% 至 +2.48%。1,000 个静止对象另做复查。单观察者首测中位 +1.87%、P95 +16.52%，8 观察者中位 +7.54%、P95 +2.02%。 分别轮换 5 个版本各 5 次后，单观察者中位 −0.29%、P95 −16.76%，8 观察者中位 +1.78%、P95 +14.54%。后一项波动较大（基线 119.6 至 173.2 µs，配置版 117.6 至 152.1 µs），再做 11 次新旧交替。最终单观察者中位 −0.57%、P95 −6.97%，8 观察者中位 +1.02%、P95 −7.45%，未复现持续回退。
- 另在 GC 暂停且有 1 MiB 正对照时，比较 1,000 × 8 的 3,000 Tick 托管堆增长。静止、移动、丢包、切换可见性和控制权交接依次为 0、114,688、286,720、114,688、4,096 字节。前后相同。此测量包含原有辅助分配，不能推断每个方法零分配。

阶段 6 采用三项，累计验证 18/22，采用 16，保留原实现 2。下一步分别验证物理和动画。

## 阶段 7 物理与动画

本阶段对照 `95e15b1`。刚体与骨骼运行时见 `e61d87e`，回滚与动画见 `a36924c`，刚体配置分开验证。

| 类 | 直接成员行数 / 字段 | 采用的设计 |
| --- | --- | --- |
| NetworkRigidbodyBase | 2,104 / 36 → 2,053 / 36 → 2,013 / 19 | [校正状态](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/RigidbodyCorrectionState.cs)统一静止停滞、伺服启停及旋转恢复。静止重置保留旋转计时。23 个可调值移至[六组配置](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.Settings.cs)，保留共享策略资产、隐藏的旧速度设置和调试字段。 |
| RollbackModule | 1,640 / 15 → 1,574 / 7 | [ColliderIndex](../Assets/3rd/PurrNet/Runtime/CoreModules/ColliderRollback/RollbackModule.cs#L398)按物理维度组合有序列表和按碰撞体查询的映射。注册与有序删除一起维护这些集合，2D、3D 继续共用去重集合。 |
| NetworkBones | 491 / 22 → 392 / 18 | [NetworkBoneRig](../Assets/3rd/PurrNet/Runtime/Components/NetworkBones/NetworkBoneRig.cs)管理渲染器和附加骨骼去重、哈希、采样及三通道插值数组。越界告警仍由组件按生命周期去重。 |
| NetworkAnimator | 1,298 / 11 → 1,186 / 11 | [ActionQueue](../Assets/3rd/PurrNet/Runtime/Components/NetworkAnimator/NetworkAnimatorLogic.cs)把租借、相邻替换、批末去重和归还集中处理。字段总数持平。仅原有六类动作跨间隔去重，ResetTrigger 和 IK 仍只合并相邻同键操作。 |

### 经验证后调整的实现

- 回滚第一版把历史和边界引用打成一条记录。5 组交替测量后再测 5 组，64 个碰撞体的未命中射线中位耗时在 3D 上均增加 83.33%，2D 均增加 90.91%。放弃此布局。第二版保留各自的连续列表，查询循环与原逻辑相同。独立品控逐项比对了物理宏、手动采样、同 Tick 去重和有序移除。
- 首版骨骼容器和刚体分组在源码中是私有嵌套类型，编织后会成为公开类型。改用程序集内部类型后重跑签名比对。相对第四轮起点，公开 C# 接口和 170 个 RPC 完全一致。显式序列化标注由 240 减至 215，差异只有变换、刚体原 34 个字段和 9 个新入口。9 组仍保存全部 34 项设置，外部项目须自行迁移旧路径。
- 新的动画测试夹具在重置身份后调用延迟销毁。池化身份会拦截这次销毁，后续场景扫描可能复用残留对象。原版和候选日志中均发现 `NetworkBones.SendTransforms` 在停服后访问 MTU。改为禁用、重置后即时销毁测试对象，同步修正交接和 3 个原有夹具。清理仅限测试代码。后续完整运行不再出现该异常。

### 阶段 7 综合结论

- 先跑含新增用例的原版 394/394。刚体和骨骼、回滚和动画、刚体分组各自的最终组合均 394/394，无跳过。覆盖[双物理校正](../Assets/3rd/PurrNet/Tests/NetworkRigidbodyCorrectionLifecycleTests.cs)、[共享策略和切换所有者](../Assets/3rd/PurrNet/Tests/NetworkRigidbodySharedSettingsTests.cs)、[历史对齐与命中次序](../Assets/3rd/PurrNet/Tests/RollbackHistoryIndexTests.cs)、[骨骼重生与分片](../Assets/3rd/PurrNet/Tests/NetworkBonesLifecycleTests.cs)及[真实出站动画 RPC 解码](../Assets/3rd/PurrNet/Tests/NetworkAnimatorQueueTests.cs)。动画测试使用禁用的 Animator，未验证完整控制器的视觉求值。
- 仓库内未找到直接保存这两种刚体组件的预制体或场景。隔离 Editor 为 2D 和 3D 各创建预制体，逐项修改全部 26 个原配置值，核对默认、编辑、重新加载、实例覆盖与还原。两版记录逐字节相同。两对象共用策略时，改变一方的控制权和策略不会释放另一方的实例。
- Windows Mono 播放器，按阶段 6 的 300 + 3,000 Tick 交替测 5 组。表内为各组统计的中位数，单位 µs。动画短批每轮 16 次，每批 4 条动作。结果限于探针覆盖的方法，不包括完整物理仿真、动画求值和发包耗时。

| 相对阶段 7 起点 | 中位耗时 | P95 |
| --- | ---: | ---: |
| 3D 静止检查 / 16 次恢复 | 21.9 → 21.9 / 22.6 → 22.7 | 22.4 → 22.6 / 23.0 → 23.1 |
| 2D 静止检查 / 16 次恢复 | 20.6 → 20.7 / 24.1 → 24.1 | 21.4 → 21.4 / 24.5 → 24.9 |
| 64 × 2 历史写入 / 插值 | 37.3 → 37.4 / 24.0 → 23.9 | 44.5 → 45.1 / 25.4 → 25.3 |
| 3D / 2D 未命中查询 | 2.4 → 2.4 / 2.2 → 2.2 | 2.4 → 2.5 / 2.3 → 2.3 |
| 动画短批 / 56 动作 | 8.5 → 6.9 / 28.3 → 24.3 | 8.6 → 7.2 / 29.3 → 26.5 |
| 24 骨骼推进 / 重建 | 3.6 → 3.6 / 19.6 → 19.7 | 3.7 → 3.6 / 40.7 → 34.5 |

另用 1 MiB 正对照验证托管堆采样。预热 128 轮、暂停 GC 后独立测两次，11 组稳态方法各 1,024 轮前后均未检测到堆增长。骨骼重建原本需要分配，每 32 轮原版 737,280 至 745,472 字节，组合版 733,184 至 737,280 字节。此结果不能排除采样粒度以下的小额分配。

阶段 7 采用四项，累计逐类验证 22/22，采用 20，保留原实现 2。

## 阶段 8 组合复验

第四轮从 `098fe5f` 开始，运行时与配置截至 `4072a88`。最终结论为 22 项均已验证，采用 20 项，BitPacker 和 HierarchyV2 保留原实现。ByteData 的切片修复独立统计。

### 全链路与边界

- **测试**　Unity 2022.3.62f3 在隔离工程通过 395/395 项。仓库内 PurrNet 套件 393 项，隔离预测探针 2 项。无跳过、无重试。独立品控复核了测试报告和清理路径，运行日志仅有订阅异常隔离用例预期的两条异常。两个隔离工程各 500 份 PurrNet 运行时源码与工作树一致。
- **连续场景**　[NetworkLifecycleIntegrationTests](../Assets/3rd/PurrNet/Tests/NetworkLifecycleIntegrationTests.cs) 在本地服务器走完登录、场景就绪、生成、换主、超时接管、相同凭据重连、退场、同一实例换 ID 再生和停服。模拟远端连接、登录及入站消息，直接注入权威位姿，禁用定向出站 RPC。未覆盖独立客户端的渲染。旧确认、异常重试、对象池订阅和 UDP 的两种回环测试也通过。
- **预测**　同帧发送探针的 Host 批次仍为 26 字节。另一条测试借用 Host 的客户端模块，临时模拟客户端角色并注入一条真实编码的权威检查点。3 次前推、3 次回放、一次恢复和一次误差累计，随后第二次 Update 没有重复校正。未改仓库内 PurrDiction，未复验跨进程物理世界或公网抖动。
- **消息**　第四轮起点与终版在独立播放器中按相同 ID 和输入对照，20 种场景的 90 行统计及完整字节一致。正式消息 405,359 条，共 212,864,500 字节，另有 41,094 条预热消息。独立的双向编解码检查中，原版写、终版读写、原版再读通过，20,167 字节完全相同。这里的跨进程对照采用本地文件交换。
- **构建**　Windows Mono 播放器和 Editor 测试正常。另按 Unity 的响应文件及本地引用做 11 组 C# 编译，覆盖精简 Player、WebGL、精简 WebGL、模拟网络、禁用动画、Addressables 的 Editor/Player/WebGL、仅 2D、仅 3D 及双物理关闭。全部成功。WebGL 仅编译，未验证浏览器、IL2CPP、Unity 6 专用分支、真实 WebRTC 协商或外网中继。
- **资源**　[SimpleSetup](../Assets/3rd/PurrDiction/Examples/SimpleSetup.unity) 的 30 Hz、Web 端口 5001、UDP 端口 8800、预制体集合和可见性引用保持原值。该场景原有两处管理器配置引用以及 MinimalSetup 的一处仍未解析。静态核对还发现 SimpleSetup 另外五处脚本或材质 GUID 在当前资源及包缓存中找不到，均为基线已有。共享资产、业务代码、场景、既有脚本 GUID 和 PurrDiction 均未改动。唯一随组件迁移的业务资源是 Player.prefab 的 NetworkTransform 配置。从原版重放字段映射与工作树一致，重复映射零改动。

### 累计性能复验

对照 `098fe5f` 与最终运行时，使用同一台机器和 Windows Mono 播放器。每个负载交替运行 5 组，单组预热 300 轮、采样 3,000 轮。每个指标逐组取中位数，变化率以原版为分母。详见[各组计时样本](./purrnet-round4-samples.csv)。`matched_counter` 按场景记录两版一致的正式包数、操作结果校验值或对象复用顺序校验值，池峰值按对象数记录。

- **变换同步**　20 种负载的中位耗时变化为 −4.92% 至 +3.80%，P95 为 −16.10% 至 +3.88%。两项最大增幅都在 1,000 个移动对象、8 名观察者的场景，中位 1,342.2 → 1,393.2 µs，P95 1,625.0 → 1,688.1 µs。最终的 [90 行逐观察者数据](./purrnet-observer-metrics.csv)与仓库已有统计逐行相同，完整二进制按同次运行的两端分别核对。
- **物理与动画**　12 种负载的中位耗时变化为 −18.82% 至 +1.02%，P95 为 −17.44% 至 +0.58%。两组未命中查询的中位数均持平，长动画批次中位耗时 28.2 → 24.3 µs。
- **集中回池**　预制体池和场景池各测 100 与 1,000 个实例。每轮先全部借出，场景池同时验证重认领与剩余项回收，再核对回池数量。两版的顺序校验值相同，借出与空闲峰值均等于对应对象数。4 种负载的中位耗时变化为 −0.36% 至 +0.06%，P95 为 −1.76% 至 +1.79%。这项测试验证身份池的集中取还，未叠加观察者发包。

以上 36 种负载的 180 组新旧对照均核对计数或结果，按各负载 5 轮统计的中位数判断回退。个别单轮仍有波动。分配另用阶段 6、7 的暂停 GC 和正对照检查，不能从计时器的分配计数推断零分配。

### 配置路径对照

外部项目如需采用本版，应先在副本上迁移旧预制体、场景、变体覆盖和按字符串访问的字段路径。将原名称去掉开头的下划线，加上对应组名和点号。例如 `_syncScale` 迁至 `_channels.syncScale`。下表以第四轮起点为准。控制权字段在两个组件上同名，均迁至各自的 `_authority.ownerAuth`。旧的 `_clientAuth` 别名需按控制权字段处理。仓库内没有引入运行时双写或通用迁移器。

| 组件 | 组入口 | 组内字段 |
| --- | --- | --- |
| NetworkTransform | `_channels` | `syncPosition`、`syncRotation`、`syncScale`、`syncParent` |
| NetworkTransform | `_buffer` | `interpolateSettings`、`minBufferSize`、`maxBufferSize`、`characterControllerPatch` |
| NetworkTransform | `_authority` | `ownerAuth`、`interpolationTiming`、`adaptiveSynchronization` |
| NetworkRigidbodyBase | `_authority` | `ownerAuth`、`space`、`syncParent`、`useParentFramePositionError` |
| NetworkRigidbodyBase | `_smoothing` | `interpolationDelay`、`autoInterpolationDelay`、`predictionFactor`、`maxExtrapolationDuration` |
| NetworkRigidbodyBase | `_spring` | `positionStrength`、`correctionRange`、`rotationCorrection`、`rotationStrength` |
| NetworkRigidbodyBase | `_snap` | `hardSnapDistance`、`resetLinearVelocityOnSnap`、`hardSnapAngle`、`resetAngularVelocityOnSnap`、`acceptableRotationError` |
| NetworkRigidbodyBase | `_recovery` | `stallRecoveryDelay`、`settledSnapPositionError`、`hardSnapOnStall` |
| NetworkRigidbodyBase | `_thresholds` | `positionChangeThreshold`、`rotationChangeThreshold`、`velocityStopThreshold` |

### 22 个目标类的最终复查

同一套 Roslyn 统计合并所有 partial，排除嵌套类型内部成员、常量、静态字段和自动属性的隐式字段。直接成员行数合计 25,297 → 23,625，显式实例字段 491 → 390。达到 1,000 行的类从 14 降至 11，达到 20 个字段的类从 17 降至 7，同时达到两项的类从 9 降至 6。

统计直接成员只能衡量宿主承担的职责。全包 Runtime 共修改或新增 64 个 C# 文件，Git 差异为增加 3,372 行、删除 2,596 行，净增加 776 行。分组没有消除原本要保存的数据。以阶段 6 和 7 为例，发送槽位、注册表、控制状态、骨骼容器、回滚索引、动画队列分别有 110、136、56、117、49、81 行直接成员。控制状态另有 3 个自动属性。6 个刚体配置组仍保存 23 项设置，3 个变换配置组仍保存 11 项设置。

| 目标类 | 成员行数 | 实例字段 | 其中显式序列化 | 保留的边界与理由 |
| --- | ---: | ---: | ---: | --- |
| HierarchyV2 | 2,583 → 2,583 | 25 → 25 | 0 | 保留原实现。观察者分发原型在连续测量中超线，退场与延迟可见性仍共用现有队列。 |
| NetworkIdentity | 2,196 → 2,052 | 27 → 25 | 11 | 双端角色、父子关系与生成事件共用身份。重复生成与末端退场已由 SpawnLifecycle 统一判断，回池时仍须按身份的固定顺序清理订阅。 |
| GlobalOwnershipModule | 1,018 → 969 | 11 → 11 | 0 | 待认领队列已接管取消和重试，权限检查留在模块。 |
| NetworkTransform | 1,475 → 1,384 | 36 → 26 | 3 | 通道、插值缓冲、控制权和时序分组保存。采样、代次、接收及回放分别已有状态持有者，同 Tick 的捕获顺序留在组件。 |
| NetworkTransformModule | 1,574 → 1,464 | 23 → 21 | 0 | 按 ID 遍历和复用槽位同属注册表。发送组、扇出与确认必须使用同一 Tick 和注册代次，模块保留调度入口。 |
| NTUnreliableSendStream | 97 → 57 | 23 → 17 | 0 | 槽位数组由一处扩容，确认窗口仍按连接独立。 |
| RPCBatch | 1,040 → 802 | 24 → 19 | 0 | 组成员、反向索引和空闲槽统一维护。 |
| RPCModule | 1,092 → 1,035 | 10 → 7 | 0 | 批次及强制刷新归调度器。不同签名的收发入口共享权限检查与重放逻辑，逐签名拆类会重复校验。 |
| DeltaModule | 1,018 → 956 | 21 → 14 | 0 | 发送索引和最近访问缓存共用生命周期。 |
| BitPacker | 1,141 → 1,141 | 5 → 5 | 0 | 保留原实现。游标组合原型超过性能阈值，缓冲区仍由原类管理。 |
| NetworkRigidbodyBase | 2,104 → 2,013 | 36 → 19 | 9 | 六组配置和单一纠偏状态已分开。剩余接口负责物理适配、父系变换和权威状态应用，须在同一校正周期按序执行。 |
| RollbackModule | 1,640 → 1,574 | 15 → 7 | 0 | 一个索引管理一个物理维度。查询保留 2D 和 3D 各自的结果类型、无分配缓存和命中顺序，放弃复制成对引用的遍历。 |
| NetworkBones | 491 → 392 | 22 → 18 | 8 | 骨骼顺序与插值缓冲一起重建，组件保留分片和发送。 |
| NetworkAnimator | 1,298 → 1,186 | 11 → 11 | 4 | 队列接管租借与去重。公开转发方法仍逐项更新 Unity Animator，保持原有参数及即时副作用。 |
| NetworkManager | 1,814 → 1,770 | 35 → 33 | 15 | 配置占 15 项。传输订阅与迁移退出标记已收拢，双端启动和停机仍共用同一管理器与模块实例。 |
| RawNetManager | 398 → 270 | 20 → 11 | 5 | 双端绑定各自管理模块、订阅、Tick 和清理。 |
| PlayersManager | 629 → 555 | 20 → 16 | 0 | 重连凭据和转服待回归名单统一维护，在线连接分开管理。 |
| PurrTransport | 1,688 → 1,650 | 32 → 31 | 12 | 12 项是资源配置。两端选路、直连、中继与离线通知共用端点和在线名单，拆为两张可写表会引入同步问题。 |
| UDPTransport | 555 → 525 | 20 → 16 | 7 | 连接索引与释放路径集中维护。 |
| WebTransport | 457 → 435 | 22 → 19 | 11 | 关闭标志和心跳统一维护，跨客户端重建保留发包时钟。 |
| NetworkAssets | 490 → 323 | 22 → 13 | 6 | 资源索引与共享资产配置分开。 |
| StatisticsManager | 499 → 489 | 31 → 26 | 13 | 配置占 13 项。发送探针已有独立计划，界面采样和收包停滞统计仍从同一连接读取。 |
