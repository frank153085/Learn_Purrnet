# PurrNet 3.06　位姿收发与基线修复

按[原清单](../tools/PurrNet/RuntimeScope-eadd859.csv)核对 [CoreModules/NetworkTransform](../Assets/3rd/PurrNet/Runtime/CoreModules/NetworkTransform) 下本任务的 17 个文件，修改 8 个。接收窗口和延迟生成缓存沿用 [3.03](purrnet-phase3-rpc.md)。没有更改包结构、标志位、位宽、序号起点或基线距离。

## 按职责核对

| 文件 | 决定与依据 |
| --- | --- |
| NetworkTransformFactory.cs | 工厂停用后清空场景索引与遍历列表。重新加载同一场景会建立已订阅的模块，避免取到已停用的旧实例。 |
| NetworkTransformModule.cs、NetworkTransformModule.SendGroups.cs | 离场只结束对应玩家的会话。迁服、主机提升及停用会结束全部收发流。各流分别释放环形表、共享写入及待确认锚点。服务端每个锚点 tick 检查共享修复过期，即便当时没有可以发送的玩家。全局分发异常时也清理已登记的本轮共享包。 |
| NTDeliveryHistory.cs、NetworkTransformModule.BaselineAdoption.cs | 包号及 ACK 窗口属于各自的玩家。确认头必须在该流的环形表中匹配，才可处理其前 32 个包的掩码。没有独立条目表的修复包和共享包只确认送达。保留旧包在窗口内补确认、锚点延迟采纳和按登记代次检查变换的逻辑。 |
| NTRepairCache.cs、NetworkTransformUnreliable.cs、NetworkTransformModule.GlobalFanout.cs | 共享修复按列表引用和 tick 配对。共享表清空时逐项归还数组。玩家独有副本和排除列表跟随待处理锚点释放。重发只转交条目引用，使用新序号，保留原采样 tick 和顺序。无 ACK 达到 64 tick 时停止等待过期锚点，转入按对象补发。 |
| NetworkTransformModule.DeltaReader.cs、NetworkTransformModule.ObservedPacketWriter.cs | 读取时验证长度边界。跳过某个主体也必须更新包内长度、标识和距离。按玩家复制可见条目时保留原主体位数据，按新包重建压缩头。 |
| NetworkTransformModule.SharedPacketCache.cs、NTEncodeCache.cs | 共享包限一次发送过程使用。单对象编码缓存区分当前 tick、基线和速度。注销时归还绝对值及增量写入器。 |
| NetworkTransformModule.TransformRegistry.cs、NTSendSlots.cs、NTPeerSlotIndex.cs | 对象网络顺序与登记槽分离。注销时清理发送基线及自适应引用，登记代次阻止旧回包影响下一对象。玩家可见性行只在当次分发中有效。 |
| NetworkTransformModule.AdaptiveSend.cs、NTReceiveClock.cs | 自适应调度与采样历史分离。因发送容量不足重试时，同一 tick 只推进一次写入历史。时间估计使用近期最大偏移，在静默期间延续最后记录。显示收敛由 3.07 单独核对。 |

## 验证及边界

- [新增六例](../Assets/3rd/PurrNet/Tests/NetworkTransformRepairLifecycleTests.cs)检查共享清空、玩家离场、迁服、序号窗口、跨回绕的过期、工厂重启，以及在实际层级中缺基线时登记 NACK、收到修复后继续解码增量。最后一例手动注入修复包，未模拟传输重试。
- [收发反馈测试](../Assets/3rd/PurrNet/Tests/NetworkTransformReceiveStreamTests.cs)、[延迟位姿测试](../Assets/3rd/PurrNet/Tests/NetworkTransformDeferredPoseTests.cs)、[槽位测试](../Assets/3rd/PurrNet/Tests/NetworkTransformSlotLifecycleTests.cs)分别覆盖同步断线、缺失对象回放、槽位复用与旧确认。完整网络互通结果由本批验收单列。
- ACK 头与当前环形表不匹配时丢弃整组。旧包恰好复用同一场景、玩家和当前有效序号时，现有 ACK 字段无法区分两次会话，仍依赖底层连接隔离。不能仅凭此处检查断言所有跨会话迟到数据均可识别。
- 回退时一起还原流关闭、锚点归还、发送修复和确认采纳，工厂场景索引可单独还原。保留包格式、历史基线与独立回归。
