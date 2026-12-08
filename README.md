# PurrNet 双人训练场

## 第一次运行

1. 用 Unity 2022.3.62f3 打开本工程，在 Project 面板双击 `Assets/Scenes/SampleScene.unity`。
2. 按 **Play**，点击 **Game** 视图。左上角显示「主机 · 已连接　在线 1 人」。用 **WASD** 或**方向键**移动标有「我」的士兵。士兵会转向移动方向，停下后回到待机动作。
3. 保持 Unity 正在播放，双击工程内的 `Builds/Windows/Learn_Purrnet.exe`。客户端会自动连接本机主机。连接成功后，两个窗口都显示「在线 2 人」。
4. 分别点击一个窗口再移动。当前窗口里标有「我」的角色响应输入，另一个窗口能看到它移动。关闭客户端后，主机人数回到 1。再次打开客户端，第二个角色会重新出现。

客户端使用本机 UDP 端口 `5000`。如果显示「未连接」，先确认编辑器仍在 Play、主机显示「已连接」，再重开客户端。若要把客户端移到别处，请复制整个 `Builds/Windows` 文件夹。

![两人联机时，士兵出现在沙袋和集装箱围起的训练场内](Assets/Demo/TwoPlayers.png)

## 从哪里读代码

- **场景中的 NetworkManager** 挂有 `NetworkManager`、`UDPTransport` 和 `PlayerSpawner`。启动标志让编辑器同时运行服务端和本地客户端，Windows 程序只启动客户端。
- **角色生成**由主机上的 `PlayerSpawner` 负责。它从 `Assets/Demo/DemoNetworkPrefabs.asset` 注册的 `Player.prefab` 生成士兵，并把它分配给加入的玩家。`DemoSpawnPoints.cs` 为第二位玩家选取离场上角色更远的出生点。
- **移动同步**可以从 `Assets/Demo/Scripts/DemoPlayer.cs` 读起。拥有角色的一端读取输入，预制体根节点上的 `NetworkTransform` 将位置和朝向同步到另一端。
- **角色外观**使用 Quaternius Toon Shooter Game Kit 的 `Character_Soldier.fbx`。两端根据角色的实际位移驱动 `Assets/Demo/Soldier.controller`，在待机和持枪跑步之间切换。场景中的 `Training Yard` 包含同一素材包的集装箱、沙袋和补给道具。
- **联机状态和头顶标记**由 `Assets/Demo/Scripts/DemoHud.cs` 绘制。它从网络管理器读取连接状态和玩家数，并在本地角色头顶显示「我」。

修改脚本、场景或预制体后，退出 Play，在 **File → Build Settings** 中选择 **Windows / x86_64**，点击 **Build**，输出到 `Builds/Windows/Learn_Purrnet.exe`。然后按上面的顺序启动两个窗口。
