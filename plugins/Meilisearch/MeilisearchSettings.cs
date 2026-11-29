using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Plugins.Meilisearch;

/// <summary>站点保存的 Meilisearch 连接配置。</summary>
internal sealed record MeilisearchConfiguration
{
    public string Endpoint { get; set; } = "";

    public string IndexUid { get; set; } = "netpress_contents";

    public string? ProtectedApiKey { get; set; }

    public int TimeoutSeconds { get; set; } = 5;

    public bool Enabled { get; set; }

    public Guid Revision { get; set; }

    internal bool IsActive => Enabled && !string.IsNullOrWhiteSpace(Endpoint);
}

/// <summary>管理员提交的 Meilisearch 连接编辑请求。</summary>
internal sealed class MeilisearchSettingsEdit
{
    public string? Endpoint { get; set; }

    public string? IndexUid { get; set; }

    public string? ApiKey { get; set; }

    public bool ClearApiKey { get; set; }

    public int TimeoutSeconds { get; set; } = 5;

    public bool Enabled { get; set; }
}

/// <summary>后台回显的连接配置（绝不回显明文 API Key）。</summary>
internal sealed class MeilisearchSettingsView
{
    public string Endpoint { get; set; } = "";

    public string IndexUid { get; set; } = "netpress_contents";

    public int TimeoutSeconds { get; set; } = 5;

    public bool Enabled { get; set; }

    public bool HasApiKey { get; set; }

    public bool NeedsRebuild { get; set; }

    public bool SwitchedBackToLocal { get; set; }
}

/// <summary>后台手动触发重建的响应。</summary>
internal sealed class MeilisearchRebuildView
{
    public string Provider { get; set; } = MeilisearchSearchProvider.ProviderName;

    public int Indexed { get; set; }

    public int Skipped { get; set; }

    public long ElapsedMs { get; set; }
}

/// <summary>连通性测试响应。</summary>
internal sealed class MeilisearchTestView
{
    public bool Healthy { get; set; }

    public string? Status { get; set; }

    public long? DocumentCount { get; set; }

    public string? Message { get; set; }
}

/// <summary>配置验证结果。</summary>
internal sealed record MeilisearchSettingsResult(
    MeilisearchConfiguration? Configuration,
    string? Field = null,
    string? Message = null,
    bool NeedsRebuild = false,
    bool SwitchedBackToLocal = false);

/// <summary>Shell 级 Meilisearch 运行态配置快照（含索引设置同步修订号，避免每次查询查库）。</summary>
internal sealed class MeilisearchRuntimeState
{
    private readonly Lock _gate = new();
    private MeilisearchConfiguration _current = new();
    private Guid _settingsSyncedRevision;

    internal MeilisearchConfiguration Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    internal void Update(MeilisearchConfiguration? configuration)
    {
        lock (_gate)
        {
            _current = configuration ?? new MeilisearchConfiguration();
        }
    }

    internal bool NeedsIndexSettingsSync(Guid revision)
    {
        lock (_gate)
        {
            return revision != Guid.Empty && _settingsSyncedRevision != revision;
        }
    }

    internal void MarkIndexSettingsSynced(Guid revision)
    {
        lock (_gate)
        {
            _settingsSyncedRevision = revision;
        }
    }
}

