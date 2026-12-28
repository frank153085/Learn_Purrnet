# 3.04　RPC 分派与重放

按[冻结清单](../tools/PurrNet/RuntimeScope-eadd859.csv)评审 [CoreModules/RPCs](../Assets/3rd/PurrNet/Runtime/CoreModules/RPCs) 下的 37 个文件。改动 6 个。请求登记和回复配对沿用 [3.01～3.02](purrnet-phase3-rpc.md) 的结论。

## 改动

| 文件 | 原因与处理 |
|---|---|
| `RPCModule.cs`、`RPCDispatch.cs` | 即时回调嵌套普通回调时，普通包会继承外层的即时标志。嵌套即时回调返回时，又会提前清掉外层标志。两个批次分别绑定接收入口，将来源逐条传入静态、实例和子模块分派。独立消息仍按普通包处理。 |
| `RPCBatch.cs`、`RPCBatch.LocalDeliveryQueue.cs` | 回调中清空队列后，解码循环及本地投递快照仍可能执行旧消息。清空时更新版本，当前回调结束后停止旧批次，释放剩余副本，继续处理新排入的消息。普通刷新不会中断当前批次。重复释放批次不会重复归还缓冲。超 MTU 的单条消息重置编码器后，本地副本仍计入待发送量。 |
| `RPCReplayBuffer.cs` | 身份移除和场景卸载仅释放对应实例及子模块。模块停用时同时归还残留流、清空顺序表及键索引，静态重放也在此结束。保留世界状态的主机迁移仍只清发送队列。 |
| `RPCSignature.cs` | 调用方提供的目标序列可能中途抛错。快照构造失败时归还列表并原样抛出异常。分派与重放写入的性能采样使用作用域，异常退出时也会结束。 |

## 沿用的实现

| 文件 | 评审决定 |
|---|---|
| `BatchKey.cs`、`RPCBatch.RecipientCache.cs`、`RPCBatch.SharedGroups.cs` | 沿用玩家与通道分组。命中缓存前核对成员版本和逐项 ID，分通道刷新时保留其他组。 |
| `IRpc.cs`、`RPCPacket.cs`、`ChildRPCPacket.cs`、`StaticRPCPacket.cs`、`NetworkIdentityRPCHeader.cs`、`MinimalIdentityHeader.cs`、`MinimalModuleHeader.cs`、`MinimalStaticHeader.cs`、`UnionRPCHeader.cs` | 保留三种包、头部转换、可空目标和稳定哈希。即时来源从已有批次类型确定，无新增线上字段。 |
| `NetworkIdentityRpcHash.cs`、`RPCDeltaPackingHelpers.cs` | 保留按包类型、上下文和参数偏移区分增量基线的方式及生成器入口。 |
| `GenericRPCHeader.cs`、`GenericRpcDispatch.cs` | 缓存键复制类型数组，调用完毕后归还临时类型及实参数组。 |
| `RPCKey.cs`、`RPCRegistry.cs`、`StaticRpcRouting.cs` | 静态处理器由模块按类型和方法编号缓存。保留空的公开注册类。路由选择不提前枚举调用方的目标。 |
| `RpcError.cs`、`RpcException.cs` | 保持拒绝码数值与异常类型。 |
| `ObserversRpcAttribute.cs`、`ServerRpcAttribute.cs`、`TargetRpcAttribute.cs` | 保留生成器读取的参数顺序、默认权限、通道及缓冲选项。 |
| `GuardFailureAction.cs`、`LocalModeAttribute.cs`、`RunContextAttributes.cs`、`ServerOnlyAttribute.cs`、`StripCodeMode.cs`、`StripInClientOnlyBuildAttribute.cs`、`UsedByIL.cs` | 保持调用环境、拒绝策略和裁剪标记的含义及枚举顺序。 |

## 验收边界

[新增五例](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.RpcDispatch.cs)可按 `RpcDispatch` 筛选。目标枚举异常后池计数应恢复且没有部分重放。普通及即时队列中，回调 1 清空并插入 4 后只执行 1 和 4。超 MTU 单条即时消息应在首次刷新时本地投递一次。Host 即时批次嵌套普通批次及空即时批次时，三个处理器观察到的来源应依次为即时、普通、即时。场景移除保留静态重放，停止 Host 后三类记录均应清空。

嵌套测试临时注入静态处理器，结束时移除，使用真实 Host 批次编码与解码。场景测试直接写入重放表。另用 [RPCBatchDeliveryTests](../Assets/3rd/PurrNet/Tests/RPCBatchDeliveryTests.cs) 对照分组、刷新和按目标覆盖后的重放顺序。以上用例不覆盖独立进程间的数据传输，跨端互通和冻结协议比较由阶段验收单列。
