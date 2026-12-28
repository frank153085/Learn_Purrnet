# PurrNet 重构验收

从仓库根目录执行，使用 PowerShell 7.2 以上版本和 Unity 2022.3.62f3 Windows x64 Mono。Unity 需能访问本机许可证，安装 Windows Build Support。每次指定新的输出目录。脚本只在副本中运行 Unity，主工程可保持打开。

## 准备输入

- 保留提交 `eadd8598273732995fdaccf0b0b5fb627f253ae4`，并让主工程先解析一次 `Packages/packages-lock.json` 中的依赖。隔离工程通过本地 `Library/PackageCache` 使用对应版本。
- 检查 `Assets/3rd/PurrNet` 下的 `System.Runtime.CompilerServices.Unsafe.dll`、`K4os.Compression.LZ4.dll` 和完整工程的 `PurrNet.Analyzers.dll`。该提交只跟踪这些文件的 Unity 元数据。脚本从工作区补入缺失的 DLL 和模型，核验 DLL 摘要。缺失时需先恢复原项目资源。
- `RuntimeScope-eadd859.csv` 把原有 503 个 Runtime 源文件各归入一个评审任务。任务号按字符串处理。每次导出记录代码路径、原始 SHA-256 和统一换行后的 SHA-256。新增和删除的路径单独写入 `scope-changes.csv`。目录分配本身不代表代码已通过评审。

## 0.01　复现原始测试

```powershell
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination obj/baseline/tests
& ./tools/PurrNet/Test-PlayModeComparison.ps1 -Baseline obj/baseline/tests -Destination obj/baseline/checks
```

第一轮仅运行原有 507 项 PlayMode 用例并记录覆盖率。随后在副本中加入 4 份冻结的专项测试，分别启动两个 Unity 进程。专项各 29 项，基线预期各 15 项失败。检查完整用例名称、失败诊断、断言位置和运行次数。Unity 专项进程退出码 2 只在 XML 证明预期失败时接受。历史诊断见 `Expected-eadd859.csv`。

已有 XML 可用 `Compare-PlayMode.ps1 -Results <结果目录>` 单独验证。非基线运行使用工作树。按修复进度选择 `-Stage Lifecycle`、`Sync`、`Rpc`、`Transform` 或 `Fixed`。前两者分别要求生命周期、生命周期及同步问题关闭。Rpc 和 Transform 各自再要求对应问题关闭。Fixed 要求全部通过。

建议同时传入 `-PreviousResults` 指向最近通过的结果目录，防止已通过用例消失或重新失败。约定变更时，用 `-ReviewCases` 指定替换的专项源码目录，`-Migrations` 指定包含 Run、Name 和 Replacement 的 CSV。名称使用 NUnit 完整名，Run 取 suite 或 review，新断言必须通过。原夹具保留供旧版复验。

阶段 1 的候选套件额外包含 `PurrNet.Prediction.PlayModeTests`。按如下方式带上新的回调约定和退场回归，保留全部原始用例的对照关系。

```powershell
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination obj/candidate/tests -Stage Lifecycle `
    -PreviousResults obj/baseline/tests -ReviewCases tools/PurrNet/CurrentCases -Migrations tools/PurrNet/Migrations.csv
& ./tools/PurrNet/Get-RuntimeCoverage.ps1 -Lcov obj/candidate/tests/Coverage/Report/lcov.info `
    -Manifest obj/candidate/tests/source-files.csv -Output obj/candidate/tests/per-file.csv
```

覆盖率脚本用源文件相对路径和行号合并多条 LCOV 记录。纯接口或未出现在 LCOV 中的文件在汇总表显示 0 / 0，不能据此断定已经覆盖。新增源文件需要在脚本中指明归属任务，原始清单保留不变。

### 阶段 2 的同步回归

将 `-PreviousResults` 指向阶段 1 通过的目录。保留冻结的原始专项。当前专项把 `SyncList.ToList()` 的旧别名行为改为验证独立浅拷贝，替换关系登记在 [Migrations.csv](Migrations.csv)。

```powershell
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination obj/sync/tests -Stage Sync `
    -PreviousResults obj/purr-phase1/final -ReviewCases tools/PurrNet/CurrentCases -Migrations tools/PurrNet/Migrations.csv
