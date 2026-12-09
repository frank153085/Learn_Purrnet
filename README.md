# PurrNet 横版射击

用 Unity 2022.3.62f3 打开工程。双武器靶场和 1v1 对战都使用 `Assets/Arena` 下的士兵、武器、地图和战斗规则。

## 双武器靶场

打开 `Assets/Arena/Scenes/WeaponRange.unity`，按 **Play**，点击 Game 视图。用 **A/D** 移动、**空格**跳跃、**鼠标**瞄准、**左键**开火，**1 / 2** 切换步枪与火箭筒。也可以在 Windows 客户端的大厅点「进入离线双武器靶场」。

试着把鼠标放在靶子身上，同时按 A 后退；再分别对准中央墙面和墙上方的靶子开火。步枪立即显示曳光，火箭有飞行时间，命中靶子后会出现准星提示、受击动作和血条变化。靶场两种武器都有无限弹药，靶子被击倒后会重新出现。Esc 返回大厅。

## 1v1 局域网对战

1. 在编辑器菜单选择 **Arena → Build Windows client and server**。客户端输出到 `Builds/Arena/Client`，战斗服输出到 `Builds/Arena/Server`。分发时复制对应目录，可略去 Unity 生成的 `*_DoNotShip` 调试文件夹。
2. 在主机运行 `Builds/Arena/Server/StartServer.cmd`。它使用标准 Windows 构建以 `-batchmode -nographics` 启动独立战斗服；本版本不依赖 Dedicated Server Build Support。进程默认监听 UDP 5000，日志是同目录的 `ArenaServer.log`。
3. 每位玩家运行 `Builds/Arena/Client/Arena.exe`。同机填 `127.0.0.1`，局域网填战斗服机器的局域网 IPv4；局域网访问需要主机防火墙允许该程序的 UDP 5000。也可以在编辑器打开 `Assets/Arena/Scenes/ArenaLobby.unity` 作为一个客户端。
4. 第一位玩家创建房间，第二位点击列表中的房间或输入房号。双方点「准备」后倒计时 3 秒。另两位玩家可以同时开第二间房。

对战地图中央的集装箱会挡住地面直射。两侧出生高台可以对射，也可以跳上箱顶争夺射界。每局 3 分钟，先到 5 分获胜。时间到按击杀数判定，同分为平局。玩家有 100 生命，阵亡 3 秒后复活，出生保护持续 1 秒，主动开火即解除。步枪无限备弹，火箭每次出生配两发。战斗中退房或离线按弃权处理。Esc 离开对局，空房自动释放。

## 从哪里读横版对战代码

1. 从 `Assets/Arena/Games/SideScroller/Runtime/ArenaPredictedMotor.cs` 开始。每个席位有一个预测身份。`GetFinalInput` 提交移动、瞄准和开火输入，`Simulate` 推进移动。自己的士兵使用本地预测，对手使用已确认位置插值。
2. 接着读 `ArenaPredictedMatch.LateSimulate`。两个席位完成移动后，同一预测 tick 处理枪械冷却、火箭飞行、掩体、伤害、重生和胜负。每个房间有自己的 `PredictionManager`。步枪在服务端使用 PurrDiction 的延迟补偿查询目标受击盒。
3. `ArenaMatchState.cs` 中的 `MatchState` 保存双方战斗数值、在飞火箭和最近的表现事件。PurrDiction 管理每一份历史状态的复制、确认和回滚。地图、出生点和可调规则分别在 `ArenaMap` 与 `MatchRules.asset`。
4. `ArenaPlay` 连接预测状态与显示。本机开火获准后立即播放枪口反馈，服务器确认后显示命中标记、血量和比分。`ArenaFighterView` 处理动作与握枪，`ArenaEffects` 按预测视图中的火箭位置绘制弹体。
5. `ArenaServer` 用 PurrNet 管理房号、场景、席位、准备和回收。`ShooterGame` 处理对战弃权与合作退房。战斗运行在 PurrDiction 的 30 Hz 模拟中，状态发送频率配置为 15 Hz。离线靶场在本地使用 `LocalTransport` 启动 host，共用同一套战斗组件。

要复测多房间，先构建同一版本的 Windows 客户端和服务端，再选 **Arena → Build acceptance client**，从项目根目录运行 `Assets/Arena/Tests/RunMatchCheck.ps1`。它在本机启动一个独立战斗服和四个后台客户端，使用 UDP 5126，检查延迟下的本地起跳、对手视角和人为位置误差的自动校正，再验证计分、弃权及房间回收。测试记录在 `obj/ArenaQA`。

## 原双人移动示例

### 第一次运行

1. 用 Unity 2022.3.62f3 打开本工程，在 Project 面板双击 `Assets/Scenes/SampleScene.unity`。
2. 按 **Play**，点击 **Game** 视图。左上角显示「主机 · 已连接　在线 1 人」。用 **WASD** 或**方向键**移动标有「我」的士兵。士兵会转向移动方向，停下后回到待机动作。
3. 保持 Unity 正在播放，双击工程内的 `Builds/Windows/Learn_Purrnet.exe`。客户端会自动连接本机主机。连接成功后，两个窗口都显示「在线 2 人」。
4. 分别点击一个窗口再移动。当前窗口里标有「我」的角色响应输入，另一个窗口能看到它移动。关闭客户端后，主机人数回到 1。再次打开客户端，第二个角色会重新出现。

客户端使用本机 UDP 端口 `5000`。如果显示「未连接」，先确认编辑器仍在 Play、主机显示「已连接」，再重开客户端。若要把客户端移到别处，请复制整个 `Builds/Windows` 文件夹。

![两人联机时，士兵出现在沙袋和集装箱围起的训练场内](Assets/Demo/TwoPlayers.png)

### 从哪里读移动示例代码

- **场景中的 NetworkManager** 挂有 `NetworkManager`、`UDPTransport` 和 `PlayerSpawner`。启动标志让编辑器同时运行服务端和本地客户端，Windows 程序只启动客户端。
- **角色生成**由主机上的 `PlayerSpawner` 负责。它从 `Assets/Demo/DemoNetworkPrefabs.asset` 注册的 `Player.prefab` 生成士兵，并把它分配给加入的玩家。`DemoSpawnPoints.cs` 为第二位玩家选取离场上角色更远的出生点。
- **移动同步**可以从 `Assets/Demo/Scripts/DemoPlayer.cs` 读起。拥有角色的一端读取输入，预制体根节点上的 `NetworkTransform` 将位置和朝向同步到另一端。
- **角色外观**使用 Quaternius Toon Shooter Game Kit 的 `Character_Soldier.fbx`。两端根据角色的实际位移驱动 `Assets/Demo/Soldier.controller`，在待机和持枪跑步之间切换。场景中的 `Training Yard` 包含同一素材包的集装箱、沙袋和补给道具。
- **联机状态和头顶标记**由 `Assets/Demo/Scripts/DemoHud.cs` 绘制。它从网络管理器读取连接状态和玩家数，并在本地角色头顶显示「我」。

修改脚本、场景或预制体后，退出 Play，在 **File → Build Settings** 中选择 **Windows / x86_64**，点击 **Build**，输出到 `Builds/Windows/Learn_Purrnet.exe`。然后按上面的顺序启动两个窗口。
