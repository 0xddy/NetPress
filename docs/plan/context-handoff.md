# NetPress 接续记录

## 最新结果：NP016 / WP022均结束（2026-11-05，优先于下方历史）

- **当前无活动QA**：NP016 session67507、WP022 session33005均exit0，109/141状态，0pageerrors，22/15冻结文件未变，context/browser/宿主/私有容器网络均清理。不要再poll旧handle。
- WP022 layout四残组orientation/wrap、URL/newwindow、width-preset-end、save-roundtrip全部observed，原生layout当前所选范围无需补采。E015已登记本站buttons方向/换行设置入口缺口；不泛称渲染不支持。
- 两站structure nested-selection、move up/down+undo、lock move/remove+unlock完成。NP组合已实操成功并undo，解除组入口待核；其余duplicate/delete/rename/visibility/save菜单regex漏快捷键前空格。WP组合真实菜单名称待核。structure代理首轮返修进行中，仅其cjs/README可写。
- WP022视频播放/暂停、替换库取消、说明、六选项、海报三动作、字幕四动作完成。循环+海报保存原断言false只因poster键顺序；root已wx写video-evidence-review-022.json：源summary hash、canonical全值相同（仅排WPclientId/originalContent）、validity true、API raw content相同、draft/loop/poster完整。**不重跑WP视频保存或任何已证动作**。
- NP016视频播放/暂停、说明、预加载完成；五开关必须真实祖先label点击（input被track遮挡），toolbar操作前重聚焦避免sidebar导致toolbar消失，海报确认限定实际picker对话框（全页2同名）。video代理首轮返修进行中，仅其cjs/README可写；canonical排序对象键但不删其他字段。
- 两站embed-form本机不支持地址输入/提交完成；该fixture的更换网址/响应式条件不可达，不重复采同状态寻按钮。真实提供商成功/取消/修改/响应式仍未验，不判功能缺失。
- 拟下一NP017：video仅replace/options除preload/poster/tracks/save；structure仅duplicate/delete/rename/visibility/save。WP023仅structure同五组+group。先root审设施，再新的WorkName合并采，现未启动。
- reuse_shared_evidence探查未能核定逐例/冻结对应，不据其报告关闭S。root进一步确认最新完整log52/53+定向1/1，tests最后变动d97304f9，freeze002/003 JS/CSS不同；当时最终视觉重建和日志关系需继续核对。E001保持，不重测。
- native_gaps_remaining只读核评论/上一篇下一篇/read-more源码：已有评论模板不等于专用块；查询分页/空结果本就已登记。报告待root核，不关闭G表。
- 32/45已更新本轮范围和E015，产品/tests未变，未跑全门禁。文档尚未提交；保持33/AGENTS/CLAUDE。

## 历史启动记录：NP016 / WP022

- NP015 session61126、WP021 session4331均已exit0：38/70状态，零pageerrors，19/12冻结源未变，浏览器/宿主/私有容器网络清理完成。不要再次poll旧handle。
- NP015按钮文字、轮廓/宽度、分隔线、间隔高度、按钮组布局+链接保存/API/reload已完成；方向/换行侧栏入口缺席继续待核。WP021链接新窗口/撤销重做、分栏2→3/手机堆叠/垂直对齐、35%栏宽、按钮文字/轮廓、分隔线/间隔高度完成。
- WP剩余layout设施已由root修正：方向/换行在样式页签，布局选项可显示换行；新链接提交按钮为“提交”；宽度为style.dimensions.width的var:preset|dimension|100；概览选择须限左secondary-sidebar，避免右侧同clientId列表重复。
- **当前NP016 exec session67507，WP022 exec session33005运行中**。NP集中video-embed+structure；WP同两模块再layout四残组。所有collector/runner/modules/README及served资产保持不变到两站terminal。新模块video-embed-actions.cjs、structure-actions.cjs由Sol独立准备/root审读，尚无真实通过结论。
- WP本次PrivateUploads；视频fixture为video-fixtures/audit-two-seconds.mp4，135843bytes，SHA9848C3ACC6047E688A7185299E12FAD3DE5D33C47C790304B3190B8C01D74F77，2秒480×270 H264+AAC，本地生成无外部媒体。新模块及fixture加入hash跟踪。父模块边界使用cases.post.url核对ownedDraft。
- WP layout PLAN为buttons-layout orientation/wrap、button-content-link link-url/link-new-window、button-style-width width-preset-end、save-roundtrip。本站layout和两站text已证部分不重跑。
- reuse_shared_evidence Terra只读核实最新E2E52/53及定向1/1对应场景、freeze关系和共享操作原始证据。汇总日志没有逐例通过明细，不能只看历史文档就关闭S行。旧quote失败仍E001，不再复测。
- 仍全编辑器集中发现：无产品改动、无新增正式tests、无全门禁。下一未用NP017/WP023，启动前检查不存在。33/AGENTS/CLAUDE保留。

