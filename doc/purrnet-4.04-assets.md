# PurrNet 4.04　资源、预制体与场景引用

按[冻结清单](../tools/PurrNet/RuntimeScope-eadd859.csv)逐项检查 18 个 Runtime 文件，修改 5 个。沿用已有的整数 ID、场景作用域、序列化字段和资源文件。未重新扫描、保存或烘焙项目资源。

## 索引与作用域

| 文件 | 决定与依据 |
| --- | --- |
| NetworkAssetID.cs、PrefabID.cs | 保留可空场景作用域、整数编码和无效值。复合索引先过滤无效 ID，再加偏移，防止后一个提供者的 −1 覆盖前一个的最后一项。 |
| NetworkAssetIndex.cs、NetworkAssetResolver.cs | 保留对象、类型和名称、持久 ID 的查找规则。场景内按注册顺序累加索引跨度。稀疏表沿用最高有效 ID 加一，保留中间空位。 |
| NetworkAssets.cs | 旧表只缺少 GUID 列时，遍历本表和链接表，按对象补齐缺失列的运行时查找信息。保留原数字 ID 和空槽。数字列与对象列长度不符时，先按现有源列表完整重建，避免留下部分反查结果。两条路径复用按对象去重、防止循环链接的遍历。 |
| NetworkPrefabs.cs | 同一预制体的两个 GUID 仍可分别正查。反查返回首次注册的 GUID，与对象反查的数字 ID 和池设置一致。 |
| IPrefabProvider.cs、PoolingConfig.cs、AssetScannerUtility.cs | 保留同步、异步和持久 ID 接口、预热次数及编辑器扫描排序。扫描结果的已有池设置继续由原匹配逻辑保留。 |
| CompositePrefabProvider.cs、PrefabResolver.cs | 由目标异步提供者决定是否需要加载。普通空槽不发起加载。等待期间若刷新改变了统一 ID 所指的提供者或局部 ID，丢弃过期结果。原提供者继续拥有资源句柄。场景范围内继续同步查找。 |
| SceneRegistry.cs、NetworkSceneAssets.cs、NetworkScenePrefabs.cs | 注册时保存原场景句柄，根对象跨场景移动后，禁用时从原表移除，重新启用时注册到当前场景。多个组件指向同一资源时按组件位置移除，保留其余资源的相对次序。保留两个组件的资源字段。持续启用期间不会即时迁移注册项。 |

资源和预制体共用同一注册逻辑。每个场景按注册顺序额外保存组件引用，禁用时查找组件并同步删除对应位置的资源。读取仍然只做一次字典查找，返回原列表，调用方应将其视为只读。移除末尾的重复项不会改变前面各项的整数偏移。若移除的是前面的组件，后续项仍沿用原有的紧凑排列规则。

## Addressables 边界

当前工程未启用 `ADDRESSABLES_PURRNET_SUPPORT`，以下 4 个文件仅做静态评审。未安装新依赖，也未执行真实资源加载、重试或释放。

| 文件 | 评审结论与待验证项 |
| --- | --- |
| AddressableNetworkPrefabs.cs | 同 GUID 的在途请求共用加载工作，全部释放后通过代次区分旧任务。需在启用包的工程验证单项加载失败时 `LoadAllAsync` 最终设置的 `isLoaded` 是否符合调用方预期。 |
| AddressableLoadStatePacket.cs、AddressablesSyncModule.cs | 保留加载状态消息布局、客户端状态失效和释放确认流程。需实测断线后旧确认及重新加载。 |
| AddressableUsageTracker.cs | 手动保留计数与已生成对象共同决定使用状态。当前先发送释放请求，再登记待确认项。若传输层允许同步回调，应实测确认到达顺序。 |

## 验收与回退

[8 项新增回归](../Assets/3rd/PurrNet/Tests/AssetRegistryLifecycleTests.cs)与[已有的 6 项索引测试](../Assets/3rd/PurrNet/Tests/NetworkAssetsIndexTests.cs)覆盖注册与反查。首轮 Unity 快速测试通过当时新增的 7 项和原有 6 项，涉及 7、9（空）、12 的稀疏旧表与循环链接、截断数字列、预制体别名、跨场景禁用和重启、加载中刷新偏移、无效 ID 以及无需加载的空槽。异步用例使用可控的测试提供者。

复核时新增第 8 项。在同一场景依次注册 A、B、A，将末项移到其他场景并禁用，原列表应保留 A、B。将末项移回原场景并重新启用，再禁用首项，原列表应保留 B、A。这两次断言分别排除总是删除第一个或最后一个相同资源的实现。[最终全量测试](purrnet-phase405.md)中以上 14 项均通过。

[旧场景](../Assets/Demos/Simple/SampleScene.unity)的 `_playerPrefab` 保存 GUID `1a8c356e9b438b7438e8d95fa41fa59b`、fileID `2577195516621515097`，与阶段 0 的 `assets.tsv` 中 DemoNetworkPrefabs 的序列化槽和运行时槽 0 一致。此处核对序列化引用，未手动进入示例场景联机。

若旧表连数字列也已损坏，按源顺序重建无法恢复已经丢失的原编号。自定义提供者若在同一局部 ID 上替换对象，仍需自行管理在途任务和句柄。出现兼容性回归时，可单独回退以上 5 个 Runtime 文件及对应新增测试，重跑索引和协议验收。项目资源及协议基线无需迁移。
