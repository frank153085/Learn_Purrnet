# PurrNet 4.01　身份、认证与重连

已按 [Runtime 清单](../tools/PurrNet/RuntimeScope-eadd859.csv) 评审 13 个文件，修改 4 个。认证请求、拒绝原因、确认包、登录响应及玩家事件均沿用原字段和顺序。新增状态只在服务端内存中存在。

## 逐组结论

| Runtime 文件 | 结论与依据 |
| --- | --- |
| Authentication/IAuthentication.cs | 两种泛型认证共用版本检查，保留校验期间的读缓冲。异步返回时核对本次等待记录，带原因的拒绝和完成事件指向同一记录，避免旧回调消费新连接。 |
| Authentication/SimpleAuthenticator.cs | 沿用泛型认证流程，保留示例校验和客户端载荷。 |
| CoreModules/Auth/AuthModule.cs | 普通登录只消费一次等待记录。断线、超时和停用使旧记录失效。拒绝前先登记待确认项，回调同步断线时撤销发送，提升为服务端时解绑客户端回调。 |
| CoreModules/Cookies 下的 CookiesModule.cs、ProcessPrefs.cs | 保留连接、进程和持久化三种作用域，继续使用现有存储键和编辑器会话存储。 |
| CoreModules/Players 下的 PlayersManager.cs、PlayerConnectionIndex.cs | 管理器向泛型认证器提供本次校验记录。沿用现有双向连接索引，换线后旧连接已无玩家映射，迟到的旧连接断开不会移除新连接。 |
| PlayerReconnectIndex.cs | 同一玩家迁移后收到新共享标识时清理旧反查记录。标识易主后，原玩家离开也不会误删新映射。 |
| IPlayerAuthenticator.cs、IPlayerBroadcaster.cs、PlayersBroadcaster.cs | 保留接口。服务端广播继续用当前已认证的连接查找玩家，提升期间跳过分发。 |
| PlayerID.cs、SceneID.cs | 保留标识、相等性和打包方式。 |

## 回归与边界

[认证回归](../Assets/3rd/PurrNet/Tests/PlayersManagerReconnectTests.Authentication.cs) 覆盖重复请求、停用重启、版本策略两分支、迁移后替换共享标识、旧校验迟到、带原因拒绝中同步复用连接号。[原有重连回归](../Assets/3rd/PurrNet/Tests/PlayersManagerReconnectTests.cs) 覆盖在线接管、离线重连、旧连接迟到断开、本机提升及迁移保留席位。

版本不匹配时，Warning 继续，Deny 拒绝。普通登录沿用 `VersionMismatch`，泛型认证沿用校验异常对应的 `AuthenticatorRejected`。新增版本用例直接覆盖普通登录。上述夹具在本地通过广播模块驱动，不覆盖跨进程传输、旧版二进制互通或外部认证服务。

自定义类型若直接继承 `AuthenticationLayer` 并自行异步触发仅含连接号的完成事件，仍需自行取消过期请求。框架的等待记录可区分两次泛型认证，但协议中的连接号本身无法区分同号的迟到传输事件。
