# PurrNet 3.07　网络行为与播放

[原清单](../tools/PurrNet/RuntimeScope-eadd859.csv)共 37 个文件。本页核对采样、播放与插值的 32 个文件，另有[玩家生成、规则和绑定的 5 个文件](purrnet-3.07-player.md)。合计修改 7 个 Runtime 文件。

## 静止目标为何需要近 28 秒

[上一批诊断](purrnet-phase345.md)中，客户端已解码出 x = 7，实际位置却长时间停留在目标之外。假设误差处理是主因，保持 20 Hz 并固定目标后，单独执行校正应能复现每秒仅前进 0.25 个单位。

原实现每 tick 最多消除目标步长与 `tickDelta × 0.25` 中较大的一项。目标停止时，20 Hz 下每次只能消除 0.0125。初始误差为 7 时，单靠该速率进入 0.02 容差就需要约 27.92 秒。[定向回归](../Assets/3rd/PurrNet/Tests/NetworkTransformConvergenceTests.cs)用普通位置和大坐标绝对位置各测一次，并分别加入定期重收相同样本的对照。旧实现 4 例在第 20 步均只到 0.25。

现在首次修正保留原有小步长。目标移动时保留限速，防止校正量过大导致显示轨迹倒退。连续两个目标相同时，每步沿用原有 0.65 衰减系数收敛。四例均在 20 步内进入 0.02 容差。这个时间仅适用于所测条件，实际联机还包括采样、传输和显示缓冲。

连续换父时，上一次世界位置已经包含前一次过渡的偏移。再次换父只需计算该位置与新目标的差。例如从 10 向 0 过渡一轮显示 8，再换至 3，下一轮应显示 7。旧实现重复叠加后显示 13.4。现在校正记录和世界位置过渡分别检查各自的参考系。

## 逐组评审

以下文件位于 [Components/NetworkBehaviour](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour) 和 [Interpolation](../Assets/3rd/PurrNet/Runtime/Interpolation)。

| 文件 | 决定与依据 |
| --- | --- |
| NetworkTransform.cs、NetworkTransformReceiveState.cs | 接受新代次时清除旧速度、播放历史和待显示队列，保留当前实际位姿。新父节点尚未到达时不消费包序，允许补齐后按原序重试。拒绝旧代次时不改现有历史。 |
| NetworkTransformPlayback.cs、NetworkTransformCorrection.cs | 将位置衰减与旋转、缩放更新分开。新时间线可在 tick 0 或重置当帧开始，正常时间线每 tick 最多渲染一次。无对端时钟时使用可回绕的本地 tick 差。换父时丢弃旧坐标系中的纠偏量。 |
| NetworkTransformReceiveHistory.cs、NetworkTransformState.cs、NetworkTransformData.cs | 历史按到达顺序保留，按发送 tick 采样。保留帧标识、父标识及位置格式选择，延续原有量化、速度推导和外推规则。 |
| NetworkTransformSendState.cs、NetworkTransformCaptureHistory.cs、NetworkTransformPredictionCache.cs | 保留组件当前值、按 tick 采集值和线路样本的区分。环形采样检查完整 tick，短期跳过判定与外推区间使用各自的缓存条件。 |
| NetworkTransform.ControlState.cs、NetworkTransformRegistration.cs | 切换本地控制时作废旧流。Host 两侧独立维护模块槽位，共享对象标识和生命周期。保留角色交接与注销入口。 |
| NetworkTransform.Interpolation.cs、NetworkTransform.ObserverPose.cs、NetworkTransform.UpdateSubscriptions.cs | 保留位置、旋转及缩放通道，按配置订阅实际帧回调。区分渲染目标、刚体当前位置与刚体睡眠状态。 |
| NetworkTransformStrategyState.cs、NetworkTransformSyncStrategy.cs、NetworkTransformDefaultStrategy.cs、NetworkTransformCompositeStrategy.cs | 保留采样间隔、回填上限和同坐标系检查。直线回退、圆弧拟合和组合策略各自保留。组合策略逐项使用独立结果，退出时还原递归深度。 |
| Vector3WithParent.cs、QuaternionWithParent.cs、ScaleWithParent.cs、TransformUtils.cs | 维持世界、父局部和绝对位置之间的转换，保留局部缩放的零分量保护。 |
| INetworkTransform.cs、INetworkTransformPositionTransform.cs、NetworkTransform.Settings.cs、InterpolationTiming.cs、SyncMode.cs、TransformSyncMode.cs | 沿用公开接口、序列化配置和现有枚举值。无须修改预制体或重编网络格式。 |
| NetworkTransformDebug.cs | 沿用按需打开文件及销毁时关闭的诊断方式。联机验收使用相同的 UDP 夹具。 |
| Interpolated.cs、InterpolatedWithDispose.cs | 传送清除播放计时，重新等待所需样本。可释放缓冲缩容时立即裁剪，保留被移除区间的最后一个样本作为新起点，之前的样本各释放一次。动态调小容量后仍为新样本留出空间。 |

## 验收与回退

- [收敛测试](../Assets/3rd/PurrNet/Tests/NetworkTransformConvergenceTests.cs)覆盖静止、移动、换父、时钟回绕、重置、传送与缩容。[移交测试](../Assets/3rd/PurrNet/Tests/NetworkTransformHandoffTests.cs)在真实服务端角色下检查新代次早于父节点到达，原样本停止播放、同序号仍可重试。
- 回退时一起恢复接收代次检测与组件移交处理。世界位置过渡、位置衰减和两种通用插值缓冲可以分别回退。复跑原有移交、延迟生成、移动中纠偏和两版客户端并排测试。
- 完整结果见[本批验收](purrnet-phase307.md)。仍需在高负载、频繁换父和持续微幅移动下复验渲染稳定性。可释放缓冲假定每个传入样本具有独立的释放权。
