# 2.10～2.12　确认、输入、事件与计时

依据[评审标准](code-quality-standard.md)逐项检查[清单](../tools/PurrNet/RuntimeScope-eadd859.csv)中的 6 个文件。对照提交为 `548223e`。保留现有 RPC、消息字段顺序、通道和两个嵌套 SyncVar 的槽位。

手动构造事件时，将 `signal.InvokePacket(new SyncEventData().AddData(42))` 迁移为 `signal.InvokePacket(new SyncEventPayload().AddData(42))`。通常直接使用 `signal.Invoke(42)` 即可。传入的本地负载由 InvokePacket 消费，未交给它的负载应在调用方释放。SyncEventData 仍是传输结构，租约与版本只存在于本地写入器。清单的字段比较包含 DontPack 字段，故连同原有的所有权标志一并保留。

## 2.10　权威值与延迟引用

| 文件 | 失效情形和处理 |
| --- | --- |
| [ValidatedSyncVar.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/ValidatedSyncVar.cs) | 原接收端允许再次完成已结束的提案，新拥有者可能继承上一位拥有者的发送编号下限。现只允许当前拥有者的当前待确认编号完成一次，拒绝后先恢复权威显示再通知失败。交接时撤销预测，重置服务端的接收进度，保留本机外发序号。预测监听内再次写值后跳过已被取代的外层发送。复用恢复构造初值。 |
| [SyncLazyRef.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncLazyRef.cs) | 切换到尚未生成的目标时先解除旧值，后续只按场景及对象编号一起匹配。根据实际写入的编号更新显示，重复解析同一目标不会重复通知。退场解除层级和编号监听。内层 SyncVar 回池会清空监听，下一轮早期生成时重新绑定。 |

本地监听收到 `null` 表示现有目标失效，目标在新场景出现时会另发一次解析成功通知。没有为线上编号追加会话字段，复用后相同拥有者与相同编号的不同会话仍依赖底层连接隔离。

## 2.11　输入和增量历史

| 文件 | 失效情形和处理 |
| --- | --- |
| [SyncInput.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncInput.cs) | 旧历史表每次写入都增长，确认只改编号，较旧样本可覆盖新值。现在每次只保留最新完整输入，编号差按带符号整数比较，收到对应确认后停止重发。重复样本仍答复确认。Host 按最新已排队值去重，可以在延时内从初值改动再改回，零延时也按入队顺序消费。退场、换主和回池清理队列。 |
| [ReliableDeltaStream.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/ReliableDeltaStream.cs) | 原有全局脏列表在首次不可靠发送后就清空。现在按观察者保留待发索引，晚加入从最新索引集开始，ACK 由已有 DeltaModule 跟踪。读取时完整解码旧包，以便维护基线并消费正确位数，仅编号较新的变化可以更新显示。退出观察时只清该玩家，退场后清空流。 |

完整输入只保证最新状态收敛，不逐个重放已被覆盖的中间值。增量待办的空间随观察者人数和未确认索引数增长。旧编码的未变化记录只带基线号，回到以前的基线与该基线的迟到副本无法只凭值编号区分。使用相同索引的不同流仍应提供不同的稳定键。 机器人、服务端自身和 Host 共享实例不建立网络重试队列。每个索引区分首次写入和重试，确认后的重试不发无变化副本，主动恢复到旧基线仍发送。编码时额外借用一个临时缓冲，筛选完待发项后再写入条目数。新增用例验证机器人排除、同包部分确认及主动恢复到旧基线。

## 2.12　事件和计时

| 文件 | 失效情形和处理 |
| --- | --- |
| [SyncEvent.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncEvent.cs) | 嵌套调用时外层 BitDataScope 曾引用已归还的缓冲。现在逐层保存和恢复负载，在读取作用域退出后由 finally 归还。手工打包失败也释放缓冲。通过不参与打包的租约检查避免结构体副本二次归还，接收端借用的数据仍由原消息负责释放。 |
| [SyncTimer.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkModule/SyncTimer.cs) | 计时动作先提交到网络再通知本地监听，避免回调嵌套请求颠倒发送次序。复用时清理时钟、剩余时间和监听。晚加入恢复暂停或运行状态，不重放起始动作。统一处理本地和接收端状态，Host 不重复应用回声。 |

`StopTimer(syncRemaining: true)` 使本地与观察端都保留停止时的剩余值。需要停止并清零时使用默认的 `StopTimer()`。推进越过零时将读数限制为零，非控制端仍等待停止事件。

## 验证与回退

[回归测试](../Assets/3rd/PurrNet/Tests/SyncStateLifetimeTests.cs)可按 `SyncStateLifetime` 筛选。确认测试设置待处理状态后调用接收逻辑，检查拒绝、重复、未来编号、换主和迟到确认。延迟引用用 Host 层级先写编号再注册和移除对象，手动模拟内层 SyncVar 回池。输入测试模拟丢失确认和乱序，另用 Host 调整延迟。增量测试使用两个 DeltaModule 编解码，手动送入 ACK。事件测试覆盖嵌套调用、监听异常和释放后的副本。计时测试恢复暂停状态，检查手动推进、重复恢复、期间校时及回池清理。

上述用例未依赖外部匹配服务。未在真实跨场景加载延迟下复现异步流程，未给专用 RPC 注入独立广域网丢包。回退按组件成组恢复发送和接收、初值及清理方法。事件需同时回退负载租约和分发作用域，计时需一并恢复停止语义和对应调用方。保留冻结协议表。
