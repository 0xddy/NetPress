# 标题与摘要实体编辑契约（2026-11-06）

接续181cb91f的E041/E005/E019，不重启模块发现。缓存block-library.js61632–61673明确post-title在Number.isFinite(queryId)时禁止实体修改；59012附近post-excerpt同样!isDescendentOfQueryLoop，且page始终允许摘要。不能因“跨实体”名称在查询循环中新增原生没有的写入口。

## 核心端口与历史

- 编辑器内部PostTextEditor（与既有PostDiscussionEditor同级）只接已拥有的文章草稿。key标识稳定会话，get返回contentId/contentType、原始title/规范化excerpt字符串和字段可写性；write(field,value,expected,scope)同步校验字段白名单、当前scope/原值、宿主可编辑性后调用PostStore.edit，subscribe用于同步多个实例。无宿主、身份不匹配、非法字段、陈旧原值均不写。不引入从DOM推测的跨文章PUT或无版本保存。
- 普通文章startApp提供端口，区域默认不提供。标题与摘要沿原PostStore.current/edit/isDirty/save/version/autosave，不能保存到block.attrs。清空和撤销回基线应恢复clean；保存期间继续编辑仍沿既有sentEdits对账。
- FieldEdit新增post目标，key编码scope和title/excerpt；仅父PM历史携带原/新字符串，doc不变，仍由isFieldEditOnly排除正文dirty。undo/redo写回真实草稿，首次保存ID变化后scope保持，不能把一个会话的步骤套到别的文章。JSON解析严格字段/类型校验。
- QuoteInlineEditor增加默认不生效的plainText/readText/editable选项，外部字段读纯文本，不解析HTML或允许image/math/marks，粘贴/拖放只收纯文本；沿已有父历史undo、焦点、IME和选区同步，不改已有富文本槽默认行为。
- PostTitleBlock/PostExcerptBlock仅Preview额外提供实际content id/type标记，给NodeView核对归属，不写作者数据或访客HTML；当前正文外的预览身份不匹配保持只读。core/query任意祖先均只读；更多文字/署名仍是区块属性编辑，不能被一并锁死。

## 叶子接线与验收

- 标题纯文本实体槽接到实际h0–h6或链接内，设置和外观保持；末尾Enter沿现有insertParagraph(after)守卫。摘要选中时显示原始可编辑摘要，未选中读服务端截断结果；更多文字仍独立编辑。非当前/无权限/循环/无端口预览只读，实际原生占位，不伪造成功。
- Root核心先实现/类型通过，再派NodeView与既有单canvas场景。复用app/mount或post集中场景证明标题/摘要同时同步、草稿dirty、自动保存、版本冲突/保存中编辑、undo/redo、ID首次创建前后及区域/循环只读。只针对性检查，不跑整套/正式包/浏览器。
- 其他非query实体的完整multi-entity保存队列/模板上下文若本阶段无对应提供者继续E041，不以本篇端口冒充全部实体功能完成。完整语言门禁旧问题和其余块仍待整体修复。


历史分组：canvas/post-text.ts集中提供editPostText与closePostTextHistory，同scope字段连续500ms且父状态未换组的输入合并；字段/焦点/正文或选区改变分组。已读安装版history.ts280–287确认无正文范围步骤可用composition逻辑令牌合并，采用post-text前缀字符串避免原IME数字标识碰撞。主标题和侧栏摘要同走该入口，端口内部直接PostStore.edit不递归。保存前后沿既有closeHistory，清空/撤销回基线清除相应edits，不能只把正文标脏。


摘要选中显示：原生59040–59090用rawExcerpt或自动生成的rendered excerpt作为编辑初值。Preview仅摘要根补data-np-excerpt-source（同原生上限101规则），先经既有密码保护摘要路径，不能泄露保护正文。手写摘要从宿主原值按无格式RichText读纯文本；空手写时用该预览初值，未编辑不写回。标题/摘要根data-np-post-id/type只用于身份核对，core/query任意祖先维持只读。其他循环须以服务端实际身份匹配当前拥有草稿，未证明身份前不编辑。

摘要写回仍为无格式RichText HTML：字面的尖括号和&amp;先转义，换行保留；标题写纯字符串。撤销保留修改前的原始摘要HTML。预览回包不在组合输入时替换DOM，应用后恢复仍可编辑的真实槽焦点与PM选区。

本批开发检查：既有mount集中it 1通过/19跳过、post-terms集中it 1通过、pullquote共享富文本回归1通过；QueryLoopBindingTests Release集中Fact 1通过且编译零警告；类型、13个TS lint、CSS、2个C#空白检查通过。2新键在实际extract输出、POT及zh/en齐备，compile共4842。全量翻译检查原有失败仍未关闭；未跑全量或正式资源/包/浏览器验收，不将3个受影响场景写作整套前端通过。
