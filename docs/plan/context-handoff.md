# 批次接续记录

更新时间：2026-11-04。先读根目录 agent.md；实际分支和进度以 Git 为准。

## 持续约束

- 自动按批推进所有仓库内剩余计划，goal 保持 active，不建定时任务、不等待用户提醒。先集中发现一组有证据的问题，统一实施，冻结后完整门禁；返修只复跑失败和受影响检查。
- 每批收尾更新本摘要再继续。当前没有主动压缩工具，不宣称手动压缩；系统压缩后照摘要接续。
- 对照真实 WordPress 页面、交互、内部按钮。外部 npm 发布暂缓；真机/生产条件单列。
- 用户明确选择：手机图片链接展开面板保留可用宽度，其余样式和交互对齐。本站 390px 下 popup374 / URL280；不复制原生118/24异常，不再询问。
- 分支 week4-editor。用户修改 docs/plan/33-collaboration.html、未跟踪 AGENTS.md、CLAUDE.md 不得暂存或覆盖。
- artifacts 清理已授权，但先前路径核对后的删除被自动审批拒绝；已告知，不重试绕过。
- 核心由主会话实施；只读 Terra、叶子 Sol high，显式 model、fork none，按 agent.md。外部 Git 逐命令代理 http://127.0.0.1:10886，不推送/发布。
- 浏览器和宿主验收期间不构建 served 资产；截图必须 caret:'initial'，默认隐藏光标会改 contenteditable 并触发 PM 重解析。

## 最近完成：图片输入边界与原文保留

上一批d97304f9“补齐图片非像素尺寸与单位交互的跨管线支持”；当前批次提交见git log。30/32/43已更新，32锚点image-input-boundary。所有测试代理与宿主均结束，无活动写者。

- 原生 image-input-boundary-reference/proof.json：8组57状态，3次REST/reload全等，completed/allCasesFinished true、errors0、browserClosed true。14580已结束0；仅共享WP/MariaDB仍运行。负原文保留，改另一轴不清；输入-20%时原文-20%，Tab归0%；20PX改height保留，宽ArrowUp为21px；2e2px显示200、步进201px；零/小数/清空已核对。
- root修SDK BlockCss.Length与JS cssLength：有符号安全长度字符串合法（含-0），不改旧负number拒绝；512/16层、有限值、单位/函数/量纲校验和资源声明拒绝保持。浏览器决定特定属性能否应用负值。cssLengthInput仅UI单位小写；原attrs直到该轴编辑才规范化。ImageDimensionsControls输入时不clamp，onBlur负数归0。
- 源码/复制补漏：schema/dimensions.ts从单个安全原始width/height声明读取，重复声明仍CSSOM级联，严格源码入口拒重复。schema.ts image toDOM在惰性template文档造img，setAttribute保存安全style原文，避开PM cssText剔除负宽高和改单位。综合测试包含copied.outerHTML→DOMParser完整attrs和图注回读。
- 宿主发现普通画布负width+height120呈160×120而原生/绑定/guest645×120。root ImageView.checked保留MediaInfo，img HTML尺寸优先作者整数px，再fallback所选variant/媒体固有尺寸；不回写作者PM。verify/pick同步info、旧media响应id guard保持。负HTML数字值不生成。
- Transfer既有整数px入站规范化保持：20PX/0px→数字20/0，与站内编辑另一轴保留原文区分。负字符串、+20px、2e2px原文保留。扩展既有综合测试，不新增碎文件；POT已重提。

验证：

