# PurrNet 4.08　集合编码与增量历史

按[冻结清单](../tools/PurrNet/RuntimeScope-eadd859.csv)检查 BitPacker/Packers 中 22 个集合相关文件，修改其中 12 个。目标是让读端能复用输出对象，同时保留下一次增量所需的基线。版本、编译环境和总验收结果由本批报告记录。

## 兼容性和调用方

- 保留完整集合长度、存在位、增量标志、编辑指令编号和注册入口。Stack 仍按从栈顶到栈底的顺序发送。新读端先暂存再反向压栈，可恢复原顺序。旧读端仍有倒序行为，依赖正确出栈顺序的两端都应更新。
- 旧版池化字典只要内容相同就省略增量，忽略了键的遍历顺序。若发送端已经将调序后结果设为基线，后续按位置编码的修改会应用到不同键。现在仅调序也发送既有 Add、Insert、Delete 操作。此边界的字节可以与旧写端不同，操作格式和编号不变。旧写端若已省略这次重排，读端无法推断其顺序。
- 增量调用方应保留基线实例并用独立变量接收结果。基线和输出结构体共享池租约或原生分配时，读端会分离目标。调用方分别释放两者。示例为 `var result = history;`，然后调用 `DeltaPacker<DisposableList<int>>.Read(reader, history, ref result);`，使用后在各自拥有者处调用 Dispose。避免直接将唯一持有基线的变量作为 ref 输出，否则独立基线失去释放入口。
- 原生数组的增量编码继续把空数组和未创建数组视为同一状态，解码空结果为 default。完整编码仍有单独的存在位。

## 文件评审

| 文件 | 决定与依据 |
| --- | --- |
| PackCollections.cs | 保留旧栈发送顺序，修正读端逆序。托管数组及列表在目标与基线相同时分离。公开 ReadDeltaDArray 改为写入 newValue 并委托给已注册的实现。池化集合读取异常时归还已借用的集合。 |
| PackDisposableArrays.cs、PackDisposableLists.cs | 数组通过临时列表读写时用 finally 释放结果。输出和基线按有效租约与版本判别，同一底层空数组可属于两个不同租约。长度变化时先构造精确副本再归还旧输出，避免仅扩容的 Resize 留下旧尾部。元素增量的旧列表读入口也先分离基线，避免清空或释放仍需读取的列表。 |
| PackDisposableDictionary.cs、PackDisposableHashsets.cs | 按实际遍历顺序对齐字典键值，检查声明的条目数与解码长度。集合别名先分离，写入的临时索引使用作用域归还。 |
| MyersPackDisposableLists.cs | 无旧列表时从长度 0 开始校验，复用的输出容器先清空。移除旧目标容量不足时重复借还的分支。无变化、清空和实际修改均保护基线。写指令异常时清理每个操作及外层租约。 |
| MyersPackNativeLists.cs、PackNativeCollections.cs | 通过原生列表头或数组存储识别别名。原生列表先验证编辑操作，再用已知长度分配和初始化结果。无变化时使用已有复制入口。 |
| MyersDiff.cs、MyersDiffNative.cs | 搜索正常结束或中途失败时统一释放路径缓存。原生列表插入扩容后从尾部搬移现有元素，避免为每次插入创建 Persistent 临时列表。保留搜索顺序和操作合并规则。 |
| DiffOp.cs、DiffOpNativeSerializer.cs | 若输出和基线共用操作的值列表，先分离。无变化的原生操作显式复制值列表，避免浅拷贝后两份结构体持有同一释放句柄。 |
| DiffOpNative.cs、OperationType.cs | 保留操作结构和释放入口，继续用 2 位分别表示 Add、Insert、Delete、End。 |
| ArrayComparator.cs、ListComparator.cs | 保留无引用元素的逐字节比较，以及引用元素路径和运行时列表布局探测。 |
| DictionaryComparator.cs、HashsetComparator.cs、QueueComparator.cs、StackComparator.cs | 保留按遍历顺序检查元素的规则，避免随意改变已有增量决定。队列和栈仍借用临时列表，暂未为其增加专用比较路径。 |
| NativeCollectionComparators.cs、NullableComparator.cs | 保留原生内容比较和可空值存在位判断。原生存储别名的检查在解码器中单独处理。 |

## 复验与边界

[CollectionCodecLifetimeTests](../Assets/3rd/PurrNet/Tests/CollectionCodecLifetimeTests.cs)在 0ef77d8 定义 10 项回归，f6928e6 另加 5 项，覆盖缩至 0 或 1 时的独立输出与同租约输出，以及共享空数组的独立租约。覆盖旧栈布局、托管数组和列表别名、旧输出残留、清空、重复值、池租约、字典调序和连续更新、原生数组及原生操作。使用固定种子产生 36 对列表，托管与原生的编辑流互相解码，核对位数、结果与原基线。测试程序集新增 Unity.Collections 引用，Runtime 无新增依赖。

测试只覆盖标量整型集合。引用元素自身若再持有独立租约，仍需由元素的复制与释放契约管理。Myers 搜索保留整条路径，大型且差异较多的序列仍可能占用较多内存。本次不改写其选路算法。托管比较器的哈希方法沿用原容器的哈希值，不能据此建立按内容相等的字典索引。

回退时同步恢复公开数组辅助方法与注册实现，成对恢复池化、原生的编辑流和操作读取方法。旧栈读端和字典顺序的行为差异需同步告知调用方。最后复跑列表重排、两端协议样本和包含池化集合的同步回归。
