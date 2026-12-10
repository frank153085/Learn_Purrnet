# M3 房间调试与复现

## 在 Unity 里调一局

启动 Windows 开发服，在 Unity 打开 ArenaLobby 并进入 Play Mode，连接后建房。打开 **Arena → Room Debugger**。作为房主可以在该房间暂停、单步、恢复和录制。另一位成员可以查看状态。在编辑器进程本身运行服务端时，面板的房号下拉框可选择本机任一房间。面板显示地图路径、代次、席位加载状态和网络 tick。射击房另外显示双方最近确认的预测 tick、输入序号、预测偏差和弹体数。回合房显示当前席位、轮次和剩余筹码。

暂停和单步控制射击玩法的模拟入口。PurrDiction 继续传输权威快照，战斗服继续处理其他房间、心跳与加载。暂停的客户端收到快照后停止推进本房玩法，单步结果由服务端确认。开发命令绑定发送者、房号、代次和控制版本。可连续使用相同版本重发请求验证幂等性。[房间端](../Framework/ArenaServer.Diagnostics.cs) · [射击端](../Games/SideScroller/Runtime/ShooterDiagnostics.cs) · [编辑器面板](../Editor/RoomDebugger.cs)

本次交付的 Windows 开发包位于 `Builds/ArenaM3/Development`，正式包位于 `Builds/ArenaM3/Release`。可分别运行开发目录的 `StartServer.cmd` 和 `StartClient.cmd`。编辑器连接同一个本机开发服时使用 `127.0.0.1`。

## 捕获一次预测纠正

1. 房主选 **开始记录**，在两台客户端交火，再选 **导出最近记录**。默认写入服务端 `Application.persistentDataPath/ArenaTraces`，可用服务端启动参数 `-arena-trace-dir <目录>` 指定输出位置。
2. JSON 保存最近 300 个实际推进的玩法 tick，30 Hz 下约十秒，暂停不占帧。两席的客户端样本也有容量上限。先以房号和代次确定当局，再以席位及输入序号关联 `frames[].events`、`firstPosition/secondPosition` 和 `clients[]`。标记 `presented` 的行表示客户端消费了已确认的表现事件，`matched` 表示找到了该序号的原始本地预测。单独的姿态样本记录收到的权威位置。客户端诊断消息仅用于观测。
3. 选 **重放最近一次导出**。重放从首帧状态和双席姿态开始，用导出的两路输入、tick 时长和历史命中查询结果，依次调用游戏实际的移动、武器、AI 与结算代码。每 tick 对比完整状态和双席姿态的摘要，报告第一处差异的 tick、输入序号、预期和实际摘要。可在另一台 Windows 开发服用 `-arena-replay <已有 JSON>` 启动，进入相同地图后重放。导出保留构建 GUID、Unity 版本、地图碰撞与出生/巡逻点指纹、规则指纹。地图或规则不匹配会拒绝重放。[记录与重放](../Games/SideScroller/Runtime/BattleTrace.cs)
4. `enemyBytes/rocketBytes/effectBytes` 是 PurrNet 对三个实际列表执行完整序列化后的字节数，含容器开销。对应的 `*Count` 可以区别空列表和交火样本。用 `duplicateTimerTicks / timerFrequency` 得到该帧复制整份 `MatchState` 的采样耗时（秒）。差量压缩后的网络流量可另从容量运行的 `traffic.csv` 读取。

## 自动回归

先通过 Unity 菜单构建 acceptance client、Windows development client and server、Windows client and server。关闭将用于离线靶场验收的 Unity 工程，或用 `-RangeProject` 指向同版本的独立副本。以下命令从工程根目录执行。

```powershell
./Assets/Arena/Tests/RunRegression.ps1 -Tier Combat
./Assets/Arena/Tests/RunRegression.ps1 -Tier Rooms
./Assets/Arena/Tests/RunRegression.ps1 -Tier Release -DevelopmentBuild Builds/ArenaM3/Development -ReleaseBuild Builds/ArenaM3/Release
```

