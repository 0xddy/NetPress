using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using NetPress.Settings;

namespace NetPress.Plugins.RedisCache;

/// <summary>站点保存的 Redis 连接。修订号用于隔离配置变更前后的缓存数据。</summary>
internal sealed record RedisConfiguration
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 6379;
    public string? Username { get; set; }
    public string? ProtectedPassword { get; set; }
    public bool Tls { get; set; }
    public bool Enabled { get; set; }
    public Guid Revision { get; set; }
}

/// <summary>管理员提交的候选连接，空密码保留原值，显式清除标记删除原值。</summary>
internal sealed class RedisSettingsEdit
{
    public string? Host { get; set; }
    public int Port { get; set; } = 6379;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public bool ClearPassword { get; set; }
    public bool Tls { get; set; }
    public bool Enabled { get; set; }
}

/// <summary>断联期间发生过缓存失效的待轮转版本标记。</summary>
internal sealed class RedisRecoveryState
{
    public Guid? DirtyRevision { get; set; }
}

/// <summary>在站点数据库中保存连接，通过宿主的密钥环保护密码。</summary>
internal sealed class RedisSettings(ISettingStore settings, IDistributedLock writeLock, IDataProtectionProvider protection)
{
    internal const string Key = RedisCachePlugin.Id + ".connection";
    internal const string RecoveryKey = RedisCachePlugin.Id + ".recovery";
    internal const string PasswordPurpose = Key + ".password.v1";

    internal Task<RedisConfiguration?> ReadAsync(CancellationToken cancellationToken) =>
        settings.GetAsync(Key, RedisSettingsJson.Default.RedisConfiguration, cancellationToken);

    internal async Task<Guid?> ReadDirtyRevisionAsync(CancellationToken cancellationToken) =>
        (await settings.GetAsync(RecoveryKey, RedisSettingsJson.Default.RedisRecoveryState, cancellationToken))?.DirtyRevision;

    internal async Task MarkDirtyRevisionAsync(Guid revision, CancellationToken cancellationToken)
    {
        if (revision == Guid.Empty)
            return;
        await using var lease = await writeLock.AcquireAsync(RecoveryKey, cancellationToken);
        var current = await settings.GetAsync(RecoveryKey, RedisSettingsJson.Default.RedisRecoveryState, cancellationToken);
        if (current?.DirtyRevision == revision)
            return;
        await settings.SaveAsync(RecoveryKey,
            JsonSerializer.SerializeToElement(new RedisRecoveryState { DirtyRevision = revision }, RedisSettingsJson.Default.RedisRecoveryState),
            RedisCachePlugin.Id, cancellationToken);
    }

    internal async Task ClearDirtyRevisionAsync(Guid? expectedRevision, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(RecoveryKey, cancellationToken);
        if (expectedRevision is { } expected)
        {
            var current = await settings.GetAsync(RecoveryKey, RedisSettingsJson.Default.RedisRecoveryState, cancellationToken);
            if (current is null || current.DirtyRevision != expected)
                return;
        }
        await settings.DeleteAsync(RecoveryKey, cancellationToken);
    }

    internal async Task<(RedisConfiguration? Configuration, bool Rotated)> RotateIfCurrentAsync(Guid expectedRevision, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var current = await ReadAsync(cancellationToken);
        if (current is not { Enabled: true })
            return (current, false);
        if (current.Revision != expectedRevision)
            return (current, false);

        var next = current with { Revision = Guid.NewGuid() };
        await WriteAsync(next, cancellationToken);
        await ClearDirtyRevisionAsync(expectedRevision, cancellationToken);
        return (next, true);
    }

    internal async Task<RedisSettingsResult> SaveAsync(RedisSettingsEdit edit, CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        var current = await ReadAsync(cancellationToken) ?? new RedisConfiguration();
        var result = Prepare(edit, current);
        if (result.Configuration is not { } next || next == current)
            return result;

        next.Revision = Guid.NewGuid();
        await WriteAsync(next, cancellationToken);
        return result;
    }

