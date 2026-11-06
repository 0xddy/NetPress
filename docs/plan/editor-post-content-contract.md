# 动态正文原语契约（2026-11-06）

> 编号归属更正（2026-11-06）：本文保留正文与JSON模板的真实实施事实；历史叙述将模板多实体归E-041、共享预览归E-037不准确，E-041原义是嵌入预览/说明，E-037原义是额外排版控件。后续按固定五批及原问题验收范围执行，不据本文扩张原问题关闭条件。模板API独立设计尚无产品WIP，先回到B1集中闭合。

接续3abd69e3及已冻结的文章家族缺口。原生post-content.php、缓存block-library.js58006–58310确认：从实际postId取正文；同ID祖先递归停止；密码门、more/nextpage和the_content在包装前处理；标签只认div/main/section/article。编辑器查询内只读，非查询有编辑权限时调用useEntityBlockEditor，不能把预览HTML当正文草稿。

## 核心与迁移

- core/post-content为动态none叶，不保存当前正文副本，tagName默认div。共享外观：typography8、文字/背景/渐变/链接及标题元素色、四边距、padding、border4、wide/full、layout/blockGap、minHeight、背景图片与尺寸；实际动态正文子树参与布局样式收集。公开WXR自闭合，只配置/metadata/未知字段，不固化正文或把它变成children。
- PostContentBlock复用当前PostData快照和同次Run的ContentRenderer；回调从core/post-content入口执行ContentBodyProjection和PostContent正文钩子，保资源/样式/绑定/缓存tags，不新开IBlockRenderer递归作用域。原RenderContentAsync公开签名不变，其他动态消费者沿原路径。
- 不可变祖先ID集合随嵌套正文传播；HookAnchor=PostContent的根正文预先标记当前ID，防body内再次自引；兄弟重复显示互不抑制，跨A/B/A也应停止。访客递归空，Preview给原生递归警告。
- 访客始终走IContentPasswordGate，管理员也须已有解锁cookie；Preview只有实际HTTP用户可编辑当前目标文章时可看受保护原稿，查询中其他人的密码正文不能因根文章可编辑而泄漏。无HTTP/授权服务默认不放行。锁定预览给本地化警告，访客表单经既有门。正文过滤用现有ContentHooks.Body与ContentRef，空正文仍可被过滤填充，包装前处理]]>。
- 源码登记、动态父缓存绕过、主题实际selector和基础样式同批接通；后端事实场景复用QueryLoopBinding集中Fact，迁移复用Transfer首Fact，无新Fact。

## 编辑器与后续边界

- 当前没有完整模板正文实体会话与多实体保存队列。必须补真实实体归属与版本化保存后再接可编辑模板正文，不以contenteditable服务端HTML或block.children副本代替。当前普通文章内自引应给递归警告，query正文只读，无上下文显示原生三段占位。独立模板编辑没有文章上下文符合原生，不据此创造预览文章选择器。
- 先完成上述核心、编译及真实后端场景，再接精确叶子UI；页面参考已有完整模块发现可复用，缺少post-content实际页面证据时在私有参考站补对应页面，不能声称已经验收。此契约不把只读原语当完整模板编辑完成，整个E041及共享作者能力仍开放。
- 只必要Release/type/lint/受影响检查；整轮最终全量/正式资产/包/浏览器/主题/窄屏仍未执行。用户的两项已批准UI例外不变，不新增例外。

## 核心开发检查结果

