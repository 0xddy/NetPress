# NetPress 接续记录 · 2026-11-07 宿主集中返修与最终门禁

## 当前入口（本批已收口）

- 分支 week4-editor，HEAD 10106c195882313aadb04334d2b610ae7ab61d51（第一组返修已提交）。第二组提交标题为“fix(editor): 集中修复宿主交互与布局继承”，所在提交以当前git log为准。保护用户 dirty docs/plan/33-collaboration.html；AGENTS.md、CLAUDE.md、tmp/、icons __pycache__ 不碰。
- **没有运行中的门禁。** 原91713已结束：完整format退出0、Release/Debug整体构建0警告、40个包打包成功；每配置完整815项757过/1败/57跳过，同一导航旧CSS断言集中修正后两配置各1项通过（session55543已结束，final-container-status.json五项均0，含唯一后改文件format）。合并核销758过/0未解决/57跳过，不称同一次全绿815。不要重启全套。
- 原53宿主首验43过10败。第二组12项（10原失败+2受影响）10过2败；两条长场景集中采集后又核实原按钮未输入、最常用默认偏好、默认flex gap压过主题逐轴间距等尾部问题。修后 **host-tail-final.log 两项全过、0跳过**。原10均已核销；不是重新同轮跑53全绿，不混淆证据。
- **最终编辑器全量155文件958项通过** final-editor-tests.log。第二组UI 6文件44项过；gap影响3文件40项过；后端BlockLayout/CoreRenderer/ThemeSnapshot 13项过。类型/lint/完整运行资产/原型构建均过，最终.NET门禁及失败范围复验均已收齐。
- machine、30/32/45与本摘要已更新：44组已实施范围通过验收、0组待统一验收、E-002未闭合，整体productAcceptance仍false。保留原45冻结定义与原始失败证据，E-001当前同一场景和可复现分支通过，不声称追溯还原历史缺失的事务trace。后续只处理下方两项指标取舍和外部条件，不能为“下一批”重开已完成发现或同基准。

## 用户范围与执行方法

连续完成全部仓库内总计划、自动下一批，不定时、不push，外部npm发布暂缓。整模块发现入账→冻结→整批修复→集中测试→归并失败，不能逐按钮重开WP或重复已绿全套。无新增Fact/it或测试文件，只扩既有综合场景。冻结45组是功能/UI/交互/迁移对齐组，非45次崩溃；当前44已实施范围通过验收、E-002未闭合。环境无主动压缩工具，维护本摘要，不宣称手动压缩。

两项批准例外：手机图片URL保可用宽度；删当前导航覆盖层返回原文章保引用。E-002异步优先级未答：原生p95 190.7ms/本站214.5ms；20%动画82.5ms但漂移277.2px被拒。无答复不改动画、不放宽100ms。原测Chromium153，现Chrome156，不能冒称同环境复测。

## 第二组实际修改与证据

- App.tsx去掉footer的compact JSX gate；现有CSS在<=781px隐藏、782px显示，与固定WP源码一致。手机宿主全过。
- DropdownMenu MenuContent不再以分组index为key，改首命令身份。canCreateNote因rename/visibility弹窗暂时去掉前置批注组时，来源菜单节点不再替换，Modal cleanup能回同节点；扩原Popover综合场景，无新it。两个真实回焦宿主全过。不改Modal，不重复加Canvas已有modal guard。
- EditorBlocks/Plugin/Interaction三个插入helper关闭面板后先验证E-035要求的顶部toggle聚焦，再显式Focus正文。此前Tab实际在header、表格四格全空，非table算法故障。原按钮输入后即时校验文字，不能靠造默认attrs掩盖未输入。
- Spike默认200块保持裸画布，仅tools=1创建store挂生产BlockTools，把手用.npe-wbt__drag真物理拖动。200块<50ms与拖动同批都过。未改内核移动交易迎合测试。
- 过期断言：样式菜单按语义父组；/引有引用和引文，继续/引用唯一选择；变换严格8项；表格说明在figure/table+figcaption，不是table/caption。偏好默认不显示最常用；通过真实偏好设置开启后验证分隔符在最常用中。
- HTML原Fact底部6个独立子流程统一收集异常，Quote缺imageId显式依赖失败；清理额外页面先ToArray避免枚举时关闭集合。末次两个完整长场景全部通过，含六子流程/保存重开/访客。
- **实际渲染修复**：BlockLayout.cs与schema/layout.ts的flex默认gap用独立:where零权重规则，作者显式gap仍正常权重；signature默认追加inherited，避免同值作者/默认CSS去重冲突。全局应用按钮48px轴间距不再被默认8px覆盖。只更新buttons/navigation两份DOM快照的临时类名，无正文变化；7份后端主题快照未变，13后端实际过。
- 临时E2EFlow探针已完全移除，artifact JS/轨迹留作证据，不提交。

