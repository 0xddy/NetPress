# 文章标题、摘要、作者集中修复契约（2026-11-06）

接续冻结台账E-013/E-023/E-039/E-041及remaining-shared-targets三行，不重新发现模块。原生block.json、block-library.js及本轮从原私有已停止容器只读docker cp取得的post-title/excerpt/author.php为证据；未新建或启动参考站。

- title：保level=2、isLink=false，补rel/linkTarget=_self/levelOptions/placeholder，文字对齐及完整原生外观。链接仅isLink开启时输出；target/rel转义，不把标题固化公开保存。原父主题selector与作者根选择器分开。
- excerpt：新excerptLength按原生55默认、UI滑块范围10–100（手写原生配置允许0），showMoreOnNewLine=true，moreText为安全行内富文本。原生PHP对手写和自动摘要都wp_trim_words，自动摘要先取101词保证超限可判断；语言为characters时按Unicode码点，其余按ASCII空白词，省略号…；空字数与更多链接行内/独立段落均核。旧NP length=120字符模式保留，不能假别名。新增属性的schema缺省与树加载/保存需保明确区分旧模式与新插入原生模式；预览不得擅改作者属性。
- author：补avatarSize48/showAvatar=true/showBio/byline/isLink=false/linkTarget_self、textAlign与原生外观，inserter=false（弃用组合块仍可编辑已保存实例）。作者归档仅无postId时回退；有失效文章ID不能换成另一个人。用户/头像/讨论设置缓存沿既有PostAuthorReadScope/AvatarReadScope，头像复用已有图片/Gravatar逻辑，duotone仅头像。byline及bio安全处理。prefix旧别名保持，不与原生byline混为同一字段。
- 公开迁移三类保持动态声明并专用投影完整属性，未知metadata/bindings不丢；原生缺省显式物化。legacy字符摘要不假映射词数；扩展元数据需在源身份配置未改才恢复旧配置。旧NP组合作者缺showAvatar保持旧显示；新插入/原生导入默认true，codec必须保存显式默认避免模式丢失。
- CoreBlocks/renderer/codec由root实施且Release/type通过再派叶子。共享能力来自authoring-supports.json；补3离线fallback但不覆盖真实定义。专用面板、标题级别/链接及摘要更多文字/作者byline编辑应复用原生UI模式和既有控件；无功能不放入口。
- 仅扩既有单站单Fact/单canvas单it受影响场景，最后整轮冻结才完整门禁/正式包/真实WP/NP主题窄屏。当前契约不是完成声明；旧length公开WP字数不可等价及其余不可投影条件如实列出，不冒充完整互操作已过。


## 开发检查与明确未完成范围

核心、迁移和3类前端接线已落，Version2迁移在补schema默认前保旧excerptLength=null/showAvatar=false，旧导入与新插入schema默认分开，codec明确保存native55/true。专用面板按实际源码：excerpt滑块10–100；组合作者头像为24/48/96及已保存值的Select，不是凭空滑块；ToolsPanel隐藏/重置具实际作用。更多链接禁止交互格式，署名沿安全内联编辑。title直接跨实体标题和excerpt正文尚无服务契约，未虚写区块属性。普通elements共享颜色配置已不再重复显示原始JSON。

原生style.css与PHP六源由原已停止私有容器docker cp只读取出；访客与编辑器基础CSS接到实际根/头像/内容目标，移除组合作者旧.875em/opacity.8覆盖。未启动/重建参考站，未做浏览器验收。

开发证据：前端json31+集中canvas1+BlockPanel48，共80独立检查；QueryLoopBinding和Transfer首方法各真实1成功/0失败，含真实两locale、空/0/边界/Unicode、共享缓存计数、动态完整外观往返与改后再选默认不复活旧桥接。typecheck、新CSS stylelint、10自有C#空白及受影响Release零警告通过。新增14语言键通过i18n compile和实际提取POT/zh/en集合一致验证；Architecture.Localization两个检查仍失败，当前动态键部分提取/历史资源、AudioPlaylistAssets内部异常/DateWidgets月份字串如实列为后续集中清理，不报告语言门禁全绿。

整个组未完成：跨实体编辑、Author Name等替代原语、标题get_the_title过滤/受保护或私密标题修饰及主题/全局/窄屏仍待原生集中核对；旧length字符模式无等价WP词数设置，当前公开投影55+标准元数据保NP旧配置往返，不能称WP渲染等价。查询不可直接投影条件及其余E013/E023/E041继续。完整正式资产/全套门禁与真实宿主验收仍最后执行。
