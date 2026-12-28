# 从 eadd859 迁移到重构后的 PurrNet

本指南针对仓库内的 PurrNet、PurrDiction 和 Arena。对照起点为 `eadd8598273732995fdaccf0b0b5fb627f253ae4`。先处理下面两类 C# 调用，再重新编译 Runtime、Codegen 和包含 RPC 调用的程序集。**优先升级产生同步操作的一端**，包括具有写权限的客户端。网络格式兼容不能修正旧端已经发出的错误操作。

## 1　先检查会影响编译的调用

| 搜索旧写法 | 当前接口 | 迁移动作 |
| --- | --- | --- |
| `new SyncEventData().AddData(x)` | `SyncEventPayload.AddData<T>(T value)` | 本地写入改用新负载。线上参数与接收端读取仍用 SyncEventData。 |
| `InvokePacket(SyncEventData)` | `SyncEventLogic<T>.InvokePacket(SyncEventPayload)` | 修改手工构包、转发辅助方法和相关委托。强类型 Invoke 仍可直接用。 |
| `List<T> xs = items.list`、`items.list.Add(x)` | `SyncList<T>.list` 返回 `IReadOnlyList<T>` | 只读代码接收实时视图，写入调用同步集合本身。需要独立列表时调用 ToList。 |
| 继承 NetworkReflection 后重写单人观察回调 | 反射快照移到 `OnObserversAdded(IReadOnlyList<PlayerID> players, bool isSpawner)` | 原单人回调仍继承自 NetworkIdentity，可继续处理逐人业务。覆盖批量回调时调用基类一次。 |

旧 DLL 即使只读取 `items.list`，也可能引用原先返回 List 的 getter。重新构建所有调用方。只替换 Runtime DLL 还会留下旧的 RPC 调用路径。后文 C# 片段使用 `PurrNet`，需要时补充 `System.Collections.Generic`、`PurrNet.Pooling` 或 `UnityEngine`。

### 同步事件

下面两种写法任选一种。手工构包时，参数数量、顺序和泛型类型须与接收端逐项一致。

```csharp
static void SendScore(SyncEvent<int, int> signal, int player, int score)
{
    signal.Invoke(player, score);
}

static void SendScorePacket(SyncEvent<int, int> signal, int player, int score)
{
    var payload = new SyncEventPayload().AddData(player).AddData(score);
    signal.InvokePacket(payload);
}
```

`InvokePacket` 消费本地负载。权限拒绝和监听器抛异常也会结束租约。若决定放弃发送，调用方应释放尚未交出的 payload。普通结构体赋值会共享租约，不要缓存负载供第二次发送。监听器异常仍可传给调用方。嵌套事件返回后会恢复外层读取状态。直接处理接收数据时保留 `BeginRead()` 和 `ReadData<T>()`，不要把借来的数据当作发送器。

核对点见 [SyncEvent.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncEvent.cs) 和 [SyncStateLifetimeTests.cs](../Assets/3rd/PurrNet/Tests/SyncStateLifetimeTests.cs)。

### SyncList 与状态机

```csharp
var initial = new List<int> { 1 };
var items = new SyncList<int>(initial);
IReadOnlyList<int> live = items.list;
List<int> snapshot = items.ToList();

items.Add(2);
items[0] = 7;
// live 为 [7, 2]。snapshot 和 initial 仍为 [1]。
```

构造函数复制输入容器，`ToList()` 每次创建独立容器。两者都是浅拷贝。已生成后须由有权一端写入。若元素是引用对象，原地修改属性后调用 `items.SetDirty(index)`。生成前调用 SetDirty 会直接返回。插入、删除和排序分别使用 `Insert`、`RemoveAt`、`Sort(Comparison<T>)`。

[StateMachine.states](../Assets/3rd/PurrNet/Runtime/Components/NetworkStateMachine/StateMachine.cs) 已从 `_syncedStates.ToList()` 迁移到 `_syncedStates.list`，以便持续看到运行时变更。只修改 SyncList 调用点。[PurrDiction 的临时列表](../Assets/3rd/PurrDiction/Runtime/GameObjectPool.cs) 使用的 `DisposableList<T>.list` 仍是租约内的可写 List。