## 历史活动补采：NP015 / WP021（现已结束）

- 最新文档提交9ac6854a，记录E014和014/020部分结果。产品/tests未变，33/AGENTS/CLAUDE保留。
- **NP015 exec session61126、WP021 exec session4331正在运行。** NP仅layout6组残项；WP先text默认唯一link-new-window，再layout剩余8组；具体PLAN在各进程启动命令及layout README末尾。19/12冻结文件，所有collector/runner/modules/README/served资产禁止改到两站terminal。先poll同handle，不重启。
- layout第二/最后返修root已审：模块owned beforeunload独立accept/dismiss+catch，parent仅让权；group-start/seed-start进度；isValidtrue且validationIssues字段不存在接受并记录hasValidationIssues=false，非法/非空仍拒绝。NP按钮文本真实span.npe-button。PLAN优先STEPS，attempt只执行requestedActions，按group固定顺序，save整体组。所有相关施工代理返修额度已尽，后续root接手，不再派第三轮。
- NP PLAN：buttons-layout orientation/wrap；button-content-link text；button-style-width outline/width-preset-end；separator-style wide/dots；spacer-height height-input；save-roundtrip。WP PLAN：columns-layout two-to-three/mobile-stack/vertical-alignment；column-width width；buttons-layout justify/orientation/wrap；button-content-link text/link-url/link-new-window；最后4组同NP。
- NP buttons方向/换行只定位侧栏缺入口pending，别称整个渲染不支持。root核ButtonGroupLayout.tsx只修改align/justifyContent/verticalAlignment，LayoutToolbar.tsx gate supports.layout，buttons定义支持align未layout；其余等价入口待核，WP本轮对应动作尚在跑。
- text默认NP范围空，不再调用；WP仅新窗口（实际checkbox“在新窗口打开”，root正则中可选）。NP014两个格式与WP020 HTML已复用；不重跑保存。
- 成功后核hash/cleanup/页面错误，再离线复核原始pending/semantic差异，更新32/45/本摘要。下一未用NP016/WP022（先查不存在）。全编辑器仍发现阶段，不能因为本组完成就冻结清单。

## 最新结果：014/020设施中断已清理（2026-11-05）

- 最新提交96f6f5b0。32/45/handoff增加E014及本段partial结果未提交；保留33/AGENTS/CLAUDE，产品/tests不改。
- **无活动QA。** NP014 session44914、WP020 session40725在0054后无新进度；layout navigate与parent都listenerCount>1 return，未保存beforeunload无人处理。0057 root核精确run命令路径，taskkill /T /F Node25172(NP)/17652(WP)树，runner各exit1，19/12hash不变、WPcleanup true、相关Node/host进程不在。不得再poll旧handle或重启原目录。下一NP015/WP021先确认不存在。
- text两站最终summary已独立写且源hash不变，可复用；父和layout无最终summary，不称整轮通过/零pageerrors。NP014 strike/inline-code两组全完成。WP020 HTML组完成：编辑代码、HTML/CSS/JS tabs、全屏、HTML更新/undo/redo、实时iframe、重开/取消；CSS/JS只入口。WP新窗口已打开编辑+高级，但checkbox实际“在新窗口打开”，root已把定位中设可选。下一text只WP link-new-window，NP剩余scope为空不要调用text。
- layout原始progress+每step：NP6组，group-variants3动作完整；group-width3动作完整，inherit只是未证独立入口不重跑；columns2→3/垂直对齐完整，mobile入口缺失E014；column-width35%完整；buttons-layout仅justify完整，orientation/wrap待定位；button-content-link URL/newwindow完整，text因未链接按钮不是a待补。WP3组：group-variants/group-width同上完整；columns2→3实际新增成功但新column isValid=true无validationIssues，工具强要[]误报（本地blocks.js3227+createBlock无issues字段），其后历史/mobile/vertical未执行。其他组未开始。
- E014已登记数量range/number及mobile-stack checkbox入口/属性差异：WP020实际controls/NP014无，同NP definitions829–850/CoreBlocks329–334仅verticalAlign；NP已有工具栏预设2→3，未断言手机实际布局错误。E013补原生020实测，但CSS/JS权限/执行/文章保存未测。
- layout_internal_actions收到第二/最后返修，当前可改唯一layout两文件：模块负责owned beforeunload、parent独自让权；group/seed-start进度；isValidtrue+issues缺省接受但保留记录，非法/非空拒绝；NPbutton真实非a文本；方向/换行实际入口；增加NP_AUDIT_LAYOUT_PLAN按组→stage筛选，避免重跑已证部分。
- 拟下一NP仅layout：buttons-layout orientation/wrap；button-content-link text；button-style-width outline/width-preset-end；separator-style wide/dots；spacer-height height-input；save-roundtrip整组。WP先text唯一新窗口，再layout排除已证group-variants/group-width，剩余8组全。父已接layout19/12跟踪。等待代理最后返修/root审后启动，之后root维护。
- text/table/query返修已用尽由root维护。shared-evidence-inventory.json仍partial45动作4旧原始证据，不能关S行；raw44/101索引见下。集中发现未结束，不产品修复/全门禁。

