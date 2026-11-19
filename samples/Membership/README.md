# Membership 会员阅读示例

本示例仅使用 NetPress SDK 的内容类型、角色目录、用户目录、能力检查和区块渲染服务，演示由管理员显式管理的只读会员访问。没有开放注册、支付、订阅计费或会员有效期功能。

## 打包和安装

在仓库根目录执行：

```powershell
dotnet pack samples/Membership/NetPress.Samples.Membership.csproj -c Release -o artifacts/packages
```

通过后台「插件 → 安装插件」上传生成的 `netpress.samples.membership.*.nupkg` 并启用。也可以用 CLI 安装本地包；以下 `$package` 为生成包的实际路径，`--data-directory` 必须指向目标宿主使用的数据目录，CLI 的数据库和插件目录配置也需与宿主保持一致：

```powershell
$package = (Get-ChildItem artifacts/packages/netpress.samples.membership.*.nupkg | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
dotnet run --project src/NetPress.Cli -c Release -- --data-directory ./data plugin install $package --enable
```

## 配置会员与文章

首次启用会创建「示例会员」角色 `sample-member`，仅授予 `content:member-article:read_private`。管理员在现有后台「用户」中创建或编辑用户并分配此角色，即可开放会员阅读；撤销该角色后，后续请求立即重新检查权限。编辑角色负责管理会员文章，普通作者、投稿者以及示例会员均不获得会员文章写权限。管理员也可以通过 SDK 的 `IUserDirectory.SetRolesAsync` 与 `IRoleDirectory` 管理用户角色和能力。

在后台「会员文章」中创建内容，将状态设为「私有」才能供会员阅读。内容使用独立的内部类型 `member-article`，只接受草稿 `draft`、待审核 `pending`、私有 `private` 和回收站 `trashed`；不能发布或定时发布。公开文章仍按原有规则展示。会员文章不会出现在普通公开列表、搜索、Feed 或 Sitemap 中，插件停用、宿主重启也不会把现有私有内容转为公开内容。

再次启用时会保留已有 `sample-member` 角色的能力自定义，不会恢复管理员已撤销的能力；编辑角色会获得该类型的管理能力。停用插件不会删除已有会员内容或角色，重新启用后可继续管理。

## 阅读入口

登录会员账户后访问 `/api/netpress.samples.membership/v1/articles/{slug}`，例如本地默认宿主上的 `http://localhost:5080/api/netpress.samples.membership/v1/articles/member-guide`。

这是一个最小 HTML 阅读端点，包含编码后的标题和区块渲染正文，不是完整主题页面；导航、站点页眉和会员中心等界面应由实际主题或应用集成。端点返回 `Cache-Control: private, no-store`，匿名访问返回 401，已登录但缺少会员阅读能力返回 403；有能力时，仅私有文章返回 200，草稿、待审核、回收站或不存在的 slug 返回 404。

若文章另设内容密码，入口继续使用核心 `IContentPasswordGate` 密码门：有会员能力但尚无有效密码 cookie 时只显示密码表单，不输出正文。会员能力不能替代内容密码。

核心内容单条 API 同样检查会员阅读能力，曾是文章作者也不能在撤权后继续读取。只有只读会员能力的用户不能通过管理列表查询私有文章、写入或删除内容、查看或恢复修订。SDK 服务是供受信任插件使用的基础设施；实际应用仍需在自己的入口检查身份和能力。
