# PurrNet 5.03～5.04　传输连接、分片与中继

按[冻结清单](../tools/PurrNet/RuntimeScope-eadd859.csv)核对 Runtime/Transports 中的 25 个文件，5.03 共 13 个，5.04 共 12 个。修改其中 10 个。评审依据为[代码质量标准](code-quality-standard.md)，关注会话所有权、回调重入、失败清理和协议兼容。批次版本、Unity 构建和执行结果以阶段验收记录为准。

## 主要问题与调用方影响

- 旧的复合连接可以命中新连接复用的子传输编号，导致误发或误断。复合层现在只保留活动映射，跨重启延续本地编号。调用方应保存当前 onConnected 给出的 Connection，断开后丢弃。服务端 onDataSent 也返回该编号。无效目标的发送和关闭被忽略，FlushConnection 返回 false，RTT 返回 -1，MTU 采用接口默认预算。
- 同步状态回调可能取消启动、立即重启或在一次发送中发起第二次发送。状态与资源先完成交接，再通知用户。分片在回调结束前独占发送缓冲，Reset 中止余下分片。丢弃通知只保存值，在预算回收后分发。回调异常仍向上传递，未投递的同批通知会清除。
- 中继批量加入时，回调可以发包或再次接收加入通知。共享写入器会覆盖尚未读完的 ID。每次读取现在独立借用池中读取器，在方法结束或异常时归还。登录、房间发现和管道连接在状态通知之前登记取消令牌，避免已取消的启动继续打开通道。
- 保留分片标记 0、1、2，分片头仍为 13 字节。Web 心跳仍是独立单字节 0xFF。中继消息枚举、四字节小端连接 ID、可靠通道编号和 WebRTC 信令字段不变。未修改序列化注册入口或引入新协商步骤。

## 5.03 基础传输

| 文件 | 评审结论 |
| --- | --- |
| CompositeTransport.cs | 改用双向活动映射，断开时移除反查项。显式 Connect 与默认启动共用订阅逻辑，重入期间保留新客户端的订阅。按快照检查批量退出的连接。停止时逐个关闭并退订已监听的子端，清空映射和停止标记后再报告首个异常。 |
| FragmentationLayer.cs | 分离发送回调的缓冲所有权，拒绝越界切片，避免 MTU 加减溢出。清理和驱逐完成后再发丢弃通知，移除发送者时清除对应拒绝记录。 |
| Interface/Connection.cs | 保留结构及运算符。历史等号仅比较编号，Equals 与哈希同时考虑有效位。反查使用字典，避免默认值匹配有效的零号连接。 |
| Interface/GenericTransport.cs | 保留探测前的支持性检查、单次探测限制和超时轮询。外部驱动时由调用方推进消息泵，探测结束走 StopProbe。 |
| Interface/ITransport.cs | 保留 ByteData 切片与 Duplicate 拷贝语义，异步持有方仍须复制。保留默认 MTU 和未知 RTT 的返回值。 |
| Interface/PingResult.cs | 保留 RTT 优先、连接耗时回退和失败时的负值标记。 |
| LocalTransport.cs | 允许 Connecting 回调取消。按会话判断连接通知是否仍有效，重连前发完旧连接双端的断开通知。监听端公布 Disconnected 前先退出现有客户端。队列写入失败时归还借用的 BitPacker，断开前清空旧队列。 |
| NetworkSimulation.cs | 保留延迟与丢包的独立开关及编辑器和构建版的应用条件。 |
| PeerInfo.cs | 保留地址、端口、编号快照。生命周期由 UDPServerConnections 管理。 |
| UDPServerConnections.cs | NetPeer 按实例身份反查，避免相同地址的新旧对端相等。Clear 仍原地清空公开视图，保留原服务端编号重置规则。 |
| UDPTransport.cs | 取消启动后不再打开套接字。显式断开前摘除旧对端，停止通知期间保留旧端点，在通知结束或下一轮监听开始前清除。解析失败时报告一次 ConnectionFailed。忽略重复连接通知，缺少对应对端时不报告发送成功。 |
| WebTransport.cs | 取消监听可发生在服务器构造之前。停止时先清理服务器再通知。超时关闭仅完成原客户端的断开，过滤不存在的服务端连接断开通知。 |
| WebTransportHeartbeat.cs | 保留共享发送时钟、超时值三分之一的间隔、接收续期和主动断开原因优先级。停用超时时不发心跳。 |

## 5.04 中继、发现与 WebRTC

