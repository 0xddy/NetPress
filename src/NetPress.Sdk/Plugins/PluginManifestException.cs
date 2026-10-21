namespace NetPress.Plugins;

/// <summary>插件清单不合法。<see cref="Errors"/> 列出全部问题，便于一次改完。</summary>
public sealed class PluginManifestException : Exception
{
    /// <summary>创建异常。</summary>
    public PluginManifestException()
        : this(["插件清单不合法。"])
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">消息。</param>
    public PluginManifestException(string message)
        : this([message])
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">消息。</param>
    /// <param name="innerException">内部异常。</param>
    public PluginManifestException(string message, Exception? innerException)
        : this([message], innerException)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="errors">全部问题。</param>
    /// <param name="innerException">内部异常。</param>
    public PluginManifestException(IReadOnlyList<string> errors, Exception? innerException = null)
        : base(string.Join(" ", errors ?? throw new ArgumentNullException(nameof(errors))), innerException)
    {
        Errors = errors;
    }

    /// <summary>全部问题。</summary>
    public IReadOnlyList<string> Errors { get; }
}
