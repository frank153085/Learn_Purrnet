# 5.02　动画、骨骼与音频同步

按[基线清单](../tools/PurrNet/RuntimeScope-eadd859.csv)及[代码质量标准](code-quality-standard.md)核对 12 个 Runtime 文件，修改 5 个。以 `548223e` 中的实现为对照。保留 RPC 签名、动画动作编号、骨骼键、音频标志位和通道。没有新增需迁移的公开接口或序列化设置。

## 动画

| 文件 | 评审结论 |
| --- | --- |
| AnimatorParameterLayout.cs | 保留按控制器和参数数量失效的布局缓存。参数下标解码遇到本地不存在的项会跳过，切换控制器后重新查表。 |
| NetAnimatorAction.cs | 保留动作枚举、各自的载荷及应用顺序。参数下标可用时按 1～256 映射为一个字节，其余回退到名称哈希。原测试逐动作比对构造、编码及解码。 |
| NetAnimatorActionBatch.cs | 保留全量校正的资源、参数、启用时的动画层、组件设置顺序。停用期间优先取缓存值。逆向运动学（IK）目标另在动画回调校正。 |
| NetworkAnimator.cs | 重新绑定到另一 Animator 时清除旧模型的 IK 目标。保留原来的公开方法、权威判断和待发送动作。播放和交叉淡入动作按调用顺序追加。 |
| [NetworkAnimatorLogic.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkAnimator/NetworkAnimatorLogic.cs) | 原实现发送结束才清空整个列表，RPC 预处理期间新写入的动作也会被清空。现在先移交当前批次，发送期间的新动作留待下次刷新，递归刷新不发送同一批次。发送完成或异常退出均释放当前列表。IK 只保留同一动作和目标的末次值，避免每次 IK 回调重放全部历史。移除观察者时取消其待发校正，未绑定 Animator 时跳过读取。 |
| NetworkAnimatorReflection.cs | 保留禁用时缓存参数和末次触发器操作、重新绑定时清空值和触发器、单独切换控制器时暂留参数的区别。非控制端仅应用接收状态。 |

**动作合并规则。** 相邻重复设置仍按原动作和键替换。跨动作合并仅覆盖布尔、浮点、整数、设置触发器、层权重和速度，重置触发器保留原相邻合并规则。批次优化由双重遍历及逐条删除改为逆向扫描，复用集合标记已处理的类型和键，将保留的动作按末次出现顺序一次压紧。平均时间复杂度从 O(n²) 降到 O(n)，新增集合容量随单批不同键数增长。

**回池约定。** 回池清空收到的 IK 目标、待校正玩家和补发状态。待发送动作仍保留到主动刷新或下一次非控制端 tick。控制端再次生成后可发送旧队列中尚未交付的动作。

## 骨骼

| 文件 | 评审结论 |
| --- | --- |
| BoneInfo.cs | 保留局部位置、旋转及缩放和三组增量键。每次重新生成按新身份重新构建。 |
| BoneInfoType.cs | 保留三个通道的数值常量。 |
| NetworkBoneID.cs | 保留场景号、身份号、作用域、骨骼索引和通道组成的稳定键。 |
| [NetworkBoneRig.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkBones/NetworkBoneRig.cs) | 先遍历渲染器骨骼，再追加额外骨骼。两处均略过空引用并按首次出现去重。运行中销毁的骨骼保留原槽和最后采样，其他槽不重排。退场时释放插值数组和变换引用。 |
| [NetworkBones.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkBones/NetworkBones.cs) | 重新生成重置累积时间，换主或断开重连后用当前本地姿态重置插值。接收区间用更宽的整数计算结束位置，保留同一组件仅报告一次不匹配。连续未变化的骨骼也会写入基线信息，现在按相同包长边界丢弃全未变化的段，重新开始时重置增量键缓存和起始下标。 |

分段仍使用原有单骨骼大小估算，未改变线上起始下标、条目数与增量数据格式。两端骨架仍须一致，若导入时已缺少不同骨骼，同样的数量不能证明各槽名称及层级匹配。

## 音频

[NetworkAudioSource.cs](../Assets/3rd/PurrNet/Runtime/Components/NetworkAudioSource/NetworkAudioSource.cs) 在发送配置前取走当前标志，保留预处理回调中的新写入。播放命令前的配置仍走有序可靠通道。持有权变更时清理旧控制端的待发标志。回池时停止音源，清空待发标志和每轮命令计数，保留组件配置和外部音频资源。组件未绑定或已销毁时忽略写入。

服务端可以从已接收的拥有者状态为新观察者发送快照。同一片段已播放时应用快照只校正位置，显式多次播放仍是多条独立命令。一次性音效只在收到命令时播放，不加入迟到者的快照。

## 验证与回退

- [新增 12 项回归](../Assets/3rd/PurrNet/Tests/PresentationLifetimeTests.cs)可按 `PresentationLifetimeTests` 筛选。动画检查 RPC 预处理期间递归刷新、264 次交错写入的末次顺序、IK 目标上限与回池、空绑定校正。骨骼检查缺失和销毁、区间回绕、长未变化前缀以及换主插值。音频检查配置与播放命令的可靠顺序、复用、发送时再写、停止命令的时间字段和空组件。
- [原动作测试](../Assets/3rd/PurrNet/Tests/NetworkAnimatorActionTests.cs)、[参数测试](../Assets/3rd/PurrNet/Tests/NetworkAnimatorParameterTests.cs)、[队列测试](../Assets/3rd/PurrNet/Tests/NetworkAnimatorQueueTests.cs)及[骨骼生命周期测试](../Assets/3rd/PurrNet/Tests/NetworkBonesLifecycleTests.cs)继续验证编码、参数切换、原有回池语义和重新生成后的骨序。
- 测试读取生成的出站 RPC、注入骨骼写入器并检查组件状态。未采集实际扬声器输出，未对美术模型执行逐帧视觉对比，未独立测量大骨架吞吐或网络音频延迟。动画用例依赖 `UNITY_ANIMATION`。
- 如需回退，成组恢复动画的批次移交和 IK 缓存，或成组恢复骨骼集合、分段与接收区间。音频可单独还原。保留协议基线和现有回归测试。
