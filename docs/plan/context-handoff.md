# NetPress 接续记录 · 2026-11-07 统一验收采集中

## 直接接续

- 当前分支 `week4-editor`，冻结产品提交 `76ced1f0a5f3cc81866467ceea125bc6e7d6907f`（B5）；本次只更新台账，没有产品/测试源码改动。
- **真实宿主全套仍在运行，exec session `69160`**。下次先轮询该句柄，不要重启全套。日志 `artifacts/editor-unified-acceptance-20261107/host-enabled-tests.log`，完成状态 `host-status.json`，TRX 在 `host-trx/`。
- 显式 `NETPRESS_E2E=1`、Release，53项；清除了 typography/editor section 过滤，原三排版子流程默认一起跑；spike已构建。首个旧 spike 拖把手定位超时已入账；结果仍不完整，不提前判全部失败或通过。
- 先收集完整宿主结果，再按根因整批返修。不要逐项发现后修改、反复跑已绿全套。发现阶段已冻结，不重开WordPress整轮采集。
- 其余执行句柄均已完成：`72956` .NET完整门禁、`67346` 模板验收；没有在跑的施工代理。两个Terra只读探查已结束。
- 当前权威状态：`docs/plan/editor-discovery-freeze.json` 的 `repairCheckpoint.unifiedAcceptance20261107`；人读入口 `45-editor-issue-audit.html#unified-acceptance` 和 `32-progress.html#editor-unified-acceptance-20261107`。

## 用户约束与总目标

- 持续完成所有仓库内总计划，自动接续、不设定时、不push，外部npm发布暂缓。总goal仍active；编辑器验收完成也不能替整个项目标complete。
- 整个模块集中发现并入账→冻结→整批修复→集中测试→归并失败返修；不新增Fact/it或测试文件，扩展既有综合场景。失败断言数不是新增产品问题数。
- 冻结45组，44组已实施待统一验收，1组未闭合E-002。包括功能/界面/交互/迁移差异，不是45个崩溃。
- 页面、内部按钮、交互/UI按WP对齐。仅两项批准例外：手机图片URL保留可用宽度；删除当前导航覆盖层返回原文章并保留模板引用。
- 每批维护本摘要。无主动压缩工具，不宣称手动压缩；系统压缩后按本页继续。
- 先读根agent.md。Root亲自做SDK/存储/查询/认证/主题/迁移/跨系统核心；独立只读Terra、叶子施工Sol high，均fork none按指定模型。

## 完整首轮门禁结果（不是全部验收通过）

证据根 `artifacts/editor-unified-acceptance-20261107/`，冻结HEAD在 `head.txt`。

- 前端冻结离线安装、常规lint、typecheck、完整build通过。`frontend-status.json`列7门禁。
- 编辑器155文件958项，941通过/17失败，8失败文件/5失败快照。NPUI32文件245项全过。
- 编辑器CSS lint 72错全在 `client/editor/src/media/native-waveform/player.css`；固定WP快照，后续应核对并严格限定规则例外，保留参考样式字节。
- 正常在线 `dotnet restore` 通过，**没关NuGetAudit**。指定10886代理端口未监听导致首次失败；清除当前子进程HTTP/HTTPS/ALL_PROXY并NO_PROXY=*后正常直连还原成功。未改仓库/全局代理。
- .NET完整Debug/Release构建均0警告0错误。各815项732通过/26失败/57跳过；两配置相同26项，不重复累计。57包含53宿主门控，不能算宿主通过。
- 整个集成项目11项都实际通过，包含PG5项；PG使用缓存postgres:17-alpine与自己的Testcontainers，未动用户参考站容器。
- 完整format12处IMPORTS（using顺序）。Release pack40个nupkg通过。
- `dotnet-status.json`、`dotnet-test-inventory.json`、`release-tests.log`/`debug-tests.log`与各配置TRX留存；TRX部分中文名称乱码，用纯文本日志的正确名称作人读清单。
- 独立模板 `eng/verify-template.ps1 -Configuration Release -PackagesDir artifacts/editor-unified-acceptance-20261107/packages -SkipPack -KeepTemp`通过：插件build/test/pack、PluginReference只导出契约、负例CS0234/CS0246及NP1005、主题生成。
- 模板临时目录 `C:/Users/DING/AppData/Local/Temp/netpress-template-981ee67f212c41ceb04e5f88376cba53`：Root校验绝对路径/本次证据后尝试删除，**自动审批拒绝，返回blocked by policy**。未绕过或再次尝试，目录保留；需在用户报告中如实说明。
- 独立SDK tarball消费者安装/ESM/类型/Vite真实共享模块边界通过；日志 `sdk-smoke.log`，证据 `artifacts/editor-sdk-release/smoke-d29df29685f84ebcaadbb7be8d84938d/`。没有对外发布。