& ./tools/PurrNet/Run-Compatibility.ps1 -Destination obj/sync/game -Baseline obj/purr-phase0/game
```

独立 UDP 用例由服务端修改数组和队列。旧服务端配新客户端仍应复现原来的错序，新服务端配任一客户端都应收敛。以下命令使用同一套探针重建两个版本，开始前校验输入一致。更多记录见[阶段 2 第一批验收](../../doc/purrnet-phase2-sync.md)。

```powershell
$old = & ./tools/PurrNet/Udp/Build-UdpProbe.ps1 -Destination obj/sync/old
$new = & ./tools/PurrNet/Udp/Build-UdpProbe.ps1 -Destination obj/sync/new -WorkingTree
if ((Get-FileHash obj/sync/old/fixture.csv).Hash -ne (Get-FileHash obj/sync/new/fixture.csv).Hash) { throw 'Fixture mismatch' }
$probe = './tools/PurrNet/Udp/Run-UdpProbe.ps1'
& $probe -ServerExe $old -ClientExe $new -Expect Baseline -Results obj/sync/old-server
& $probe -ServerExe $new -ClientExe $old -Expect Fixed -Results obj/sync/new-server
& $probe -ServerExe $new -ClientExe $new -Expect Fixed -Results obj/sync/new-pair
& $probe -ServerExe $new -ClientExe $old -SecondClientExe $new -Expect Fixed -Weak -Results obj/sync/mixed-weak
& $probe -ServerExe $new -ClientExe $new -Expect Fixed -Reorder -Results obj/sync/reorder
& ./tools/PurrNet/Udp/Measure-Udp.ps1 -Player $new -Expect Fixed -Results obj/sync/measure
```

### 阶段 3 的 RPC 和延迟位姿回归

在阶段 2 第一批验收的基础上使用 `-Stage Fixed`，要求原始专项按迁移清单逐名通过。这个参数只控制测试预期。阶段 2 的剩余模块和两个里程碑仍需各自验收。

```powershell
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination obj/rpc/tests -Stage Fixed `
    -PreviousResults obj/purr-phase2/final-sync -ReviewCases tools/PurrNet/CurrentCases -Migrations tools/PurrNet/Migrations.csv
& ./tools/PurrNet/Run-Compatibility.ps1 -Destination obj/rpc/game -Baseline obj/purr-phase0/game
```

[本地发送专项](CurrentCases/RpcLocalSendReviewTests.cs.txt) 在完整套件跑完后才复制进隔离工程。它声明了专用的实例、子模块和静态 RPC。不要把这份夹具放进正式协议采集工程。两轮专项各应包含 12 项 `RpcLocalSendReviewTests`。检查异步发送时区分 RPC 批次和时钟同步广播。

独立 UDP 验证沿用上一节的构建和五组组合，使用新的输出目录。探针的乱序场景作用于已生成对象。生成前的乱序、回绕和最终插值位置另见 [NetworkTransformDeferredPoseTests.cs](../../Assets/3rd/PurrNet/Tests/NetworkTransformDeferredPoseTests.cs) 和[阶段 3 第一批验收](../../doc/purrnet-phase3-rpc.md)。

### 阶段 3、4、5 的并行回归

以 3.01～3.03 的完整结果为上次通过记录，核对 RPC 分派、重连、切片和碰撞回滚。保留两轮专项及独立 UDP 验收，见[本批报告](../../doc/purrnet-phase345.md)。

```powershell
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination obj/cross/tests -Stage Fixed `
    -PreviousResults obj/purr-phase3/final-rpc -ReviewCases tools/PurrNet/CurrentCases -Migrations tools/PurrNet/Migrations.csv
& ./tools/PurrNet/Run-Compatibility.ps1 -Destination obj/cross/game -Baseline obj/purr-phase0/game
& ./tools/PurrNet/Protocol/Compare-PackerRegistration.ps1 -Baseline obj/purr-phase0/game `
    -Candidate obj/cross/game -Destination obj/cross/registration
```

最后一条命令使用 Unity 随附的 Mono.Cecil，要求两份协议工程仍保留 `Project/Library/ScriptAssemblies`。它比较 PurrNet 和 Arena 等程序集中的注册入口与优先级、直接绑定和生成的读写方法签名，忽略记录排列，保留重复项。它不比较方法体行为、注册执行先后或发布版裁剪结果。缺失或新增记录均会报错，差异写在 `diff.csv`。

