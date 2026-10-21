using NuGet.Versioning;

namespace NetPress;

/// <summary>当前插件的身份信息：ID、版本、安装目录。所有注册都自动记到它名下。</summary>
/// <param name="Id">插件 ID，反向域名风格、全局唯一，同时是钩子 ID 前缀、text domain 默认值、表名前缀、静态资源路径段。</param>
/// <param name="Version">插件版本。</param>
/// <param name="Directory">插件包解压后的目录，用于定位模板、区块定义、静态资源等约定文件。</param>
/// <param name="IsBuiltIn">是否随宿主发布的内置模块。</param>
public sealed record PluginContext(string Id, SemanticVersion Version, string Directory, bool IsBuiltIn);