| 文件 | 评审结论 |
| --- | --- |
| AutomaticCloudSetups.cs | 保留 Edgegap 适配开关及条件编译下的默认值。 |
| PurrServicesProjectLink.cs | 保留编辑器配置与构建配置的公开项目键读取规则。未读取实际用户配置。 |
| PurrTransport.cs | 监听和管道先登记取消，客户端等待房间期间也检查取消。用独立读取器解析加入与退出，拦截截断的 ID、重复加入和跨通道残留通知。WebRTC 对端关闭异常时仍收尾对应的主机或客户端通道。客户端断开回调抛错时仍清理 NAT 和通道，忽略递归断开，将回调中的重连请求合并为一次，等旧通道收尾后再加入配置的房间。 |
| PurrTransport.Nat.cs | 保留介绍令牌 6 秒有效期和 0.5 秒重试间隔。介绍状态、对端候选和已选路径保持独立。 |
| PurrTransport.PipeSession.cs | 保留认证和数据帧的长度检查与偏移读取。认证回调同步关闭后按现有约定发布当时的连接 ID。 |
| PurrTransport.RelayChannel.cs | 即使断开中的状态通知抛错，仍在 finally 内检查通道状态。仅在状态仍为 Disconnecting 时完成断开，避免覆盖回调启动的后继连接。 |
| PurrTransport.RelayRoom.cs | 保留服务端和客户端请求隔离、取消时新增请求同轮取消、过期查询不覆盖房间和迁移分配复用。 |
| PurrTransportUtils.cs | 重试等待结束后再次检查取消，避免多发一次请求。保留已有请求成功返回后由调用方判断分配是否可复用的规则。 |
| WebRtc/IPurrWebRtcPeer.cs | 保留可选原生工厂、事件和投递方式接口。模拟对端通过同一工厂接入。 |
| WebRtc/PurrTransport.WebRtc.cs | 关闭前解除对端事件，按快照关闭所有旧对端后重新抛出首个异常。防止递归轮询，清空轮询引用。协商失败后等待中继裁决，直接连接确认时清走另一条路径积压的数据。 |
| WebRtc/PurrWebClient.cs | 保留浏览器专用桥接、代际检查和连接前回退。SimpleWeb 只在回调期间借用池化数据。 |
| WebRtc/WebRtcHostInbox.cs | 保留可靠方式 0 和 2 的入队复制，按原始偏移保存。最多 128 包和 1 MiB，已退出的 ID 在 Clear 前保持退役。 |

## 验证与边界

新增 [TransportSessionBoundaryTests](../Assets/3rd/PurrNet/Tests/TransportSessionBoundaryTests.cs) 覆盖启动回调取消和重试、旧路由失效、分片嵌套发送、过期通知抛错及重入、逆序重组、重复分片、中继批量加入重入和对端清理。复用 LocalTransportSessionTests 的双向队列和归还断言、WebTransportLifecycleTests 的超时和心跳断言、UDPTransportLifecycleTests 的本地回环，以及 PurrTransport 的 NAT、Pipe、RelayRoom、RelayChannel 和 WebRtc 套件。

[CompositeTransportRestartTests](../Assets/3rd/PurrNet/Tests/CompositeTransportRestartTests.cs) 的七例覆盖子端或组合层抛出停机异常、从断开状态或服务端退场通知同步重连、从本地或组合层的连接状态通知替换会话，以及子端先发断开通知再更新状态的情况。断言旧路由失效、其余子端完成关闭、普通重复连接请求被忽略、重启后可用、新连接双向收包及事件次序。同步重连可能在当前回调返回前触发旧客户端的断开通知。组合层能继续关闭其他子端，抛错子端本身的底层资源仍由其实现负责。单个事件内某个订阅者抛错时，不保证同一事件之后的订阅者仍能执行。

[PurrTransportWebRtcTests](../Assets/3rd/PurrNet/Tests/PurrTransportWebRtcTests.cs) 新增两例，分别模拟客户端对端关闭抛错与断开回调抛错，检查递归断开只通知一次、对端移除和通道收尾。重连排队只核对了代码路径，未向外部房间发起连接。[UDPTransportLifecycleTests](../Assets/3rd/PurrNet/Tests/UDPTransportLifecycleTests.cs) 新增一例，离线注入无对端的 UnknownHost 事件，验证重复通知被忽略且下一次连接可以重试。

组合传输补修前，使用项目既有编译响应文件对 Runtime 和首批测试做 Roslyn 静态检查，共 505 个源文件，0 个编译错误。最终批次以阶段验收记录为准。新增测试在本地进程内构造回调和数据帧。原生 WebRTC 模拟仅在编辑器或非 WebGL 条件下编译。离线证据不覆盖真实公网中继、DNS、NAT 路由、浏览器桥接、不同系统套接字超时和真实断网恢复。已发出的外部发现请求仍可能完成，取消只阻止后续尝试和过期结果写回。借用分片和消息切片跨回调使用前必须复制。

## 回退

按批次提交回退，基础传输和中继若分开回退，先撤销中继及对应测试，再撤销基础传输及余下测试。PurrTransport.cs 与 WebRtc/PurrTransport.WebRtc.cs 的收件箱清理职责须同步恢复。若单独回退重连补修，一并恢复 LocalTransport 和 CompositeTransport 的通知顺序及订阅逻辑。回退后重跑上述套件并检查路由 ID、主动关闭原因和分片预算。无需迁移场景、切换协议版本或修改对端配置。
