# NetPress 接续记录 · 2026-11-07 B5收尾

## 用户约束

- 持续完成仓库内总计划，自动接续；不设定时、不 push，npm 正式发布暂缓。
- 全模块集中发现并冻结→整批实施→集中测试→归并失败后返修；不逐按钮重开WordPress，不重复成功全套。
- 页面、内部按钮、交互和UI按WP核对。已授权例外仅两项：手机图片URL保留可用宽度；删除当前导航覆盖层返回原文章并保留模板引用。
- 每批整理此摘要。环境没有主动压缩工具，不宣称已手动压缩；系统压缩后按本页继续。

## 当前状态

- 分支 `week4-editor`；B5提交标题 `feat(editor): 补齐共享样式和真实排版链路`，实际hash以 `git log -1` 为准。此前 B4 `4d484632`、B3 `b611a475`、B2 `bd6d2292`、B1 `33f609e7`。
- 冻结45组：**44组已实施待统一验收，1组未闭合 E-002**。包含原生功能/界面/交互/迁移差异，不是45个崩溃或整个项目剩余数。
- B5 E-037/E-039已核销；下一步是整轮统一验收，E-002优先级答复仍待。不要重新开始发现或编造新的基础批次。
- 当前机器状态看 `docs/plan/editor-discovery-freeze.json` 的 repairCheckpoint/currentRepairProgress、executionBatches、executionReview20261107、b5BatchDevelopment。原始发现定义、覆盖及证据不改。
- 用户改动须保护：`docs/plan/33-collaboration.html`；未跟踪 AGENTS.md、CLAUDE.md、tmp/、client/npui/icons/wp-icons/__pycache__/。本批不暂存、不删除这些路径。
- Root负责核心/SDK/存储/查询/认证/主题/迁移；按agent.md独立只读用Terra，独立施工用Sol high，fork none。B5两个Sol均已用满两轮返修并交回，剩余由Root实施，当前无在跑施工。
- 旧 `query_wxr_import_scene` pending_init 不干预。当前无exec/test句柄。总goal保持active；本批完成不等于总目标完成。

## E-002待答复

已发异步问题：保留WP完整动效时，冻结参考首次可点击p95约191ms、本站215ms；sub100ms方案路径漂移277.2px。选项为“保留WP动效，以原生对齐为准”或“严格100ms，允许调整动效”。没有答复不等于同意，未放宽100ms要求或改变动效。
证据 `artifacts/inserter-first-action/{probe.cjs,analyze.cjs}`，run-dfd01f9fd5ad488e8e50a2761fdc2765。原基准Chromium153、200段落、每组21次；本批浏览器Chrome156，未重测性能或宣称同环境比较。

## B5实际交付

- 复用冻结30行219项；当前107个实际Core登记中声明219/219，原六缺口全部补齐：日期边框/渐变、特色图片padding/margin、导航gap/align。登记数不等于原生metadata数量。
- 日期和导航父块沿共享样式迁移，保PHP日期/默认自闭合和未知元数据；特色图片/导航公有出口保wide/full。
- 主题增加三块真实选择器、文字流安全校验与nested typography；显式flat值（包括null）优先；导航主题gap只作内层默认，局部作者值优先。
- 导航画布根/列表有canonical类；隐含supports.align接入真实工具栏，none清除；侧栏菜单卡片CSS限定button，避免同名样式串入画布。浏览器核display:flex、row、同排和实际28px距离。
- 行缩进移除重复关联标签；尺寸重置后aria-disabled菜单项保留焦点，Escape可关闭并返回开关。
- 适应文本修复真实测量/应用：测量暂用pre保显式换行与空白，避免折行误判900px；原生未绑定NodeView忽略fitText临时style记录，测量不回写作者内容；ResizeObserver最终尺寸相同不反复测量。画布645→270px时字号75→31px，访客1440/640两视口真实通过。
- B4通用metadata补全会复活专用post叶出口已删/重建的netpressPost，已修复。无关vendor保留。
- 原综合场景的旧表格footerRowCount/hasFixedLayout和CSS背景简写、主题条件/链接选择器预期集中校正。完整正文含实时embed会绕过父缓存，另测静态子树命中及样式恢复。
- WXR同站四组合带文章/导航/目标页三实体闭包，独立来源避免幂等跳过。片段不含附件，明确通过SDK恢复媒体上下文核动态特色图访客，不冒充附件完整迁移。
- 三动态块没登记customCss，该未知惰性属性按数据保留；实际CSS权限由旧容器四组合场景验证。特色图横向外边距保已有受限auto居中，核外壳保存声明；padding和纵向margin核计算值。
- 无新增SDK API、语言键、迁移、Fact/it或测试文件。实际测量字号仅临时DOM/状态，不存正文/历史。