## 最新结果（2026-11-05，013/019均已终止）

- 最近提交0e0510dd。32/45/handoff增加本段013/019证据与E013尚未提交；产品/tests未改，保留33/AGENTS/CLAUDE。
- **无活动QA。** NP013 session21592和WP019 session12793均exit0，166/60状态、0pageerrors、18/11hash不变、浏览器/宿主/私有容器网络已清理。不要再poll旧handles。下一NP014/WP020先确认目录不存在。
- NP013 table merge/split/两undo全部完成；query title-link真实toggle/undo完成。table/query不再补当前已测组。
- NP013 text16组：bold/italic/link-apply(+_blank)/link-cancel/list-indent/quote-edit/citation/code-language/code-edit/classic-edit/convert/save-paragraph完成；strike和inlinecode菜单名实际带Shift+Alt+D/X后缀，定位regex未接后缀。NP HTML无预览是产品差异E013，不再重跑无入口。save-list真实保存/reload仅两个list-item首段paragraph id重建，作者id/内容树一致。text-evidence-review-013.json已wx离线复核，serialize/json.ts183–203生成首段、290–298投影为text；reload后额外API读取未执行，不虚称。
- WP019 text7组：link基本应用+history/取消、headinglevel/transform、classicedit完成；code-language注册无此属性是扩展边界。link新窗口误getByLabel命中预览链接而非checkbox，截图014显示编辑链接铅笔，应真实点击“编辑链接”再找高级/checkbox。HTML合法raw种子已显示实际预览；截图050 toolbar和sidebar按钮是“编辑代码”（不是编辑HTML）。实际原生源码block-library.js33840–34040：modal.block-library-html__modal、HTML/CSS/JS tabs、PlainText aria-label HTML、实时iframe预览、取消/更新、全屏。下一root据此补代码弹窗。
- E013已登记：NP HTML DOM仅div.npe-html文字HTML；schema/schema.ts506–507，views/index.ts无HTML专用视图，plugin.tsx208–215镜像核心不走默认预览；WP019实际预览+编辑代码入口。仅确认画布/编辑入口，不把CSS/JS/权限未实测推成全通过。
- text代理两次返修额度已尽，后续root处理，只补NP strike/inlinecode、WP link新窗口/HTML弹窗；现有完成组必须复用。布局Sol正在写新layout-actions.cjs/README，静态已过、待最终交付/root审，尚未接线。可在下一同站批次合并布局和残余文字，避免额外宿主。
- shared-evidence-inventory.json现partial，7行45动作：4有原始证据、41candidate。旧日志有实现不等于当前UI全验；未root全面审核，不能关闭S行。raw属性44/101索引已root抽查并纠正table.rows，E009仍两类。

## 最新续轮结果（2026-11-05，优先于下方记录）

