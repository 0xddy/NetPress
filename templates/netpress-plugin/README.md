# Acme.Sample

一个 NetPress 插件。

- `plugin.json`：清单。`id` 是插件的全局标识；`version` 与 `assembly` 在构建时按项目文件自动同步。
- `SamplePlugin.cs`：入口类，在 `Configure` 里注册钩子和注册表项。
- `tests/Acme.Sample.Tests`：测试项目，用 `NetPress.Testing` 的 `ShellFixture` 一行起一个带本插件的完整站点。
  跑测试：`dotnet test tests/Acme.Sample.Tests`。
- `dotnet pack` 产出可直接在后台上传安装的插件包（nupkg）。包 ID 就是清单里的 `id`，所以文件名是 `acme.sample.0.1.0.nupkg`。
- 要用别的插件导出的契约，在清单的 `dependencies` 里写上它的 `id`，再在项目文件里加
  `<PluginReference Include="别的插件id" Version="1.0.0" />`：编译期只拿到那个插件清单 `exports` 里的契约程序集，
  不复制到自己的输出目录也不进自己的包，运行期那一份由被依赖插件的加载上下文提供。

开发时在宿主的 `appsettings.Development.json` 里把 `Plugins:DevPaths` 指向本项目的输出目录，重新编译后宿主自动重建 Shell，不用重启。