## 2　按发送顺序迁移同步逻辑

### SyncArray 与同步队列

```csharp
static void ReplaceFirst(SyncArray<int> values)
{
    if (values.Length == 0) values.Length = 1;
    values.Clear();
    values[0] = 7;
}
```

- `Length` 可扩缩，`Clear()` 将元素置为默认值并保留长度。不要改用 `Add`、`Insert`、`Remove` 或 `RemoveAt`，这些操作不受支持。
- 生成前的配置进入初始快照。生成后的写入按提交顺序排队，扩缩操作记录当时的长度。设置元素或长度时，若 `sendIntervalInSeconds <= 0`，可立即按序刷新队列。单独的 Clear 和 SetDirty 等待 tick 或后续触发刷新。正间隔下，新观察者加入可提前刷新既有观察者的积压，并给新人发送当前快照。
- 本地 `onChanged` 可在调用内触发，不代表远端已经收到。同步队列的入队回调可以再次出队，发送顺序与本地操作保持一致。不要把输入的每个中间值当作可靠事件。SyncInput 在补发时保留最新完整输入。
- [UDP 发送探针](../tools/PurrNet/Udp/UdpProbe.cs.txt) 明确执行 Clear、赋值 7 和测试用 OnTick，[副本](../tools/PurrNet/Udp/UdpReplica.cs.txt) 在入队回调中立即出队。正常业务让框架驱动 tick。此组合下，旧服务端与新客户端仍可能错序。新服务端与旧客户端的对应验证见[同步验收](purrnet-phase2-sync.md)。

### 其他有状态模块

| 模块 | 调用方要检查的假设 |
| --- | --- |
| SyncQueue、SyncHashSet、SyncDictionary | 通过同步接口变更内容。队列和集合实现 Unity 序列化回调，复用时恢复初始配置。字典新观察者获得当前快照，勿再手动重放历史增量。 |
| ValidatedSyncVar、SyncLazyRef | 提案被拒绝时先恢复权威显示。引用更换后可先通知 null，待场景和编号同时匹配后再通知新值。 |
| [`Reference<T>`](../Assets/3rd/PurrNet/Runtime/Utils/Reference.cs) | 生成前调用 `SetReference(component)` 只保存本地引用。已生成服务端发送前也保存当前值，后来加入的观察者可取得同一引用。 |
| SyncTimer、ReliableDeltaStream | 晚加入恢复已有计时状态，不重复执行开始逻辑。增量流按观察者跟踪确认，退场清空。不同流即使索引相同也应使用不同的稳定键。 |
| SyncAsset、SyncFile、SyncBigData | 用 `assetToSync` 设置来源，读 `asset` 获取解码结果。文件用 `filePath` 与 `content`，失败后重设同一路径可重试。解码纹理和精灵只借用到替换、清空或退场。自定义适配器覆盖 `ReleaseContent(T content)` 时仅清理自己创建的资源。 |

详见[权威值、输入与计时](purrnet-2.10-12-sync.md)和[文件传输边界](purrnet-2.13-15-files.md)。既有大数据确认消息没有新增独立传输号，完全复用序号时仍需依赖连接隔离。

## 3　配对生成、退场与管理器事件

### 网络对象的生命周期

在生成回调中调用 `Despawn()` 后，本轮其余生成回调和添加通知会先完成。框架在本轮结束时同帧处理退场。不要再添加“下一帧再退场”的补偿逻辑，也不要假设调用返回时对象一定已经注销。

```csharp
// 放在 NetworkBehaviour 派生类中。
private readonly SyncQueue<int> _jobs = new SyncQueue<int>();
private int _changes;

protected override void OnSpawned()
{
    _changes = 0;
    _jobs.onChanged += RecordChange;
}

protected override void OnDespawned()
{
    _jobs.onChanged -= RecordChange;
}

private void RecordChange(SyncQueueChange<int> change) => ++_changes;
```