- 文档提交514dd648已完成；之后32/45/本摘要新增012/018证据尚未提交。产品/tests未变，33/AGENTS/CLAUDE保留。
- **当前没有活动QA。** NP012 session25787、WP018 session4072均exit0，172/222状态、0pageerrors、18/11hash全不变，context/browser/host/私有容器网络清理已核。勿再poll旧handle。下一WorkName NP013/WP019须确认不存在。
- NP012 table alignment+undo完成；merge→实际重新点击合并格→split→一次undo作者树完整恢复，raw grid唯一差异ProseMirror-selectednode类。离线table-evidence-review-012.json已核，只剩下一次undo撤销merge未执行。root已修semanticGrid仅排除两个选中类，保留原始证据/作者class。WP018 alignment+四插入undo全部完成，后续无需table重跑。
- NP012 query 5组预览均匹配完整真实render响应及最终DOM：perPage3 F/E/D、offset1 E/D、sort A/B、category E/C、empty无标题。title-link仍未操作：input有id但label无for，旧逻辑漏ancestor fallback；root已修真实祖先label后备。WP018 empty offset100、excerpt-more、title-level修改/undo完成。访客分页/其他查询组合仍未测。
- NP012 text22组：heading-level/heading-transform/list-order/list-start/list-reversed已完整UI+undo/redo；HTML源变更+undo/redo已采但预览未完成；其他真实选区/聚焦/toolbar定位失败保留pending。WP018四格式、list-order/indent/start/reversed、quote-edit/citation、code-edit、classic-convert、save-paragraph/save-list已采；文本链接、heading、HTML初始化、classic-edit待补。WP语言入口扩展边界不当NP缺陷。
- text_internal_actions已接第二/最后设施返修，仅text模块/README，当前可编辑；完成后root审再启动。重点真实click后page.keyboard避免nonfocusable p.press模糊焦点、实际toolbar上下文、真实WP文本link/HTMLschema，不凭图片弹框猜文本控件。之后root接手。table/query返修额度已用尽，由root维护。
- raw_attribute_audit Terra索引已完成44unique核心/101object-array字段；2confirmed仍E009。root抽查group/overlay-close/query及table，纠正table.rows：schema/canvas.ts34–35/52–54的consumedAttribute排除，无新增问题。索引限一般侧栏，不外推动态插件/全部支持参数。
- 本轮产品没有修改、没有新增正式tests/完整门禁，仍全编辑器集中发现。下一批只补缺项并接续剩余布局/导航/共享操作；已有证据适用直接复用。

## 最新增量（2026-11-05，表格／查询结果已复核，准备文字合并补采）

- 上一提交4c5fe832；当前仍发现阶段，产品/tests不改、全门禁不跑。32/45已登记本轮实测、E011/E012及H001，尚未提交；保留用户33、AGENTS.md、CLAUDE.md。
- **当前无活动QA。** NP010 session35053、WP016 session11743已exit1：父/模块同时accept beforeunload导致设施中断，表头开关证据可复用。root已让父dialog在存在临时模块监听时让权并catch。NP011 session32497、WP017 session32024已exit0：170/165状态、0pageerrors、17/10源hash不变，浏览器/宿主/私有容器网络已清理。勿再poll旧handle或重跑保存。下一未用WorkName拟NP012/WP018，启动前核不存在。
- NP011/WP017表格：NP行列6操作及undo、图注、4×4保存/API/reload已实测；WP页脚/定宽/条纹开关、删除行列及undo已实测。**E012**：NP缺页脚、定宽切换、条纹入口，CoreBlocks/definitions契约亦缺，对应表头已经实现且实测，不误记缺失。
- `table-evidence-review-017.json`离线复核WP017保存：raw grid一致，语义树仅排除clientId/originalContent即一致，isValid=true/validationIssues=[]，API draft且9文本保留。图注undo作者树恢复，DOM null→FEFF只是空编辑入口。WP插入行列位置正确，作者空内容对应单FEFF占位导致旧断言误判，undo尚未执行。两站alignment模型第二列center，旧读取漏class；NP合并成立，split禁用需要真实重新选合并格后复核。
- 查询NP011模型修改/undo15组及save/API/reload已有；title-link被track遮挡属设施。WP017 14组已有，empty offset99999超原生MAX100未生效、excerpt-more定位应为a.more-link、H3菜单实际标题3。**不能据模型或早期截图认定预览通过**：NP修改防抖300ms，旧几何settle120ms太早。需匹配实际完整模板render响应与当前属性，等fixture标题顺序数量后采集。访客分页仍待核。
- 原代理table/query均已用完两次返修，后续root接手。table修class/computed、限定空模型+单FEFF、独立WP有效性、拆分真实选区探查。query修真实请求/响应/DOM等待及PREVIEW_ONLY筛选、关联label、WP三入口。root已读关键实现；没有业务执行。text_internal_actions新增22组text模块与README，root已发首次返修（有效性硬门禁、转换后重新选择、实际editable/link入口）。父接线尚待完成。
- 覆盖层B38：NP008模式＋保存返回刷新重开＋390模式，NP009只补两视口菜单；WP013桌面菜单，WP015模式＋保存返回刷新重开＋390模式完成。WP手机菜单内部未全开。E009 raw elements、E010默认空模板待修。
- 媒体NP008/009为106/61状态、0errors、15hash；WP013/014/015为97/57/32状态、0errors、8hash，全部清理。已补裁剪旋转翻转取消、替换/添加库取消、背景开关、gallery链接、image链接图注。已有代表保存复用。gallery无独立replace但实际添加路径成立；链接Escape取消树未变不算失败。
- `media-action-tree-review-014.json`：6源hash、33实际取消/undo，32恢复；H001 WP gallery一次undo仅parent.linkTo仍media，NP恢复，待2undo/redo联动历史核查，未判产品bug。E011裁剪界面差异：NP额外角度数字输入、标尺/图标/侧栏间距不同，NP008/042 vs WP013/042，同1200×900媒体1440屏。尚未测裁剪另存/访客。
- `native-entry-alias-audit.json`42唯一候选：1映射作者名称、8部分替代、33在当前catalog/variations/core固定patterns无专用入口。只限定本次注册，不外推用户动态pattern/其他主题；E007旧作者差异仍有效。`text-layout-evidence-audit.json`仅12类型初筛，已撤回混入文章面板的错误结论，不作冻结依据。
- 下轮合并针对性表格＋查询预览/少量子块＋全部文字，单站单浏览器。已有保存不重跑。采集中任何collector/runner/module/README/served资产不得改。图片caret initial。仅初始化写API，被测动作真实UI。记录完整树、WP有效性、原始pending与来源hash，不以截图量称全通过。

