# PurrNet 4.03　场景加载、注册与退场

按 [Runtime 清单](../tools/PurrNet/RuntimeScope-eadd859.csv) 评审 10 个文件，修改 9 个。保留 `SceneID`、场景路径哈希、Addressables GUID、动作类型、消息字段和打包顺序。改动集中在本地队列、历史筛选、注册表和事件的执行时机。

## 逐项结论

下表路径以 `Runtime/CoreModules` 为根目录。

| 文件 | 结论与依据 |
| --- | --- |
| Scenes/SceneEqualityComparer.cs | 保留现有实现。相等比较和哈希都使用 Unity 场景句柄，可区分同一路径的不同实例，兼容旧版整数句柄和 Unity 6.3 的类型化句柄。 |
| Scenes/SceneHistory.cs | 倒序筛选晚加入历史。同一 ID 卸载后换路径重载只留下当前绑定，最新一次 Single 加载以前的场景失效。保留有效动作的相对顺序。 |
| Scenes/ScenesModule.cs | 分配 ID 时跳过进行中的普通加载。Unity 接受异步加载后才替换 Single 场景并记录动作。迁移时由实际匹配或排队的操作登记动作。 |
| Scenes/ScenesModule.Operations.cs | 防止重入重复消费队首和迁移后误删新队首。处理 SetActive，跳过已失效的卸载。Host 客户端按自身映射移除场景。普通加载按路径匹配，回调期间保留待办，退出时准确移除。卸载事件先出队再通知。 |
| Scenes/ScenesModule.Registry.cs | 无对应场景时允许撤销待办标记。离线清理同步移除退场场景的反查和顺序项，保留存活管理器及常驻场景的末尾反查。 |
| Scenes/ScenesModule.Cleanup.cs | 原始场景索引无效时结束本轮清理，避免停在等待另一端完成的分支。传入保留的管理器场景，兼容缺少规则的情况。 |
| Scenes/ScenesModule.Addressables.cs | 先移除已完成待办，再分发事件。加载回调前登记句柄，回调后确认映射仍然有效。迁移淘汰和失败分支由句柄拥有方负责释放，共享端只移除本地记录。 |
| Scenes/ScenePlayersModule.cs | 统一远端、Host 和机器人加载确认。加入或加载回调中退出会终止后续加载通知。公开场景时避免重复加入，卸载时先移除成员及加载表，仅对实际已加载的成员发送卸载事件。 |
| Scenes/SceneObjectsModule.cs | 每轮扫描单独借用身份列表，避免嵌套 Awake 覆盖外层扫描结果。保留烘焙顺序和池根节点排除条件，异常时归还列表。 |
| SceneScopedFactory.cs | 重复启停只生效一次。按场景快照启动，先登记再启用。启动失败时停用部分初始化的模块、撤销订阅并清理已启动的模块，允许重试。停用前移除索引和订阅，逐个尝试清理后再抛出异常，多个异常合并报告。 |

## 回归与边界

[新增 8 项回归](../Assets/3rd/PurrNet/Tests/SceneLifecycleTests.cs) 覆盖加载回调异常、卸载回调递归刷新、同 ID 换路径重载、工厂重复启停、首次启动失败后重试、跨场景启动回滚与停用异常、无效卸载后激活临时场景，以及 Host 上机器人在加入回调内离开。筛选 `SceneLifecycle` 可同时命中独立夹具和 Host 用例。[原有回归](../Assets/3rd/PurrNet/Tests/ScenesModuleOperationsTests.cs) 继续检查双向映射、同路径首项匹配、迁移时同时匹配 ID 与路径、回调顺序和离线保留管理器场景。

迁移撤销普通加载仅清理本地待办，Unity 已启动的异步操作仍可能完成。当前工程未启用 Addressables，条件编译路径仅静态评审。工厂重启用例检查模块实例数，完整的资源场景重载仍需用实际场景核对网络对象数量和烘焙顺序。

如需回退，按 4.03 一起还原上表修改的 9 个文件和新增测试及其 `.meta`，保留其他阶段的变更。无需更改协议基线、类型注册或场景资源。
