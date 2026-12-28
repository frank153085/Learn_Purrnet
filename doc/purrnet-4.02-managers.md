# 4.02　管理器、消息循环与角色切换

按[原始清单](../tools/PurrNet/RuntimeScope-eadd859.csv)核对 Managers 下 34 个文件和 CoreModules/Ticks/TickManager.cs。修改其中 8 个。对照提交为 `1400d87`。本轮只调整本地生命周期和事件转发，保留收发批次、时间同步消息和统计包。

## 一次启动对应一次关闭

旧流程在显式停止时由传输层通知了一次，收到断开并清理模块时又通知一次。Host 仅停止客户端就会让仍在运行的服务端失去使用简单事件注册的资源。现在每个角色独立记录是否已启动，显式停止和意外断开共用结束入口。简单事件在第一个角色开始和最后一个角色结束时各调用一次。若应用需要在每个客户端退出时处理逻辑，应订阅带角色参数的 `onNetworkShutdown`。

- [NetworkManager.Subscriptions.cs](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.Subscriptions.cs) 和 NetworkManager.Broadcasting.cs 使用模块就绪状态处理迟到注册。启动分发开始后新增的监听立即补发，当前遍历固定上界。退订先标空，最外层分发完成再压缩列表。同一委托在自己的启动回调中重新注册时，不递归调用同一角色。用户显式多次注册的独立条目仍保留。
- NetworkManager.cs、NetworkManager.ModuleBindings.cs 在启动传输的调用栈内记住停止请求，启动返回时立即执行。销毁时也检查保留的模块，先排空延迟消息。清理时解绑旧 tick、玩家、场景玩家、认证及客户端生成校验回调，清空会话缓存。PurrMonoBehaviour.cs 保存注册时的管理器，停用时在原实例上退订，每个已订阅角色只清理一次。
- [TickManager.cs](../Assets/3rd/PurrNet/Runtime/CoreModules/Ticks/TickManager.cs) 在原 BroadcastModule 上撤销对应角色的处理器及两个即时消息标记。服务端接收 TickManagerRequestLocalTick，客户端接收 TickManagerResponseLocalTick。晋升复用 Enable，重复启用不重复绑定，过期角色的 Disable 不会关闭新角色。管理器另在原 TickManager 上解绑 PreTick、Tick、PostTick。
- StatisticsManager.cs、StatisticsManager.ServerStats.cs 通过原 PlayersManager 订阅探针和客户端帧率消息。销毁时即使已查不到模块也能解除监听。Host 共用一个 ITransport 流量监听源，任一角色继续运行就保留。重复连接不会重置已有测量。禁用界面仍保留回声处理。

## 执行顺序

1. NetworkManager.ModuleAssembly.cs 的添加顺序为 PlayersManager → PlayersBroadcaster → TickManager → BroadcastModule → AuthModule → CookiesModule → DeltaModule → ScenesModule → ScenePlayersModule → NetworkTransformFactory → HierarchyFactory → GlobalOwnershipModule → RPCModule → RpcRequestResponseModule → ColliderRollbackFactory → NetworkLODFactory。开启对应条件时最后添加 AddressablesSyncModule。ModulesCollection.cs 负责模块与监听器列表，保留原启用顺序。
2. [NetworkManager.MessagePump.cs](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.MessagePump.cs) 在双端 Update 后执行 ReceiveNow。两端暂缓普通消息，传输层执行 UnityUpdate，退出时恢复标记。主 tick 依次执行 PreFixed、服务端和客户端积压消息、ReceiveMessages、Fixed、PostFixed、Batch、PostBatch、发送。每轮按服务端、客户端处理，清理反序，以便客户关闭回调能要求同轮清理服务端。Host 由服务端驱动共享 tick。帧末依次刷新两端即时 RPC，按连接刷新失败时回退到整批发送。
3. NetworkManager.HostMigration.cs 记录本地停止和被踢状态。NetworkManager.MigrationFlow.cs 停止并等待旧连接，晋升探测监听成功后迁移保留的客户端模块，改绑为服务端，清理客户端引用并重放服务端广播。完成晋升回调后由 NetworkManager.MigrationRoster.cs 跟踪重连，再按需启动本机客户端。迁服到另一服务端时保留旧状态直到登录被接受，等待期间不执行客户端固定更新及即时 RPC 刷新。

## 其余文件的处理

| 文件 | 评审结论 |
| --- | --- |
| INetworkManager.cs、INetworkModule.cs、IRegisterModules.cs、NetworkModules.cs | 保留管理器接口和模块装配约定，空文件不引入新入口。 |
| NetworkManager.TransportBinding.cs、NetworkManager.Consensus.cs、NetworkManager.Addressables.cs | 传输绑定仍配对挂接和拆除，保留房间会话代次和资源跟踪边界。外部共识服务和可选资源分支未实联。 |
| RawNetManager.cs、RawNetManager.RoleBindings.cs | 独立角色只装配 tick 和广播。保留按插入顺序回放以及手工重复订阅语义。 |
| InstanceHandler.cs、StartFlags.cs | 保留静态实例显式注销、清空及启动配置。 |
| ClientProbeSchedule.cs、PacketLossWindow.cs、PingEstimator.cs、NetworkQualityTransition.cs、TrafficCounter.cs、ServerFrameRateWindow.cs | 采样间隔、丢包窗口、预热、阈值过渡、流量与帧率算法不变。 |
| StatisticsManager.Connection.cs、StatisticsManager.Overlay.cs、StatisticsConnectionLabels.cs、StatisticsTextCache.cs | 保留连接显示、标签和缓存更新逻辑，显示开关独立于网络订阅。 |

## 验证和回退

[新增 7 项回归](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.RoleLifetime.cs)。前五项在修改前分别暴露重复关闭、旧事件源未解绑、晋升后 3 个请求处理器、重复统计监听和自退订跳过后继。另两项检查通知中重新注册，以及启动中要求停止。统计测试主动重复发送连接状态，晋升测试复用 Host 监听探针。全量回归、四条主流程和独立进程结果见[本批验收](purrnet-phase405.md)。

回退时一起恢复管理器角色状态、模块清理与 tick 绑定。统计的两个分部文件须同步还原。恢复调用者旧事件时机后复跑上述测试，保留协议基线。