## 最新增量（2026-11-04 深夜，优先于下方历史记录）

- 用户最新要求仍为**整个块编辑器集中发现→记录→冻结→逐项修复→统一完整测试**。本轮仍发现阶段，未改产品／tests、未跑完整门禁。goal active、自动接续、npm暂缓、两项WP可用性例外不变。
- 当前分支 week4-editor；此前提交9a8e240f。本轮更新32／45／本摘要，提交号以git log为准。用户33、AGENTS.md、CLAUDE.md仍不纳入。
- **初始入口全部采到：NP44／WP43（差为NP扩展Markdown），内部业务仍未全部核查，不能冻结。** 最新 `editor-full-audit/block-entry-comparison-012.json` 合并9个源hash；新特殊上下文要看下列实际摘要，不沿用006旧计数。
- 新E-009：group与overlay-close侧栏暴露elements/null原始JSON。NP003/279与NP007/113截图、BlockPanel.tsx:256–270未排除elements、attributes.tsx:240–242对象回退JsonControl。新E-010：新建overlay NP仅空p（defaultCloseCount0），WP当前主题group+右对齐close行+纵向nav（1）；NP007/WP012 create-real-overlay.after树和NavigationOverlayEndpoints.cs:58–64固定空p确认。现有NavigationOverlayPatterns设计存在，后续核默认主题适配、引用及访客，再集中修；不要复制某主题颜色到全部主题。
- 新E-008：同步样板侧栏为数字ref输入，原生名称＋编辑原文；NP工具栏已有编辑原样板（新窗口）与脱离同步，实际分离＋撤销成功，不能误记功能缺失；WP选项内分离先弹确认框。NP006／WP012真实分离段落及撤销恢复。WP010仅打开确认框，旧undoRestoredTree=true不等于执行过分离，不采信该条。跨实体编辑保存、缺失引用、手机仍待核。
- G清单原先剩余5类已由WP008补齐10实际入口／变体：comments、previous/next、category/tag、readingtime/wordcount、archive/search/posttype-title。189状态、0pageerrors、4hash不变、cleanup完成。006普通入口 + 新B脚注、样板、覆盖层均已写45。G其余候选的源码索引 `native-equivalence-source-audit.json` 32行：评论/搜索前台模板不等于编辑器专用块，组合能力也不自动等价；只无同名登记不能直接判缺陷。
- 脚注／真实同步样板：NP005 19状态、WP009 24状态，目标选择与侧栏均完成；NP005 13hash不变。NP006 10状态、13hash不变。WP010 12状态。全0pageerrors且自有资源退出。脚注旧inline-footnote-edit是真实保存/跳转/删除证据，但初始化/选区部分用了dispatch；最新完整52/53在quote前置失败，不能宣称当前完整脚注执行通过。
- **合并内部采集NP007／WP012已终止且资源清理完成**：各116状态、0pageerrors；NP15hash／WP8hash不变。三种媒体1200×900真实上传；NP image/cover alt、gallery columns实际UI保存→API→reload模型/控件一致；WP image/cover alt同样一致，gallery最终保存因选区变化未执行。各步骤结束只表示执行，不等于全部业务通过。
- 两站关闭覆盖层均在真实创建的合法独立模板里选择，桌面text/both/icon和作者文字保留真实通过。NP同名颜色菜单、390列表；WP同名颜色折叠、390模板页签不可见使流程中断，**保存重开尚未执行**。旧binding-navigation-reference/close-controls是在文章根注入，不作合法上下文依据。
- 媒体采集中断是设施定位：WP img被真实resizable外壳挡；NP隐藏checkbox被switch轨道挡；NP cover/gallery外壳点击要求过窄；WP data-block误匹配列表与画布；NPgallery列表reselect。不要当产品bug。NP图库caption/undo根ID没变，WPcaption前子图选区、后父图库选区。两位Sol已收到集中返修任务，只改模块/README、不跑服务。
- WP011在上传tmpfs守卫阶段失败，未运行浏览器；Docker --tmpfs不列在Mounts。root已用HostConfig.Tmpfs和实际mountinfo核实私有可写tmpfs，修正runner；精确ID/名称/network核对后清理011（manual-cleanup.json）。012已验证该守卫和真实上传。共享参考站卷始终RO，不动共享站/DB。

