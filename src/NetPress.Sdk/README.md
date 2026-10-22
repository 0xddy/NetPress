# NetPress.Sdk

NetPress 插件 SDK。插件和内置模块只引用这个包：钩子键、注册表接口、内容契约、清单模型，以及随包分发的源生成器与分析器。

- 继承 `NetPress.Plugin`，在 `Configure(IShellBuilder)` 里注册钩子和注册表项；
- 钩子是类型化的静态字段（`ActionHook<T>`、`FilterHook<TValue, TArgs>`、`AsyncFilterHook<TValue, TArgs>`、`TakeoverHook<TArgs, TResult>`），只能在 Shell 构建期注册；
- 清单 `plugin.json` 的模型是 `NetPress.Plugins.PluginManifest`；
- 主题程序集继承 `NetPress.Themes.Theme`，只有呈现类入口。

## 版本与兼容

从 `1.0.0-preview.1` 起公开 API 冻结：`PublicAPI.Shipped.txt` 是已发布的公开面，改动它里的成员是破坏兼容（构建报 RS0017），新增成员先登记进 `PublicAPI.Unshipped.txt`（构建报 RS0016 提醒），发布时并入 Shipped。包验证（`EnablePackageValidation`）保证同一包内各目标框架一致；1.0 正式版发布后加上基线版本比对。

插件编译时引用的 SDK 版本 ≤ 宿主的 SDK 版本、且主版本相同即可加载；1.x 内不破坏兼容。