### 3.05～3.07　广播、位姿修复与播放

与上批比较时，将 `Run-PlayMode.ps1` 的 `-PreviousResults` 指向 `obj/purr-phase345/final-batch`，沿用 `Fixed`、相同专项、协议与注册检查。对照命令需要两份使用相同夹具的 UDP 构建，且两份都已修复阶段 2 的数组和队列次序问题。

```powershell
& ./tools/PurrNet/Udp/Build-UdpProbe.ps1 -Destination obj/playback/current -WorkingTree
& ./tools/PurrNet/Udp/Compare-Playback.ps1 -Previous obj/purr-phase345/udp-batch `
    -Candidate obj/playback/current -Results obj/playback/paired -Port 20721
```

每个服务端版本各运行两次。A 和 B 在同一场景连接同一服务端，第二次互换客户端版本。B 在首次观察结束后重连。使用连续四个本机端口。输出 `playback.csv` 分别记录首次生成和开始等待观察更新至得到目标结果的时间。每一行仅用一个客户端的本地时钟。传入 `-ReadOnly` 可按原构建路径复核已有日志。

该对照补充[标准五组 UDP 场景](Udp/README.md)，不改变原夹具、位置容差和超时。收敛算法在 PlayMode 中还按固定 20 Hz 输入单独验证。详见[本轮验收](../../doc/purrnet-phase307.md)。

### 4.02～4.05　角色、场景、资源和所有权

用 [3.05～3.07](../../doc/purrnet-phase307.md) 的完整结果检查回归。以下命令需要独立的空输出目录。协议、资源和注册清单仍以阶段 0 为准。

```powershell
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination obj/roles/tests -Stage Fixed `
    -PreviousResults obj/purr-phase307/final-batch -ReviewCases tools/PurrNet/CurrentCases -Migrations tools/PurrNet/Migrations.csv
& ./tools/PurrNet/Run-Compatibility.ps1 -Destination obj/roles/game -Baseline obj/purr-phase0/game
& ./tools/PurrNet/Protocol/Compare-PackerRegistration.ps1 -Baseline obj/purr-phase0/game `
    -Candidate obj/roles/game -Destination obj/roles/registration
