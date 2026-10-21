# NetPress.Plugin.Sdk

编写 NetPress 插件用的 MSBuild SDK：

```xml
<Project Sdk="NetPress.Plugin.Sdk/0.1.0">
  <PropertyGroup>
    <Version>1.0.0</Version>
  </PropertyGroup>
</Project>
```

它负责：设置 `TargetFramework` 与 `EnableDynamicLoading`；引用同版本的 `NetPress.Sdk` 但不把它和其他共享程序集复制到输出；校验并同步 `plugin.json`（版本号以项目文件为准）；带上分析器（禁止引用内核程序集、禁止可变静态状态）；`dotnet pack` 产出带私有依赖的插件包。