## 已归并的返修范围（尚未改产品/测试源码）

- 前端：5快照布局/default变化；blocks-dom旧29样本全目录断言、post-terms旧94数量；slash新增候选、media新增音频、BlockTools转换新增引文；InserterLibrary most-used替代旧recent展示/分类scope、父外回退与拖拽需核实；image-bindings锁定循环、comments-form标题背景能力需核实；container-authoring默认5秒超时。
- 图片命令 `canvas/image-dimensions.ts`已有editable/lock.editing/blockEditingMode/绑定身份守卫。`editing-mode.ts`区段根自身返回default，不能凭断言认定守卫缺失；定点定位失败是lock还是templateLock。合法无变化命令返回true但不dispatch。
- .NET：2Architecture本地化+2CLI生成检查；12场景固定能力/清单/数量早期断言；7主题快照（shadow token/样式hash，single还含评论表单）；2核心HTML渲染场景；1媒体上传结果待核实。
- 12能力/清单场景：AudioPlaylist、BlockSharedAuthoring、SearchBlock、IconBlock、BlockImageEffects、BlockShadow、BlockSpacing、BlockDimensions、BlockLayout、BlockBindingEditor、CoreBlockDefinition（BlocksTests.cs）、BlocksApi。先核真实契约，不能全都盲改实际值。
- 资源提取：每语言289未知/4缺失，POT错误键CommentsBlock.。289中155有完整源码字面量（39文件），134可能动态拼接，**不能批量删除**。SourceScanner按契约仅取静态普通字面量；CSharpScanner/ScriptScanner无法完整提取条件/变量/模板拼接。Root决定修调用还是提取契约后再派叶子；不得加无运行意义的资源清单或宽松忽略。
- 本地化代表：CommentPartBlock.cs:108 拼接错误提取CommentsBlock.；AvatarBlock.cs:60、BreadcrumbsBlock.cs:179条件；DateWidgets.cs:73 switch及229月份硬中文；PostTimeToReadBlock.cs:28变量；FiniteBlock.cs:96插值；PlaylistBlock.cs:100翻译器命名。AudioPlaylistAssets.cs:16内部异常中文也触发架构门禁。
- CLI hooks.json与POT需要通过正式CLI重新生成，资源通过i18n compile生成SDK/UI/TS，不能手改生成文件。
- 完整宿主结果尚未收齐，暂不把这些失败分类算额外E编号。

## E-002仍待用户答复

已发异步选择：保留WP完整动效，首次可点击p95参考190.7ms/本站214.5ms；或严格100ms允许调整动画。20%方案82.5ms但路径漂移277.2px被拒绝。**无答复不等于同意，不改动画、不放宽100ms。** 证据 `artifacts/inserter-first-action/` run-dfd01f9fd5ad488e8e50a2761fdc2765。原基准Chromium153，本轮Chrome156，不冒称同环境性能复测。

## B5与后续总计划

B5三排版子流程分别开发检查通过，默认聚合首次留本轮；实际fitText画布645→270字号75→31，导航真实row/gap28px、日期/特色图/导航公私WXR三实体闭包等证据在机器索引 `b5BatchDevelopment` 和 `artifacts/editor-next-query-source/b5-*`。前端开发去重68/后端37不替本轮完整结果；无新增SDK API/语言键/迁移/Fact/it。

统一验收后对总计划核销：docs30缓存工人/跨库写引发重渲染待Root判断是否仍需优化；doc44当前候选完整用户门禁；doc42生态脚本等优先复用可靠证据。跨主机密钥恢复、生产长期读写压测、外部安全/公测、真机软键盘属于外部条件；不凭历史“未完成”字样扩出新任务。

## 工作区与执行

- 保护用户dirty `docs/plan/33-collaboration.html`；untracked AGENTS.md、CLAUDE.md、tmp/、client/npui/icons/wp-icons/__pycache__/不暂存、不删除。旧query_wxr_import_scene pending_init不干预。
- 先rg --files定位未知路径，别再猜文件名或把PowerShell通配符交给rg路径参数。
- 不并发.NET build/test共享产物；宿主全套运行期间不能改其运行资产。后续返修只复跑失败/受影响范围，新增证据才扩测。
- pnpm cwd client，filter @netpress/editor。MTP多个同类filter-method OR，不混用filter-class与filter-method导致0测试。
- 外部Git每命令先用proxy http://127.0.0.1:10886，不改global/remote。