/// <summary>Meilisearch 连接设置读写与密钥保护服务。</summary>
internal sealed partial class MeilisearchSettings(
    ISettingStore settings,
    IDistributedLock writeLock,
    IDataProtectionProvider protection,
    MeilisearchRuntimeState runtimeState,
    ISiteInfo? siteInfo = null)
{
    internal const string Key = MeilisearchPlugin.Id + ".connection";
    internal const string ApiKeyPurpose = Key + ".api-key.v1";

    [GeneratedRegex("^[a-zA-Z0-9_-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex IndexUidPattern();

    /// <summary>按站点唯一标识生成隔离的默认索引名，防止多站点共用同一 Meilisearch 实例时互相清空覆盖。</summary>
    internal string DefaultIndexUid()
    {
        var uid = siteInfo?.Current.Uid ?? Guid.Empty;
        return uid == Guid.Empty
            ? "netpress_contents"
            : $"netpress_{uid:N}"[..17];
    }

    internal async Task<MeilisearchConfiguration> ReadAsync(CancellationToken cancellationToken)
    {
        var config = await settings.GetAsync(Key, MeilisearchJson.Default.MeilisearchConfiguration, cancellationToken)
            ?? new MeilisearchConfiguration { IndexUid = DefaultIndexUid() };
        runtimeState.Update(config);
        return config;
    }

    internal async Task<MeilisearchSettingsResult> SaveAsync(MeilisearchSettingsEdit edit, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var current = await ReadAsync(cancellationToken);
        var result = Prepare(edit, current);
        if (result.Configuration is not { } next)
        {
            return result;
        }

        var targetChanged = !string.Equals(next.Endpoint, current.Endpoint, StringComparison.Ordinal)
            || !string.Equals(next.IndexUid, current.IndexUid, StringComparison.Ordinal)
            || (!current.Enabled && next.Enabled);
        var switchedBackToLocal = current.IsActive && !next.IsActive;

        if (next == current)
        {
            return result with { NeedsRebuild = false, SwitchedBackToLocal = false };
        }

        next = next with { Revision = Guid.NewGuid() };
        await settings.SaveAsync(
            Key,
            JsonSerializer.SerializeToElement(next, MeilisearchJson.Default.MeilisearchConfiguration),
            MeilisearchPlugin.Id,
            cancellationToken);
        runtimeState.Update(next);
        return new MeilisearchSettingsResult(next, NeedsRebuild: targetChanged && next.IsActive, SwitchedBackToLocal: switchedBackToLocal);
    }

    internal async Task<MeilisearchSettingsResult> PrepareTestAsync(MeilisearchSettingsEdit edit, CancellationToken cancellationToken) =>
        Prepare(edit, await ReadAsync(cancellationToken));

    internal async Task<bool> RemoveAsync(CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var current = await ReadAsync(cancellationToken);
        var wasActive = current.IsActive;
        await settings.DeleteAsync(Key, cancellationToken);
        runtimeState.Update(new MeilisearchConfiguration { IndexUid = DefaultIndexUid() });
        return wasActive;
    }

    internal string? UnprotectApiKey(string? protectedKey)
    {
        if (string.IsNullOrEmpty(protectedKey))
        {
            return null;
        }

        return protection.CreateProtector(ApiKeyPurpose).Unprotect(protectedKey);
    }

    private MeilisearchSettingsResult Prepare(MeilisearchSettingsEdit edit, MeilisearchConfiguration current)
    {
        var endpoint = edit.Endpoint?.Trim().TrimEnd('/') ?? "";
        if (endpoint.Length == 0)
        {
            if (edit.Enabled)
            {
                return new(null, "endpoint", "Enter a valid http:// or https:// Meilisearch endpoint URL.");
            }
        }
        else if (!TryNormalizeEndpoint(endpoint, out endpoint))
        {
            return new(null, "endpoint", "Enter a valid http:// or https:// Meilisearch endpoint URL without query or fragment.");
        }

        var indexUid = string.IsNullOrWhiteSpace(edit.IndexUid) ? DefaultIndexUid() : edit.IndexUid.Trim();
        if (!IndexUidPattern().IsMatch(indexUid))
        {
            return new(null, "indexUid", "Index UID must be 1–128 characters containing only ASCII letters, digits, hyphens, or underscores.");
        }

        var timeout = edit.TimeoutSeconds <= 0 ? 5 : edit.TimeoutSeconds;
        if (timeout is < 1 or > 30)
        {
            return new(null, "timeoutSeconds", "Timeout must be between 1 and 30 seconds.");
        }

        var replacesKey = !string.IsNullOrEmpty(edit.ApiKey);
        if (edit.ApiKey is { Length: > 4096 })
        {
            return new(null, "apiKey", "API key must be at most 4,096 characters.");
        }

        if (edit.ClearApiKey && replacesKey)
        {
            return new(null, "apiKey", "Enter a new API key or clear the saved key, not both.");
        }

        var endpointChanged = !string.Equals(endpoint, current.Endpoint, StringComparison.Ordinal);
        if (current.ProtectedApiKey is not null && endpointChanged && !replacesKey && !edit.ClearApiKey)
        {
            return new(null, "apiKey", "Changing the endpoint URL requires re-entering the API key or clearing the saved key.");
        }

        var protectedKey = current.ProtectedApiKey;
        if (replacesKey)
        {
            protectedKey = protection.CreateProtector(ApiKeyPurpose).Protect(edit.ApiKey!);
        }
        else if (edit.ClearApiKey)
        {
            protectedKey = null;
        }

        return new(current with
        {
            Endpoint = endpoint,
            IndexUid = indexUid,
            ProtectedApiKey = protectedKey,
            TimeoutSeconds = timeout,
            Enabled = edit.Enabled,
        });
    }

    private static bool TryNormalizeEndpoint(string raw, out string normalized)
    {
        normalized = "";
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        // scheme 与 host 按 RFC 3986 小写归一化，path 保留原大小写以区分大小写敏感的反向代理路径。
        var authority = uri.GetLeftPart(UriPartial.Authority);
        var path = uri.AbsolutePath.TrimEnd('/');
        normalized = path.Length == 0 ? authority : authority + path;
        return normalized.Length > 0;
    }
}
