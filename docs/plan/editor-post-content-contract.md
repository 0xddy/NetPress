# 动态正文原语契约（2026-11-06）

接续3abd69e3及已冻结的文章家族缺口。原生post-content.php、缓存block-library.js58006–58310确认：从实际postId取正文；同ID祖先递归停止；密码门、more/nextpage和the_content在包装前处理；标签只认div/main/section/article。编辑器查询内只读，非查询有编辑权限时调用useEntityBlockEditor，不能把预览HTML当正文草稿。

## 核心与迁移

- core/post-content为动态none叶，不保存当前正文副本，tagName默认div。共享外观：typography8、文字/背景/渐变/链接及标题元素色、四边距、padding、border4、wide/full、layout/blockGap、minHeight、背景图片与尺寸；实际动态正文子树参与布局样式收集。公开WXR自闭合，只配置/metadata/未知字段，不固化正文或把它变成children。
- PostContentBlock复用当前PostData快照和同次Run的ContentRenderer；回调从core/post-content入口执行ContentBodyProjection和PostContent正文钩子，保资源/样式/绑定/缓存tags，不新开IBlockRenderer递归作用域。原RenderContentAsync公开签名不变，其他动态消费者沿原路径。
- 不可变祖先ID集合随嵌套正文传播；HookAnchor=PostContent的根正文预先标记当前ID，防body内再次自引；兄弟重复显示互不抑制，跨A/B/A也应停止。访客递归空，Preview给原生递归警告。
- 访客始终走IContentPasswordGate，管理员也须已有解锁cookie；Preview只有实际HTTP用户可编辑当前目标文章时可看受保护原稿，查询中其他人的密码正文不能因根文章可编辑而泄漏。无HTTP/授权服务默认不放行。锁定预览给本地化警告，访客表单经既有门。正文过滤用现有ContentHooks.Body与ContentRef，空正文仍可被过滤填充，包装前处理]]>。
- 源码登记、动态父缓存绕过、主题实际selector和基础样式同批接通；后端事实场景复用QueryLoopBinding集中Fact，迁移复用Transfer首Fact，无新Fact。

## 编辑器与后续边界

- 当前没有实体正文编辑端口、RecursionProvider或模板预览文章选择/多实体保存队列（只读探查已确认）。必须补真实实体归属与版本化保存后再接可编辑模板正文，不以contenteditable服务端HTML或block.children副本代替。当前普通文章内自引应给递归警告，query正文只读，无上下文显示原生三段占位。
- 先完成上述核心、编译及真实后端场景，再接精确叶子UI；页面参考已有完整模块发现可复用，缺少post-content实际页面证据时在私有参考站补对应页面，不能声称已经验收。此契约不把只读原语当完整模板编辑完成，整个E041及共享作者能力仍开放。
- 只必要Release/type/lint/受影响检查；整轮最终全量/正式资产/包/浏览器/主题/窄屏仍未执行。用户的两项已批准UI例外不变，不新增例外。

## 核心开发检查结果

- 复用QueryLoopBinding集中Fact及Transfer首Fact各实际1通过，Release零警告，无新Fact。运行时含真实API草稿隔离、查询/嵌套/兄弟与A-B-A递归、实际子树gridSpan样式、正文根钩子/过滤器、空正文和原始渲染片段的]]>、真实单篇与归档more/nextpage、缓存父、作者自有密码/管理员查询/作者他人密码/无HTTP及访客错/对密码cookie。
- 迁移场景实际发现wide对齐丢失，已将post-content单独列为原生align保留类型并复跑原断言通过；未放宽外观/metadata/unknown逐项一致。未给正文块添加无关linkTarget属性。
- 类型检查、10个自有C#whitespace通过。7个新键实际extract/POT/zh/en齐备，compile4854；原生占位/递归/密码中文来自缓存官方翻译。post-content准确图标由原生源码提取，191→192，旧191项逐项相同；无SDK公开API变动，仅生成词表/图标资源。
- 核心登记96，离线后备仍92，当前未接专用NodeView/设置/实体正文端口；原15组待统一验/30未完保持。模板页当前为Liquid文件编辑器、区域store不具预览文章归属，接续必须补真实版本化多实体保存与对应原生页面，不能把此后端原语当完整编辑器完成。正式资源/包、完整语言门禁旧失败、全量及浏览器验收均未闭。
- 共享迁移残项归现有E019：WxrImporter.RemapMediaIds当前只映射media、视频tracks和items，尚不映射背景图描述中的附件id；本批无附件的公开配置往返不能证明跨站背景媒体身份。背景URL保留/重写与附件ID不是同一个证明，后续媒体迁移批统一补实际附件场景，不扩成逐个发现即插队修复。
