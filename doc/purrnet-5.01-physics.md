# PurrNet 5.01　刚体校正与碰撞回滚

按 [Runtime 清单](../tools/PurrNet/RuntimeScope-eadd859.csv) 评审 34 个文件。保留 24 个刚体文件现有职责，修改 10 个碰撞回滚文件中的 5 个。改动限于本地订阅、采样和物理查询，沿用已有 RPC、打包字段和顺序。

## 刚体校正

下表文件均在 `Components/NetworkRigidbody`。发送基准、收到的样本、播放目标和 Unity 刚体各自有独立状态。

| 文件 | 评审结论 |
| --- | --- |
| NetworkRigidbodyBase.cs、NetworkRigidbodyBase.Ordering.cs、RigidbodyStateOrdering.cs、RigidbodySendState.cs | 保留权限切换、来源序列与中继序列的检查。拒绝过期样本，切换权限时重置播放历史。发送基准单独记录最近位置、设置与强制同步窗口。 |
| NetworkRigidbodyBase.Validation.cs、RigidbodyStateValidator.cs | 保留坐标系、非有限数和速度范围校验。无效入站增量走原有基线恢复路径。 |
| NetworkRigidbodyBase.Playback.cs、RigidbodySnapshotBuffer.cs、RigidbodySnapshotClock.cs、RigidbodySyncTarget.cs | 发送时间映射至本地时间轴。环形缓冲保留样本，插值、受限外推和预测更新播放目标。时间大幅跳变或坐标系失效时清理相应历史。 |
| INetworkRigidbodyPositionTransform.cs、RigidbodyParentBinding.cs、NetworkRigidbodyFrameMath.cs、NetworkRigidbodyBase.Forces.cs | 保留绝对坐标转换、软父级优先级与施力位置转换。父级速度计算包含旋转产生的点速度。 |
| NetworkRigidbody.cs、NetworkRigidbody2D.cs、RigidbodyCorrectionState.cs | 物理步根据目标和实际姿态计算误差，驱动弹簧、停滞恢复或硬校正。保留每个刚体独立的计时器，以及 2D 角度单位转换。 |
| NetworkRigidbodyBase.Settings.cs、NetworkRigidbodySettings.cs、NetworkRigidbodySettingsInstance.cs、NetworkRigidbody2DSettings.cs、NetworkRigidbody2DSettingsInstance.cs | 共享配置资产，每个刚体创建校正实例，释放时调用实例的退场钩子。保留 3D 的旧配置适配。 |
| NetworkRigidbodyBase.Debug.cs、RigidbodySampleDiagnostics.cs | 显示原始样本与预测前目标，保留拒收原因和采样模式。 |

## 碰撞回滚

| 文件 | 评审结论 |
| --- | --- |
| ColliderRollback/ColliderRollback.cs、CoreModules/ColliderRollback/ColliderRollbackFactory.cs | 工厂在 Host 可复用同一场景模块。修正组件退订顺序，最后一个引用该模块的角色退出时才注销。再次登记从空历史开始。 |
| ColliderRollback/SimpleHistory.cs、CoreModules/ColliderRollback/RollbackModule.cs | 保留按 tick 排序和同 tick 覆盖。两维共用一次二分查找，不再将 tick 截成 32 位。精确命中直接读取，缺样时在每侧 8 tick 内插值或取唯一可用的一侧。 |
| CoreModules/ColliderRollback 下的 Collider2DState.cs、Collider3DState.cs、Collider3DExtensions.cs | 保留按维度插值和几何查询。历史位姿用于变换查询，实际刚体保持当前位置。 |
| RollbackBroadphase.cs | 按 8 tick 保存位置包围盒、最大半径和采样位图。跨块插值合并两端范围。端点缺失或已裁剪时交给历史查找，避免遗漏穿过两块之间或缩小前的碰撞体。 |
| RollbackModule2D.cs、RollbackModule3D.cs | 普通射线将长度换算到当前空间，命中距离换回历史世界单位后比较最近结果。法线按逆转置转换并归一化。 |

## 验收与边界

- [新增测试](../Assets/3rd/PurrNet/Tests/RollbackSamplingTests.cs) 覆盖 Host 两种退订顺序、重复退订和重新登记，2D/3D 高位 tick 与乱序写入、跨块和缺样插值、最近样本的 8 tick 边界、裁剪后的历史回退、缩放后的射线长度、命中点、法线及查询后物体姿态。
- 配合 `RollbackHistoryIndexTests` 检查删除、重登记和最近命中。配合 `RigidbodyPlaybackTests`、`RigidbodyStateOrderingTests`、`NetworkRigidbodyCorrectionLifecycleTests` 等检查乱序、权限变化和实际校正。可按 `Rollback|Rigidbody` 筛选。
- 每块保留最大半径，缺样或禁用时保守放行会增加精查候选。密集场景的内存和耗时尚未量化。`double` 查询参数超过 2⁵³ 后无法分辨所有相邻整数 tick。
- 测试覆盖无父级盒体的位姿和普通射线。历史只记录位置、旋转、局部缩放和启用状态。父级非均匀缩放、运行时更换几何体、带体积扫掠的尺寸变换、超过固定缓存容量的查询以及跨版本联机仍需单独验证。