- 复用QueryLoopBinding集中Fact及Transfer首Fact各实际1通过，Release零警告，无新Fact。运行时含真实API草稿隔离、查询/嵌套/兄弟与A-B-A递归、实际子树gridSpan样式、正文根钩子/过滤器、空正文和原始渲染片段的]]>、真实单篇与归档more/nextpage、缓存父、作者自有密码/管理员查询/作者他人密码/无HTTP及访客错/对密码cookie。
- 迁移场景实际发现wide对齐丢失，已将post-content单独列为原生align保留类型并复跑原断言通过；未放宽外观/metadata/unknown逐项一致。未给正文块添加无关linkTarget属性。
- 类型检查、10个自有C#whitespace通过。7个新键实际extract/POT/zh/en齐备，compile4854；原生占位/递归/密码中文来自缓存官方翻译。post-content准确图标由原生源码提取，191→192，旧191项逐项相同；无SDK公开API变动，仅生成词表/图标资源。
- 核心登记96，离线后备仍92，当前未接专用NodeView/设置/实体正文端口；原15组待统一验/30未完保持。模板页当前为Liquid文件编辑器、区域store不具预览文章归属，接续必须补真实版本化多实体保存与对应原生页面，不能把此后端原语当完整编辑器完成。正式资源/包、完整语言门禁旧失败、全量及浏览器验收均未闭。
- 共享迁移残项归现有E019：WxrImporter.RemapMediaIds当前只映射media、视频tracks和items，尚不映射背景图描述中的附件id；本批无附件的公开配置往返不能证明跨站背景媒体身份。背景URL保留/重写与附件ID不是同一个证明，后续媒体迁移批统一补实际附件场景，不扩成逐个发现即插队修复。

## 原生页面核实与正文会话（2026-11-06）

- 复用冻结E041范围，在新的独立tmpfs原生7.1.4站核实内容块。证据目录为artifacts/editor-next-query-source/post-content-native-ui-20261106-01；独立模板的三段占位、设置与HTML元素选择、实际文章模板模式和跨模式保存均已记录。浏览器默认blob iframe未加载，使用原生HTML逐字节同源交付设施，JS/CSS未改，不能声称默认iframe已通过。旧私有环境未重建，共享代码只读。
- “显示模板”属于文章模式：模板内正文是文章4的真实可编辑区块；“编辑模板”则标题/正文显示占位，文章草稿仍保留。正文改动后进入模板，撤销使保存不可用，重做恢复可用，确认共享历史跨模式连续。编辑模板模式不能强制注入文章上下文。
- 单模板实体保存直接成功；文章与模板都改动时显示“准备好保存了吗？”及两个勾选项。实际保存后，文章4正文为“正文实体甲在模板中修改”，文章5仍是“原始正文乙”，single模板来源custom且post-content tagName=section；单独样本模板7保存article。保存归属不能由一次toast替代数据库事实。
- 内容块侧栏无额外设置/样式页签，直接显示共享排版/背景/布局/尺寸/边框/元素/高级；tagName选择div/main/section/article，已有main时禁用重复main。原生编辑画布仍用div包裹，选择的语义标签进入保存与访客输出。文案按实际页面“显示文章的或页面的内容。”。
- Root内部Canvas.createMirror(element): CanvasMirror已编译。多个视图共用原宿主EditorState，事务、标题/摘要、正式保存与自动保存仍由原文章拥有；每个视图独立事件总线，避免内部按钮广播重复。旧文档事务、原宿主只读、卸载后的回调拒绝写入；setTree同步所有视图，销毁原宿主级联销毁。此处仅是正文会话基础，尚未接“显示模板/编辑模板”的完整入口与版本化模板存储。
- 精确叶子任务：离线post-content定义、专用只读查询预览/普通正文递归/无上下文占位、共享外观及高级HTML元素设置。普通文章有postText端口且不在query时直接递归提示；查询才请求带完整query上下文的动态正文，禁止编辑服务端HTML。模板正文编辑将在完整实体归属接线后使用镜像，不以本叶子任务关闭E041。

## 本批开发结果与存储契约

