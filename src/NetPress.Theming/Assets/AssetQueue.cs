using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using NetPress.Assets;

namespace NetPress.Theming.Assets;

/// <summary>本次请求的资源队列（请求作用域）。</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "就是一个队列：按排队顺序输出")]
public sealed class AssetQueue(IAssetRegistry registry, ILogger<AssetQueue> logger) : IAssetQueue
{
    private readonly List<string> _handles = [];
    private readonly HashSet<string> _dequeued = new(StringComparer.Ordinal);
    private readonly List<string> _inlineStyles = [];
    private readonly List<(string Js, bool InHead)> _inlineScripts = [];
    private string? _nonce;

    /// <summary>日志（给 <see cref="PageAssets"/> 用）。</summary>
    internal ILogger Logger { get; } = logger;

    /// <inheritdoc />
    public string Nonce => _nonce ??= Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));   // 十六进制：没有 + / =，模板里 {{ csp_nonce }} 不会被编码成实体

    /// <inheritdoc />
    public IReadOnlyList<string> Handles => _handles;

    internal long MutationVersion { get; private set; }

    /// <summary>内联样式，按加入顺序。</summary>
    public IReadOnlyList<string> InlineStyles => _inlineStyles;

    /// <summary>内联脚本，按加入顺序。</summary>
    public IReadOnlyList<(string Js, bool InHead)> InlineScripts => _inlineScripts;

    /// <inheritdoc />
    public void Enqueue(string handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        MutationVersion++;
        if (registry.Find(handle) is null)
        {
            ThemingLog.UnknownAsset(logger, handle);
            return;
        }

        _dequeued.Remove(handle);
        if (!_handles.Contains(handle, StringComparer.Ordinal))
        {
            _handles.Add(handle);
        }
    }

    /// <inheritdoc />
    public void Dequeue(string handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        MutationVersion++;
        _handles.Remove(handle);
        _dequeued.Add(handle);
    }

    /// <inheritdoc />
    public bool IsEnqueued(string handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return !_dequeued.Contains(handle) && (_handles.Contains(handle, StringComparer.Ordinal) || registry.Find(handle)?.Always == true);
    }

    /// <summary>是否被显式取消（<c>Always</c> 的也不再输出）。</summary>
    /// <param name="handle">句柄。</param>
    /// <returns>是否取消。</returns>
    public bool IsDequeued(string handle) => _dequeued.Contains(handle);

    /// <inheritdoc />
    public void AddInlineStyle(string css)
    {
        ArgumentNullException.ThrowIfNull(css);
        MutationVersion++;
        _inlineStyles.Add(css);
    }

    /// <inheritdoc />
    public void AddInlineScript(string js, bool inHead = false)
    {
        ArgumentNullException.ThrowIfNull(js);
        MutationVersion++;
        _inlineScripts.Add((js, inHead));
    }
}
