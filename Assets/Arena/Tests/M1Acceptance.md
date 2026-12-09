# M1 房间加载与大厅订阅验收

客户端和战斗服需要使用同一版大厅协议。用 Unity 菜单 `Arena/Build Windows development client and server` 构建开发包，用 `Arena/Build acceptance client` 构建验收包。从工程根目录运行以下命令。每次运行的客户端、战斗服日志及验收标记都保存在 `obj/ArenaQA/<场景>-<时间>/`。

```powershell
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario InitialLoad
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario Recovery
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario Restart
```

- **首次加载。** 服务端故意给首张地图留一个预测席位。两个成员都收到超时通知并返回大厅，服务端核对房间数和战斗场景数均为零。随后房主重建，独自等待 32 秒。第二个人加入时，验收客户端挂起 Unity 场景激活，单独消耗自己的 30 秒确认期限。两人再次建房后放行旧场景，保持未准备 32 秒，再通过正常准备流程进入战斗。最后单测最后一人在地图尚不可用时离开。[客户端验收](ArenaLobbyProbe.cs) · [服务端故障注入](ArenaSceneRecoveryFixture.cs)
- **重开失败。** 在打出火箭后让新场景加载超时，检查两端仍在原房、原代次，弹药保持原值。再让一人在切换时断线，检查另一人回到等待，最后离房时场景与房间回收到基线。[重开恢复用例](ArenaWaveProbe.cs)
- **大厅分发。** 一个大厅观察者和四名对战客户端连接同一开发服。A 房连续重开 20 次，B 房持续对战，席位上的客户端直接统计收到的列表消息。观察者核对房间人数和阶段，计数包含 A 房首次开局。B 房还会在对局中显式请求大厅列表，以覆盖服务端的订阅校验。[大厅观察者](ArenaLobbyProbe.cs) · [双房用例](ArenaWaveProbe.cs)

## 2026-12-09 Windows 实测

Unity 2022.3.62f3，同机独立战斗服和客户端进程。三组 M1 用例均通过。

- `InitialLoad` 的缺席位、客户端未确认、健康对局结束和加载中离开四个检查点，服务端均记录 `rooms=0 gameplayScenes=0`。两个客户端在第三个房间通过准备并开始战斗。
- `Recovery` 的两端在加载超时后均保留第一代对局和剩余一发火箭；后续切换时一名成员断线，另一名回到等待并正常退房。
- `Restart` 的 A 房从第 1 代重开至第 21 代。留在房内的四名玩家收到的公开列表均为 0 条，大厅观察者看到 A 房 21 次进入战斗，B 房仍在第 1 代。此组和 `Recovery` 的战斗客户端配置了约 100 ms 模拟延迟和 2% 丢包。

本次独立交付目录是 `Builds/ArenaM1/Development` 与 `Builds/ArenaM1/Release`。复测这份开发包时，为 `Restart` 命令追加 `-DevelopmentBuild Builds/ArenaM1/Development`。
