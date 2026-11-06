# 作者名称原语修复契约（2026-11-06）

接续6fb9801e，属于已冻结的E005/E019/E041文章家族；不重启发现。复用wordpress-007/276原生页面、block-library.js56847–57120及只读取得的post-author-name.php/style.css。现有组合作者已按原生弃用隐藏，不能用它冒充独立作者名称入口。

- 服务端新增core/post-author-name，内容模型none，仅isLink=false、linkTarget=_self和共享外观；实际姓名只从当前文章AuthorId或无postId时作者归档读取，失效文章不得回退到归档。共享PostAuthorReadScope保证一页作者批读；内容及用户cache tag保留。类型不支持author时访客空、预览给原生提示；无作者预览给名称占位。名称安全转义，预览链接#author-pseudo-link且画布点击阻止导航，访客链接走作者归档路由、保target。
- 共享能力照原生：typography8、文字/背景/渐变/链接色、四类边框、四边margin/padding、anchor；无textColumns、无头像/简介/署名假字段。基础CSS仅box-sizing。
- 动态WXR自闭合注释，导入导出完整外观、metadata和未知原生配置，不固化姓名HTML、不沿用组合作者legacy桥接。原生默认target保_self。
- 旧core/post-author只单向转换到post-author-name或已存在post-author-biography，保内部ID/锁/名称/可见性及textAlign；原生转换不继承旧链接/头像/署名设置。守卫绑定、只读、父允许类型、删除锁，单次撤销/重做，不开放反向假转换。
- Root负责登记/渲染/共享声明/迁移/基础样式及核心转换并先Release/type编译。Sol只接指定前端NodeView/原生设置/对齐和既有单canvas场景；另一个Sol只扩既有QueryLoopBinding和Transfer集中场景。不得新增it/Fact，不改SDK公开契约、不提交、不触碰33/AGENTS/CLAUDE/tmp/cache。
- 验收只受影响type/lint/CSS、既有canvas单场景、查询和公开WXR各1个集中后端场景、所改C#whitespace。全量、正式资产/包、真实页面主题窄屏仍留整轮冻结后；原15组待统一验/30未完不因新增原语自动变更。

开发检查已收束：既有canvas单场景1通过、QueryLoopBinding与Transfer首Fact各实际1通过，Release零警告；typecheck、7个TS定向lint及10个C#空白检查通过。3个新键真实extract/POT/zh/en齐备，2个前端回退，compile4845。不支持作者的提示先前误用原生%s导致.NET不插值，已改{0}并保持双语具体类型断言复测通过。

共用PostLeafView还补草稿authorId刷新（组合作者同受益）、自动摘要draft.body刷新和绑定draft.fields刷新；既有画布场景证明只改作者、正文且不递增版本仍更新。作者名称加入动态父缓存绕过名单；主题普通样式编译显式映射.np-post-author-name并有定向断言。通用BlockGlobalStyles“套用全站”支持列表及完整主题/窄屏验证仍归E039，不把本项选择器接线当其已完成。
