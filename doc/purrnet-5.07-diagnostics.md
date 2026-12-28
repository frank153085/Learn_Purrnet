# PurrNet 5.07　诊断、清单与程序集边界

按[冻结清单](../tools/PurrNet/RuntimeScope-eadd859.csv)核对 11 个文件，改动 6 个。测试入口为 `DiagnosticLifetimeTests`，编译开关复验入口为 [Test-Diagnostics.ps1](../tools/PurrNet/Test-Diagnostics.ps1)。

| 文件 | 结论 |
| --- | --- |
| Profiler/Runtime/BandwidthProfilerToFile.cs | 文件打开成功后才计入检查器，重复启用不再重复订阅。关闭时先退订并清空当前引用，再释放写入器。重复关闭不影响下一次采集。 |
| Profiler/Runtime/BroadcastSample.cs、RpcsSample.cs | 构造时若序列化或复制失败，已借出的缓冲在异常路径归还。样本正常创建后由采样周期负责释放。 |
| Profiler/Runtime/DroppedSample.cs | 只记录类型、原因和字节数，保留值语义，不引入新的缓冲租约。 |
| Profiler/Runtime/TickSample.cs | 重复释放同一对象不再清空已被下一轮复用的集合。回调借用样本，需跨采样保存时应复制所需数据。 |
| Profiler/Runtime/Statistics.cs | 首次 BeginAggregation 清空计数，后加入的使用者共享当前窗口。EndAggregation 返回快照，最后一位退出时清空计数。暂停期间不累加流量，重复结束不会令计数为负。需要独立窗口的使用者应在调用端取差值。 |
| Telemetry/PurrInternalTelemetry.cs | 定义 PURRNET_NO_TELEMETRY 时 SendEvent 为同步空实现，测试验证无异步状态机。默认编译中批处理与 CI 仍关闭遥测，请求生命周期覆盖异常退出。 |
| Manifest/Manifest.cs、RPCManifestEntry.cs、RPCManifestKey.cs | 保留声明类型和 RPC 槽号组成的键、签名描述与未知项回退。加载哈希后逐项查表并核对名称。生成清单仍由原代码生成入口填充，协议比较另核对槽序。 |
| AssemblyInfo.cs | 保留 DontRecord 及 Editor、Steam、Prediction 和测试友元声明，未放宽程序集可见性。 |

`NetworkManager` 仍负责重置时清空 Manifest、在采样边界调用 Statistics.MarkEndOfSampling。文件检查器与汇总统计独立计数。测试覆盖启停、文件长度、暂停与嵌套、重复释放、清单查表和遥测关闭。程序集引用以实际 Unity 编译和注册表对照为准，可选集成的友元声明不代表已安装对应插件。

## 成本测量

默认编译从全套 PlayMode 的 suite.log 取样。另从同一 Git 树建立干净项目，在项目副本的 Assets/csc.rsp 增加编译符号，核对测试进程中的关闭标记和 6 项结果。两种编译均在批处理下执行，不向遥测服务器发送测试事件。每组先预热一对，再记录三对，每轮循环 100,000 次。关闭路径仅检查 shouldTrack，开启路径还将 16 字节广播计入类型汇总。按 Stopwatch 频率折算每次平均耗时，各取三轮中位数。结果只反映本机编辑器的统计开销，不用于推断线上遥测或写盘耗时。

### 实测

独立过滤第一次有 1 项失败。文件记录器测试曾依靠同进程其它测试先注册 Int32，完整套件掩盖了该依赖。d63e9a3 在该用例中自行调用 LoadOrGenerateHashes。重新创建项目后，关闭遥测的 6 项均通过，日志包含 `TELEMETRY COMPILED OUT`。正常批处理编译也在完整套件中通过。

| 测试环境 | 统计关闭，纳秒／调用 | 统计开启，纳秒／调用 |
| --- | ---: | ---: |
| d63e9a3，默认编译，全套带覆盖采集 | 15.81 | 153.60 |
| d63e9a3，关闭遥测，独立无覆盖采集 | 7.30 | 195.56 |

只比较同一行的两种统计状态。两次编译的覆盖采集和并发负载不同，行间差值无法归因于遥测。原始记录见 `obj/purr-c2/final-batch/suite.log` 和 `obj/purr-c2/diag/measure.csv`。
