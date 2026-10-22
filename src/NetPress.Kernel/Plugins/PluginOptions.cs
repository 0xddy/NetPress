namespace NetPress.Kernel.Plugins;

/// <summary>插件加载选项，绑定配置节 <c>Plugins</c>。</summary>
public sealed class PluginOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Plugins";

    /// <summary>开发目录：插件项目的输出目录，或若干输出目录的父目录。重新编译后宿主自动重建 Shell。</summary>
    public IList<string> DevPaths { get; } = [];

    /// <summary>是否允许后台在运行期安装插件；关闭即「不可变部署模式」，只能启停预置的插件（阶段 5 生效）。</summary>
    public bool AllowRuntimeInstall { get; set; } = true;

    /// <summary>
    /// 动态加载前先把插件目录复制到影子目录再加载。开发目录必须开：Windows 上被加载的程序集文件处于锁定状态，
    /// 不复制的话 <c>dotnet watch build</c> 写不回输出目录。
    /// </summary>
    public bool ShadowCopy { get; set; } = true;

    /// <summary>影子目录；缺省为系统临时目录下的 <c>netpress/shadow</c>。宿主通常指到数据目录下。</summary>
    public string? ShadowCopyDirectory { get; set; }

    /// <summary>是否监视开发目录的变化并自动重建 Shell。</summary>
    public bool WatchDevPaths { get; set; } = true;

    /// <summary>开发目录变化后等待多久没有新变化才重建（一次编译会写多个文件）。</summary>
    public TimeSpan DevReloadDelay { get; set; } = TimeSpan.FromMilliseconds(500);
}