- 专用NodeView及原生共享设置已接，离线93项且unique93；后台96项、原27入口历史台账与15待统一验/30未完不变。直接子结构保留布局，被动SVG/Math和安全背景/本地filter URL保留；事件、表单写入与主动HTML过滤。完整草稿变化触发动态正文刷新，不只观察body，因为正文还可含标题、作者与绑定字段。动态HTML不保存回原树。完整媒体嵌入在查询正文里的原生显示与只读交互仍须统一浏览器验收，不能用删除主动嵌入后的安全断言代替视觉等价。
- SDK新增 `ITemplateOverrideStore.TrySaveAsync(string themeId, string path, string content, int? expectedVersion, CancellationToken cancellationToken = default)`，返回 `Task<TemplateSaveResult?>`：null结果是并发冲突；非空结果沿现有Vetoed/Override语义。期望版本null要求数据库尚无覆盖；已有记录初始版本0合法，不能用0表示无记录。旧SaveAsync兼容保留；默认接口显式NotSupported，不能静默退化为无版本写入。EF更新以原版本为并发条件，首次插入唯一键竞争同样返回冲突；失败不刷新主题缓存。
- 复用既有Admin模板Fact，核对无覆盖、0版本、陈旧创建/替换、语法拒绝、负版本及前台即时生效/还原。初版“0=无覆盖”被实际场景证伪，已改nullable并保持原陈旧写入断言通过。真实同时插入的跨连接竞争和多节点PostgreSQL在最终统一验收时核对；当前方法的竞争捕获代码不冒充该并发实测。
- 前端既有集中场景2、后端Admin模板与Transfer首Fact各1通过；types、定向TS/CSS与4个C#空白检查通过，Release零警告，资源compile4854。无新Fact/it。正式SDK包、本站浏览器、全量/语言旧失败与统一验收未闭，完整E041不关闭。
- 共享预览残项归既有共享预览范围：`client/editor/src/canvas/views/query.ts:149` 非活动项直接clone服务器HTML，未经过正文视图的被动过滤。初版恶意fixture有alert日志；精确区分父请求和专用正文请求后，本正文断言通过，不能据此宣称父行安全。后续对共享预览消费入口集中核查和修复，不让叶子代理越界扩写。

## 可视化模板的作者表达与执行契约（e60fc314之后）

- 新增独立 `templates/{name}.json`，正文是完整 `{"v":1,"blocks":[...]}` 区块树，表示完整页面的可视化主体。它不包含或转换任意Liquid源码。已有templates/*.liquid、layouts、parts与文章内容都保留原语义；JSON模板只在真实存在时进入候选，没有区块模板就不能伪造可视化编辑入口。
- 候选名优先于格式：先取最具体候选，再比较该名JSON/Liquid所处层；较高层先，同层JSON先。子主题Liquid可遮父主题JSON，用户JSON覆盖可遮主题Liquid。复用LayeredFileProvider.LayerOf及既有失效，不因新增格式改变候选钩子与Selected钩子。通用扁平文件提供者同名时JSON先。
- JSON模板必须明确v=1和blocks数组，每块有非空type、children如非null必须为数组；不接受空串、null、{}或null区块来悄悄清空模板。合法空blocks允许空模板。patterns/*.json沿旧规则，不把本契约强加到历史样板。
- ThemeRuntime内部读取/缓存严格模板树，与模板失效一起清缓存；先通过IBlockRenderer及实际页面BlockContexts渲染主体，再经系统文档外壳输出head/footer/CSP/主题资源与body class。正文里的core/post-content继续读取真实文章，并执行已实现的密码、more/nextpage、正文钩子与祖先递归门。先渲染主体保证动态区块资源在head输出前已排队。JSON不经过Liquid语法解析，区块文字中的Liquid语法保持字面值。
- JSON主题文件与已有可信Liquid/样板同属主题作者代码；公开区块编辑写入端点后续必须做能力授权/区块清洗/版本比较，不能借本执行路径开放无权限写入。本步骤仅扩展已有主题文件目录/验证和完整运行时，不宣称已有可视化模板API或跨实体保存队列。
- Root文件：TemplateResolver、TemplateValidator、ThemeRuntime.BlockTemplates及Invalidate、FluidPageRenderer、core/internal/block-document.liquid、ContentTemplates；Admin允许路径与现有路径帮助翻译同步；SDK旧模板文件范围XML同步，暂无新增SDK符号。先Release编译再派叶子测试。
- 集中场景复用ContentTemplatesTests：同站JSON自定义模板实际HTTP文章正文/版式/资源、子父格式优先、显式空树与非法树、版本化覆盖后缓存失效、Liquid字面值不执行；Admin TemplateEditor既有保存/还原Fact补JSON文件目录/校验/版本保存。无新Fact/it。仅受影响检查，整轮统一验收仍后置。
- 失效时替换文件查找、模板选路及JSON树缓存的字典快照，不仅Clear；否则失效前开始的GetOrAdd工厂可在Clear后把旧文件/旧路径放回共享缓存。独立集中步骤用明确阶段闸门复现旧加载在失效后才完成，并证明新请求仍用新源，不依赖sleep猜时序。既有整页缓存仍通过DatabaseCacheRevision提交标记刷新主题运行时及按代选键，不另造缓存旁路。
