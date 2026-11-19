> 当前B3已整批实施（2026-11-07）：E-005/E-013/E-019/E-023/E-041五组的产品代码及集中开发检查完成，首轮收集的失败均经分组返修和受影响复跑通过；当前36组待统一验收/9组未闭合。接续B4七组，再B5两组，完整门禁及宿主验收仍后置。机器b3BatchDevelopment保存初轮与复跑证据，后文为历史。

> 最新B2导航/查询整批已实施（2026-11-06），10前端文件151项、3条原后端Fact与开发门禁通过；当前31/14，下一批B3。SDK交互声明、默认覆盖层、专用布局/按钮预览与实际局部翻页同批闭环，完整产品验收仍待最终冻结；下方批次数值为历史。机器b2BatchDevelopment记录契约、原生来源与证据。

> 最新B1整批已实施（2026-11-06），17前端文件197项与3条后端综合场景及开发门禁通过；当前26/19，下一批B2。完整产品验收仍待整个修复冻结；下方旧批次数值为历史。详细记录见机器b1BatchDevelopment。

# 六类同根作者能力修复清单（2026-11-06）

本表是 E-039 冻结问题的实施映射，不重新开启全模块发现。原始发现与最终验收仍以 `45-editor-issue-audit.html` 和 `editor-discovery-freeze.json` 为准。先列全本批问题，再集中修改；开发只检查受影响路径，整轮冻结后统一跑完整门禁和真实页面验收。

| 块 | 已确认的缺口及修复范围 | 保留的边界 |
| --- | --- | --- |
| list-item | 渐变、四项边框和默认控件提示未完整投影；公共导入只留文字，导出删除整个 class，丢失作者样式。接通 li 外壳和标准 WP 样式注释。 | 行内富文本继续经可信渲染器清洗；保留子列表身份与顺序。原生全局边框 selector 的嵌套限制留主题层 E-037，不据此禁用作者行内边框。 |
| buttons | 八项排版、背景/渐变、边框、padding 和上下 margin 声明缺失；公共迁移只保 layout/gap/align。补齐外壳样式和注释。 | 不开放文字颜色；保留已有 flex 布局与双轴 buttonGap，不增加重复的通用布局或 blockGap 控件。 |
| video | 四边 margin/padding 缺失；公共迁移只保媒体属性。补齐 figure 外壳的间距与标准注释。 | 不开放无原生依据的颜色、排版、边框；保留视频属性、轨道、封面及说明。 |
| embed | 四边 margin 缺失；公共迁移忽略外壳间距。保存可编辑 URL/provider 和标准外壳。 | 不固化提供者远程 HTML，不新增 padding/排版/颜色/边框。 |
| site-title | 渐变、边框、竖排和默认控件提示缺失。复用已有动态标题与文本迁移。 | 动态自闭合保存，不把当前站点名称写成静态正文。 |
| site-tagline | 渐变、边框、竖排和默认控件提示缺失。复用已有动态副标题与文本迁移。 | 动态自闭合保存；不新增原生没有的 link 颜色目标。 |

共同修正：六类块均支持 anchor，补齐前四类遗漏的声明。WP spacing 的默认提示缺键仍回落为可见，现有“只取 true 列表”会把缺键误判为收起。原生 blockGap 同时存在数组和带 sides 的对象两种声明，manifest 需要兼容数组并保持旧 bool C# 属性兼容；竖排需要兼容 `__experimentalWritingMode` 别名，显式普通名称优先。边框未提供默认提示不自动展开；不把间距的缺省规则套到其他类别。

依据：`artifacts/editor-next-query-source/native-shared-supports.json`；原生缓存 `artifacts/wp-source/wp-includes/js/dist/block-editor.js` 中 DimensionsPanel 默认值及 94441 附近调用。参考数据已在冻结发现阶段采集；本批源码检查不冒充新的真实浏览器验收。

集中开发检查范围：六类后备/REST 能力、控件默认显示、真实样式修改与历史、li/figure/动态标题作用目标、保存重开、四种公私有及 CSS 权限迁移。完整前端、正式资源、Debug/Release 全门禁、真实宿主/主题/窄屏统一留整轮修复冻结后。

