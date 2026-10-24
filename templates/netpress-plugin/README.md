# Acme.Sample

一个 NetPress 插件。

- `plugin.json`：清单。`id` 是插件的全局标识；`version` 与 `assembly` 在构建时按项目文件自动同步。
- `SamplePlugin.cs`：入口类，在 `Configure` 里注册钩子和注册表项。
- `CalloutBlock.cs`：示例区块「提示框」的渲染器；`wwwroot/` 是它的样式表与编辑模块；`editor/` 是编辑模块的前端工程。
- `tests/Acme.Sample.Tests`：测试项目，用 `NetPress.Testing` 的 `ShellFixture` 一行起一个带本插件的完整站点。
  跑测试：`dotnet test tests/Acme.Sample.Tests`。
- `dotnet pack` 产出可直接在后台上传安装的插件包（nupkg）。包 ID 就是清单里的 `id`，所以文件名是 `acme.sample.0.1.0.nupkg`。
- 要用别的插件导出的契约，在清单的 `dependencies` 里写上它的 `id`，再在项目文件里加
  `<PluginReference Include="别的插件id" Version="1.0.0" />`：编译期只拿到那个插件清单 `exports` 里的契约程序集，
  不复制到自己的输出目录也不进自己的包，运行期那一份由被依赖插件的加载上下文提供。

开发时在宿主的 `appsettings.Development.json` 里把 `Plugins:DevPaths` 指向本项目的输出目录，重新编译后宿主自动重建 Shell，不用重启。
编辑模块与样式表都在 `wwwroot/` 下，改完重新编译就生效（开发时静态资源不缓存，刷新一下后台即可）。

## 区块

`SamplePlugin.Configure` 里用 `shell.Blocks.Add` 登记一个区块，一次说清：名字（命名空间是插件 ID）、插入器里的标题
与图标、属性 schema、内容模型、supports、资源、渲染方式。示例的「提示框」有两个属性（`text` 文字、`tone` 样式），
渲染由 `CalloutBlock` 输出 `<div class="acme-callout acme-callout--{样式}">`，前台样式表 `wwwroot/callout.css`
在页面上出现这个区块时才排队。

**零 JS 就已经可用**：去掉定义里的 `.Editor(…)`，编辑界面就是「按属性 schema 自动生成的检查器 + 服务端预览」——
文字是输入框、枚举是一组分段按钮，画布里显示的是后端真实渲染的结果。大多数「配置 + 展示」型区块到这里就够了。

要**自己画画布里的样子**（就地编辑文字、拖拉、自定义工具栏按钮）才需要编辑模块：写一个 ES 模块，默认导出
`defineBlockEditor({ edit, inspector, toolbar })`，在定义里用 `.Editor("admin/callout.js", "admin/callout.css")`
指过去（路径相对插件 `wwwroot`）。编辑器在画布里第一次遇到这个区块时动态 import 它；取不到或导出不对就退回服务端预览，
只在控制台记一条，不会把编辑页弄坏。

## 编辑模块（`editor/`）

```
cd editor
pnpm install
pnpm build      # → ../wwwroot/admin/callout.js
pnpm typecheck
```

- 源码 `editor/src/callout.tsx`，构建产物 `wwwroot/admin/callout.js` **提交进仓库**：装这个插件的站点不需要 node。
- `wwwroot/admin/callout.css` 是编辑器里的样式，由 `.Editor` 的第二个参数指过去，模块加载时自动挂上；
  颜色与间距只用后台的 `--npa-*` 设计令牌。
- `@netpress/editor-sdk` 提供 `defineBlockEditor`、检查器面板 `InspectorPanel`、控件库（`TextControl`、
  `SelectControl`、`ToggleControl`、`MediaControl`…）与规范图标 `Icon`。
- **依赖由后台的 import map 提供，一个都不要打包**：`react`（实为 `preact/compat`）、`react/jsx-runtime`、
  `preact`、`preact/hooks`、`prosemirror-*`、`@netpress/editor-sdk`。`vite.config.ts` 里的 `SHARED` 就是这张表，
  都列在 `rollupOptions.external` 里；各打一份会出两套 preact 实例，hooks 直接炸。
- SDK 还没发布到 npm 时，把 `package.json` 里的 `"@netpress/editor-sdk": "^0.1.0"` 临时改成
  `"file:../../../client/editor-sdk"`（或 `pnpm link`）指向 NetPress 仓库里的那一份。