& ./tools/PurrNet/Udp/Build-UdpProbe.ps1 -Destination obj/roles/udp -WorkingTree
```

在测试窗口中按 `RoleLifetime`、`SceneLifecycle`、`AssetRegistryLifecycleTests` 和 `Ownership` 筛选定向回归。独立进程沿用[五组 UDP 场景及性能采样](Udp/README.md)。[本批验收](../../doc/purrnet-phase405.md)列出已验证的配置和可选依赖限制。

## 0.02、0.04　协议与游戏构建

```powershell
& ./tools/PurrNet/Run-Compatibility.ps1 -Destination obj/baseline/game -BuildArena
& ./tools/PurrNet/Run-Compatibility.ps1 -Destination obj/candidate/game -Baseline obj/baseline/game
```

基线导出旧框架，覆盖当前 Arena 夹具以统一场景和资源路径。候选版使用工作树。各次运行依次做地图正反预检、两次协议采集和逐表比较。基线额外测试比较器能否识别变异和残缺数据。详见[协议表定义](Protocol/README.md)。协议采集与 UDP 探针使用不同副本，避免引入探针专用的 RPC。

`-BuildArena` 另外构建 Probe、开发版客户端与服务端、正式版客户端与服务端，核对五份打包清单。运行旧版与候选版时应固定相同的 Arena、资源、测试与编译条件。清单不一致时先查输入差异，再判断是否影响网络协议。

## 0.03、0.05　独立客户端与容量

```powershell
$old = & ./tools/PurrNet/Udp/Build-UdpProbe.ps1 -Destination obj/baseline/udp
& ./tools/PurrNet/Udp/Run-UdpProbe.ps1 -ServerExe $old -ClientExe $old -Expect Baseline -Reorder -Results obj/baseline/order
& ./tools/PurrNet/Udp/Measure-Udp.ps1 -Player $old -Expect Baseline -Results obj/baseline/perf
& ./obj/baseline/game/Project/Assets/Demos/Arena/Tests/RunWaveCheck.ps1 -Scenario Capacity
```

性能测试串行运行。默认 3 轮正常网络和 3 轮模拟弱网，各取 300 个服务端 tick。`runs.csv` 保留逐轮数值，`summary.csv` 给出各指标的最小值、中位数和最大值。P95 的汇总是各轮 P95 的中位数。客户端收到的数组首项与队列长度在基线为 0 和 1，而服务端为 7 和 0。完成 S1、S2 后将期望改为 `Fixed`。混版命令和采样边界见 [UDP 说明](Udp/README.md)。

Arena 分 1、2、4、8 房运行。每档等所有客户端准备完毕，预热 30 秒、采样 120 秒。把输出中的 Capacity 目录传给 `Test-ArenaCapacity.ps1 -Results <目录>`，按原始时间戳和逐 tick 数据复核席位、P99 不超过 1000/30 毫秒、频率至少 29.5 Hz。容量结果与最小 UDP 场景的耗时分列。里程碑 A、B、C 使用配套构建所在副本的 `RunRegression.ps1 -Tier Release`，其中已包含 Capacity。

## 冻结重建与最终核对

[任务索引](../../doc/purrnet-plan-index.md)关联 53 项任务和分项记录。[原问题复验](../../doc/purrnet-final-findings.md)列出专项断言迁移。以下命令在仓库根目录运行，每次使用新的输出目录。隔离脚本只接受十六进制提交号或 Git 树号。树号用来在提交前冻结工作，长期复跑推荐使用已提交的版本。隔离工程从指定版本导出，未纳入 Git 的必要输入仍从本机复制并检查摘要。

```powershell
$old = 'obj/verify/old'
$candidate = 'obj/verify/current'
$revision = 'd63e9a3'
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination $old
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination $candidate -Checkpoint $revision -Stage Fixed `
    -PreviousResults $old -ReviewCases tools/PurrNet/CurrentCases -Migrations tools/PurrNet/Migrations.csv
& ./tools/PurrNet/Test-Diagnostics.ps1 -Destination obj/verify/diagnostics -Checkpoint $revision
& ./tools/PurrNet/Run-ArenaSceneReload.ps1 -Destination obj/verify/reload -Checkpoint $revision
& ./tools/PurrNet/Protocol/Test-CrossCodec.ps1 -Destination obj/verify/cross -Checkpoint $revision
& ./tools/PurrNet/Get-ReviewMetrics.ps1 -ProjectPath "$old/Project" -Destination obj/verify/base-metrics
& ./tools/PurrNet/Get-ReviewMetrics.ps1 -ProjectPath "$candidate/Project" -Destination obj/verify/metrics
& ./tools/PurrNet/Compare-RuntimeScope.ps1 -Baseline "$old/source-files.csv" -Candidate "$candidate/source-files.csv" `
    -BaselineTypes obj/verify/base-metrics/types.csv -CandidateTypes obj/verify/metrics/types.csv -Destination obj/verify/scope
& ./tools/PurrNet/Get-RuntimeCoverage.ps1 -Lcov "$candidate/Coverage/Report/lcov.info" `
    -Manifest "$candidate/source-files.csv" -Output obj/verify/lines.csv
```

- `Test-Diagnostics` 在副本中定义 PURRNET_NO_TELEMETRY，检查 6 个测试、编译标志和统计开关的配对耗时。默认编译的同组耗时在 suite.log 内。
- `Run-ArenaSceneReload` 在完整工程副本中使用现有本地服夹具，检查真实 DuelMap 两次自动烘焙的根顺序、网络身份、预测对象与卸载登记。测试期间会修改副本的测试程序集配置，原场景文件应保持原始哈希。
- `Test-CrossCodec` 单独构建两个版本的编辑器夹具，原版回读新样本。最终一次调用故意翻转 1 位，需返回失败并指向预定字段。以脚本退出码与 result.json 判断整组结果。
- `Get-ReviewMetrics` 使用 PowerShell 自带的 Roslyn 和唯一的 Editor 编译响应文件。请使用能解析 C# 9 的 PowerShell 7 环境。统计普通方法的分支、嵌套及局部认知复杂度估计，不含生成后的 IL。每个类、结构体或接口按符号合并分部，枚举和委托不计入类型表。CBO 只计项目内源类型。Groups 使用实例状态及方法调用连通分组。样本重叠的重复行只算一次。
- `Compare-RuntimeScope` 以原始 503 条路径为约束，按相对路径和换行归一后的哈希统计文件差异。新增 Runtime 文件必须有明确归属。types.csv 对比类型名，重命名计为删除和新增。范围表反映落盘差异，分项文档另记审查理由。