### 当前设施与下一步

- `NP_AUDIT_PHASE=actions` 合并媒体＋覆盖层；新增 `NP_AUDIT_ACTION_MODULES=media,overlay`（可只选择其一）。**下一轮清除NP_AUDIT_PATTERN_ACTIONS**，样板分离已完成；否则原生会再次跑样板。原生媒体必须`-PrivateUploads`。
- `media-actions.cjs`／README Sol第二次（最后返修）已完成并node --check通过、未运行：补WP真实可交互外壳／选中目标已有工具栏免额外聚焦，NP真实列表Enter+Escape聚焦父块、关联label开关、分别顺逆旋转；加`NP_AUDIT_MEDIA_TYPES`和`NP_AUDIT_MEDIA_STEPS`筛选。应主会话审查后只补未完成动作，不能重跑NP3种保存及WP2种保存。以后再有问题由主会话接手，不继续派返修。
- `overlay-close-actions.cjs`／README Sol首次返修已完成并node --check通过、未运行：菜单按实际section/DOM身份消歧；NP手机先真实关闭设置再开列表（旧概览inert/hidden）；WP仅按真实活动实体认上下文、不强求可见模板tab；**桌面后先保存返回刷新重开，再手机**，各视口独立留pending，手机失败不能挡持久化；加入视口筛选。主会话审查后补采。
- 正在修改模块时不能启动冻结采集。NP runner tracks媒体和overlay模块；WP runner现在自动前后8脚本hash对照。新WorkName从NP008/WP013起（查目录再用）；007/012不能覆盖。没有活动宿主／浏览器／容器，本轮静态返修代理也已交付；主会话尚未完整审阅返修差异。
- `coverage-reuse-text-layout-query.json` 汇总旧列表绑定、group置顶、spacer拖动、page-list转换、共享导航、post-date真实证据及边界。表格行列/合并、查询过滤/分页/空结果内部动作仍需集中核查；不要再次只查注册清单，也不要盲目把测试源码视作实测通过。
- 发现设施仍在artifacts被忽略；不要强制加入成千截图。计划HTML已检查ID唯一、本地链接、B44/G42行唯一；本批提交前再次git diff --check并仅暂存32/45/本摘要。
- 原生新采集不中断产品工作授权。无需用户确认，不搞定时、不请求再次“继续”；按待核矩阵自动推进。

## 以下为9a8e240f时的历史接续（上方增量优先）


## 最高优先级：用户最新工作方式

- 继续自动推进所有仓库内剩余工作，goal active，无定时、无需提醒；npm对外发布暂缓。
- **先集中发现整个块编辑器的问题并记录台账，再冻结清单逐项修复，最后统一完整测试。当前仍在发现阶段，禁止边发现边修产品或继续单点quote反复试验。** agent.md已同步这一新要求。
- 参照实际WP的页面、交互、内部按钮。两项例外已授权：390px图片链接保留可用宽度；删除导航覆盖层返回原文章且保留引用，不复制WP错误页。
- 核心由主会话；独立只读Terra、叶子Sol high，按agent.md显式模型。每批维护本摘要，环境无主动压缩工具，不宣称已手动压缩。
- 保留用户docs/plan/33-collaboration.html、未跟踪AGENTS.md和CLAUDE.md。外部git每命令代理http://127.0.0.1:10886，不推送。
- 批量artifacts删除曾被自动审查拒绝，已告知，不绕过。只清理本次明确自有QA资源。共享wp-reference-wordpress-1/db不动。

## Git和本轮结果

- G:/Development/Project/NetPress，PowerShell7，week4-editor。先读agent.md。
- 249f8051完成导航覆盖层；17965e96建立全量巡检台账。
- 本轮提交内容：agent.md新流程、32进展、45台账、此摘要；提交号以最新git log为准。用户33不纳入。
- **产品代码和tests未修改，没有执行完整门禁。全部本次宿主/浏览器/私有容器已结束，无活动QA进程。**
- 最新台账docs/plan/45-editor-issue-audit.html：B01–B44当前核心块、S-01至S-07共享面、G01–G42原生候选；每行已按最新证据更新，不以截图量当完成率。
- 当前普通上下文入口覆盖：NP41、WP对应40；差一项是NP扩展Markdown。脚注、同步样板引用、覆盖层关闭按钮仍需专用上下文/核定旧证据。**入口采集不等于内部业务完成，尚不能冻结修复清单。**

