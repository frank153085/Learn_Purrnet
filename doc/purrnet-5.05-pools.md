# PurrNet 5.05　集合租约与异步销毁

按 [Runtime 清单](../tools/PurrNet/RuntimeScope-eadd859.csv) 逐项核对 18 个文件，修改 12 个。优先处理可能让旧副本访问新使用者数据、重复归还、回调异常泄漏或跨场景滞留的问题。保留打包接口、原有集合顺序和 Unity 代理的生成入口。

## 所有权与回调

- 普通结构体赋值共享租约。任何副本第一次成功归还后，另一份副本再调用 Dispose 不会触碰已经交给新使用者的存储。需要独立持有时使用 Duplicate。原始数组、列表、字典或集合引用只在当前租约内有效，框架无法收回调用者已取走的裸引用。
- 原先数组扩容会归还旧数组，却保留同一份租约。现在先准备替代数组与独立租约，复制原区间、清空新增区间，再结束旧租约并替换当前值。调用者应保存扩容后的可变值。尺寸相等或更小时继续沿用原行为。已核对 [4.08 的数组打包器](../Assets/3rd/PurrNet/Runtime/BitPacker/Packers/PackDisposableArrays.cs) 使用 ref 目标。
- 使用集合前检查版本。归还时在同一临界区验证版本、标记失效并决定是否回收租约。重置存储在锁外完成，重置失败时不会再次尝试归还同一份存储。锁只保护租约交接，集合的实际读写和释放仍需调用方串行化。
- 判断两个数组是否共享所有权时，SharesLeaseWith 检查有效租约对象和版本。空数组可能共享底层零长度缓冲区，但两次租用必须独立归还。Duplicate 在调用自定义复制器前将元素读到局部变量，回调结束逐项复核原租约。即便最后一个回调使原租约失效，也会释放临时目标并抛出 ObjectDisposedException。对外部裸数组的 Create 重载无法追踪外部所有权。
- 异步销毁在停用对象、解除父级之前占用队列位置。OnDisable 再次请求销毁同一根或子节点会命中现有请求。准备失败释放占位，普通失败沿用 Unity 的直接销毁，异常继续向上传播。已排队的对象在下帧起按原预算自底向上销毁，队列仍以 64 个根为限。场景卸载同步清理失效项及仍属于该场景的根，最后一个根移除时同时退订更新和场景事件。

## 逐文件决定

| 文件 | 决定与依据 |
| --- | --- |
| Pooling/AllocationDetails.cs | 保留分配栈、上次使用栈与弱引用，诊断信息不应使被跟踪对象存活。 |
| Pooling/AllocationTracker.cs | 保留线程本地跟踪和失效弱引用扫描。编辑器启用 PURR_LEAKS_CHECK 时应在同一线程完成租借与归还。 |
| Pooling/CollectionPool.cs | 初始化原先一直为空的静态实例。首次 New 即可租用，Destroy 后复用空集合。 |
| Pooling/DictionaryPool.cs | 每线程首次访问懒初始化，避免以归还为首次操作时访问空实例。沿用清空和编辑器跟踪。 |
| Pooling/DisposableArray.cs | 扩容更换租约，枚举器经原租约读取。外部 CopyTo 或元素复制失败时回收暂存数组。含引用元素的数组归还时继续清空。 |
| Pooling/DisposableDictionary.cs | 构造和复制失败时归还目标。字典与有序键列表分开释放，枚举器检查键列表租约。保留原键顺序。 |
| Pooling/DisposableHashSet.cs | 构造与复制失败释放目标，枚举器检查有序成员租约。差集和交集即使输入中途失败仍清理失效索引。对称差一次读取外部序列，再依插入顺序补齐新成员。 |
| Pooling/DisposableLease.cs | 增加 TryReturn，在同一个锁内裁决唯一归还方。到 int.MaxValue 后停用该租约，防止版本绕回。保留 SyncEvent 使用的 Return 入口。 |
| Pooling/DisposableList.cs | 元素复制、索引访问或枚举异常时归还新列表。收回所有权后才清空有主列表，保留外借列表的所有权约定。 |
| Pooling/GenericPool.cs | 保留先重置、后压栈的顺序。重置失败时对象不会再次租出。裸池的调用方仍须确保只归还一次。 |
| Pooling/HashSetPool.cs | 按线程懒初始化，首次查询数量或归还均可用，仍由调用方管理裸集合。 |
| Pooling/ListPool.cs | 按线程懒初始化。零容量独占第 0 桶，正容量按二进制位数分级，避免归还空列表后请求容量 1 却得到零容量。无容量要求时仍优先复用最近归还的列表。 |
| Pooling/QueuePool.cs | 保留独立静态实例及清空后再复用的行为。适用于串行访问。 |
| Pooling/StackPool.cs | 保留静态实例与栈清空逻辑，调用方控制同一实例的生命周期。 |
| UnityProxy/AddressablesProxy.cs | 条件编译的退场遍历改用作用域租约，跳过早先回调已销毁的组件。保留资源句柄及实例释放路径。 |
| UnityProxy/AsyncDestroyer.cs | 增加准备前占位、失败回收、场景卸载清理与对称退订。销毁回调之后按根引用删除，避免移除已变化的队首。 |
| UnityProxy/InstantiateData.cs | 保留实例化参数与复用场景对象的变换逻辑。父级、世界空间和目标场景均按原重载选择，未合并有差异的创建路径。 |
| UnityProxy/UnityProxy.cs | 销毁遍历用作用域租约回收身份列表。退场回调后检查根和后续组件是否仍存在。保留直接调用、同步及异步代理入口。 |

## 验收与回退

- [PoolLeaseTests](../Assets/3rd/PurrNet/Tests/PoolLeaseTests.cs) 覆盖扩容与更小请求、空数组租约区分、复制器在首项或末项释放并重租源、过期枚举器、重复归还、版本上限、可枚举源与复制器异常、单遍对称差、列表容量分级和通用池复用。对列表及字典失败后的池数量或原存储身份做断言。
- [AsyncDestroyLifecycleTests](../Assets/3rd/PurrNet/Tests/AsyncDestroyLifecycleTests.cs) 使用 [OnDisable 探针](../Assets/3rd/PurrNet/Tests/AsyncDestroyProbe.cs) 触发同步重入。额外场景测试让零预算队列保留未处理节点，在 sceneUnloaded 回调内核对队列已清理。可按 `PoolLeaseTests|AsyncDestroyLifecycleTests` 筛选。
- 尚未量化更换租约、临时快照与高并发下的开销。裸池跨线程并发、用户自定义相等比较持续抛错、进程内存耗尽、Addressables 条件分支和编辑器泄漏诊断需独立验证。此批只回收容器，未改变容器内任意 IDisposable 元素的所有权。
- 回退时将租约与四个可释放容器一起恢复，三个线程本地池及通用集合池可以单独回退。销毁队列和两个代理的遍历改动可成组恢复。同步撤回相应测试及其 .meta，复核对象池、4.08 集合打包和场景卸载。没有新增线上字段或持久化数据迁移。
