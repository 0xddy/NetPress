# Acme.Sample

一个 NetPress 插件。

- `plugin.json`：清单。`id` 是插件的全局标识；`version` 与 `assembly` 在构建时按项目文件自动同步。
- `SamplePlugin.cs`：入口类，在 `Configure` 里注册钩子和注册表项。
- `tests/Acme.Sample.Tests`：测试项目，用 `NetPress.Testing` 的 `ShellFixture` 一行起一个带本插件的完整站点。
  跑测试：`dotnet test tests/Acme.Sample.Tests`。
- `dotnet pack` 产出可直接在后台上传安装的插件包（nupkg）。

开发时在宿主的 `appsettings.Development.json` 里把 `Plugins:DevPaths` 指向本项目的输出目录，重新编译后宿主自动重建 Shell，不用重启。
