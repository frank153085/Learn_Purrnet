# Arena M5 验收

## M5.1 大厅

起点 `c9c26ce`。Unity 2022.3.62f3 的 Windows 开发客户端、无窗口战斗服和测试客户端均构建成功。构建时读取实际编译的 `Arena.Lobby.dll` 引用，项目程序集为 `PurrNet.Runtime` 和 `Arena.Rooms`，其余为 netstandard 和 Unity 引擎模块。

`RunWaveCheck.ps1 -Scenario Mixed` 运行五个客户端。双人对战房、三人筹码房分别开局、收到结算、重开并离房。重复点击准备仅出现一次待确认状态。筹码房退出一人后剩余两席收到服务端清除准备的通知，旧代次准备无效，两人重新准备得到确认。原始数据目录为 `obj/ArenaQA/Mixed-20261210-110039`。

编辑器入口 `ArenaRangeCheck.Run` 从大厅进入靶场，验证后退瞄准、持握、墙面命中、弹体飞行与命中反馈，再经靶场退出按钮共用的回调返回大厅。日志 `obj/ArenaM1Work/M51-range.log` 含两条 RANGE PASS。

构建入口 `ArenaSmokeBuild.BuildAcceptancePair`。本机交付在 `Builds/M51/Development`，配套探针在 `Builds/M51/Probe`。

## M5.2 按成员关系分发命令

四间三人筹码房、两代对局共进入玩法处理器 32 次。每房每代有三次入场状态读取及一次合法取筹码。每席每代额外发送错房、旧代次请求，离房后再发一次请求，均没有增加处理器次数。房间回收后活动处理器为零。证据在 `CommandRoutes-20261210-110307/4-rooms/route-clean`。

`Mixed-20261210-110306` 和 `RoomLimits-20261210-110307` 通过。向 A 房处理器投递故意抛错的命令后，B 房继续推进并发射火箭；最终场景数回到 1，房间、加载、排队数回到 0。RoomLimits 同时覆盖两席同 tick 互杀与独立容量限制。以上目录均在 `obj/ArenaQA` 下。

复测使用 `RunWaveCheck.ps1 -Scenario CommandRoutes`、`Mixed` 和 `RoomLimits`，参数 `-DevelopmentBuild Builds/M52/Development -ProbeBuild Builds/M52/Probe`。
