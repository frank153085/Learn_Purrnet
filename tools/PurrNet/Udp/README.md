# UDP 一服双端基线

在仓库根目录使用 PowerShell 7.2 以上版本和 Unity 2022.3.62f3。脚本会在全新目录创建隔离工程并构建 Windows x64 Mono Player。默认导出 `eadd859`，加 `-WorkingTree` 使用本地源码。保留原工程的认证规则，启动独立服务端和两个客户端进程，使用本机 UDP。

```powershell
$old = & ./tools/PurrNet/Udp/Build-UdpProbe.ps1 -Destination obj/udp-old
$probe = './tools/PurrNet/Udp/Run-UdpProbe.ps1'
& $probe -ServerExe $old -ClientExe $old -Expect Baseline -SampleTicks 300 -Results obj/udp-normal
& $probe -ServerExe $old -ClientExe $old -Expect Baseline -SampleTicks 300 -Weak -Results obj/udp-weak
& $probe -ServerExe $old -ClientExe $old -Expect Baseline -Reorder -Results obj/udp-reorder
```

每次运行使用新结果目录。并行运行时分别指定空闲的 `-Port`，性能比较应串行。混版验收前比较两次构建的 `fixture.csv`，确保输入路径、GUID 和 SHA-256 相同。脚本在导入后复查 GUID，编辑器在构建前检查预制体组件顺序和场景引用。

```powershell
$new = & ./tools/PurrNet/Udp/Build-UdpProbe.ps1 -Destination obj/udp-new -WorkingTree
if (Compare-Object (Get-Content obj/udp-old/fixture.csv) (Get-Content obj/udp-new/fixture.csv)) {
    throw 'Use matching fixtures for both builds.'
}
& $probe -ServerExe $old -ClientExe $new -Results obj/udp-old-new
& $probe -ServerExe $new -ClientExe $new -SecondClientExe $old -Results obj/udp-mixed
& $probe -ServerExe $new -ClientExe $new -Expect Fixed -Results obj/udp-fixed
```

## 行为对照

- 客户端 A、B 登录并加载场景。服务端生成一个池化对象。两端通过可等待 RPC 确认收到初始值 9。随后服务端清空数组并赋值 7，在入队通知中立即出队，再把对象移动到 x = 7。观察者在收到本轮结束通知、位姿误差不大于 0.02 后记录结果。
- `-Expect Baseline` 要求两端数组首值与队列长度均为 0、1，复现 S1 与 S2。服务端值为 7、0。`-Expect Fixed` 要求两端均为 7、0。默认 `Observe` 仅记录两项行为的已知组合，供迁移期间或混版检查，不能据此宣布修复。
- B 断线重连，核对玩家 ID 和完整快照。服务端随后退场，将同一实例重新生成后再退场。服务端与 A 的共享生成、退场各两次，B 因重连各三次。文件只协调进程，数组、队列、位姿和 RPC 负载均经 UDP。
- `-Weak` 在两个客户端启用 LiteNetLib，按往返 96～104 毫秒配置，双向各模拟 2% 丢包。实际 RPC 耗时还包括 tick 等待和重传。编译加入 `SIMULATE_NETWORK`，避免非开发版本裁掉模拟代码。
- `-Reorder` 让服务端分 tick 移动。客户端 A 在测试传输层暂存第一条实际位姿消息，将较新 tick 先交付给框架，再交付原消息。B 作为对照。A 日志须有 `reordered pose ticks` 和最终位姿。此处验证已生成对象。生成前暂存的 T1 另由 `../ReviewCases/DeferredPoseReviewTests.cs.txt` 检查正常、逆序和 16 位回绕。

## 采样与证据

`run.json` 记录构建路径、端口、条件及预期。`server.log`、`a.log`、`b.log` 记录各进程本地时间、tick、RPC 往返、位姿与回调。各进程时钟起点不同。用 `a.csv`、`b.csv` 检查远端结果，并核对三份 `.pass` 标记及驱动退出状态。

`-SampleTicks N` 在 B 重连后测量单个对象、两名观察者、每 tick 一次数组写入。先预热一个 tick 率对应的轮数，再从最后一次预热的 post-tick 到第 N 次样本的 post-tick 计算频率，默认 N 为 0，跳过采样。旧版夹具默认 20 Hz。相同配置应多轮比较。

`ticks.csv` 报告配置频率、实测频率、服务端 pre-tick 到 post-tick 的 P50 和 P95、主线程分配计数差及 UDP 收发字节和包数。主线程分配按 Mono 计数器原样记录，不能据此推断整个进程的分配。`memory.csv` 记录 Windows 对三个进程工作集峰值的观测值，含启动期。此处测量小型网络场景，Arena 的整体预算另行验收。

阶段 1 补充了包数和可靠队列计数。两版均须用同一份新夹具重建，核对 `fixture.csv` 完全相同。夹具仅在预热前读取一次 UDPTransport 的服务端实例并确认两个对端，每个 post-tick 记录完耗时后读取双方通道 0 的有序、无序可靠发送队列之和。`peak_queued_packets` 为这些采样点的最大值，`end_queued_packets` 为末次值。未统计在途消息和业务层缓冲。