- **Combat** 跑带画面的离线靶场，再运行双房射击、预测纠正、比分与房间回收测试。
- **Rooms** 追加双房暂停与回放、合作关、弱网同 tick 击杀、20 次重开、首次加载失败、重开失败、混合玩法和当局任务。
- **Release** 追加正式服拒绝开发指令，以及 1、2、4、8 房的交火容量测试。容量脚本使用支持自动重开的开发服务端，每档预热 30 秒、测量 120 秒。
- **单独复现** 可以执行 `./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario Diagnostics` 或 `-Scenario CoopTie`。后者在基线 2% 丢包上按固定顺序加入 40、160、80 ms 延迟，并在合作关剩一个敌兵时对第二席中断收包 1.1 秒。两枚火箭在中断期间同 tick 击杀最后一个敌兵。恢复后核对门、剩余敌人数及双方的结果。
- 所有用例将服务端、各客户端日志与断言标记保留在 `obj/ArenaQA/<场景>-<时间>`。开发服功能回归失败时，启动脚本先通知活动房导出环形记录，再停止进程。已崩溃的进程保留其最后写出的文件。可用 `-DevelopmentBuild`、`-ReleaseBuild`、`-ProbeBuild` 指定同一版构建的位置。

## Windows 实测 · 2026-12-09

- 两个 1v1 房间同时交火。A 房经历暂停、重复单步请求和恢复。两席都收到只前进一个玩法 tick 的状态，期间 B 房的 tick 和开火事件序号继续增加。非房主及过时代次的控制请求被拒绝。
- 房间 1001、第 1 代、席位 0 的输入序号 120 在服务端 tick 225 开火并命中。客户端预测横坐标为 −4.00 m，权威记录为 −4.60 m，客户端在 tick 226 确认。重复输入、上一代以及复活前生命代次的输入都未额外扣血。客户端开火表现按序号计数，通过了同一序号只派发一次的断言。
- 对战的 153 个 tick、合作关的连续两段记录（300、174 个 tick）均用两路原始输入重放通过。修改中间一帧的预期摘要，回放报告了被修改的准确 tick。合作关断网用例在服务端 tick 495 记录两次爆炸、一次击杀；两席最终观察到门开启和通关。
- 合作关第一段 300 帧中，3 个敌人完整序列化为 97 B，1 枚火箭为 29 B，32 条表现事件为 1,062 B，各空列表为 1 B。诊断探针对整份 MatchState 执行一次历史复制的实测中位数为 2.2 μs，P99 为 22.5 μs。第二段 174 帧的中位数和 P99 分别为 2.6 μs 和 9.8 μs。两组都在启用房间记录时测量。
- 该次原始文件位于 `obj/ArenaQA/Diagnostics-20261209-162609`、`obj/ArenaQA/Coop-20261209-162629`、`obj/ArenaQA/CoopTie-20261209-162656`。每次重跑会生成新的时间戳、房间记录和日志。

## 本版合作关容量

Windows 10、i5-14600K、20 个逻辑处理器、32,509 MiB 内存、Unity 2022.3.62f3。服务端与客户端同机运行，每房两人打三名敌兵、通关和重开，关闭房间录制。每档预热 30 秒、采样 120 秒。服务端按 30 Hz 的 33.3 ms 整进程预算判定。

- 1 房 / 2 客户端，29.996 Hz，整进程 tick P99 为 0.9424 ms。服务端平均工作集 162.1 MiB，每客户端平均接收 1.69 KiB/s、发送 3.54 KiB/s。
- 2 房 / 4 客户端，30.005 Hz，整进程 tick P99 为 1.2004 ms。服务端平均工作集 167.8 MiB，每客户端平均接收 1.69 KiB/s、发送 3.54 KiB/s。
- 4 房 / 8 客户端，30.005 Hz，整进程 tick P99 为 1.7179 ms。服务端平均工作集 178.8 MiB，每客户端平均接收 1.69 KiB/s、发送 3.54 KiB/s。
- 8 房 / 16 客户端，29.998 Hz，整进程 tick P99 为 2.5755 ms。服务端平均工作集 201.0 MiB，每客户端平均接收 1.70 KiB/s、发送 3.56 KiB/s。

该负载下已验证八房。原始的服务端 tick、客户端收发与工作集数据位于 `obj/ArenaQA/Capacity-20261209-163213/<房数>-rooms/`。