## 已登记问题/差异

- E-001 引用列表Enter偶发实际失败，根因未定。E-002 插入器正常动效首次命中p95超100ms。E-003 原失败证据固定名覆盖/缺诊断。
- E-004 已确认缺独立偏好入口及常规/外观/无障碍/区块4子页。原生桌面/手机各4页已采，7次代表开关切换恢复、区块搜索恢复、关闭焦点；其他效果持久化仍待核。
- E-005 原生可插入70类型与NP44比较，42无同名。007真实插入36项；结合源码确认audio/file/details/accordion/tabs/shortcode六个专用块能力缺口。**不能把42全当缺陷**：行内公式已有；NP core/post-author部分对应新post-author-name；pattern-ref对应WP core/block。
- E-006 已确认快捷键说明缺项：功能区域导航、多块成组、结束设计、新批注、[[文章链接、nbsp、列表折叠其他；实际命令是否实现还须核。
- E-007 同名旧post-author能力不齐：WP已弃用，头像/尺寸/简介/链接/重新创建；NP只有前缀/归档链接。源QueryBlocks.cs:375–399、NP003/448与WP006/155真实截图；新作者三块/迁移/旧内容兼容待核。WP头像因禁止外部请求未加载不是产品bug。
- 旧43里插件来源文本写回、非px图片尺寸待办已过时；32 #custom-binding-write/#image-input-boundary/#image-saved-history已有后续实现，不重开。

## 采集目录与运行方式

全部artifacts/admin-wp-remaining/editor-full-audit/（Git忽略，不强制加大量产物）。
- netpress.cjs共享collector，wordpress.cjs入口；netpress-run.ps1、wordpress-run.ps1私有生命周期；README。
- block-inspectors.cjs/README：auditBlockInspectors；NP_AUDIT_BLOCK_TYPES逗号筛选44核心；summary明确requested/excluded。每类型独立草稿，私有3篇published查询seed，无结果offset999。NP稳定ID祖先；WP只读model确定clientId后真实列表链接选择，freeform唯一类型+模型路径回退；不dispatch选区。
- preferences-audit.cjs/README：auditPreferences，内部双视口，父只调用一次。
- native-gaps.cjs/README：auditNativeGaps；从registration-comparison.json.enabledPostInserterOnlyWordPress动态读42候选；真实搜索/option点击/只读核对类型。NP_AUDIT_GAP_TYPES可筛选；progress可覆盖但不是最终证据，summary wx；只读5s超时，隐藏/预览frame跳过并记录。
- NP_AUDIT_PHASE=shell默认/deep/preferences/blocks/gaps，gaps只WP。新WorkName，不覆盖旧目录。
- NP命令：读取artifacts/overlay-lifecycle-freeze-003.json的4hash，netpress-run.ps1 -WorkName netpress-005等新名字 -FreezeFile该文件 -ExpectedEditorSha256/-ExpectedEditorCssSha256/-ExpectedHostSha256/-ExpectedCliSha256对应值 -SamplePackage artifacts/admin-wp-remaining/bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg -Frozen。
- WP：wordpress-run.ps1 -WorkName wordpress-008等新名 -Frozen。tmpfs私有DB+readonly共享WP代码/空MU插件，random loopback端口；finally精确ID/名称/network核对后仅清理自己资源。
- QA运行中不得改served JS/CSS/Host/CLI或采集脚本。截图caret:initial，默认hide可能改变contenteditable。JSON只提小字段，长HTML勿全行输出。

## 已运行证据（全部资源清理完成）

- 001初轮：WP115登记20状态；NP46登记26状态但脚本basename混入pages/editor.css误报hash；不是产品异常。部分动画截图不作静态几何依据。
- 002：NP29状态46登记(44core+2Events)，11hash不变；WP32状态115登记。pageerrors0。registration-comparison.json含3源hash，WP当前文章117含变体条目/70类型/42候选。
- 003：NP553状态，40/44目标侧栏，13hash；WP1160状态，24/44目标侧栏，pageerrors0。所有菜单只开入口未点击子项。NPquery动态nth错误，WP容器点中子块/多实例等仅设施待补。旧WP tab遍历误含外层文章/区块，相关无关快照不作块差异。
- 004：NP只补query，13状态成功/13hash；WP只补16缺项，142状态，补7项，余9因展开span判断错误。
- 006：WP只补上述9项，170状态全部选中和侧栏成功，pageerrors0。**合并权威block-entry-comparison-006.json含5来源hash及NP41/WP40成功行。** 003版comparison和sidebar-control-inventory仅初筛，别把控件文字差集算bug（主题/折叠/选区影响）。
- 005候选：到audio inserted后>180s无新证据；主会话精确匹配run路径停止Node69804树，runner退出1且cleanup.json true、4源hash不变。无summary，仅29部分截图，archives插入和初始侧栏已采，不能称整轮完成。
- 007候选：排除archives复用005，41请求/41记录/36真实插入类型核对；556状态，pageerrors0、4源hash不变、cleanup成功。native-gaps-summary-wordpress.json为权威。
- 007未插入5类型：comments两个同名option；post-navigation-link实际上一篇/下一篇；post-terms分类目录/标签；post-time-to-read阅读时间/字数；query-title归档标题/搜索结果标题/文章类型标签。**须逐变体，不按generic候选标题猜。** 源wordpress-002/post-inserter-items.json已明确id。
- 007六项已插入但后续侧栏中断：audio/avatar/details/more/pullquote/search，关闭插入器正常卸载预览iframe触发frameElement detached。不是产品错误，未重跑41项。

## 采集设施最新修正及下一步

- WP展开span CSS恒visibility:hidden，子svg单独visible（artifacts/wp-source/wp-includes/css/dist/block-editor/style.css:3101–3118）；真实点svg冒泡展开，祖先/链接连续150ms几何稳定、10s失败边界，不force。block agent已返修2轮，后续root接手。
- 公共settle已从无限等Animation.finished改为可见frame字体3s/几何5s有界，6连续帧+120ms稳定，捕获JS spring；排除隐藏/屏外iframe。006实际验证有效。
- **007结束后root又修：settle/controls只忽略确认已分离的子frame（主画布错误仍抛）；几何监测加npe-wbt-wrap/block-editor-block-toolbar。仅node --check通过，尚未浏览器运行这个最后版本。** 下一次内部业务顺带补上述6项，勿重跑整个41。
- 下一入口：集中核实5个原生同名/变体入口、特殊上下文3项、已加载媒体和44块所有内部子按钮/设置/样式事务/保存重开/撤销与共享S01–S07。复用适用旧证据，逐项记录实际差异后才冻结修复；不要回到quote单点实验。
- 先核原生+本站，再按共同实现归并问题；发现阶段仍可修采集设施，但不实施E004/E005/E006/E007产品改动。

## 既有冻结与可复用业务证据

artifacts/overlay-lifecycle-freeze-003.json（与quote-enter-diagnostic-freeze-002相同）：
JS C18B768B5831649F63401D23EF86FB3F0ED8E36DDBFC93E91F7B4367036B39D3；CSS BBCA6AEB70F7960C182F6B0CA94A45AF9546DF7873F37CACF179206FB33B2E4F；Host D69AEF02C21091FCDBA1A0B82FC24DD9C77A9955DE4A1E4511F5772F4ACD0565；CLI 6D15ABB6D2A2DDDC5C0CE3E79C8EE6FECD7601646DA9F0FDCA1D89F000281933。
Events307包SHA3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE。

- 覆盖层249f8051：WP reference004/005及history006；NP live-final/fixed002两种history各2undo2redo、37状态、6条CLI、11hash/errors0；visual-final/fixed001补警告箭头。32 #overlay-lifecycle，不重跑范围。
- 上次完整门禁：前端906、Debug/Release719pass57skip、Release零warning、format0；完整Chromium52/53(quote失败)+定向1/1，不能称53/53。
- 32 #inline-objects脚注/行内图片/公式已有保存重开、跳转、删除撤销；图片#image-saved-history/#image-history/#image-input-boundary；绑定#custom-binding-write/#binding-text-selection按对应场景复用，不把整块全标完。
- quote诊断已暂停：简化40/40、原综合6次带事件全过，根因未知。临时产品hook/测试依赖撤回、E2E Release --no-dependencies重建回HEAD；probe-light.js仅准备未跑。

## 其他未决/命令

- Hook5filter默认191.79ns/50目标，diagOff10.58、5timestamp对约164ns、原子17–37ns；不删统计/换目标宣称达标。
- 插入器正常动画p95 214.5/100，WP190.7；20%路径82.5但277px轨迹偏差不采用。
- SQLite/PG overfetch05ab2f5、冷启动2.794s、模板5设计已完成。npm/真机/生产长期运行单列外部条件。
- pnpm根client；MTP dotnet test --solution，定向--project ... -- --filter-method '*中文*'。rg不接Windows展开glob路径，先rg --files。PowerShell Python输出设置PYTHONIOENCODING=utf-8避免GBK报错。