    internal async Task<RedisSettingsResult> PrepareTestAsync(RedisSettingsEdit edit, CancellationToken cancellationToken) =>
        Prepare(edit, await ReadAsync(cancellationToken) ?? new RedisConfiguration());

    internal async Task RemoveAsync(CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        await settings.DeleteAsync(Key, cancellationToken);
    }

    internal async Task RotateAsync(CancellationToken cancellationToken)
    {
        await using var lease = await writeLock.AcquireAsync(Key, cancellationToken);
        if (await ReadAsync(cancellationToken) is { } current)
            await WriteAsync(current with { Revision = Guid.NewGuid() }, cancellationToken);
    }

    private Task WriteAsync(RedisConfiguration configuration, CancellationToken cancellationToken) =>
        settings.SaveAsync(Key, JsonSerializer.SerializeToElement(configuration, RedisSettingsJson.Default.RedisConfiguration),
            RedisCachePlugin.Id, cancellationToken);

    private RedisSettingsResult Prepare(RedisSettingsEdit edit, RedisConfiguration current)
    {
        var host = edit.Host?.Trim() ?? "";
        if (host.Length == 0 ? edit.Enabled : !IsHost(host))
            return new(null, "host", "Enter a Redis hostname or IP address without a scheme or port.");
        if (IPAddress.TryParse(host, out var address))
            host = address.ToString();
        if (edit.Port is < 1 or > 65535)
            return new(null, "port", "Enter a port between 1 and 65,535.");

        var username = string.IsNullOrEmpty(edit.Username) ? null : edit.Username;
        if (username is { } user && (user.Length > 512 || user.Any(char.IsControl)))
            return new(null, "username", "Enter a Redis ACL username with at most 512 characters and no control characters.");

        var replacesPassword = !string.IsNullOrEmpty(edit.Password);
        if (edit.Password is { Length: > 4096 })
            return new(null, "password", "Enter a password with at most 4,096 characters.");
        if (edit.ClearPassword && replacesPassword)
            return new(null, "password", "Enter a new password or clear the saved password. Choose one.");

        var password = current.ProtectedPassword;
        var connectionChanged = !string.Equals(host, current.Host, StringComparison.OrdinalIgnoreCase) ||
            edit.Port != current.Port || !string.Equals(username, current.Username, StringComparison.Ordinal) || edit.Tls != current.Tls;
        if (password is not null && connectionChanged && !replacesPassword && !edit.ClearPassword)
            return new(null, "password", "Changing the host, port, username, or TLS requires entering a password or clearing the saved password.");

        if (replacesPassword)
            password = protection.CreateProtector(PasswordPurpose).Protect(edit.Password!);
        else if (edit.ClearPassword)
            password = null;

        return new(current with
        {
            Host = host,
            Port = edit.Port,
            Username = username,
            ProtectedPassword = password,
            Tls = edit.Tls,
            Enabled = edit.Enabled,
        });
    }

    private static bool IsHost(string host) => host.Length <= 253 &&
        !host.Any(static character => char.IsWhiteSpace(character) || char.IsControl(character)) &&
        host.IndexOfAny(['/', '\\', '?', '#', '@', ',', '=']) < 0 &&
        (IPAddress.TryParse(host, out _) || Uri.CheckHostName(host) == UriHostNameType.Dns);
}

/// <summary>候选连接通过验证时携带连接，否则携带可以安全公开的字段提示。</summary>
internal sealed record RedisSettingsResult(RedisConfiguration? Configuration, string? Field = null, string? Message = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RedisConfiguration))]
[JsonSerializable(typeof(RedisRecoveryState))]
[JsonSerializable(typeof(RedisSettingsEdit))]
[JsonSerializable(typeof(RedisSettingsView))]
[JsonSerializable(typeof(RedisHealthView))]
[JsonSerializable(typeof(RedisTestView))]
internal sealed partial class RedisSettingsJson : JsonSerializerContext;