关键日志都在 artifacts/editor-unified-acceptance-20261107：host-repair-cohort.log(12/10/2)、host-tail-tests.log(两场景收集失败，六独立子流程仅按钮gap失败)、host-tail-final.log(2/2/0)、host-batch-frontend.log(44)、host-gap-frontend-final.log(40)、host-gap-content.log(13)、final-editor-tests.log(958)。host-gap-frontend.log初轮2快照失败，审核后只更新临时类名，再3文件40全过；不要把初轮失败混到最终结果。

## 第一组保留事实

10106c19已核销原17前端、26.NET失败（完整首验每配置815：732/26/57，同26不能双计）。资源5102：真实共享JSON标签141(92core+49social)，正确惰性与复数调用、拒绝拼接参数部分前缀，删10确实弃用键补3实际缺键。DateWidgets中文月单位、按钮默认flex与作者不回写均已修；7后端主题快照审阅过。文件块缺失下载文字应空，不造默认值；PostTimeToRead Words/Characters必须实际字面量TranslatePlural而非动态key+Mark。

第一组Release全解0警告；原12 IMPORTS已按精确名单修复并逐文件verify过，最终全format及后改文件verify均退出0（有workspace加载警告文本，未报告格式错误）。40nupkg与模板正反依赖消费者首验已过；SDK资源更新后真实tarball消费者 smoke-5af54095a036474a9b8162556cc884d9 过，未发布。第一组细证据见machine.groupedRepairOne及原repair-*.log，无需重载整轮历史。

## 总计划核销（只读Terra已核）

- 30-roadmap:44所述缓存工人空闲命中、任务后和PG跨库写后重渲染已有32-progress:549–553双库实测证据。首次历史未命中事务无记录，不称追因完成，也不能当作尚未开发而再启动一轮。
- 42生态仓库演示已验收；npm用户暂缓、真机软键盘待外部验收。阶段9跨机密钥恢复、生产长期压测、外部安全和公测属外部条件。
- 44候选的仓库门禁本轮可复用；实际候选版本/负责人/目标环境由发布方给定，不编造完成。
- 30:88与32:411–416的钩子目标冲突已实测：默认逐处理器完整统计191.79ns、关闭统计10.58ns；光五对时间戳读取163–165ns。不要再把它当“未实现”或重跑同基准替代决策。用户未授权取消默认统计/放宽目标。本轮已异步询问保留完整统计接受当前耗时，或坚持50ns改采样计时；尚未收到答复。

## 执行约定与保护

先读agent.md。Root负责核心/SDK/查询/认证/主题/迁移；独立只读Terra、叶子Sol high，fork none显式模型。当前新子任务均完成；旧query_wxr_import_scene pending_init不干预。pnpm cwd client/filter @netpress/editor。MTP同类filter OR，不混class/method；完整类名命名空间含NetPress.Contents.Tests。先rg --files找真实路径，勿猜路径或PowerShell通配符传rg。命令切cwd时证据用绝对路径，避免误读client/artifacts。

外部Git逐命令先proxy http://127.0.0.1:10886，不改global/remote。Temp模板消费者 C:/Users/DING/AppData/Local/Temp/netpress-template-981ee67f212c41ceb04e5f88376cba53 先前清理被自动审批blocked by policy，已向用户报告，保留，不绕过重试。
