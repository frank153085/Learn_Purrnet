# PurrNet 3.07　玩家生成与规则绑定

本节覆盖[评审清单](../tools/PurrNet/RuntimeScope-eadd859.csv)中 3.07 的 5 个非播放文件，均位于 [Components/NetworkBehaviour](../Assets/3rd/PurrNet/Runtime/Components/NetworkBehaviour)。仅修改 PlayerSpawner.cs。

| 文件 | 结论 |
| --- | --- |
| ActionAuth.cs、NetworkRules.cs | 保留服务端、所有者、观察者的权限标志，以及生成、离线清理、所有权、迁服等规则的序列化值。现有权限判断分别处理服务端、所有者和其他玩家，未变更已有资产的策略或版本迁移。 |
| NetworkBehaviour.cs、PrefabLink.cs | 两者沿用 NetworkIdentity 的生命周期和资源标识。PrefabLink 保留作为无需自定义网络行为时的身份组件。 |
| PlayerSpawner.cs | 将服务端订阅绑定到实际登记的场景玩家模块。重复订阅同一模块不会再补发一轮生成。停用时直接解除原订阅，客户端退订不影响服务端。 |

## 避免重复生成

原实现在订阅时直接遍历场景模块的活动玩家列表，生成点提供者若同步改变玩家所在场景，会使遍历失效。现在先复制已加载玩家列表，到达每个玩家时再次确认仍在场景。生成点回调返回后再次检查订阅与加载状态。回调内同一玩家退出再加入时，只允许当前调用完成一次生成，异常退出仍清除进行中标记。

重新启用生成器时，即使默认策略要求断线销毁，玩家也可能一直在线。现在检查当前场景下该玩家已有的同一预制体实例。保留离线对象或已提升为主机时，仍按原策略跨场景查询。显式启用 `_ignoreNetworkRules` 继续跳过所有权去重。预制体匹配使用原有带作用域的标识。无效生成点移除后，轮换索引重置到列表起点。

## 验收与回退

[五个 Host 回归](../Assets/3rd/PurrNet/Tests/NetworkManagerHostSmokeTests.PlayerSpawner.cs)可按 `PlayerSpawner` 筛选。覆盖重复订阅与退订、回调移出玩家、回调同步重入、下一个生成点消失，以及使用已注册的 PrefabLink 重新绑定生成器。场景移出再加入用来隔离加载通知的影响，真实跨进程断线由独立 UDP 探针另行验证。该探针没有加载此生成器。未注册或没有网络身份的普通对象没有所有权记录，显式退订后重新订阅无法通过所有权索引识别这些对象。

若需回退，成组恢复 PlayerSpawner 的场景订阅、生成流程、生成点索引和所有权查询，保留新增用例用于复现。未增加线上字段、消息或预制体组件。
