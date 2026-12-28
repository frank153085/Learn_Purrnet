# PurrNet 阶段 2 第一批验收

2026-12-28 · Windows x64 · Unity 2022.3.62f3 Mono · [原评审](purrnet-assessment-eadd859.md) · [阶段 1](purrnet-phase1.md) · [复跑命令](../tools/PurrNet/README.md)

本批从 `423700f` 开始，完成 2.01～2.09 的实现与基础验收。覆盖阶段 2 原清单的 10 / 32 个文件，另调整两个身份文件的观察者登记。S1～S6 的复现用例已通过。2.10～2.17 的其余 22 个文件和 2.18 里程碑 A 仍待验收。

## 对调用方的影响

- **先更新发送端。** 此次修正发送顺序，协议布局保留。旧服务端发出的错序指令仍会让新客户端得到旧结果。客户端拥有写权限时也应更新相应客户端。
- **迁移列表写入。** `SyncList<T>.list` 返回只读实时视图。写入使用 `items.Add(value)`、`items[index] = value`、`items.RemoveAt(index)` 等同步接口。构造函数复制传入列表，`ToList()` 每次返回独立容器。两者均为浅拷贝，引用类型元素仍然共享。只读遍历可直接访问 `list`。
- **回池清理订阅。** 数组、队列、集合恢复初始化时的内容。业务监听需在下一轮重新绑定。队列和集合在本地修改后先分派，再通知监听器。嵌套操作仍可立即读取本地新值。

## 实现与证据

| 任务 | 文件 | 决定与验证 |
|---|---|---|
| 2.01、2.03 | [SyncArray.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncArray.cs) | 同一条队列保存操作、当次下标或长度和值。零间隔赋值和改长会先排空更早的操作。200 毫秒间隔下用同帧受控时钟验证 190 毫秒未发、210 毫秒已发。提前刷新后从刷新时重新计时。缩短再扩容没有恢复截断值。Host 跳过发给自身的旧快照。 |
| 2.02、2.04 | [SyncQueue.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncQueue.cs) | 入队 42 的回调内出队，独立两端队列长度都回到 0。补测嵌套清空、再次入队及先后顺序。非空初值保留重复项和次序。 |
| 2.05 | [SyncHashset.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncHashset.cs) | 恢复原成员，重复添加不会产生多一份变更。数组、队列、集合分别用程序初始化及 Unity 反序列化，覆盖空和非空、连续两次重置、旧监听清理。 |
| 2.06 | [SyncVar.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncVar.cs) | 通知前捕获本次值。监听器嵌套写入时，0→1 和 1→2 各出现一次，最终值为 2。 |
| 2.07 | IOwnerAuth.cs、[NetworkModule.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/NetworkModule.cs) | 接口保持原样。模块按参数名传递权限和角色，四种布尔组合与父对象一致，并覆盖 Host 换主。 |
| 2.08 | [SyncList.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncList.cs)、[StateMachine.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkStateMachine/StateMachine.cs)、StateNode.cs | 保留 Unity 配置字段。运行期按节点身份追踪切换，处理迟到节点及目标被删除。实际借回同一物体后，列表视图不变，监听重新绑定，旧切换队列清空。 |
| 2.09 | [SyncDictionary.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncDictionary.cs) | 已有观察者按次序接收积压变更。两名新观察者之间再写入时，分别得到值 7 和 8 的快照。验证仅所有者可见、临时失权、强制发送和加入回调内换主。 |

### 快照边界

身份的观察者名单可能早于用户回调整批生效。[NetworkIdentity.Rules.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.Rules.cs) 在成员加入、异步转正时标记待接收快照的玩家，移除和转入等待时清理。[NetworkIdentity.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkIdentity/NetworkIdentity.cs) 在所有权回调前处理仅拥有者可见的模块。若换主发生在加入期间，则正常加入负责发快照。数组、列表、字典分别维护各自的进度，失去控制权时取消未发送的旧变更。

第一版协议检查发现额外的 `HashSet<PlayerID>` 类型和 8 条字段。仅标记 `DontPack` 时，生成器仍递归收集其字段依赖。将临时收件人状态封装进 `ObserverSnapshots`，通过空的 `PackerDependencies` 声明它没有网络负载依赖。保留原始协议表和比较器，证据包的 `protocol/before-fix.json` 记录了该次差异。

## 基础验收

