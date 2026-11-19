# 动态文章标题显示契约（2026-11-06）

接续70c4caa5及冻结的文章家族，不重新巡检。原生post-title.php调用get_the_title，post-template.php118–174先加密码/私密标题格式，再执行the_title；缓存原生zh_CN.l10n.php确认中文为“密码保护：%s”和“私密：%s”。编辑器可写实例继续用原始草稿，查询等只读实例显示已渲染标题。

- 仅接本批post-title显示路径，复用现有ContentHooks.Title.For(content.Type)和ContentRef，非新增SDK钩子；本批不改其他标题读者、Liquid视图或绑定原始字段。
- 先按原生非空密码（含PHP的字符串0例外）/私密顺序加本地化格式，再执行既有标题过滤器；过滤后再决定访客空输出，允许过滤器补空标题或清空标题。Preview保空根实际身份用于当前文章编辑，port仍读原始title，不把装饰/过滤结果存回草稿。
- NetPress现有字符串标题钩子按文字转义输出，不把插件字符串升级为可信HTML；链接目标、rel、级别、实际文章上下文及身份保持。动态父缓存绕过应含post-title，避免缓存父跳过运行时过滤。
- 复用QueryLoopBinding单站集中Fact证明中英文密码/私密/优先级、过滤顺序与ContentRef、空标题双向过滤、安全字符、当前API草稿与访客分离、缓存父上下文变化。历史分类标题预期按新原生装饰更新，不能为旧断言去掉前缀。
- 只受影响Release编译、该集中Fact、所改C#whitespace及2新词条提取/compile。全量/正式资产/浏览器仍留整轮冻结后；其他原生过滤扩展、post-content、多实体和语言旧失败仍待，不声称文章家族全部完成。

开发结果：QueryLoopBindingTests Release实际1/1通过，零警告；3个C#空白检查通过。2新键实际extract/POT/zh/en齐备、compile4847，无新SDK公开API/Fact/前端资源变动。原分类受保护标题预期更新为密码保护前缀，未削弱内容/身份断言。所有最终浏览器/主题/窄屏/正式包及全量门禁仍未执行。
