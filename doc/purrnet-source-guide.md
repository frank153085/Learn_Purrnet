# PurrNet 源码导读

按本机 Learn_Purrnet 工程 `e6c98b0` 的源码和场景配置整理。版本为 [PurrNet 1.27.0](../Assets/3rd/PurrNet/package.json) 和 [PurrDiction 1.6.0](../Assets/3rd/PurrDiction/package.json)。下文聚焦常规客户端、服务端及 Host 模式。断点用于跟读，未启动 Unity 实测。

**第一次读，先跟着一个角色走。** 打开 [SampleScene](../Assets/Demos/Simple/SampleScene.unity#L1433)，从 [DemoPlayer.Update](../Assets/Demos/Simple/Scripts/DemoPlayer.cs#L31) 看谁能移动，再逆推谁给了它所有权、谁把它发给其他玩家。读完第 2、3 节后，再到第 4 节看网络包。

## 1　从 NetworkManager 找到负责的模块

下图按职责归类。服务端和客户端各自启用一套模块，图中只展开其中一套。

```text
NetworkManager
├─ Transport                               连接与字节收发
├─ NetworkRules / NetworkPrefabs            默认权限与预制体注册
└─ ModulesCollection                       当前端的框架服务
   ├─ TickManager                          何时处理消息与推进逻辑
   ├─ BroadcastModule                      Connection 级类型消息
   ├─ AuthModule + PlayersManager          Connection ↔ PlayerID
   ├─ PlayersBroadcaster                   PlayerID 级类型消息
   ├─ ScenesModule                         SceneID ↔ Unity 场景实例
   ├─ ScenePlayersModule                   哪些玩家已加入、已加载
   ├─ HierarchyFactory
   │  └─ HierarchyV2 × 每个场景
   │     └─ NetworkID → NetworkIdentity    生成、销毁与观察者
   │        └─ NetworkModule × 每个字段    SyncVar、SyncList 等
   ├─ GlobalOwnershipModule                玩家与所属身份的映射
   ├─ RPCModule                            定位接收对象与方法
   └─ NetworkTransformFactory
      └─ NetworkTransformModule × 每个场景  批量同步位置、旋转等
```

看对象时可以沿树往下找。看数据包时则横向追踪多个服务。例如，SyncVar 属于某个网络身份，值更新时会借助 RPCModule，再经玩家消息、连接消息和 Transport 送到远端。

[NetworkManager.RegisterModules](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1254) 是看全局依赖最短的入口。方法先创建模块、传入依赖和绑定事件，再将它们加入集合。[ModulesCollection.RegisterModules](../Assets/3rd/PurrNet/Runtime/Managers/ModulesCollection.cs#L88) 逐个启用模块，并按接口把它们加入连接、收包、更新、批处理等回调列表。注册顺序和一条消息经过的顺序是两回事。

| 范围 | 负责什么 | 从哪里看 |
| --- | --- | --- |
| 进程里的网络入口 | 启停角色、绑定传输、管理两端模块 | [NetworkManager](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L882) · [GenericTransport](../Assets/3rd/PurrNet/Runtime/Transports/Interface/GenericTransport.cs#L95) |
| 每个运行角色 | 驱动时间、收发类型消息、认证、玩家表、场景成员和 RPC | [INetworkModule](../Assets/3rd/PurrNet/Runtime/Managers/INetworkModule.cs#L5) · [模块装配清单](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1406) |
| 每个网络场景 | 保存身份表，管理生成、销毁、可见性和位姿同步 | [HierarchyFactory](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyFactory.cs#L104) · [NetworkTransformFactory](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformFactory.cs#L69) |
| 每个网络身份 | 记录 ID、owner、观察者、生命周期，挂载同步字段 | [NetworkIdentity](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L281) · [NetworkModule](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/NetworkModule.cs#L15) |
| 编译阶段 | 给 RPC 生成发送包装和接收分派，生成序列化器及对象模块初始化代码 | [PostProcessor](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs#L4414) · [注册对象模块](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs#L5327) |

### Host 为什么有时会执行两次

[StartHost](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L2597) 在常规模式下依次启动服务端和客户端。两端共用一个管理器，但各有一个 `ModulesCollection`。在 Host 上 `isServer`、`isClient` 可以同时为真。回调里的 `asServer` 表示本次执行的身份。

- 查看指定端的服务，使用 [`GetModule<T>(asServer)`](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L913)。`playerModule`、`sceneModule`、`tickModule` 这几个快捷属性优先返回服务端实例。
- 同一对象在两端完成生成时，[OnSpawned(bool asServer)](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L1452) 可以各调用一次。无参 `OnSpawned()` 在本轮生成第一次完成时调用一次。需要只做一次的初始化可以放在无参回调里。
- [OnServerTick 和 OnClientTick](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1627) 都能发出公开的 tick 事件。服务端正常驱动时，内部收发循环由它统一推进。如果某段业务只应在服务端运行，在回调入口先判断 `asServer`。

## 2　一个客户端如何变成场景中的角色

| 阶段 | 产生的结果 | 推荐断点 |
| --- | --- | --- |
| 传输建立 | 得到 `Connection`，可以传字节 | [AuthModule.OnConnected](../Assets/3rd/PurrNet/Runtime/CoreModules/Auth/AuthModule.cs#L167) |
| 认证通过 | 服务端为连接分配或恢复 `PlayerID`，下发登录响应、玩家快照 | [PlayersManager.OnClientAuthed](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayersManager.cs#L647) |
| 本机身份确定 | 客户端触发 `onLocalPlayerReceivedID`。玩家快照还会让已有玩家触发 `onPlayerJoined` | [OnClientLoginResponse](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayersManager.cs#L744) |
| 加入场景 | 服务端记录谁应加入哪个 `SceneID`。公开场景可自动加入，私有场景显式邀请 | [ScenePlayersModule.AddPlayerToScene](../Assets/3rd/PurrNet/Runtime/CoreModules/Scenes/ScenePlayersModule.cs#L370) |
| 加载完成 | 客户端先发出本地加载事件，再报告完成。服务端检查归属、去重，触发 pre、loaded 和 post 三阶段事件 | [OnClientSceneLoaded 和 RemoteClientLoadedScene](../Assets/3rd/PurrNet/Runtime/CoreModules/Scenes/ScenePlayersModule.cs#L183) |
| 已有对象同步 | 在 pre 阶段按该玩家重算已有根对象可见性，发送应补齐的身份 | [HierarchyV2.OnPlayerLoadedScene](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L2297) |
| Simple 生成新角色 | 服务端的可选组件选出生点，实例化预制体，按需调用 Spawn，再执行 `GiveOwnership(player)` | [PlayerSpawner](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/PlayerSpawner.cs#L128) · [DemoSpawnPoints](../Assets/Demos/Simple/Scripts/DemoSpawnPoints.cs) |

**排查“连上了却没有角色”**。先确认客户端拿到了自己的 ID，再对照服务端的 `onPlayerLoadedScene` 是否收到同一个玩家和场景，最后看预制体注册、Spawn 权限和观察者列表。直接看移动逻辑会跳过前面三个条件。

### 身份如何定位

- `Connection` 标记一次传输连接。`PlayerID` 标记玩家，同一玩家重连后可能换连接。
- [GlobalNetworkID](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/GlobalNetworkID.cs#L5) 由 `SceneID + NetworkID` 组成。一个 GameObject 上可以有多个网络身份组件，[各自有独立的 ID](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L3807)。`NetworkID.scope` 用于区分创建方分配的编号，转移所有权不会把它变成新 owner。
- [NetworkBehaviour](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkBehaviour.cs#L3) 是 `NetworkIdentity` 的空抽象子类。[NetworkTransform](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs#L18) 直接继承 `NetworkIdentity`，所以 Simple 的业务脚本照样可以写成普通 `MonoBehaviour`。
- [NetworkModule](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.Modules.cs#L19) 由父身份和模块索引定位，如 `SyncVar<T>`。管理器级接口 `INetworkModule` 则用于整个网络端的服务。两者的注册位置和生命周期都不同。

### 动态生成、观察和销毁

动态预制体进入 [InternalSpawn](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L3481)，检查场景、预制体信息及权限，分配 ID，注册身份，触发早期回调。服务端根据可见性为观察者准备生成消息。远端接收生成数据后建立或复用实例，处理 [FinishSpawnPacket](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/HierarchyV2.cs#L1074) 后完成生成。场景中预先放置的身份还有单独的场景初始化流程。

| 问题 | 决策依据 |
| --- | --- |
| 归谁所有 | [GlobalOwnershipModule](../Assets/3rd/PurrNet/Runtime/CoreModules/Ownership/GlobalOwnershipModule.cs#L555) 维护归属。`isOwner` 判断当前本地玩家是否为 owner。 |
| 谁能写这个状态 | [IsController(ownerAuth)](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs#L335) 在关闭 owner 授权时选择服务端，开启时优先选择有效 owner，无有效 owner 时回退服务端。每个同步组件可有自己的设置。 |
| 谁能收到 | 服务端按场景、父级和[可见性规则](../Assets/3rd/PurrNet/Runtime/CoreModules/HierarchyV2/VisilityV2.cs#L339) 维护 observers。同步模块还可用 `ownerOnly` 缩小接收范围。 |

玩家离开可见范围时，服务端可以只向该玩家发 Despawn。此时服务端对象以及其他玩家的副本仍可存在。真正注销对象还会移除身份记录，执行清理、回池或销毁。

## 3　Simple 的位置怎样出现在另一台机器上

1. [Player.prefab](../Assets/Demos/Simple/Player.prefab#L60) 开启位置、旋转、插值与 `ownerAuth`，关闭缩放和父级同步。[SampleScene](../Assets/Demos/Simple/SampleScene.unity#L1492) 的网络时钟配置为 20 Hz。
2. [DemoPlayer.Update](../Assets/Demos/Simple/Scripts/DemoPlayer.cs#L31) 只让本地 owner 读取输入并改 Transform。各端在 `LateUpdate` 观察实际位移，自行选择跑步动画。
3. [NetworkTransform.OnSpawned](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour/NetworkTransform.cs#L684) 把组件注册到当前端、当前场景的同步模块。[PostBatchNetworkMessages](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformFactory.cs#L96) 调用该模块的 [PostFixedUpdate](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.cs#L4265)，采集变化并编码。
4. 远程拥有者把位姿变化发给服务端。服务端按[观察者与控制者条件](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform/NetworkTransformModule.cs#L1397) 分发。持续更新使用非可靠增量及确认机制，其他客户端插值显示。20 Hz 是调度频率，实际发送还受状态变化等条件影响。

这条路径让拥有者直接报告位置。若规则要求服务端决定移动结果，应用层应提交输入并由服务端模拟。Arena 的做法见第 6 节。

## 4　一个数据包如何到达接收函数

### 类型消息

以 Arena 的房间请求为例，客户端发请求时还不需要拥有游戏角色。

1. [RoomClient.Send](../Assets/Demos/Arena/Scripts/Runtime/Framework/RoomClient.cs#L20) 调用 `net.SendToServer(new RoomRequest { ... })`。[RoomRequest](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaMessages.cs#L45) 实现 `IPackedAuto`。
2. [NetworkManager.SendToServer](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.Broadcasting.cs#L333) 进入玩家消息层。[BroadcastModule.PackBroadcast](../Assets/3rd/PurrNet/Runtime/CoreModules/Broadcast/BroadcastModule.cs#L264) 用 BitPacker 写入稳定类型 ID 和 `Packer<T>` 编码的负载，再交给 [ITransport](../Assets/3rd/PurrNet/Runtime/Transports/Interface/ITransport.cs#L217)。
3. 对端的 [OnDataReceived](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L2799) 按角色转交模块。[BroadcastModule](../Assets/3rd/PurrNet/Runtime/CoreModules/Broadcast/BroadcastModule.cs#L512) 根据类型 ID 分派。[PlayersBroadcaster](../Assets/3rd/PurrNet/Runtime/CoreModules/Players/PlayersBroadcaster.cs#L79) 在服务端从已认证连接取得发送者的 PlayerID，解码消息后执行订阅回调。
4. [ArenaServer.Request](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaServer.cs#L87) 根据真实发送者检查房间和席位，服务端用 [Reply](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaServer.cs#L208) 发回 `RoomMembership`，客户端的 [OnMembership](../Assets/Demos/Arena/Scripts/Runtime/Framework/RoomClient.cs#L40) 更新本地数据。

### 对象 RPC 与 SyncVar

编译期的 [IL 后处理器](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs#L4145) 生成 RPC 包装和接收逻辑。运行期 RPC 复用玩家消息层。普通实例 RPC 先按场景与身份找到目标，再按方法编号分派。[子模块 RPC](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs/RPCModule.cs#L1005) 还会使用 `childId` 找到字段对应的模块。

| 机制 | 适合表达 | 容易忽略的条件 |
| --- | --- | --- |
| `ServerRpc` | 客户端向服务端请求执行一次操作 | 普通实例调用默认要求所有权。关闭所有权要求后仍检查发送者是否是观察者。业务合法性也要由服务端判断。[权限检查](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.Broadcasting.cs#L710) |
| `ObserversRpc` | 给当前观察者播放一次效果 | 默认由服务端发出，默认不为后来者回放。需要保留最近一次时可选 `bufferLast`。 |
| `TargetRpc` | 向指定玩家返回结果 | 对象 RPC 需要接收端能定位相应身份。 |
| `SyncVar<T>` | 新观察者也应获得的当前值 | 默认服务端写。改变后标脏，按 tick 和发送间隔同步，多个变化可合并。 |

以假设的生命值字段为例，玩家在受击后才看到该角色，只需要当前血量，无需重放过去的每次受击特效。[SyncVar.value](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncVar.cs#L46) 改变后立即触发本地回调，[OnTick](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncVar.cs#L257) 按条件通过 RPC 发送。服务端在 [OnObserverAdded](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncVar.cs#L177) 时向符合条件的新观察者定向发送当前值。Arena 的实际战斗数值保存在预测状态里。

## 5　什么时候收，什么时候发

[TickManager.Update](../Assets/3rd/PurrNet/Runtime/CoreModules/Ticks/TickManager.cs#L191) 使用 Unity 的非缩放时间推进网络时钟。一个渲染帧可能没有网络 tick，也可能补多个。只看常规 tick，可按以下顺序打断点。

1. `onPreTick`。PurrDiction 在这里推进预测模拟。
2. [NetworkManager 内部 OnTick](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1959) 依次执行 PreFixed、排空延迟消息和收包、Fixed、PostFixed、Batch、PostBatch、发送、清理。这里的 Fixed 是网络模块接口。
3. [公开 onTick(asServer)](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1627) 以及身份 tick、模块 tick 监听者，随后进入 `onPostTick`。

因此，在公开 `onTick` 里写入数据时，本轮常规发送阶段已经执行过。即时消息另有 [ReceiveNow 和帧末刷新](../Assets/3rd/PurrNet/Runtime/Managers/NetworkManager.cs#L1807) 路径。

## 6　Arena 在框架之上加了什么

**房间规则由项目维护。** [ArenaServer](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaServer.cs#L33) 管房号、席位、准备和轮次。[RoomSceneLoader](../Assets/Demos/Arena/Scripts/Runtime/Framework/RoomSceneLoader.cs#L52) 申请私有 Additive 场景，[ArenaSceneLoad.Invite](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaSceneLoad.cs#L71) 把玩家加入场景。等加载确认和席位准备都满足后，[服务端开始本轮](../Assets/Demos/Arena/Scripts/Runtime/Framework/ArenaServer.cs#L344)。房号、轮次和 SceneID 分开保存，同一房间重开时可以切换场景实例。

**预测是独立扩展。** [PredictionManager](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.cs#L21) 继承 PurrNet 的 NetworkIdentity，并[订阅网络时钟](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.cs#L733)。[PredictedIdentity](../Assets/3rd/PurrDiction/Runtime/Core/PredictedIdentity.cs#L11) 本身继承 MonoBehaviour，由 PredictionManager 管理预测历史。

- [ShooterGame.Begin](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Runtime/ShooterGame.cs#L36) 按席位分配控制者。[ArenaPredictedMotor](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Runtime/ArenaPredictedMotor.cs#L22) 采集、规整输入并模拟位移。[ArenaPredictedMatch.LateSimulate](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Runtime/ArenaPredictedMatch.cs#L48) 在两个角色移动后处理交火、火箭与胜负。
- 客户端本地先预测，预测管理器通过 [ServerRpc](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.cs#L3826) 上传输入。收到服务端确认帧后，客户端可基于已确认状态[重放后续输入](../Assets/3rd/PurrDiction/Runtime/Core/PredictionManager.cs#L3617)。[ArenaPlay](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Client/ArenaPlay.cs#L70) 从 viewState 取动作，从确认状态取血量和命中反馈。
- [大厅](../Assets/Demos/Arena/Scenes/ArenaLobby.unity#L208) 配置 30 Hz 网络时钟，[对战地图](../Assets/Demos/Arena/Scenes/DuelMap.unity#L621) 和 [合作地图](../Assets/Demos/Arena/Scenes/CoopMap.unity#L746) 配置 15 Hz 服务端状态更新。这是本项目的配置。

**本地跟读提示**　[地图注册](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Runtime/ShooterGame.cs#L27) 使用 `Assets/Arena/Scenes/`，而 [Build Settings](../ProjectSettings/EditorBuildSettings.asset#L15) 列出 `Assets/Demos/Arena/Scenes/`。若创建房间返回地图不可用，先在 [RoomSceneLoader.Load](../Assets/Demos/Arena/Scripts/Runtime/Framework/RoomSceneLoader.cs#L24) 看 `game.scenePath` 与 `index`。若索引为负，流程会在调用 PurrNet 场景加载前退出。
