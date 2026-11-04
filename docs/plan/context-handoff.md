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

## 最近完成：图片非 px 尺寸与单位控件

上一批提交10e4d1b“对齐区块工具栏细部几何与真实输入状态”；本批提交见 git log。30/32/43 已更新，32锚点 image-units。用户33/AGENTS/CLAUDE仍不动。

- 主会话新增SDK BlockCss.Length(string?) + PublicAPI，Blocks/Transfer共用；前端schema/css-length.ts同契约。非负长度/%/auto及calc/min/max/clamp/var，上限512字符/16嵌套，安全语法、有限值和长度量纲。旧数字为px；只将整数px转换为HTML数字，非px原文保留。负字面值仍拒绝，不宣称支持任意CSS。
- ImageDimensionsControls保留另一轴表达式；字面值编辑保留单位，函数数字框空且该轴编辑转px。非px单位菜单当前单位/px，转换保留数值；原生step映射。字段使用明确label for，避免一个label包含input/select。image-html仅对非尺寸属性禁括号，尺寸走安全parser。
- 扩展既有后端2文件、前端4文件的综合场景；不新增碎测试。SDK核心由root完成并编译后才派叶子。POT已提取。
- 原生证据 image-batch-units-reference/batch-proof.json（18值），image-units-interaction-reference/proof.json（49状态）和units-proof.json（12状态）；前者单位编辑/重置/拖拽/保存重开，后者%/em切px与ArrowUp、undo、保存重开。原生负值也保存但浏览器忽略，留作后续取舍，不能当作已完成。

验证事实：

- 前端119文件900/900，workspace类型/sample-blocks、ESLint、Stylelint、build通过；Release全方案0警告0错误。后端定向28/28，前端定向142/142。
- Debug/Release各719通过、57环境门控跳过。日志 image-units-debug-tests.log / release-tests.log。全方案format仅新测试对象排版失败，修后该文件whitespace verify通过；E2E改动另format verify通过。既有工作区加载警告。
- 完整Chromium初跑52/53；ArrowUp之后立即Escape导致尚未同步第一段选区。测试增加实际第一段.npe-selected等待，定向1/1通过（image-units-e2e-repair.log）；仅重建测试项目BuildProjectReferences=false，0警告，产品hash未变。不要写成初跑53全绿。
- 宿主 image-units-live/freeze-005：complete=true、8内容、62阶段、181状态、185检查，exportPhase passed / export-checks.complete true八条 / result PASS。1440全流程、390代表流程，%真拖拽、单位/step、重置单次undo、保存重开、guest、CLI完整PM与字段对账。桌面%控件、390 calc侧栏、绑定calc访客截图已目检。
- 冻结 artifacts/image-units-freeze.json；最终frozen-after八项JS/CSS/Host/CLI/sample/source driver/copied driver/lifecycle全部unchanged。sample Events307 SHA 3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE。50522句柄已不存在，result PASS且无对应活动进程；Docker仅共享WP/MariaDB两容器。
- 前四次宿主脚本失败，均只修脚本：API省略size full的默认语义、width().locator('..')相对选择器、手机关闭侧栏聚焦canvas CtrlZ再重开、dirtySibling等待真实DOM选区和.npe-selected后End/type!/Backspace。每条失败采证后继续独立条目，不将pending当通过。完整数据断言未放宽，生产产物未改。

## 下一批入口

- Terra image_remaining_audit 正在只读集中核对图片剩余差异，优先原生负值/输入边界、原文存储与安全投影；不为凑问题制造改动。回报后root核实并决定是否补原生UI证据，未冻结范围前不实施。
- 总目标保持active，自动接续。hook默认统计191.79ns/50ns目标、inserter p95约214ms/100ms目标仍待；SQLite/DockerPG页面目录overfetch已在05ab2f5闭环，不重复标未做。
- 引用列表Enter曾全E2E偶发失败、独立通过，根因未确认；本批未复现不代表修复。

## 工具与验收经验

- pnpm工作区在client，用pnpm --dir client或client/editor。rg不展开Windows路径通配符，改rg目录 -g模式。
- MTP用dotnet test --solution NetPress.slnx；项目过滤放--后。不要在宿主/浏览器运行中重建served产物。
- 本地脚本JSON证据巨大，提取统计和小字段；截图每次一张，caret initial。录入前确认真实可编辑节点焦点、DOM selection和PM selection，不用wrapper.locator.press代表文字输入。
- 工具栏上一批：桌面浮动真实文字输入隐藏；两次不同mousemove恢复，折叠方向键保持输入态；手机/顶部仍显示。floating随block滚动；手机<=781停靠46高而按钮48；桌面顶部64高按钮32。手机URL宽度例外已明确。
- 触屏滚动用CDP touchStart/8moves/touchEnd；synthesizeScrollGesture静态页面也无效。不要重开JS重置scroll误诊。横滚从scrollLeft0直接正向，先反向触边可能锁外层链。
- 隔离原生fixture只读共享WP卷+tmpfs DB，网络ID与name分开所有权校验，不写共享参考站；关闭自身进程/容器。不要误删合法Testcontainers。
