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