- 后端定向5+23通过、Release0警告；前端主要三文件131/131。全前端899/900，唯一image DOM快照仅style空白变化，更新一条后1/1定向通过。未写成一次全绿。workspace类型/sampleblocks、Stylelint、产品ESLint、client build通过。
- Debug/Release全套各719通过57门控跳过，52245结束0；全方案format39382结束0，有既有工作区加载警告。最终C#未再变。日志image-input-{debug-tests,release-tests,format}.log。
- 完整Chromium80992结束0，53/53、6m50s。随后ImageView返修：views.image+image-bindings 47/47，typecheck/ESLint过；重建client与Release全方案0警告（11282结束0）；两配置I18nExtractTests各2项过。最终图片落地页流程定向1/1（95628结束0，image-input-e2e-layout.log，33.9s），不把最终hash宣称又跑全53。
- 最终宿主 image-input-boundary-live/freeze-003：6内容、25阶段、67状态、99检查、errors0，complete true、exportPhase passed、export-checks complete true六条、result PASS。26136结束0。1440全部、390负输入代表；保存/reload/guest/CLI完整PMfields，10项freeze前后hash全部unchanged。已目检plain-negative-height120、plain-percent-mobile-negative-input、bound-negative-percent-final-guest。没有对应活动宿主/Node进程，Docker仅共享两容器。
- 权威冻结 artifacts/image-input-final-freeze.json：JS C81871FF98B7C4C2C68694CF69EC145B8BA0B64DBB9850531CD3B694C8E9BFD2；CSS CECBBF51A5C73CDC49E5D217580B052CD7DD59FB96BA0C550BD340D12DD607C6；Host073C5D3953001ADFBC7B18255B46B898FB2A761BF4AB885DE2127F88D2AD23DC；CLI5D3AA979AC3A00E69EBD444A6BA17FCECEFA41CEF3D44C5CA43A701946D17448。sample Events307 SHA3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE。
- QA首轮60983/freeze001结束1，三处脚本错：百分比expected漏/100、20PX的像素检查需/i、列表row查得过早（改waitFor visible/close hidden）。第二轮54645/freeze002结束1，5条完整/CLI通过，唯一普通负尺寸布局是上述真实产品问题。两轮失败证据保留，未放宽geometry或正文断言。最终第三轮全通过。

## 下一批：连续修改与撤销边界，先同等起点补证

- 原生8组中：height120→widthArrowUp一次undo回原width+auto；0→8→菜单重置一次undo直接回0。本站最终QA中前者相同；后者第一次回8px/无height，第二次回0px/auto。
- 不急改全局history：原生probe先resetBlocks种子未初始保存，本站先保存重开；下一批必须两站都初始保存重开后，通过真实UI操作，核对短/长输入间隔和重置单项/全部、undo/redo、negative输入→延迟blur的分组。原生seed只用于建立独立内容，操作与保存全部UI，不用dispatch伪造对齐。
- 静态：canvas/create.ts:407 history newGroupDelay500；ImageDimensionsControls.apply与setImageDimensions reset前后closeHistory；既有BlockPanel测试明确单项重置独立撤销。Terra未定位原生持久history边界，不能只凭500ms说根因。下一步root先定证据范围，Sol准备独立原生/本站脚本，确认差异后统一修。
- 其他仓库项：hook默认统计191.79ns/50ns目标（五对时钟本身~164ns）；inserter首次命中p95 214.5ms/100ms，WP190.7ms，短位移82.5ms但偏离原动效277px。旧证据已完整，不重复盲测或为了数字破坏已要求的UI/诊断。SQLite/DockerPG页面目录overfetch已05ab2f5完成。引用列表Enter曾偶发失败根因未确认。
- goal保持active，按批自动接续；用户npm发布暂缓/真机外部条件不变。无主动压缩工具，保存本摘要后继续。

## 工具与验收经验

- pnpm工作区在client，用pnpm --dir client或client/editor。Windows rg路径不支持shell通配符，使用rg具体目录 -g模式；先rg --files找路径。
- MTP dotnet test --solution NetPress.slnx；定向 --project ... -- --filter-class '*Class' 或 --filter-method '*中文方法*'。本批两次最终build均0警告。浏览器/宿主运行期间不得构建served资产；只读/源码修改需重新冻结并复验受影响范围。
- 巨大JSON先提统计/小字段；截图每次一张且caret initial，默认隐藏光标会改contenteditable。录入前确认真实可编辑焦点、DOM selection与PM selection，不用wrapper.press冒充输入。
- QA dirtySibling先等待p.npe-selected和DOM选区，再End/type!/Backspace恢复内容触发dirty，保存前后完整树对账；手机undo需关闭侧栏聚焦canvas CtrlZ，再重开样式页。零尺寸图通过列表选中，img加载等attached+naturalWidth，不等visible。
- 负style可能被CSSOM丢弃，但原始HTML/PM必须保留；geometry不能拿负值代入计算，必须核对HTML自然尺寸和有效另一轴。当前QA十项hash还含run/README，运行中这些也不能改。
- 工具栏已10e4d1b完成：桌面浮动输入隐藏、两次不同mousemove恢复，折叠方向键保持输入态；手机/顶部保持。手机<=781停靠46高按钮48，桌面顶部64高按钮32。手机URL宽度例外已明确不再问。
- 触屏scroll用CDP touchStart/8moves/touchEnd；synthesizeScrollGesture静态DOM也无效。避免反向触边后滚轮锁外层链，不重开JS重置scroll误诊。
- 原生fixture共享WP卷只读+独立tmpfs DB，网络ID/name分开核对、只清自身容器。不要误删合法Testcontainers。
