# NetPress.Sdk

NetPress 插件 SDK。插件和内置模块只引用这个包：钩子键、注册表接口、内容契约、清单模型，以及随包分发的源生成器与分析器。

- 继承 `NetPress.Plugin`，在 `Configure(IShellBuilder)` 里注册钩子和注册表项；
- 钩子是类型化的静态字段（`ActionHook<T>`、`FilterHook<TValue, TArgs>`、`AsyncFilterHook<TValue, TArgs>`、`TakeoverHook<TArgs, TResult>`），只能在 Shell 构建期注册；
- 清单 `plugin.json` 的模型是 `NetPress.Plugins.PluginManifest`。

1.0 之前为预览版，公开 API 可能变化。
