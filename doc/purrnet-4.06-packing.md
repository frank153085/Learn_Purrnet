# PurrNet 4.06　编解码基础

本批按[冻结清单](../tools/PurrNet/RuntimeScope-eadd859.csv)核对 [BitPacker 根目录及接口](../Assets/3rd/PurrNet/Runtime/BitPacker)的 25 个文件，修改 4 个。保留旧版字符串的存在位、31 位字节长度、内容编码及整数字节序。

## 游标、切片与归还

| 文件 | 决定与依据 |
| --- | --- |
| BitPacker.cs、BitPackerIntegers.cs | 字符串头部、长度或解码失败时恢复本次读取的起点，再抛出原异常。保留整数读写和正常的对齐路径。压缩创建的目标缓冲在失败时归还。 |
| BitData.cs、BitDataScope.cs | 借用切片记录绝对起点和长度。作用域退出时恢复原游标。跨回调长期持有时调用 `Duplicate`，成功后由接收方释放独立副本，复制中断则在原地归还租借对象。 |
| BitPackerPool.cs、BitPackerWithLength.cs | 分开复用自有缓冲和外部数组的包装器。区间无效时，刚借出的包装器也回到包装器池。归还后清除外部数组引用。长度包装仍将释放转交给所持对象。 |
| BitPackerWrapper.cs | 为 `IBufferWriter<byte>` 的默认请求提供至少一个可写字节。底层按长度获取切片的方法继续支持精确的空区间。 |
| DeserializationLimits.cs、AsyncPackableHelper.cs | 沿用反序列化上限及上一批的异步准备、错误上报和取消逻辑。 |

检查复制源时，先使用读区间或写入高水位（含末字节填充）验证，再为目标分配空间。这样可避免无效长度扩大源数组或读出池中旧字节。原有 RPC 内部快速入口仍由批次构造者保证有效长度。

两个视图可以指向同一数组。整字节移动沿用 `Span.CopyTo`。目标落在源区间右侧内部且带有零散位时，从后向前读写，每段最多 64 位，避免先写入的内容覆盖下一段源数据。普通复制保留原有的前向路径。

## 工厂与注册

| 文件 | 评审结论 |
| --- | --- |
| FactoryCache.cs、BigStructSample.cs | 无引用类型取默认值，有公开无参构造函数时调用构造函数，其他情形保留未初始化分配路径。保留大结构样本。 |
| PurrCopy.cs、PurrEquality.cs、Interfaces 下的 IDuplicate.cs、IPurrEquatable.cs、IPackedData.cs | 无引用类型保留直接复制和内存比较。保留显式复制、相等性覆盖入口及打包往返的复制方式。 |
| Packer.cs、NativePacker.cs、DeltaPacker.cs、DeltaPacker_T.cs、NativeDeltaPacker.cs | 保留普通及增量读写的托管委托和原生入口。用同一整数流交叉调用两条路径，核对结果及最终位数。 |
| PackerRegistrationEntry.cs、RegisterNetworkTypeAttribute.cs、RegisterPackersAttribute.cs、GeneratedByILAttribute.cs | 保留生成索引的方法句柄、声明类型、优先级与标记。通过编译后的索引、绑定和读写方法签名检查旧入口是否存在。 |

## 验收边界

[15 项切片用例](../Assets/3rd/PurrNet/Tests/BitPackerSliceTests.cs)和 [9 项游标用例](../Assets/3rd/PurrNet/Tests/BitPackerCursorTests.cs)均通过。首次在未修改的编解码实现上运行其中 22 项，发现 7 项产品失败，涉及读取回滚、重叠复制和默认可写空间。另有 1 项未初始化注册表，补上框架注册调用后复测。后续增加两项验证无效源区间和对象归还。

作用域只恢复位置，读取上限仍由所属缓冲确定。借用切片不应独立释放其源。失败回滚限于本次字符串读取，未扩展为任意复合对象的事务。4.07、4.08 仍需分别验证数值、增量、集合及对象格式。详见[本批验收](purrnet-phase345.md)。
