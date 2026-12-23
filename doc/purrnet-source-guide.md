# PurrNet 源码导读

按 Learn_Purrnet 工程本轮架构重构后的源码和场景配置整理。版本为 [PurrNet 1.27.0](../Assets/3rd/PurrNet/package.json) 和 [PurrDiction 1.6.0](../Assets/3rd/PurrDiction/package.json)。下文聚焦常规客户端、服务端及 Host 模式。文中断点用于跟读源码。

**第一次读，先跟着一个角色走。** 打开 [SampleScene](../Assets/Demos/Simple/SampleScene.unity#L1433)，从 [DemoPlayer.Update](../Assets/Demos/Simple/Scripts/DemoPlayer.cs#L31) 看谁能移动，再逆推谁给了它所有权、谁把它发给其他玩家。读完第 2、3 节后，再到第 4 节看网络包。

## 1　从 NetworkManager 找到负责的模块

下图按职责归类。服务端和客户端各自启用一套模块，图中只展开其中一套。

```text
NetworkManager
├─ Transport                               连接与字节收发
├─ NetworkRules / NetworkPrefabs            默认权限与预制体注册
├─ MessagePump                             收包、延迟处理与发送刷新
└─ ModuleBindings + ModulesCollection       按角色装配模块并驱动回调
   ├─ TickManager                          何时处理消息与推进逻辑
   ├─ BroadcastModule                      Connection 级类型消息
   ├─ AuthModule + PlayersManager          Connection ↔ PlayerID
   ├─ PlayersBroadcaster                   PlayerID 级类型消息
   ├─ ScenesModule                         SceneID ↔ Unity 场景实例
   ├─ ScenePlayersModule                   哪些玩家已加入、已加载
   ├─ HierarchyFactory
   │  └─ HierarchyV2 × 每个场景
   │     └─ NetworkID → NetworkIdentity    生成、销毁与观察者
   │        └─ NetworkModule × 同步字段    SyncVar、SyncList 等
   ├─ GlobalOwnershipModule                玩家与所属身份的映射
   ├─ RPCModule                            定位接收对象与方法
   └─ NetworkTransformFactory
      └─ NetworkTransformModule × 每个场景  批量同步位置、旋转等
```

看对象时可以沿树往下找。看数据包时则横向追踪多个服务。例如，SyncVar 属于某个网络身份，值更新时会借助 RPCModule，再经玩家消息、连接消息和 Transport 送到远端。

从 [ModulesCollection.RegisterModules](../Assets/3rd/PurrNet/Runtime/Managers/ModulesCollection.cs#L88) 跟进 [NetworkManager.RegisterModules](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1191)。常规启动时，管理器选中当前端的 `ModuleBindings`，由它[创建并按顺序添加模块](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.ModuleAssembly.cs#L9)，随后[恢复管理器订阅](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.Subscriptions.cs#L137)。回到模块集合后，按顺序逐个调用 `Enable`，按接口登记连接、收包、更新和批处理回调。

| 范围 | 负责什么 | 从哪里看 |
| --- | --- | --- |
| 网络入口 | 启停角色、绑定传输、管理两端模块 | [NetworkManager](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L842) · [GenericTransport](../Assets/3rd/PurrNet/Runtime/Transports/Interface/GenericTransport.cs#L95) |
| 每个运行角色 | 驱动时间、收发类型消息、认证、玩家表、场景成员和 RPC | [INetworkModule](../Assets/3rd/PurrNet/Runtime/Managers/INetworkModule.cs#L5) · [场景相关模块的装配](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.ModuleAssembly.cs#L60) |
| 每个网络场景 | 保存身份表，管理生成、销毁、可见性和位姿同步 | [HierarchyFactory](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyFactory.cs#L104) · [NetworkTransformFactory](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformFactory.cs#L69) |
| 每个网络身份 | 记录 ID、owner、观察者、生命周期，挂载同步字段 | [NetworkIdentity](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L18) · [NetworkModule](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/NetworkModule.cs#L15) |
| 编译阶段 | 给 RPC 生成发送包装和接收分派，生成序列化器及对象模块初始化代码 | [PostProcessor](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs#L4414) · [注册对象模块](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs#L5327) |

在 Inspector 里改启动选项时，从 [NetworkManagerInspector.OnEnable](../Assets/3rd/PurrNet/Editor/NetworkManagerInspector.cs#L38) 跟到[配置分组](../Assets/3rd/PurrNet/Editor/NetworkManagerInspector.Settings.cs)。启动、连接与共享资源、运行参数分别绑定同一个管理器上的属性。旧场景里的 `_tickRate` 等字段仍在原路径。

### Host 为什么有时会执行两次

[StartHost](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1668) 在常规模式下依次启动服务端和客户端。两端共用一个管理器，但各有一个 `ModulesCollection`。在 Host 上 `isServer`、`isClient` 可以同时为真。回调里的 `asServer` 表示本次执行的身份。

- 查看指定端的服务，使用 [`GetModule<T>(asServer)`](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L873)。`playerModule`、`sceneModule`、`tickModule` 这几个快捷属性优先返回服务端实例。
- 同一对象在两端完成生成时，[OnSpawned(bool asServer)](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L1221) 可以各调用一次。无参 `OnSpawned()` 在本轮生成第一次完成时调用一次。需要只做一次的初始化可以放在无参回调里。
- [OnServerTick 和 OnClientTick](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1219) 都能发出公开的 tick 事件。服务端正常驱动时，内部收发循环由它统一推进。如果某段业务只应在服务端运行，在回调入口先判断 `asServer`。
- 断开连接时，[RunPendingCleanup](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.ModuleBindings.cs#L85) 处理当前端的收尾。客户端晋升为服务端时，[AdoptPromoted](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.ModuleAssembly.cs#L100) 接管迁移过来的模块。

## 2　一个客户端如何变成场景中的角色

| 阶段 | 产生的结果 | 推荐断点 |
| --- | --- | --- |
| 传输建立 | 得到 `Connection`，可以传字节 | [AuthModule.OnConnected](../Assets/3rd/PurrNet/Runtime/CoreModules/Auth/AuthModule.cs#L167) |
| 认证通过 | 服务端为连接分配或恢复 `PlayerID`，下发登录响应、玩家快照 | [PlayersManager.OnClientAuthed](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayersManager.cs#L635) |
| 本机身份确定 | 客户端触发 `onLocalPlayerReceivedID`。玩家快照还会让已有玩家触发 `onPlayerJoined` | [OnClientLoginResponse](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayersManager.cs#L732) |
| 加入场景 | 服务端记录谁应加入哪个 `SceneID`。公开场景可自动加入，私有场景显式邀请 | [ScenePlayersModule.AddPlayerToScene](../Assets/3rd/PurrNet/Runtime/CoreModules/Scenes/ScenePlayersModule.cs#L370) |
| 加载完成 | 客户端先发出本地加载事件，再报告完成。服务端检查归属、去重，触发 pre、loaded 和 post 三阶段事件 | [OnClientSceneLoaded](../Assets/3rd/PurrNet/Runtime/CoreModules/Scenes/ScenePlayersModule.cs#L183) · [RemoteClientLoadedScene](../Assets/3rd/PurrNet/Runtime/CoreModules/Scenes/ScenePlayersModule.cs#L204) |
| 已有对象同步 | 在 pre 阶段按该玩家重算已有根对象可见性，发送应补齐的身份 | [HierarchyV2.OnPlayerLoadedScene](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L1125) |
| Simple 生成新角色 | 服务端的可选组件选出生点，实例化预制体，按需调用 Spawn，再执行 `GiveOwnership(player)` | [PlayerSpawner](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/PlayerSpawner.cs#L128) · [DemoSpawnPoints](../Assets/Demos/Simple/Scripts/DemoSpawnPoints.cs) |

**连上了却没有角色时，先确认客户端拿到了自己的 ID。** 然后对照服务端的 `onPlayerLoadedScene` 是否收到同一个玩家和场景，最后看预制体注册、Spawn 权限和观察者列表。

### 身份如何定位

- `Connection` 标记一次传输连接，`PlayerID` 标记玩家。重连时连接可能变化。`PlayersManager` 根据 cookie 判断身份，[PlayerConnectionIndex](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayerConnectionIndex.cs#L43) 维护在线列表和连接与玩家之间的双向索引。
- [GlobalNetworkID](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/GlobalNetworkID.cs#L5) 由 `SceneID + NetworkID` 组成。一个 GameObject 上可以有多个网络身份组件，[各自有独立的 ID](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L2128)。`NetworkID.scope` 用于区分创建方分配的编号，转移所有权时 `scope` 保持不变。
- [NetworkBehaviour](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkBehaviour.cs#L3) 是 `NetworkIdentity` 的空抽象子类。[NetworkTransform](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs#L18) 直接继承 `NetworkIdentity`，所以 Simple 的业务脚本照样可以写成普通 `MonoBehaviour`。
- [NetworkModule](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.Modules.cs#L15) 由父身份和模块索引定位，如 `SyncVar<T>`。管理器级接口 `INetworkModule` 则用于整个网络端的服务。[身份模块注册表](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.Modules.cs#L28) 为声明为空的模块保留 RPC 编号。生命周期回调只遍历已注册的非空模块。
- [IdentityRoleState](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/IdentityRoleState.cs#L7) 分端保存 ID、owner、生成标记和层级引用。Host 上的 [owner](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L396) 读取服务端状态。要查看指定端的 ID，可用 `GetNetworkID(asServer)`。

### 动态生成、观察和销毁

1. 动态预制体进入 [InternalSpawn](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L1810)，检查场景、预制体信息及权限，分配 ID 并注册身份。[SpawnedIdentityRegistry](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/SpawnedIdentityRegistry.cs#L32) 同步维护 ID 索引和遍历顺序。预先放在场景中的身份由 [ScenePrototypes.Setup](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.ScenePrototypes.cs#L37) 记录初始状态，清理时通过 [RestoreDefaults](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.ScenePrototypes.cs#L142) 恢复。
2. 服务端按可见性确定接收者。[SpawnPacketBatcher](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/SpawnPacketBatcher.cs#L60) 按玩家汇集生成和销毁消息，[SpawnCompletionQueue](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/SpawnCompletionQueue.cs#L87) 管理本地生成完成回调及远端完成通知。
3. 远端建立或复用实例。[OnFinishSpawnPacket](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L542) 把完成通知交给 [PendingSpawnQueue](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/PendingSpawnQueue.cs#L71)。若正在异步创建对象，可继续跟进 [AsyncSpawnCoordinator](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/AsyncSpawnCoordinator.cs#L29)。

| 问题 | 决策依据 |
| --- | --- |
| 归谁所有 | [GlobalOwnershipModule](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/GlobalOwnershipModule.cs#L555) 处理授权，[SceneOwnership](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/SceneOwnership.cs#L68) 更新所在场景的归属索引和身份状态。`isOwner` 判断当前本地玩家是否为 owner。 |
| 谁能写这个状态 | [IsController(ownerHasAuthority)](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L341) 在关闭 owner 授权时选择服务端，开启时优先选择在线 owner，没有在线 owner 时回退服务端。每个同步组件可有自己的设置。 |
| 谁能收到 | 服务端按场景、父级和[可见性规则](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/VisilityV2.cs#L339) 维护[观察者列表与成员索引](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/IdentityObservers.cs#L8)。同步模块还可用 `ownerOnly` 缩小接收范围。 |

玩家离开可见范围时，服务端可以只向该玩家发 Despawn。服务端对象和其他玩家的副本仍可存在。要跟读真正的注销流程，从 [HierarchyV2.Despawn](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L1993) 进入。对象回池时，[ResetIdentity](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L818) 重置双端状态并调用 [IdentitySubscriptions.Reset](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/IdentitySubscriptions.cs#L240) 清理订阅。

跟读对象复用时，从 [PutBackInPool](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/Pool/HierarchyPool.cs#L286) 看当前对象归哪个池。[IdlePieces](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/Pool/HierarchyPool.Pieces.cs#L11) 在禁用和重设父节点之后才让对象可取。[ActiveScenePieces](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/Pool/HierarchyPool.Pieces.cs#L124) 优先匹配仍在场景中的对象，最后按子节点在前的顺序归还未认领的对象。

## 3　Simple 的位置怎样出现在另一台机器上

1. [Player.prefab](../Assets/Demos/Simple/Player.prefab#L60) 开启位置、旋转、插值与 `ownerAuth`，关闭缩放和父级同步。[SampleScene](../Assets/Demos/Simple/SampleScene.unity#L1492) 的网络时钟配置为 20 Hz。
2. [DemoPlayer.Update](../Assets/Demos/Simple/Scripts/DemoPlayer.cs#L31) 只让本地 owner 读取输入并改 Transform。各端在 `LateUpdate` 观察实际位移，自行选择跑步动画。
3. [NetworkTransform.OnSpawned](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs#L458) 把组件注册到当前端、当前场景的同步模块。[NetworkTransformRegistration](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransformRegistration.cs#L30) 分别记录两端的模块和索引。[PostBatchNetworkMessages](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformFactory.cs#L96) 调用 [PostFixedUpdate](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.cs#L1451)，采集变化并准备发送。
4. 远程拥有者把位姿变化发给服务端。服务端依据[控制权和观察关系](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.cs#L425) 分发增量。[SendGroups](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.SendGroups.cs#L45) 管理玩家与发送流的双向索引，[GlobalFanout](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.GlobalFanout.cs#L536) 复用共享编码，按玩家补发有差异的部分。
5. 持续更新使用不可靠增量消息，每位玩家独立确认接收进度。排查丢包时，先看 [ProcessAck](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.cs#L323) 和 [BaselineAdoption](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.BaselineAdoption.cs#L83) 如何处理确认掩码与延迟采纳，再看[共享包修复](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.GlobalFanout.cs#L44)。在接收端，从 [Receiver.Decode](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.Receiver.cs#L51) 跟到[插值缓冲区](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.Interpolation.cs#L8)。20 Hz 是调度频率，实际发送还取决于状态变化等条件。

这条路径让拥有者直接报告位置。若规则要求服务端决定移动结果，应用层应提交输入并由服务端模拟。Arena 的做法见第 6 节。

### 刚体同步走哪条路径

使用 NetworkRigidbody 或 NetworkRigidbody2D 时，可从 [PushSnapshot](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.cs#L1064) 跟到 [RigidbodyPlayback](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.Playback.cs#L8)。接收端先把时间戳映射到本地时间，再把位姿、速度和参考系写入环形缓冲区。非控制端通过 [SnapshotSampler](../Assets/3rd/PurrNet/Runtime/Components/NetworkRigidbody/NetworkRigidbodyBase.Playback.cs#L73) 丢弃参考系失效的旧样本，按渲染时间选择插值或限时外推，最后应用预测。排查跨父节点时的跳变可对照[两种物理系统共用的回放测试](../Assets/3rd/PurrNet/Tests/RigidbodyPlaybackTests.cs#L138)。

## 4　一个数据包如何到达接收函数

### 类型消息

以 Arena 的房间请求为例，客户端发请求时还不需要拥有游戏角色。

1. [RoomClient.Send](../Assets/Demos/Arena/Scripts/Runtime/Framework/RoomClient.cs#L20) 调用 `net.SendToServer(new RoomRequest { ... })`。[RoomRequest](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaMessages.cs#L45) 实现 `IPackedAuto`。
2. [NetworkManager.SendToServer](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.Broadcasting.cs#L192) 进入玩家消息层。[BroadcastModule.PackBroadcast](../Assets/3rd/PurrNet/Runtime/CoreModules/Broadcast/BroadcastModule.cs#L264) 用 BitPacker 写入稳定类型 ID 和 `Packer<T>` 编码的负载，再交给 [ITransport](../Assets/3rd/PurrNet/Runtime/Transports/Interface/ITransport.cs#L217)。
3. 对端的 [OnDataReceived](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1800) 按角色转交模块。[BroadcastModule](../Assets/3rd/PurrNet/Runtime/CoreModules/Broadcast/BroadcastModule.cs#L512) 根据类型 ID 分派。[PlayersBroadcaster](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayersBroadcaster.cs#L83) 在服务端从已认证连接取得发送者的 PlayerID，解码消息后执行订阅回调。
4. [ArenaServer.Request](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaServer.cs#L87) 根据真实发送者检查房间和席位，服务端用 [Reply](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaServer.cs#L208) 发回 `RoomMembership`，客户端的 [OnMembership](../Assets/Demos/Arena/Scripts/Runtime/Framework/RoomClient.cs#L40) 更新本地数据。

### 对象 RPC 与 SyncVar

编译期的 [IL 后处理器](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs#L4145) 生成 RPC 包装和接收逻辑。运行期 RPC 复用玩家消息层。普通实例 RPC 先按场景与身份找到目标，再按方法编号分派。[子模块 RPC](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCModule.cs#L819) 还会使用 `childId` 找到字段对应的模块。

| 机制 | 适合表达 | 容易忽略的条件 |
| --- | --- | --- |
| `ServerRpc` | 客户端向服务端请求执行一次操作 | 普通实例调用默认要求所有权。关闭所有权要求后仍检查发送者是否是观察者。业务合法性也要由服务端判断。[权限检查](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.RpcValidation.cs#L24) |
| `ObserversRpc` | 给当前观察者播放一次效果 | 默认由服务端发出，默认不为后来者回放。需要保留最近一次时可选 `bufferLast`。 |
| `TargetRpc` | 向指定玩家返回结果 | 对象 RPC 需要接收端能定位相应身份。 |
| `SyncVar<T>` | 新观察者也应获得的当前值 | 默认服务端写。改变后标脏，按 tick 和发送间隔同步，多个变化可合并。 |

启用 `bufferLast` 后，[RPCReplayBuffer](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCReplayBuffer.cs) 为每个目标分别保存最后一次调用的内容。同一键再次写入时沿用首包的头、签名和回放位置。实例和子模块的缓存随身份移除或场景卸载清理，静态调用由模块保留。

以假设的生命值字段为例，玩家在受击后才看到该角色，只需要当前血量，无需重放过去的每次受击特效。[SyncVar.value](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncVar.cs#L46) 改变后立即触发本地回调，[OnTick](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncVar.cs#L257) 按条件通过 RPC 发送。服务端在 [OnObserverAdded](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncVar.cs#L177) 时向符合条件的新观察者定向发送当前值。Arena 的实际战斗数值保存在预测状态里。

## 5　什么时候收，什么时候发

[TickManager.Update](../Assets/3rd/PurrNet/Runtime/CoreModules/Ticks/TickManager.cs#L191) 使用 Unity 的非缩放时间推进网络时钟。一个渲染帧可能没有网络 tick，也可能补多个。只看常规 tick，可按以下顺序打断点。

1. `onPreTick`。PurrDiction 在这里推进预测模拟。
2. [NetworkManager 内部 OnTick](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1440) 依次执行 PreFixed、[排空延迟消息和收包](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.MessagePump.cs#L42)、Fixed、PostFixed、Batch、PostBatch、发送、清理。这里的 Fixed 是网络模块接口。
3. [公开 onTick(asServer)](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1219) 以及[身份 tick、模块 tick 监听者](../Assets/3rd/PurrNet/Runtime/CoreModules/Ticks/TickManager.cs#L236)，随后进入 `onPostTick`。

因此，在公开 `onTick` 里写入数据时，本轮常规发送阶段已经执行过。即时消息还有 [ReceiveNow](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.MessagePump.cs#L18) 和 [FlushImmediateRPCs](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.MessagePump.cs#L70) 路径。

## 6　Arena 在框架之上加了什么

**房间规则由项目维护。** [ArenaServer](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaServer.cs#L33) 管房号、席位、准备和轮次。[RoomSceneLoader](../Assets/Demos/Arena/Scripts/Runtime/Framework/RoomSceneLoader.cs#L52) 申请私有 Additive 场景，[ArenaSceneLoad.Invite](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaSceneLoad.cs#L71) 把玩家加入场景。等加载确认和席位准备都满足后，[服务端开始本轮](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaServer.cs#L344)。房号、轮次和 SceneID 分开保存，同一房间重开时可以切换场景实例。

**预测是独立扩展。** [PredictionManager](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.cs#L21) 继承 PurrNet 的 NetworkIdentity，并[订阅网络时钟](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.cs#L733)。[PredictedIdentity](../Assets/3rd/PurrDiction/Runtime/Core/PredictedIdentity.cs#L11) 本身继承 MonoBehaviour，由 PredictionManager 管理预测历史。

- [ShooterGame.Begin](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Runtime/ShooterGame.cs#L36) 按席位分配控制者。[ArenaPredictedMotor](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Runtime/ArenaPredictedMotor.cs#L22) 采集、规整输入并模拟位移。[ArenaPredictedMatch.LateSimulate](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Runtime/ArenaPredictedMatch.cs#L48) 在两个角色移动后处理交火、火箭与胜负。
- 客户端本地先预测，预测管理器通过 [ServerRpc](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.cs#L3826) 上传输入。收到服务端确认帧后，客户端可基于已确认状态[重放后续输入](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.cs#L3617)。[ArenaPlay](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Client/ArenaPlay.cs#L70) 从 viewState 取动作，从确认状态取血量和命中反馈。
- [大厅](../Assets/Demos/Arena/Scenes/ArenaLobby.unity#L208) 配置 30 Hz 网络时钟，[对战地图](../Assets/Demos/Arena/Scenes/DuelMap.unity#L621) 和 [合作地图](../Assets/Demos/Arena/Scenes/CoopMap.unity#L746) 配置 15 Hz 服务端状态更新。这是本项目的配置。

**本地跟读提示**　[地图注册](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Runtime/ShooterGame.cs#L27) 使用 `Assets/Arena/Scenes/`，而 [Build Settings](../ProjectSettings/EditorBuildSettings.asset#L15) 列出 `Assets/Demos/Arena/Scenes/`。若创建房间返回地图不可用，先在 [RoomSceneLoader.Load](../Assets/Demos/Arena/Scripts/Runtime/Framework/RoomSceneLoader.cs#L24) 看 `game.scenePath` 与 `index`。若索引为负，流程会在调用 PurrNet 场景加载前退出。