| 项目 | 阶段 1 | 本批 |
|---|---:|---:|
| PlayMode | 540 / 540 | 577 / 577 |
| 独立专项，两轮结果一致 | 17 / 30 | 25 / 30 |
| Runtime 行覆盖 | 24,459 / 53,601，45.6% | 26,118 / 53,793，48.6% |
| 本批 10 个原文件行覆盖 | 27 / 2,877，0.9% | 1,375 / 3,047，45.1% |

定向 47 项均通过，与完整套件重叠。专项单独运行，未计入覆盖。按源码路径和行号合并 LCOV，未测分支。原 `ToList` 别名的行为测试经 [Migrations.csv](../tools/PurrNet/Migrations.csv) 迁移至[独立副本测试](../tools/PurrNet/CurrentCases/SyncReviewTests.cs.txt)，旧夹具保持冻结。剩余失败为 R1 的普通和立即拒绝、R2 的本地权限失败、T1 的生成前逆序和 16 位回绕，未发现旧通过项复发。

两次协议采集互相一致，与 `eadd859` 的 [六张协议表](../obj/purr-phase2/game-sync/compatibility.json) 均无差异。对照包含 179 条 RPC、539 条类型、1,554 条字段、8 条槽位、19 条资源、15 条编码样本。PlayMode、协议、UDP 三份构建清单中的 617 个 PurrNet 源文件摘要一致。

| UDP 服务端 | 两个独立客户端 | 网络 | 两端数组首值 / 队列长度 | A、B 最终横坐标 |
|---|---|---|---|---|
| 旧 | 新、新 | 正常 | 0 / 1，复现旧问题 | 7.0000、7.0000 |
| 新 | 旧、旧 | 正常 | 7 / 0 | 7.0000、7.0000 |
| 新 | 新、新 | 正常 | 7 / 0 | 7.0000、6.9811 |
| 新 | 旧、新 | 模拟弱网 | 7 / 0 | 7.0000、7.0000 |
| 新 | 新、新 | 已生成对象位姿乱序 | 7 / 0 | 6.9831、6.9834 |

五组都通过 RPC、断线重连、身份复用与退场检查。位姿允许误差 0.02。回环 UDP 探针直接验证数组及队列的跨进程结果。字典和批量加入的证据来自 Host 的分派份数与反序列化负载，集合初值来自重置后的本地内容。尚未用独立远端逐项核对所有集合的重借首包。

## 成本与后续验证

使用相同探针，在一个对象、两名观察者、每 tick 一次数组赋值的场景串行采样。B 重连后先预热 20 个 tick，再记录 300 个 tick。每种网络各跑 3 轮，按列取中位数。旧版数据取自阶段 1 的同夹具复测。

| 网络 | 版本 | Hz | tick P50 毫秒 | tick P95 毫秒 |
|---|---|---:|---:|---:|
| 正常 | eadd859 | 20.004 | 0.0577 | 0.0830 |
| 正常 | 本批 | 20.004 | 0.0577 | 0.0785 |
| 模拟弱网 | eadd859 | 20.003 | 0.0596 | 0.0846 |
| 模拟弱网 | 本批 | 20.000 | 0.0589 | 0.0787 |

本批六轮 Mono 主线程分配计数增量均为 0。采样点的可靠发送队列峰值和末值均为 2 个包，与旧版一致。数据仅覆盖预热后的稳定发送。首次登记、突发排队和多观察者同时加入仍有分配成本，以上数值不能推断整个进程零分配或生产环境性能提升。

沿用原 Roslyn 扫描器，504 个 Runtime 文件语义编译错误为 0。按合并后的类型计算，数组的成员行数从 547 增至 581，方法最大圈复杂度从 8 增至 10。状态机从 736 行增至 765 行，最大圈复杂度从 15 增至 17。字典的最大圈复杂度从 14 降至 13。新增的状态与分支用于保存历史操作、分离快照接收者及取消无效状态切换。

后续从 2.10 的 `ValidatedSyncVar` 和 `SyncLazyRef` 开始。里程碑 A 需要补齐各模块检查、批量加入与回收成本、Arena Release 和容量验收。若需回退，应将身份登记、快照过滤和三类集合的接收逻辑一起恢复。列表 API、状态机、调用方及专项迁移一同回退。

[本机证据包](../obj/purr-phase2/PurrNet-phase2-sync.zip) 包含原始测试 XML、37 项新增用例清单、LCOV、静态度量、协议表、独立端记录、采样结果及源码摘要。构建产物和证据放在本机忽略目录。
