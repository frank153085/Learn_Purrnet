# 4.07　数值和增量编码

以 `92ba18a` 为对照。按[原始清单](../tools/PurrNet/RuntimeScope-eadd859.csv)逐一核对 19 个文件，改动 4 个。整数、半精度、量化值和四元数保持原有位布局。手工调用定宽前缀接口时，无法表示的长度会在写入前报告异常。

## 文件结论

| 文件 | 结论 |
| --- | --- |
| CompressedFloat.cs | 构造自 PackedInt 或转为 PackedInt 时直接传递量化整数。经由单精度乘除精度步长会丢失超过 2²⁴ 的低位。相等性和哈希都按整数。 |
| CompressedVector2.cs、CompressedVector3.cs | 浮点坐标按 0.001 步长独立取整。保留分量顺序和降维时丢弃 z 的约定。 |
| DeltaPackFloats.cs、FloatPacking.cs | 半精度用原始 16 位，压缩浮点用整数。单精度和双精度比较位型，差值经 ZigZag 编码。保留快读和尾部逐段读。 |
| DeltaPackInteger.cs | 保留 8、16、32、64 位各自的长度选择器、带符号差值和无符号回绕。未变化时仅消费标志。 |
| DeltaPackVectors.cs | 先判断向量变化，再按固定顺序写分量，保留对原浮点位型的判断。 |
| NormalizedFloat.cs、NormalizedFloatPacking.cs | 固定 11 位量化，步长 1 / 1024，正端点夹至 1023 / 1024。保留负端点、4 位长度前缀和差值范围。 |
| PackedQuaternion.cs、PackedQuaternionPacking.cs | 输入归一化，最大分量从其余三个量化分量推导。能精确重建时发分量编号和符号，否则保留四分量路径。 |
| Half.cs | 正负零数值相等，NaN 的不等运算与相等运算互补。键相等时统一哈希。原始 NaN 位型和零符号仍按 rawValue 收发。 |
| HalfQuaternion.cs、HalfVector2.cs、HalfVector3.cs、HalfVector4.cs | 保留各分量的半精度顺序。四元数转换和显式归一化仍是两个操作。 |
| PackedUInt.cs、Size.cs | 各整数包装沿用原值和类型。修复 Size 装箱后误与 PackedULong 比较的问题。 |
| PackingIntegers.cs | 保留 ZigZag、前导零统计、七位分组和 Size 的两位分组。WritePrefixed 先检查实际位数能否装入原前缀。ReadPrefixed 在消费前检查长度及剩余位，截断时不移动游标。 |

## 验证与迁移

[7 项回归](../Assets/3rd/PurrNet/Tests/NumericWireTests.cs)包含全部 8 位和 16 位有符号输入、量化整数极值、装箱、NaN 与符号零、非法前缀及未对齐的 64 位载荷。121 组旋转逐个断言量化分量一致，角度预算取三个分量的舍入误差、推导分量的误差和单精度 acos 余量。向量误差小于 0.001。读写位数按传入的有效位比较，末字节未用位属于填充。

前缀宽度仍按旧的 `ceil(log2(maxBitCount))` 计算。例如参数为 8 时长度只有 3 位，可表示 0～7，之前传入需要 8 位的值会干扰后一个字段。需要传递完整 64 位值时，双方都要使用原本就能容纳该长度的参数 65。不能在一端自行更换参数。标准类型的编解码未切换前缀格式。

[跨版本夹具](../tools/PurrNet/Protocol/Test-CrossCodec.ps1)独立执行原版写、本版读写、原版回读及单比特变异负对照。回退时一起恢复前缀读写，量化转换和数值相等性可独立还原，不改变已保存的原版表。
