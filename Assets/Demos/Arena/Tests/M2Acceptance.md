# M2 多玩法接入与验收

同一个 Unity 战斗服可并行承载两人横版射击与三人回合制。协议用稳定的玩法 ID、房号、对局代次和席位定位请求。大厅显示注册容量，服务端独立校验能否加入、开始或重开。

## 从哪里读

1. [房间与玩法契约](../Framework/RoomGame.cs) 定义 ID、地图路径、容量、最少开局人数、物理类型和当局入口。[房间服务](../Framework/ArenaServer.cs) 驱动准备、加载、运行和回收。[席位](../Framework/RoomRoster.cs) 归房间，[延迟任务和清理通知](../Framework/RoundContext.cs) 归具体代次，[场景加载器](../Framework/RoomSceneLoader.cs) 按完整路径选图并在退役后卸载。
2. [横版射击注册](../Games/SideScroller/Runtime/ShooterGame.cs) 绑定两个预测角色，定义对战弃权和合作关退回等待。[预测入口](../Games/SideScroller/Runtime/ArenaPredictedMatch.cs) 固定每 tick 的执行顺序。[武器](../Games/SideScroller/Runtime/WeaponSimulation.cs)、[命中查询](../Games/SideScroller/Runtime/ShotTargets.cs)、[伤害](../Games/SideScroller/Runtime/DamageRules.cs)、[敌兵](../Games/SideScroller/Runtime/EnemyWave.cs)、[胜负](../Games/SideScroller/Runtime/MatchOutcome.cs) 操作同一份预测状态，靶场共用这些实现。
3. [三人筹码规则](../Games/TakeTokens/TokenTable.cs) 只订阅当局命令，校验发送者、房号、代次、轮次、操作版本和取数。[筹码视图](../Games/TakeTokens/TokenView.cs) 绑定后读取权威快照。服务端允许每次取一至两枚，取完九枚时由最后取走筹码的席位获胜。
4. [启动注册表](../Bootstrap/ArenaCatalog.cs) 装配玩法和客户端视图。[构建入口](../Editor/ArenaBuild.cs) 由注册表生成联网场景清单，并仅在客户端射击地图上绑定表现预制体。

## 编译依赖和接入差异

以下依赖来自 Windows 开发包托管程序集的程序集引用。省略 Unity 和标准库。

- `Arena.Rooms` 引用 `PurrNet.Runtime`。
- `Arena.SideScroller` 引用 `Arena.Rooms`、`PurrNet.Runtime` 和 `PurrNet.Prediction`。射击客户端表现另外引用 `Arena.SideScroller`。
- `Arena.TakeTokens` 引用 `Arena.Rooms` 和 `PurrNet.Runtime`。
- `Arena.Bootstrap` 负责组合这些模块。筹码程序集启用条件为编辑器或 `ARENA_DEV`。

接入筹码玩法时，新增了独立程序集、一张场景、一套规则与视图，在启动层注册 ID 101 并登记编辑器场景。房间消息、席位算法和重开流程沿用原实现。射击房继续使用 3D 私有物理场景及 PurrDiction。筹码房使用 `LocalPhysicsMode.None`，不创建预测身份。两种玩法的资源在各自场景加载，筹码席位的验收同时检测内存中有无士兵预制体。通用加载器按注册的完整路径解析 Unity 构建索引，同名场景可放在不同目录。服务停止时清空当局任务与订阅。

## 复测

在工程根目录执行。开发构建默认输出 `Builds/ArenaDev`。本次独立交付位于 `Builds/ArenaM2/Development` 和 `Builds/ArenaM2/Release`。通过 Unity 菜单 `Arena/Build acceptance client` 生成验收客户端。

```powershell
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario Mixed -DevelopmentBuild Builds/ArenaM2/Development
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario RoundTasks
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario Restart -DevelopmentBuild Builds/ArenaM2/Development
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario Coop -DevelopmentBuild Builds/ArenaM2/Development
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario CoopTie
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario InitialLoad
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario Recovery
./Assets/Arena/Tests/RunWaveCheck.ps1 -Scenario Release -ReleaseBuild Builds/ArenaM2/Release
./Assets/Arena/Tests/RunMatchCheck.ps1 -ServerBuild Builds/ArenaM2/Release
```

- **混合房间。** 五个独立客户端加入两人射击房和三人筹码房。射击房重开时，筹码房保持七枚、轮到第二个席位。筹码房结算再重开时恢复九枚，射击房保留代次、比分和弹药，并收到原发射序号对应的火箭爆炸确认。另测非成员、错误轮次、非法取数、重复操作和上局迟到命令。[混合房间用例](MixedRoomProbe.cs)
- **代次隔离。** 两房分别安排三秒后执行的任务，第一秒请求重开射击房。核对退役任务执行零次，筹码房任务执行一次。随后主动停止服务，核对活动房间及当局都已释放。[任务用例](RoundTaskProbe.cs)
- **构建隔离。** 开发双端各包含筹码场景与程序集。正式双端的两项计数均为零。两个服务端构建的资源清单都排除了士兵、枪声、客户端表现预制体及离线靶场。每个产物目录的 `PackedAssets.txt` 可用于核对。


## 本次验收记录

2026-12-09，Windows，Unity 2022.3.62f3。使用 Unity 自带 Roslyn 单独编译房间框架成功，编译引用中没有任何游戏程序集或 PurrDiction。两个联网射击场景与 M1 的场景文件逐字相同，17 个原脚本 GUID 全部保留。离线靶场在有图形设备的 PlayMode 下通过了后退瞄准、持握、墙面曳光、火箭飞行与爆炸、命中动画和扣血检查。

五客户端混合房的两种模式分别完成结算或重开。三秒任务测试记录 `retired=0 other=1`，服务停止后记录 `rooms=0 activeRounds=0`。每次测试生成的日志和标记保存在 `obj/ArenaQA/<场景>-<时间>/`。

原有联机回归通过了首次加载超时、重开失败恢复、双房连续重开 20 次、合作复活与通关、同 tick 击杀去重，以及正式服重开权限检查。正式服四客户端 1v1 用例通过预测纠正、比分、弃权和连续 20 轮房间回收，收尾时服务端房间数为零。
