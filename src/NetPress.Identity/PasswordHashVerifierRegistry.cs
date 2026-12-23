using System.Diagnostics.CodeAnalysis;
using NetPress.Kernel.Shells;
using NetPress.Users;

namespace NetPress.Identity;

/// <summary>外部历史密码格式校验注册表实现：按非 Base64 前缀唯一匹配，构建期可写，冻结后只读。</summary>
public sealed class PasswordHashVerifierRegistry : IPasswordHashVerifierRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<Entry> _entries = [];

    /// <inheritdoc />
    public string Name => "password-hash-verifiers";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public void Add(string prefix, Func<string, string, bool> verify) => Add(prefix, verify, RegistrySet.CorePluginId);

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    /// <summary>按存储哈希查找唯一匹配的外部核验委托；未命中返回 <see langword="null"/>。</summary>
    /// <param name="storedHash">数据库中存储的密码哈希。</param>
    /// <returns>匹配的核验委托或 <see langword="null"/>。</returns>
    public Func<string, string, bool>? Find(string storedHash) => TryFind(storedHash, out _, out var verify) ? verify : null;

    internal bool TryFind(string? storedHash, [NotNullWhen(true)] out string? prefix, [NotNullWhen(true)] out Func<string, string, bool>? verify)
    {
        if (!string.IsNullOrEmpty(storedHash))
        {
            foreach (var entry in _entries)
            {
                if (storedHash.StartsWith(entry.Prefix, StringComparison.Ordinal))
                {
                    prefix = entry.Prefix;
                    verify = entry.Verify;
                    return true;
                }
            }
        }

        prefix = null;
        verify = null;
        return false;
    }

    internal static PasswordHashVerifierRegistry? Unwrap(IPasswordHashVerifierRegistry? registry) => registry switch
    {
        PasswordHashVerifierRegistry core => core,
        PluginView view => view.Core,
        _ => null,
    };

    private void Add(string prefix, Func<string, string, bool> verify, string pluginId)
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("外部密码校验注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记"); // i18n: ignore — 开发者诊断。
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        if (prefix.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException($"密码格式前缀「{prefix}」不能包含空白字符", nameof(prefix)); // i18n: ignore — 开发者诊断。
        }

        var first = prefix[0];
        if (char.IsAsciiLetterOrDigit(first) || first is '+' or '/' or '=')
        {
            throw new ArgumentException($"密码格式前缀「{prefix}」的首字符不能为 Base64 字符", nameof(prefix)); // i18n: ignore — 开发者诊断。
        }

        ArgumentNullException.ThrowIfNull(verify);
        foreach (var existing in _entries)
        {
            if (prefix.StartsWith(existing.Prefix, StringComparison.Ordinal) || existing.Prefix.StartsWith(prefix, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"密码格式前缀「{prefix}」与 {existing.PluginId} 已登记的前缀「{existing.Prefix}」重复或互为前缀"); // i18n: ignore — 开发者诊断。
            }
        }

        _entries.Add(new Entry(prefix, verify, pluginId));
    }

    private readonly record struct Entry(string Prefix, Func<string, string, bool> Verify, string PluginId);

    private sealed class PluginView(PasswordHashVerifierRegistry core, string pluginId) : IPasswordHashVerifierRegistry
    {
        internal PasswordHashVerifierRegistry Core => core;

        public string Name => core.Name;

        public void Add(string prefix, Func<string, string, bool> verify) => core.Add(prefix, verify, pluginId);
    }
}
