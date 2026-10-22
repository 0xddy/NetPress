namespace NetPress.Kernel.Shells;

/// <summary>Shell 构建流程的步骤（见 13「Shell 构建流程」）。</summary>
public enum ShellBuildStep
{
    /// <summary>读站点描述、解析依赖与排序。</summary>
    Resolve,

    /// <summary>加载程序集、实例化入口类。</summary>
    Load,

    /// <summary>组装容器：转发宿主单例、核心服务、每个插件的 <see cref="Plugin.ConfigureServices"/>、服务替换冲突检查。</summary>
    ConfigureServices,

    /// <summary>每个插件的 <see cref="Plugin.Configure"/>。</summary>
    Configure,

    /// <summary>主题配置（阶段 2 第 4 周）。</summary>
    Theme,

    /// <summary>冻结钩子表与注册表，构建并校验容器。</summary>
    Freeze,

    /// <summary>插件登记的迁移（容器建好之后、分布式锁里）。</summary>
    Migrate,

    /// <summary>预热与就绪钩子。</summary>
    Ready,
}

/// <summary>Shell 构建失败。带着出错的步骤与插件 ID：旧 Shell 继续服务，后台和命令行能指出是谁、在哪一步出的问题。</summary>
public sealed class ShellBuildException : Exception
{
    /// <summary>创建异常。</summary>
    public ShellBuildException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public ShellBuildException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public ShellBuildException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建异常并记下步骤与插件。</summary>
    /// <param name="step">出错的步骤。</param>
    /// <param name="pluginId">相关插件；无法归属时为 <see langword="null"/>。</param>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public ShellBuildException(ShellBuildStep step, string? pluginId, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Step = step;
        PluginId = pluginId;
    }

    /// <summary>出错的步骤。</summary>
    public ShellBuildStep Step { get; }

    /// <summary>相关插件 ID；无法归属时为 <see langword="null"/>。</summary>
    public string? PluginId { get; }
}

/// <summary>Shell 尚未就绪（启动中，或安全模式也构建失败）。</summary>
public sealed class ShellNotReadyException : Exception
{
    /// <summary>创建异常。</summary>
    public ShellNotReadyException()
        : base("Shell 尚未就绪")
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public ShellNotReadyException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public ShellNotReadyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