需要区分 Host 两侧时，使用 `OnSpawned(bool asServer)` 和 `OnDespawned(bool asServer)`。共享状态使用无参回调。回池会清理多种模块的监听，下一轮需重新绑定。手动退场可能跳过池重置，不能把所有退订都放在 `OnPoolReset()`。继承已有组件并覆盖生命周期时，保留其基类清理与初始化。

`QueueOnSpawned(Action)` 中某个用户动作失败时记录异常并继续剩余动作。原先通过捕获外抛异常重试整轮生成的代码，应改为只处理失败的业务动作。此约定限于生成流程，普通 C# 事件和 SyncEvent 监听器仍可能抛错。参见[生成回归](../Assets/3rd/PurrNet/Tests/NetworkIdentitySpawnLifecycleTests.cs)及[预测镜像](../Assets/3rd/PurrDiction/Runtime/Hierarchy/PredictedNetworkMirror.cs)。

### Host 启停

`onNetworkStartedSimple` 在第一个角色启动时触发，`onNetworkShutdownSimple` 在最后一个角色停止时触发。Host 只停止客户端时，仍在运行的服务端继续持有共享资源。若需在每一侧停止时收尾，改用带角色参数的事件。

```csharp
private bool _clientActive;

private void Attach(NetworkManager manager) =>
    manager.RegisterEvents(Started, Stopped);

private void Detach(NetworkManager manager)
{
    manager.UnregisterEvents(Started, Stopped);
    _clientActive = false;
}

private void Started(NetworkManager manager, bool asServer)
{
    if (!asServer) _clientActive = true;
}

private void Stopped(NetworkManager manager, bool asServer)
{
    if (!asServer) _clientActive = false;
}
```

`RegisterEvents` 会为已启动的角色立即补调，注册前初始化依赖。用原 manager 和原委托配对解除，UnregisterEvents 只撤销注册。直接使用 `manager.onNetworkShutdown += Stopped` 适合只关心后续停止的场景，记得用 `-=` 退订。参见 [Host 回归](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.RoleLifetime.cs)。

## 4　RPC 与反射配置

### 请求失败

带返回值的 RPC 可能在本地校验或准备参数时就失败。应等待返回的任务，并处理拒绝和断线，避免把每一次失败都按超时重发。下面以 [UDP 探针的 Echo](../tools/PurrNet/Udp/UdpReplica.cs.txt) 为例，方法体放在调用方的异步方法内。

```csharp
try
{
    int reply = await replica.Echo(11);
    Debug.Log(reply);
}
catch (RpcRejectedException rejected)
{
    Debug.LogWarning(rejected.error);
}
catch (RpcTargetDisconnectedException disconnected)
{
    Debug.LogWarning(disconnected.target);
}
```

其他异常仍交给上层处理。参数准备阶段抛出的 OperationCanceledException 通过失败通道返回，不能只检查 Task.IsCanceled。未收到回复的请求仍可能超时。新增加的 `SendRequestRPC`、`SendStaticRequestRPC`、`RpcRequest.IsPending()` 和 `FailSend(Exception)` 供生成代码和底层发送逻辑使用，业务 RPC 继续调用原声明的方法。旧端不会因为连接新版服务器而自动获得新的本地失败处理。详见[请求回归](purrnet-phase3-rpc.md)。

### NetworkReflection

保留已有 Inspector 字段、属性与方法的槽位次序。移除或插入中间槽位会改变后续索引。无效访问器会报告错误并保留位置，修复时优先恢复原槽的读写能力。首次有效接收会写入一次，即使与对象初值相同，后续相同值不重复写。访问器失败后保留重试。新观察者以批次触发快照，仍沿原协议广播。

示例沿用[反射测试探针](../Assets/3rd/PurrNet/Tests/ReflectionDispatchProbe.cs)的程序集标记。添加一个新目标时，在目标程序集顶层放置该标记，给 NetworkReflection 指定目标组件，并在 Inspector 选择所需字段、方法和 RPC 方向。

```csharp
using UnityEngine;

[assembly: PurrNet.ReflectionRPCTarget(typeof(ScoreView))]

public sealed class ScoreView : MonoBehaviour
{
    public int Score { get; set; }
    public void ShowScore(int value) => Score = value;
}
```