状态：本批已实施并通过开发检查，仍待整轮统一验收。复用原有集中场景，5 个前端文件 38 项、后端 3 个场景通过；类型、5 个 TS 定向 lint、7 个 C# 空白验证及相关 Release 编译通过。未新增测试类或 it/Fact。

集中检查捕获并修复视频/嵌入画布根样式与锚点遗漏、嵌入仅 URL 变化才渲染造成外观不更新，以及站点标题相对字号重复计算。jsdom 的四边 CSS 重排已独立复现：测试保留每边作者值和原始 CSS 的严格断言，参考元素仅用于隔离模拟器 CSSOM 缺陷，不作为真实浏览器四边几何验收。

本批检查点：`artifacts/editor-next-query-source/root-authoring-development-checkpoint.json`。E-039 其他块/父子控制与 E-037 主题继承仍未完成，15 组待统一验、30 组未完保持不变。
# B1 固定批次施工契约（2026-11-06）

当前固定B1余E007/E008/E011/E012/E014/E015/E026/E029/E042；E031/E032已核销待统一验。复用45台账原生证据，产品改动集中完后再集中场景检查，不每个小控件重开参考站/完整门禁。Root保留BlockPanel中央接线、C#与迁移、元数据和语言单写者。

- E012：`footerRowCount`为末尾tfoot行数（0–1000，按实际总行数和单头行夹取），支持多页脚行；原rows扁平数组继续兼容，`hasHeader`旧义不变。`hasFixedLayout`存布尔值，旧缺省false保持旧自动列宽，新建表格入口显式true对应原生；原生HTML/WXR未声明时按native true导入。Renderer分别thead/tbody/tfoot，rowspan不得跨分组，footer内部可跨行；fixed class+table-layout实际生效。已有stripes词条与后备styles复用，补有效作者入口，不造新样式名。
- 前端table各处（JSON codec、HTML原文、粘贴、行列键盘/命令）须一致：新增footer附空行，关闭移除所有footer（undo完整恢复）；在footer内增删行同步count，最后一格Tab/Enter增footer行；整表新增行放body末端；列变更覆盖所有分组；跨头/体/脚合并拒绝，footer内合并允许且受边界约束。画布保持既有PM表格结构，用行装饰/类表现footer；公开HTML及访客必须真实tfoot。预览不进入存储。
- E014：`isStackedOnMobile`default true；false加is-not-stacked-on-mobile并实际不堆叠，column.verticalAlign=top/center/bottom/stretch仅单栏控制，width接受px/%/em/rem/vw/vh。数量1–6调用现有applyColumnsPreset，减少时内容并入最后保留栏，保锁/绑定/ID与父属性，全部一次事务可撤销。原生设置/字号词条优先复用；新词条统一由Root收集。
- E015：buttons共享声明layout=true，沿现有LayoutPanel flex方向与可选换行控件；不把布局暴露为generic JSON。E029：共享BackgroundImageRow允许Group，保现有图像选择/尺寸/焦点/固定/重复及全部安全规则，不用另一种JSON输入替代。
- E007：按缓存官方recreateWithRecommendedBlocks创建外group（保外观/原style但剥duotone，gap=1em，flex nowrap/top），可选avatar（size，radius0，原duotone）、内group（selfStretch fill，flexSize null，gap0，vertical flex/stretch），可选byline paragraph(.5em/textAlign)、author-name(1em/isLink/linkTarget/textAlign)、showBio时biography(.7em/textAlign)。按可用定义过滤，单次原位置替换、保父锁、不能绑定或只读时写，所有新ID，原未知外观/metadata依既有转换规则保留；不以单向转换作者姓名代替重新创建。
- E008：侧栏显示实际样板名及有权限时编辑原文，排除generic数字ref；保按原位置+id+ref迟到守卫。分离先原生“拆分区块样板？”确认，取消不读写正文/不分离，确认才read并单次替换；失败留可重试提示。编辑权限用真实pattern条目/宿主能力，不由可用服务推断。工具栏/侧栏公用同一确认与分离动作，重用既有read/commands/history。
- E011裁剪、E026特色图与E042附加媒体按45原定义继续Root核心接线；未完成不提前关闭B1。所有叶子不得改其它文件/契约或独立扩大范围；行为测试集中到Root声明B1代码冻结后执行，开发期间仅必要编译/类型检查。
