namespace NetPress.Kernel.Hooks;

/// <summary>钩子表构建失败：处理器 ID 重复、before / after 约束成环等。带着插件 ID，后台能指出是谁的问题。</summary>
public sealed class HookBuildException : Exception
{
    /// <summary>创建异常。</summary>
    public HookBuildException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public HookBuildException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public HookBuildException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建异常并记下相关插件。</summary>
    /// <param name="message">说明。</param>
    /// <param name="pluginId">相关插件 ID。</param>
    public HookBuildException(string message, string? pluginId)
        : base(message)
    {
        PluginId = pluginId;
    }

    /// <summary>相关插件 ID；无法归属时为 <see langword="null"/>。</summary>
    public string? PluginId { get; }
}

/// <summary>同一钩子嵌套触发超过深度上限，通常是「在 Filter 里触发同一个 Filter」造成的死循环。</summary>
public sealed class HookRecursionException : Exception
{
    /// <summary>创建异常。</summary>
    public HookRecursionException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public HookRecursionException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public HookRecursionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建异常并记下钩子与上限。</summary>
    /// <param name="hook">钩子名。</param>
    /// <param name="maxDepth">深度上限。</param>
    public HookRecursionException(string hook, int maxDepth)
        : base($"钩子 {hook} 的嵌套触发深度超过 {maxDepth} 层，疑似处理器里触发了同一个钩子")
    {
        Hook = hook;
        MaxDepth = maxDepth;
    }

    /// <summary>钩子名。</summary>
    public string? Hook { get; }

    /// <summary>深度上限。</summary>
    public int MaxDepth { get; }
}