- 目标方法应为在目标类型中声明、非泛型、非抽象且返回 void 的实例方法。不要选择特殊访问器、ref、out、指针参数。属性需可读可写且没有索引参数。
- 未生成时调用方法执行本地实现。生成后由注入逻辑按已配置的 ServerRpc 或 ObserversRpc 路由。重载先按参数个数和可赋值性过滤，再按精确类型匹配数选取。同分时出站不发 RPC，注入调用会继续执行本地方法，入站拒绝执行有歧义的方法。不要依赖同名方法的反射枚举顺序。`ReflectionMethodData.GetMethod(Type)` 仅对唯一候选返回方法。
- 对新增配置使用不同名的包装方法。已有线上配置若要改名或改参数，应协调两端一起更新。覆盖批量观察回调时调用 `base.OnObserversAdded(players, isSpawner)`，不要在每个单人回调里再次触发全量同步。参见[字段与方法评审](purrnet-2.16-17-reflection.md)。

## 5　区分集合租约和 Unity 对象池

### 可释放集合与位切片

普通赋值会复制结构体并共享租约。只有一个使用者需要归还。独立保留用 `Duplicate()`，并释放该独立副本。过期的集合副本、枚举器及事先取出的裸数组或列表都应停止使用。

```csharp
var buffer = DisposableArray<int>.Create(2);
try
{
    buffer[0] = 9;
    using var original = buffer.Duplicate();
    buffer.Resize(4);
    buffer[0] = 7;
    // original[0] 仍为 9，buffer[2] 和 buffer[3] 为 0。
}
finally
{
    buffer.Dispose();
}
```

`DisposableArray.Resize` 只增长，保留原有元素并清空新增区间。增长会替换租约，使旧副本和枚举器失效。对可写局部变量或 ref 参数调用，避免在只读属性、临时值或 using 声明的变量上扩容而丢失新租约。要精确缩短，应创建目标长度的新数组、复制有效区间并释放旧值。不要把这个约定套到可直接缩短的 `SyncArray.Length` 上。

- [数组增量读端](../Assets/3rd/PurrNet/Runtime/BitPacker/Packers/PackDisposableArrays.cs) 会在长度变化时替换输出，避免公开旧尾部。基线与输出共享租约时保留基线，读取后分别释放各自拥有的值。空数组可能共用零长度缓冲，不能凭底层数组引用判断所有权。
- [Arena 的 BattleTrace](../Assets/Demos/Arena/Scripts/Runtime/Games/SideScroller/Runtime/BattleTrace.cs) 展示状态 Duplicate 后释放副本。裸 `ListPool<T>.Instantiate(minCapacity)` 与 `Destroy(list)` 仍须配对一次。最低容量 1 不再复用零容量列表。租约校验不提供集合并发读写保证。
- [BitData](../Assets/3rd/PurrNet/Runtime/BitPacker/BitData.cs) 的反序列化结果可以借用输入流。跨越输入生命周期前调用 Duplicate，释放独立副本。读取借用切片用 `using var scope = data.AutoScope();` 恢复游标。手动创建 `PurrNet.Modules.DeltaIDs` 或 `DeltaCache` 的调用方应在结束时 Dispose。

### 对象退场、异步销毁与重连

可复用网络对象通过 `Despawn()` 请求退场。需要按预算销毁时沿用 `UnityProxy.DestroyAsync(gameObject, msPerFrame: 1f)`。同一根对象的停用回调再次排队、或请求其仍在树内的子节点时，不会增加重复根。入队帧不会分片销毁，卸载场景会清理对应待销毁项。准备失败或队列达到上限可能回退到直接销毁。不要把“网络已退场”和“Unity 对象已销毁”作为同一完成条件。参见[对象池边界](purrnet-5.05-pools.md)。

使用 CompositeTransport 的应用应保存当前 `onConnected` 给出的 Connection，断开后丢弃，重连时更新。旧连接的发送与关闭请求会被忽略。不要自行拼接子传输编号。具体差异见[传输层评审](purrnet-5.03-04-transports.md)。

## 6　混版、构建与回退

**旧端仍有以下限制。**

