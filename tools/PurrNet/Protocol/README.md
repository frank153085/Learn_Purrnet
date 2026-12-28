# PurrNet 协议基线

从仓库根目录使用 PowerShell 7.2 或更高版本。对 `eadd859` 和候选版本分别准备完整的隔离工程，保留 Simple、Arena、同一套测试和相同的构建目标。额外的 RPC 脚本会改变清单，建议在采集结束后再安装 UDP 探针。

## 采集

将 `ProtocolCapture.cs.txt` 复制到隔离工程的 `Assets/Editor/PurrNetProtocolCapture.cs`。使用项目指定的 Unity 版本，给每次运行指定独立日志和新的空目录。以下为传给 Unity 的参数，路径均为绝对路径。

```text
-batchmode -nographics -quit -projectPath <Project> -logFile <log>
-executeMethod PurrNetProtocolCapture.Run -purrProtocolOut <output> -purrProtocolRevision <revision>
```

采集前应确认具体源码版本，`revision` 只记录调用者提供的标签。Unity 成功退出并写完最后的 `capture.tsv` 后再进行比较。可先重复采集同一版本，确认结果稳定。

## 比较

```powershell
pwsh -File tools/PurrNet/Protocol/Compare-Protocol.ps1 -Baseline $baseline -Candidate $candidate -Report $reportJson
pwsh -File tools/PurrNet/Protocol/Test-ProtocolComparison.ps1 -Baseline $baseline -Destination $newDirectory
```

比较返回 `0` 表示采集值相同，`1` 表示发现差异，`2` 表示输入无效、环境不一致或比较失败。终端最多显示前 20 项，JSON 按表和键记录全部增删及变化前后的值。反例测试在新目录内复制基线，验证相同输入、六张表中的七处差异和截断文件的报错，保留变异副本与诊断。

## 如何解读

TSV 每行一组键和值。排序用序号写进键，比较器按键匹配，保留槽位空洞、同类型字段的顺序和参数名。

| 表 | 来源与范围 |
| --- | --- |
| `rpc` | 运行注册流程后的 Manifest、生成方法的参数和返回类型、RPC 编号与发送选项 |
| `slots` | 模块字段声明、嵌套 ValidatedSyncVar、空槽及后续模块、StateMachine 实际初始化得到的槽位 |
| `types` | Hasher 注册类型与数值 ID，反查核对 |
| `fields` | 枚举值及底层类型、数据类型的实例字段与打包标记，按基类到派生类和元数据顺序记录 |
| `assets` | 预制体注册与子对象、资源注册、GUID 与文件 ID、场景次序，另用两个 NetworkRules 临时验证 NetworkAssets |
| `samples` | int、PackedUInt、PlayerID、DespawnPacket、NetworkModuleRPCHeader 的全量、变化和未变化增量，记录编码方式、有效位数和十六进制字节，逐例回读 |

字段声明变化可能只影响内部实现，需结合编码器和字节样本判断。样本和模块探针只覆盖指定输入，跨版本收发、运行时动态注册和其他自定义编码器仍需对应的集成测试。