同一检查点可用于 `Run-Compatibility.ps1 -Baseline obj/baseline/game -BuildArena -Checkpoint $revision` 和 `Udp/Build-UdpProbe.ps1 -Checkpoint $revision`，两者都需要提供不同的 `-Destination`。构建后执行编译注册对照、五组 UDP 与单独的性能采样，再执行候选副本中的 Arena Release。容量测量与 UDP 性能采样串行，结果目录使用本次生成的实际路径。

```powershell
& ./tools/PurrNet/Run-Compatibility.ps1 -Destination obj/verify/game -Baseline obj/baseline/game -Checkpoint $revision -BuildArena
& ./tools/PurrNet/Protocol/Compare-PackerRegistration.ps1 -Baseline obj/baseline/game -Candidate obj/verify/game -Destination obj/verify/registration
& ./tools/PurrNet/Protocol/Test-ProtocolComparison.ps1 -Baseline obj/verify/game/first -Destination obj/verify/negative
& ./tools/PurrNet/Udp/Build-UdpProbe.ps1 -Destination obj/verify/udp -Checkpoint $revision
# 运行 Udp/README.md 的五组组合与性能采样，此处使用独立的 Arena 工程
$game = 'obj/verify/game/Project'
& "$game/Assets/Demos/Arena/Tests/RunRegression.ps1" -Tier Release -Port 22820
$capacity = Get-ChildItem "$game/obj/ArenaQA" -Directory -Filter 'Capacity-*' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
& ./tools/PurrNet/Test-ArenaCapacity.ps1 -Results $capacity.FullName
```

回退演练使用全新输出目录，把检查点与 `-PreviousResults` 同时换成要恢复的版本及其验收输出，必要时加 `-NoCoverage`。逐名核对三份 XML 与输入摘要，无须切换当前工作区或删除后续提交。

## 复现 [Runtime 瘦身复核](../../doc/purrnet-slim.md)

从上一轮完成时的 `f74359a` 开始，沿用原始专项和迁移记录。候选用 [Migrations-slim.csv](Migrations-slim.csv) 另外核对 6 项原先直接操作旧位姿分组的测试。新用例验证真实发送路径上的玩家隔离、补发和确认窗口。所有输出目录需为空或尚未创建，具体以各脚本为准。

```powershell
$root = 'obj/verify-slim'
$base = "$root/base"
$new = "$root/current"
$revision = 'b463d79'
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination $base -Stage Fixed -Checkpoint f74359a `
    -ReviewCases tools/PurrNet/CurrentCases -Migrations tools/PurrNet/Migrations.csv
& ./tools/PurrNet/Run-PlayMode.ps1 -Destination $new -Stage Fixed -Checkpoint $revision `
    -PreviousResults $base -ReviewCases tools/PurrNet/CurrentCases -Migrations tools/PurrNet/Migrations-slim.csv
foreach ($run in $base,$new) {
    & ./tools/PurrNet/Get-ReviewMetrics.ps1 -ProjectPath "$run/Project" -Destination "$run/metrics"
    & ./tools/PurrNet/Get-RuntimeCoverage.ps1 -Lcov "$run/Coverage/Report/lcov.info" `
        -Manifest "$run/source-files.csv" -Output "$run/lines.csv"
}
& ./tools/PurrNet/Compare-RuntimeScope.ps1 -BaselineRevision f74359a `
    -Baseline "$base/source-files.csv" -Candidate "$new/source-files.csv" `
    -BaselineTypes "$base/metrics/types.csv" -CandidateTypes "$new/metrics/types.csv" -Destination "$root/scope"
```

`-BaselineRevision f74359a` 在内存中把 `HierarchyV2.Lifecycle.cs` 归入 1.01，逐条检查基线 504 条路径。省略参数仍校验原始 503 条。用 `scope/files.csv` 的 Task 和 Path 关联 `methods.csv` 的 Source（去行号）和覆盖表的 RuntimeFile（去路径前缀 `Runtime/` 后连接）。协议对照分别导出 `eadd859`、`f74359a` 和 `$revision`，按上一节运行游戏构建、注册、双向读写、联机和容量检查。
