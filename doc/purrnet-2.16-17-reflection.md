# 2.16～2.17　字段同步与反射 RPC

以 `548223e` 为起点，按[基线清单](../tools/PurrNet/RuntimeScope-eadd859.csv)检查 NetworkReflection 的 9 个 Runtime 文件，修改 6 个。另检查并修改 Codegen/PostProcessor.cs。验收关注 Inspector 槽位、观察快照、方法路由、复用和异常退出。

## 逐文件结论

| 文件 | 问题、处理与约束 |
| --- | --- |
| [NetworkReflection.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkReflection/NetworkReflection.cs) | 每位观察者加入都对全体重发已有缓存，若字段已变化还会在下一 tick 再发一次。改在一组观察者加入时采样当前值，每个有效槽广播一次。服务端接收拥有者上行后也更新本地值，供稍后加入的玩家读取。退场、池重置、销毁时解除跟踪，下一轮提前生成时重新按当前目标绑定。 |
| ReflectedValue.cs | 首次接收即使与初值相同也调用一次写入，之后跳过重复值。读写分开记录异常，失败不提交快照，保留重试，连续失败期间同一方向只记录一次。一个坏访问器不影响同组其他槽。 |
| ReflectionData.cs | 建立委托前检查属性读写能力，排除需要索引参数的属性和不可写的只读字段。缺少有效访问器会报告类型与成员，保留该槽位置。 |
| ReflectionType.cs | 沿用字段和属性两项及原枚举顺序。 |
| [NetworkReflection.Methods.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkReflection/NetworkReflection.Methods.cs) | 清理时检查注入字段当前是否仍指向本实例，避免旧跟踪器清掉新跟踪器。接收时校验方法槽及 RPC 种类。调用前按线程保存旁路开关，finally 恢复外层值。保留未生成时执行本地原方法的行为。 |
| ReflectedMethod.cs | 缓存候选方法及参数信息，按参数个数、是否可赋值及运行时类型完全匹配数选择。多个候选同分时拒绝猜测。 |
| ReflectionMethodData.cs | 与 Inspector 一样在声明类型查找可注入的实例方法。无实参的 GetMethod(Type) 只在有唯一候选时返回，原来依赖同名列表首项的调用方应改为不重名的包装方法。 |
| ReflectionRPCTargetAttribute.cs、ReflectionRPCType.cs | 保留程序集级注入标记与 ServerRpc、ObserversRpc 顺序。 |
| [Codegen/PostProcessor.cs](../Assets/3rd/PurrNet/Codegen/PostProcessor.cs) | 仅在反射目标方法的 IL 注入阶段排除特殊访问器、ref/out 和指针参数。生成器将入参装入 object[]，这些指针和托管引用不能由 stelem.ref 保存。保留注入字段、开关和 TryDispatchMethod 签名。 |

## 兼容及复验

- 原五个 RPC 保留声明顺序、特性、参数和通道。线上仍传整数槽及已有的值或参数数组，候选列表只用于槽内本地匹配。跳过无效成员不会挪动后续槽。注入过滤没有增删目标类中的任何方法。程序集标记仅用于[测试探针](../Assets/3rd/PurrNet/Tests/ReflectionDispatchProbe.cs)。
- [8 项回归](../Assets/3rd/PurrNet/Tests/ReflectionBindingTests.cs)可用 `ReflectionBinding` 筛选。Unity 定向测试 8 / 8 通过，覆盖首个快照和变化各一次、缺少或无效访问器、异常重试、复用改绑、销毁顺序、嵌套异常恢复、空值歧义和 ref 本地调用。Host 用例以真实 IL 注入检查未生成时本地执行、生成后两个重载各发一次 RPC。另用模拟的两人加入通知，断言同一批只发一次快照及下一次改值只发一次。
- 原格式没有声明参数类型。多个引用类型重载同收 null 或不同声明类型传入相同装箱值时，无法还原编译期调用意图。歧义在发端记录错误并回到原方法，在收端记录错误并跳过。尤其混用旧端时，应为此类重载声明名称不同的包装方法。共享广播仍可能到达已有观察者，接收端按值去重。没有对可变引用做深复制。
- 代码审查归类为 P2 的原问题包括错选重载、异常后外层旁路提前关闭，以及旧跟踪器清除新引用。验证边界包括真实双端反射调用、IL2CPP 裁剪、额外装箱与反射开销。独立 UDP 探针与协议表不能单独证明这些路径。
- 回退时一起恢复跟踪器两个分部文件、四个访问器及方法辅助文件、注入器和对应断言。重新编译目标程序集，检查注入字段与五个 RPC 的清单，再跑 Host 复用和异常场景。无需重排 Inspector 或重写预制体。
