# 4.08　对象、引用、字符串与内置值

按[原始清单](../tools/PurrNet/RuntimeScope-eadd859.csv)核对 BitPacker/Packers 中集合以外的 20 个文件。修改其中 8 个，另调整 [4.06 的 Packer.cs](../Assets/3rd/PurrNet/Runtime/BitPacker/Packer.cs) 内 ReadAsNetworkAsset。保留原有类型编号、注册入口和有效消息的字段顺序。

## 读写兼容性

- **BoundsInt**。已核对 `eadd859` 的 [PackUnityTypes.cs](../Assets/3rd/PurrNet/Runtime/BitPacker/Packers/PackUnityTypes.cs)。该路径不分 Unity 版本。旧写端传入浮点中心 Vector3 与整数尺寸 Vector3Int，旧读端将中心位模式解释为三个整数，再将其用作角点。新读端按浮点中心读取并减去半尺寸，四舍五入到整数位置。原写端保持不动，旧读端自身的错误仍在。超大坐标在编码中心时已丢失的浮点精度无法恢复。
- **字符串**。普通 string 非空时写 1 位存在标记、32 位字符数及每个 UTF-16 单元的低 8 位。char 也是 8 位。StringUTF8 全量格式使用存在标记、31 位 UTF-8 字节数和字节载荷。变更增量仍由内部 string 字段打包，可能截断 Unicode。两端需要无损传输非 ASCII 时，应显式走 StringUTF8 全量读写，或使用双方已约定的 UTF-8 字节载荷。切换既有字段前应协调两端版本。
- **对象与切片**。反序列化到 BitPacker 或 BitPackerWithLength 时，ref 输出拥有当前租约，可复用或被替换。外部字节包装器只读，替换时归还旧包装器，调用者应释放最终输出。BitData 的读结果仍借用输入流，超出输入的生命周期前须调用 Duplicate。
- **所有权**。原运行长度编码会把最大 ID 和 0 当作连续值，生成旧读端自身拒绝的溢出区间。新写端在该边界拆分区间，按原阈值重新决定是否压缩。正常连续范围的写法不变。

## 逐文件决定

| 文件 | 保留与改动 |
| --- | --- |
| DeltaPackingHelper.cs、DeltaReadingScope.cs | 保留变更位占位、回填和无变化回退。读取无变化时先复制基线再释放目标，允许两者共享旧租约。 |
| PackDeltaObj.cs | 无变化时先复制。写入空值或替换不同类型时释放旧输出。保留类型哈希和变更位。 |
| PackGenericObject.cs、PackIData.cs | 前者只有注释中的旧实现。实际对象回退在 Packer.cs。后者保持 IPacked、IPackedSimple 的类型标识和已有读写入口。 |
| PackNullables.cs | 保留是否有值与是否变化两级标志。内部引用类型在未变化时仍走复制。 |
| PackNetworkIdentity.cs、PackNetworkModule.cs、PackNetworkManager.cs | 读 Transform 时旧目标先清空，缺失预制体及无效子路径都返回空。资产标志存在时即使无管理器也读完整 ID，保持下一字段位置。模块仍按父身份和槽解析，管理器仍映射本地主实例。 |
| PackByteData.cs | 统一两种嵌套打包器的容量复用、读取和异常归还。避免覆盖包装器引用的外部数组。空的带长度打包器沿用零长度表示。字节切片复制，位切片保留来源与绝对位偏移。 |
| PackOwnershipChange.cs | 判断是否压缩与实际写入复用同一连续性规则。保留 scope、机器人标志和读取端溢出检查。 |
| PackStrings.cs、Strings/StringUTF8.cs | 普通字符串读取失败回退整个字段，超出接收端上限 65,536 的写入在落位前抛出 ArgumentOutOfRangeException。StringUTF8 默认值的哈希为 0。 |
| PackIntegers.cs、PackUIntegers.cs、DoublePacking.cs | 保留有符号、无符号整型位宽和 double 原始位模式。TimeSpan 和 DateTime 只写 ticks，未增加 Kind。 |
| PackUnityTypes.cs、QuaternionEqualityComparer.cs | 修正 BoundsInt 读取。保留向量分量顺序、颜色量化、Pose 增量、场景参数以及四元数逐分量精确比较。 |
| PackUnityAnimatorTypes.cs | 动画条件编译下保持各枚举位宽及半精度匹配权重。 |
| NetworkAddressable.cs | 保留 GUID 准备与异步还原。当前工程未启用此依赖，仅作静态评审。 |

## 验收与回退

Unity 定向测试 21 / 21 通过。原版写法另从 `git show eadd859:Assets/3rd/PurrNet/Runtime/BitPacker/Packers/PackUnityTypes.cs` 核对。旧端收发与本批联合验收结果由主报告汇总。

[ObjectCodecTests](../Assets/3rd/PurrNet/Tests/ObjectCodecTests.cs) 固定 24 字节 BoundsInt 样本，位置为（−10，−3，5），尺寸为（5，2，3）。字节顺序为浮点 y、x、z 和整数 x、y、z。检查写出样本和从常量读回，另测负位置、奇数、零尺寸及未对齐输入。字符串测试分别核对 null、空值、非 ASCII、超长、截断和旧增量行为。引用、切片、所有权与对象测试在字段后追加 10 位标记，检查读取是否越界或漏消费。租约用例检查复用和回收。

回退时按读写责任分别恢复 BoundsInt 读端、普通字符串边界、对象释放和切片复用、所有权分段。引用回退须同时恢复 PackNetworkIdentity.cs 与 Packer.cs 的资产读取逻辑。保留原始样本和故意错误对照，复跑协议表与注册清单。