## 通过的开发检查（不是最终全验）

- 前端去重10文件68项核销，首轮50项48过2败，分组修复后受影响复查通过；没有一次次重跑全套。
- 主要日志均在 `artifacts/editor-next-query-source/`：b5-collected-frontend.log、b5-affected-frontend-fixed.log、b5-controls-tail-closeout.log、b5-final-fit-regression.log（3文件13项）、b5-binding-view-affected.log（7项）。
- 后端去重37项：首轮34过3败，三个失败各受影响核销。最终 b5-backend-final-collected.log（完整容器/三目标/迁移Fact1过）、b5-final-typography-backend.log（2过）；主题失败在b5-backend-tail-closeout.log中通过，post迁移失败在b5-grouped-backend-repair.log中通过。
- `b5-backend-tail-check.log`曾混用filter-class与filter-method导致零测试，未算通过；已用同类filter-method重跑有效范围。
- 原一个E2E Fact聚合三个独立流程，默认全跑；`NETPRESS_E2E_TYPOGRAPHY_SECTION=original,paragraph-native,theme-blocks`可选失败子流程，不接受未知值或零场景。
- original流程在b5-grouped-host-repair.log中明确通过（当时其余两流程失败，不冒称整个Fact通过）；native最终b5-final-native-browser.log 1/1过；theme最终b5-final-theme-browser.log 1/1过。三流程尚未在最终整轮一起重跑，此项留统一验收。
- 新主题截图 `artifacts/block-typography/run-8110d78bc77143db817d265d458b7722/`；native最终截图 run-212ab53f25354569826423e362f2ba26。之后仅增加截图滚到fit段落，不重跑已过业务补图。
- b5-final-types-verified.log、b5-final-lint-verified.log（12TS）、b5-navigation-css-lint.log（1CSS）、b5-final-format-verified.log（11C#）通过。format有通用工作区加载警告；实际Release构建零警告。
- 最新宿主/CLI/E2E Release：b5-navigation-css-host-build.log；Content及资源副本：b5-final-core-resource-build.log。实际运行资产 b5-navigation-css-assets.log 构建通过，不等于独立SDK包验收。
- 完整状态/复查记录：b5-developer-closeout.json、b5-collected-failure-review.json；声明前后：b5-effective-core-supports*.json、b5-frozen-support-reconciliation*.json、b5-support-source-manifest*.json。before不覆盖，after保最新编译源hash。

## 下一步直接执行

1. B5闭环后进入一次整轮Debug/Release、全前端、format/架构/资源门禁、正式资产及SDK独立插件包验收，集中记录全部失败，再一并修；不要重新逐个发现。
2. 集中宿主/主题/窄屏/原生导入/保存重开与访问权限验收。复用可靠旧证据，当前三新增E2E流程需在整轮默认模式一起核对。
3. E-002待用户优先级，不默认为同意；可独立完成的统一检查及其他仓库总计划继续。npm发布暂缓，不push。
4. 每批更新计划和本摘要、中文提交；总目标未完成不得标goal complete。

## 执行注意

- 外部Git每命令先用代理 http://127.0.0.1:10886，不改全局或remote。
- 无并发.NET build/test共享产物；先核心编译，再叶子/集中检查。pnpm在client运行，editor过滤名@netpress/editor；eslint路径从client用editor/src/…。
- MTP用 --filter-class 或同类多个 --filter-method（OR），不同类过滤器是AND，不能混用再把零项算通过。
- Root必须先rg --files定位真实路径，不把PowerShell通配符传给rg文件参数；不要重复猜错路径。
- Host assets曾漏ATL；标准在线restore受NU1900阻断。B4仅逐命令 -p:NuGetAudit=false 用缓存restore后重建；没有改repo/global配置。当前build --no-restore。正常在线NuGet漏洞审核仍未验证，留最终门禁。
- B4详细证据仍在机器台账b4BatchDevelopment。E001确定性DOM折叠Text光标/旧NodeSelection分支已修且真实引用8子流程通过；历史确切一次性现场trace不完整，勿夸大。