| 组合或数据 | 可观察结果与操作 |
| --- | --- |
| 旧权威端发送数组和队列操作 | UDP 探针旧端先写 9，再清空并写入 7，随后入队并在回调里出队。旧发送顺序可能使客户端看到数组首项 0、队列长度 1，正确结果是 7 和 0。升级产生写入的一端，再验证两种连接方向。 |
| BoundsInt | 写端仍传浮点中心与整数尺寸。新版读端恢复整数角点，旧读端仍会误读。极大坐标已经丢失的浮点精度无法恢复。 |
| string、char、StringUTF8 | 普通 string 和 char 沿用每个 UTF-16 单元的低 8 位。StringUTF8 全量读写为 UTF-8，变动增量仍走内部 string。需要无损传输时，双方先明确全量编码或约定的字节载荷，勿单边替换已有网络字段类型。 |
| 位姿、增量与所有权 | 编码约定保留。修复发送次序、确认、重试及播放逻辑需要相应端升级。协议表和打包器注册相同无法证明所有场景下的运行行为相同。 |

[对象编码说明](purrnet-4.08-objects.md)列出样本和旧读端限制。[独立 UDP 验收](../tools/PurrNet/Udp/README.md)列出旧服新客、新服旧客、新版双方、弱网与乱序的组合。

### 复验命令

在仓库根目录使用 PowerShell 7.2 以上版本。以下示例使用 Unity 2022.3.62f3、Windows x64 Mono 和新的输出目录。按[验收脚本说明](../tools/PurrNet/README.md)准备本机许可证、Windows Build Support、依赖缓存及原工程补充文件。重跑时换目录。

```powershell
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination obj/migration/old-tests
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination obj/migration/current-tests -Stage Fixed `
    -PreviousResults obj/migration/old-tests -ReviewCases tools/PurrNet/CurrentCases `
    -Migrations tools/PurrNet/Migrations.csv

& ./tools/PurrNet/Run-Compatibility.ps1 -Destination obj/migration/old-game
& ./tools/PurrNet/Run-Compatibility.ps1 -Destination obj/migration/current-game `
    -Baseline obj/migration/old-game
& ./tools/PurrNet/Protocol/Compare-PackerRegistration.ps1 `
    -Baseline obj/migration/old-game -Candidate obj/migration/current-game `
    -Destination obj/migration/registration
```

- PlayMode 默认使用旧基线。Fixed 使用当前工作树并要求专项修复通过。[Migrations.csv](../tools/PurrNet/Migrations.csv) 只登记生成异常处理和 ToList 浅拷贝两处测试预期变化。保留旧夹具，用当前专项复验新版。
- 协议脚本不传 `-Baseline` 时导出旧框架并覆盖当前 Arena 夹具，传入基线时比较工作树。需要实际构建 Arena 时加入 `-BuildArena`。保留两份工程的 ScriptAssemblies 供注册对照。UDP 探针和测试专用 RPC 留在隔离工程中。
- Arena 使用 `Assets/Demos/Arena/`，规则文件为 `MatchRules.asset`。[Arena 测试脚本](../Assets/Demos/Arena/Tests/RunRegression.ps1) 从脚本目录向上四级定位工程。更新仍写死 `Assets/Arena/` 或旧相对深度的自定义构建脚本。
- 对照 [Runtime asmdef](../Assets/3rd/PurrNet/Runtime/PurrNet.Runtime.asmdef) 和 [Codegen asmdef](../Assets/3rd/PurrNet/Codegen/PurrNet.Codegen.asmdef) 核对依赖。反射与 IMath 注入依赖 UNITY_MONO_CECIL 对应的生成流程。按实际目标复核 Addressables、UniTask、动画、音频及 2D/3D 物理开关。UNITY_WEB 在这里与 UnityWebRequest 模块有关。Windows Mono 的结果不能代替项目所用的 WebGL、IL2CPP、专用服务端或裁剪构建验证。

若需回退，成组恢复 Runtime、Codegen、调用程序集和受影响的业务适配，重新编译并复查两端的协议表、打包注册及混版探针。保留原资源 GUID、Inspector 槽序和测试对照，不要通过改写基线消除差异。
