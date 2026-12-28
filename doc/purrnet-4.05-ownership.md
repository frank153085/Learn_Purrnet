# PurrNet 4.05　所有权和组件开关

按[冻结清单](../tools/PurrNet/RuntimeScope-eadd859.csv)核对 7 个文件，修改 5 个。保留所有权消息、字段顺序、角色标志、模块装配顺序及已有组件的序列化字段。

## 按职责评审

| 文件 | 结论 |
| --- | --- |
| GlobalOwnershipModule.PendingQueue.cs | 收包后只保留单个对象的变更数据，不持有借用的列表。回调可能解决更早的缺失对象并删除相应请求。此时后续请求会向前移动，原循环会跳过一项。现在删除时修正下一项的索引，嵌套扫描交给外层完成。仍按到达顺序在同一轮处理新追加的可用请求。 |
| GlobalOwnershipModule.cs | 重复启用不重复订阅。服务端接受已加入但未完成加载的成员请求，因此同时监听成员离场和卸载确认，按玩家和场景撤销待处理请求和待发快照。离场事件只清队列，卸载事件仍负责断线通知和断线处理。停用、迁服和主机晋升清理原连接积压，后两者保留已确定的场景关系。发送前先取走当前列表，重新核对观察关系及实际拥有者，发送中发生的副作用不会让本轮遍历继续持有已归还的列表。 |
| SceneOwnership.cs | 按场景索引中的原拥有者清理反向表，避免身份组件提前重绑时找不到原记录。转移和移除共用空集合清理逻辑。 |
| NetworkOwnershipToggle.cs | 拥有者断线时也重新计算控制权。保留立即刷新和 LateUpdate 合并刷新两种设置。组件或对象列表缺失时，仍处理其余目标。 |
| NetworkServerToggle.cs | 保留按服务端角色启用和禁用的配置，允许单个目标列表为空。主机提升由层级模块触发新一轮服务端生成回调。 |
| OwnershipToggleTarget.cs、NetworkOwnershipDebug.cs | 保留现有目标布局、正反向开关含义及调试入口。权限判断仍由所有权模块和网络规则执行。 |

## 验证与边界

- [新增七例](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.OwnershipLifetime.cs)覆盖回调删除较早请求、模块重启与迁服、加载确认前离开再加入、场景编号复用、反向索引、控制权回退、部分开关列表。离场用例在两次加入回调中经同一真实连接提交授权，首轮在加载前离开，验证生成后只应用第二轮授权。场景复用直接触发模块的加载与卸载回调，迁服直接调用模块接口。两者均保留实际 Host 层级和消息解码路径。
- [原待处理测试](../Assets/3rd/PurrNet/Tests/OwnershipPendingRequestTests.cs)检查授权和移除都早于生成时按序各通知一次，以及取消、过期和数量上限。[角色测试](../Assets/3rd/PurrNet/Tests/NetworkIdentityOwnershipTests.cs)及[同步字典回归](../Assets/3rd/PurrNet/Tests/NetworkIdentityOwnershipTests.SyncDictionary.cs)核对换主与观察关系。
- 保留客户端提交上限 1,024 和 5 秒游戏时间超时。队列仍使用列表，大批量头部删除会移动后续项。出站刷新借用一次键列表，拥挤场景下的成本需结合容量测试判断。等待请求不包含独立会话号，底层传输仍负责隔离旧连接。
- 回退时一起恢复待处理队列、模块事件绑定和场景反向索引。组件开关可单独还原。复跑所有权、仅拥有者同步及主机迁移用例。
