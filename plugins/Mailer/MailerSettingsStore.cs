using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Settings;

namespace NetPress.Plugins.Mailer;

/// <summary>配置并发冲突异常（乐观锁版本不匹配，由 API 层映射为 HTTP 409）。</summary>
public sealed class MailerConflictException(string message) : Exception(message);

/// <summary>
/// 进程内热快照：供同步属性（<see cref="NetPress.Mail.IMailTransport.IsConfigured"/>、<see cref="NetPress.Mail.IMailTransport.Name"/>）
/// 与同步钩子（<see cref="NetPress.Mail.MailHooks.Sending"/>）零阻塞读取；始终持有独立不可共享的深拷贝副本，并拒绝版本倒退。
/// </summary>
public sealed class MailerRuntimeState
{
    private readonly Lock _gate = new();
    private volatile MailerSettings _snapshot = new();
    private volatile bool _loaded;

    /// <summary>当前只读快照。</summary>
    public MailerSettings Current => _snapshot;

    /// <summary>是否已从数据库加载过至少一次。</summary>
    public bool IsLoaded => _loaded;

    /// <summary>原子更新快照（始终拷贝副本，且非强制写入时拒绝旧版本覆盖新版本）。</summary>
    public void Update(MailerSettings settings, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var copy = Clone(settings);
        lock (_gate)
        {
            if (!force && _loaded && copy.Version < _snapshot.Version)
            {
                return;
            }

            _snapshot = copy;
            _loaded = true;
        }
    }

    internal static MailerSettings Clone(MailerSettings source) => new()
    {
        Version = source.Version,
        PrimaryConnectionId = source.PrimaryConnectionId,
        FallbackConnectionId = source.FallbackConnectionId,
        DefaultFromEmail = source.DefaultFromEmail,
        DefaultFromName = source.DefaultFromName,
        ForceFromEmail = source.ForceFromEmail,
        ForceFromName = source.ForceFromName,
        DefaultReplyTo = source.DefaultReplyTo,
        EnableLogging = source.EnableLogging,
        StoreBodyInLogs = source.StoreBodyInLogs,
        LogRetentionDays = source.LogRetentionDays,
        Connections = source.Connections.Select(static c => new MailerConnection
        {
            Id = c.Id,
            Name = c.Name,
            Provider = c.Provider,
            Enabled = c.Enabled,
            FromEmail = c.FromEmail,
            FromName = c.FromName,
            SenderMatch = c.SenderMatch,
            SmtpHost = c.SmtpHost,
            SmtpPort = c.SmtpPort,
            SmtpSecurity = c.SmtpSecurity,
            SmtpAuth = c.SmtpAuth,
            SmtpUserName = c.SmtpUserName,
            ApiDomain = c.ApiDomain,
            ApiRegion = c.ApiRegion,
            ApiAccountId = c.ApiAccountId,
            ProtectedSecret = c.ProtectedSecret,
            TimeoutSeconds = c.TimeoutSeconds,
        }).ToList(),
    };
}

/// <summary>邮件插件配置读写与连接管理（密钥通过 Data Protection 加密保存，支持部署环境变量覆写与端点绑定）。</summary>
public sealed class MailerSettingsStore
{
    private readonly ISettingStore _store;
    private readonly IDistributedLock _locks;
    private readonly IConfiguration? _configuration;
    private readonly IDataProtector _protector;
    private readonly MailerRuntimeState _runtimeState;
    private readonly ILogger<MailerSettingsStore> _logger;

    public MailerSettingsStore(
        ISettingStore store,
        IDistributedLock locks,
        IDataProtectionProvider dataProtection,
        MailerRuntimeState runtimeState,
        ILogger<MailerSettingsStore> logger,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(locks);
        ArgumentNullException.ThrowIfNull(dataProtection);
        ArgumentNullException.ThrowIfNull(runtimeState);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _locks = locks;
        _configuration = configuration;
        _protector = dataProtection.CreateProtector(MailerIds.SecretProtectionPurpose);
        _runtimeState = runtimeState;
        _logger = logger;
    }

    /// <summary>读取当前持久化配置并返回独立副本，同时安全刷新热快照（不会将可变实例暴露给快照）。</summary>
    public async Task<MailerSettings> ReadAsync(CancellationToken cancellationToken = default)
    {
        var settings = await ReadRawAsync(cancellationToken);
        _runtimeState.Update(settings);
        return settings;
    }

    /// <summary>更新全局发信策略与日志设置（在独立副本上完成全部校验后再持久化与发布快照）。</summary>
    public async Task<MailerSettings?> UpdateGlobalAsync(
        MailerSettingsUpdateRequest edit,
        IStringLocalizer? localizer = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        await using var lease = await _locks.AcquireAsync(MailerIds.SettingsLock, cancellationToken);
        var current = await ReadRawAsync(cancellationToken);
        if (edit.Version > 0 && current.Version != edit.Version)
        {
            return null;
        }

        var draft = MailerRuntimeState.Clone(current);
        if (edit.PrimaryConnectionId is not null)
        {
            draft.PrimaryConnectionId = edit.PrimaryConnectionId.Trim();
        }

        if (edit.FallbackConnectionId is not null)
        {
            draft.FallbackConnectionId = edit.FallbackConnectionId.Trim();
        }

        if (edit.DefaultFromEmail is not null)
        {
            draft.DefaultFromEmail = ValidateOptionalEmail(edit.DefaultFromEmail, L(localizer, "Default From Email address is invalid."));
        }

        if (edit.DefaultFromName is not null)
        {
            draft.DefaultFromName = SanitizeSingleLine(edit.DefaultFromName, 120);
        }

        if (edit.ForceFromEmail is { } forceEmail)
        {
            draft.ForceFromEmail = forceEmail;
        }

        if (edit.ForceFromName is { } forceName)
        {
            draft.ForceFromName = forceName;
        }

        if (edit.DefaultReplyTo is not null)
        {
            draft.DefaultReplyTo = ValidateOptionalEmail(edit.DefaultReplyTo, L(localizer, "Default Reply-To email address is invalid."));
        }

        if (edit.EnableLogging is { } enableLogging)
        {
            draft.EnableLogging = enableLogging;
        }

        if (edit.StoreBodyInLogs is { } storeBody)
        {
            draft.StoreBodyInLogs = storeBody;
        }

        if (edit.LogRetentionDays is { } retentionDays)
        {
            if (retentionDays is < 0 or > 3650)
            {
                throw new InvalidDataException(L(localizer, "Log retention days must be between 0 and 3650."));
            }

            draft.LogRetentionDays = retentionDays;
        }

        ValidateRouting(draft);
        return await SaveInternalAsync(draft, cancellationToken);
    }

    /// <summary>新增或编辑发信通道（强制凭证与服务商/端点绑定，防止切换端点时泄漏旧密钥）。</summary>
    public async Task<(MailerSettings Settings, MailerConnection Connection)> UpsertConnectionAsync(
        string? connectionId,
        MailerConnectionUpsertRequest request,
        IStringLocalizer? localizer = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var lease = await _locks.AcquireAsync(MailerIds.SettingsLock, cancellationToken);
        var current = await ReadRawAsync(cancellationToken);
        if (request.ExpectedVersion is { } expectedVersion && expectedVersion > 0 && current.Version != expectedVersion)
        {
            throw new MailerConflictException(L(localizer, "Settings were modified by another session. Please refresh and try again."));
        }

        var draft = MailerRuntimeState.Clone(current);
        var isNew = string.IsNullOrWhiteSpace(connectionId);
        MailerConnection target;
        string prevProvider = "";
        string prevSmtpHost = "";
        int prevSmtpPort = 0;
        string prevApiRegion = "";
        bool hadProtectedSecret = false;

        if (isNew)
        {
            if (draft.Connections.Count >= 20)
            {
                throw new InvalidDataException(L(localizer, "Maximum number of mail connections (20) reached."));
            }

            string newId;
            do
            {
                newId = RandomNumberGenerator.GetHexString(12, lowercase: true);
            }
            while (draft.Connections.Any(c => string.Equals(c.Id, newId, StringComparison.Ordinal)));

            target = new MailerConnection { Id = newId };
        }
        else
        {
            target = draft.Connections.FirstOrDefault(c => string.Equals(c.Id, connectionId, StringComparison.Ordinal))
                ?? throw new KeyNotFoundException(L(localizer, "Mail connection not found."));
            prevProvider = target.Provider;
            prevSmtpHost = target.SmtpHost;
            prevSmtpPort = target.SmtpPort;
            prevApiRegion = target.ApiRegion;
            hadProtectedSecret = !string.IsNullOrWhiteSpace(target.ProtectedSecret);
        }

        var provider = (request.Provider ?? "").Trim().ToLowerInvariant();
        if (!MailerIds.Providers.IsSupported(provider))
        {
            throw new InvalidDataException(L(localizer, "Unsupported mail provider."));
        }

        var name = SanitizeSingleLine(request.Name, 80);
        if (name.Length == 0)
        {
            throw new InvalidDataException(L(localizer, "Connection name is required."));
        }

        target.Name = name;
        target.Provider = provider;
        target.Enabled = request.Enabled;
        target.FromEmail = ValidateOptionalEmail(request.FromEmail, L(localizer, "Connection From Email address is invalid."));
        target.FromName = SanitizeSingleLine(request.FromName, 120);
        target.SenderMatch = ValidateSenderMatch(request.SenderMatch, localizer);
        target.TimeoutSeconds = Math.Clamp(request.TimeoutSeconds ?? target.TimeoutSeconds, 3, 60);

        if (provider == MailerIds.Providers.Smtp)
        {
            var host = SanitizeSingleLine(request.SmtpHost, 253);
            if (host.Length == 0 || host.Any(char.IsWhiteSpace))
            {
                throw new InvalidDataException(L(localizer, "SMTP host is invalid."));
            }

            var port = request.SmtpPort ?? 587;
            if (port is < 1 or > 65535)
            {
                throw new InvalidDataException(L(localizer, "SMTP port must be between 1 and 65535."));
            }

            var security = (request.SmtpSecurity ?? MailerIds.SmtpSecurity.Auto).Trim().ToLowerInvariant();
            if (!MailerIds.SmtpSecurity.IsSupported(security))
            {
                throw new InvalidDataException(L(localizer, "SMTP encryption mode is invalid."));
            }

            target.SmtpHost = host;
            target.SmtpPort = port;
            target.SmtpSecurity = security;
            target.SmtpAuth = request.SmtpAuth ?? true;
            target.SmtpUserName = SanitizeSingleLine(request.SmtpUserName, 254);
            target.ApiDomain = "";
            target.ApiRegion = "";
            target.ApiAccountId = "";
        }
        else
        {
            target.SmtpHost = "";
            target.SmtpPort = 587;
            target.SmtpSecurity = MailerIds.SmtpSecurity.Auto;
            target.SmtpAuth = false;
            target.SmtpUserName = "";

            target.ApiDomain = SanitizeSingleLine(request.ApiDomain, 253).ToLowerInvariant();
            target.ApiRegion = SanitizeSingleLine(request.ApiRegion, 40).ToLowerInvariant();
            target.ApiAccountId = SanitizeSingleLine(request.ApiAccountId, 128);

            if (provider == MailerIds.Providers.Mailgun)
            {
                if (target.ApiDomain.Length == 0 || !target.ApiDomain.Contains('.', StringComparison.Ordinal) || target.ApiDomain.Any(char.IsWhiteSpace))
                {
                    throw new InvalidDataException(L(localizer, "Mailgun sending domain is invalid."));
                }

                target.ApiRegion = target.ApiRegion == "eu" ? "eu" : "us";
            }
            else if (provider == MailerIds.Providers.AliyunDm)
            {
                if (target.ApiAccountId.Length == 0)
                {
                    throw new InvalidDataException(L(localizer, "Aliyun AccessKey ID is required."));
                }

                target.ApiRegion = target.ApiRegion is "ap-southeast-1" or "ap-southeast-2" ? target.ApiRegion : "cn-hangzhou";
            }
            else if (provider == MailerIds.Providers.Postmark)
            {
                target.ApiAccountId = target.ApiAccountId.Length > 0 ? target.ApiAccountId : "outbound";
            }
        }

        // 身份边界校验：禁止将已有密钥沿用到不同的服务商、SMTP 主机/端口或区域端点。
        var boundaryChanged = !isNew && (
            !string.Equals(prevProvider, target.Provider, StringComparison.OrdinalIgnoreCase)
            || (target.Provider == MailerIds.Providers.Smtp
                && (!string.Equals(prevSmtpHost, target.SmtpHost, StringComparison.OrdinalIgnoreCase) || prevSmtpPort != target.SmtpPort))
            || (target.Provider is MailerIds.Providers.Mailgun or MailerIds.Providers.AliyunDm
                && !string.Equals(prevApiRegion, target.ApiRegion, StringComparison.OrdinalIgnoreCase)));

        if (boundaryChanged && HasDeploymentSecret(target.Id))
        {
            throw new InvalidDataException(L(localizer, "This connection's secret is managed by server configuration and cannot be reassigned to a different provider or endpoint."));
        }

        var suppliedNewSecret = !string.IsNullOrWhiteSpace(request.Secret);
        if (boundaryChanged && !suppliedNewSecret)
        {
            target.ProtectedSecret = null;
        }

        if (request.ClearSecret)
        {
            target.ProtectedSecret = null;
        }
        else if (suppliedNewSecret)
        {
            var rawSecret = request.Secret!.Trim();
            if (rawSecret.Length > 512 || rawSecret.Any(char.IsControl))
            {
                throw new InvalidDataException(L(localizer, "API key or password format is invalid."));
            }

            target.ProtectedSecret = _protector.Protect(rawSecret);
        }

        // 校验必需密钥（允许通过部署环境变量提供；边界变更后若 SMTP 开启认证且曾配置过密码，也必须重新提供）
        var resolvedSecret = ResolveSecret(target);
        if (provider != MailerIds.Providers.Smtp && string.IsNullOrEmpty(resolvedSecret))
        {
            throw new InvalidDataException(provider == MailerIds.Providers.AliyunDm
                ? L(localizer, "Aliyun AccessKey Secret is required.")
                : L(localizer, "Provider API key is required."));
        }

        if (provider == MailerIds.Providers.Smtp && target.SmtpAuth)
        {
            if (string.IsNullOrEmpty(target.SmtpUserName))
            {
                throw new InvalidDataException(L(localizer, "SMTP username is required when authentication is enabled."));
            }

            if (boundaryChanged && hadProtectedSecret && !suppliedNewSecret && string.IsNullOrEmpty(resolvedSecret))
            {
                throw new InvalidDataException(L(localizer, "Changing the SMTP host or port requires re-entering the SMTP password."));
            }
        }

        if (isNew)
        {
            draft.Connections.Add(target);
        }

        if (request.SetAsPrimary || (isNew && string.IsNullOrEmpty(draft.PrimaryConnectionId) && target.Enabled))
        {
            draft.PrimaryConnectionId = target.Id;
            if (string.Equals(draft.FallbackConnectionId, target.Id, StringComparison.Ordinal))
            {
                draft.FallbackConnectionId = "";
            }
        }
        else if (request.SetAsFallback && !string.Equals(draft.PrimaryConnectionId, target.Id, StringComparison.Ordinal))
        {
            draft.FallbackConnectionId = target.Id;
        }

        ValidateRouting(draft);
        var saved = await SaveInternalAsync(draft, cancellationToken);
        var savedConn = saved.Connections.First(c => string.Equals(c.Id, target.Id, StringComparison.Ordinal));
        return (saved, savedConn);
    }

    /// <summary>删除指定发信通道并自动清理失效的主备引用。</summary>
    public async Task<MailerSettings> DeleteConnectionAsync(
        string connectionId,
        IStringLocalizer? localizer = null,
        CancellationToken cancellationToken = default)
    {
        await using var lease = await _locks.AcquireAsync(MailerIds.SettingsLock, cancellationToken);
        var current = await ReadRawAsync(cancellationToken);
        var draft = MailerRuntimeState.Clone(current);
        var removed = draft.Connections.RemoveAll(c => string.Equals(c.Id, connectionId, StringComparison.Ordinal));
        if (removed == 0)
        {
            throw new KeyNotFoundException(L(localizer, "Mail connection not found."));
        }

        if (string.Equals(draft.PrimaryConnectionId, connectionId, StringComparison.Ordinal))
        {
            draft.PrimaryConnectionId = draft.Connections.FirstOrDefault(static c => c.Enabled)?.Id ?? "";
        }

        if (string.Equals(draft.FallbackConnectionId, connectionId, StringComparison.Ordinal))
        {
            draft.FallbackConnectionId = "";
        }

        ValidateRouting(draft);
        return await SaveInternalAsync(draft, cancellationToken);
    }

    /// <summary>设为主通道或备用通道。</summary>
    public async Task<MailerSettings> SetRoleAsync(
        string connectionId,
        bool asPrimary,
        bool clear = false,
        IStringLocalizer? localizer = null,
        CancellationToken cancellationToken = default)
    {
        await using var lease = await _locks.AcquireAsync(MailerIds.SettingsLock, cancellationToken);
        var current = await ReadRawAsync(cancellationToken);
        var draft = MailerRuntimeState.Clone(current);
        if (!clear)
        {
            var conn = draft.Connections.FirstOrDefault(c => string.Equals(c.Id, connectionId, StringComparison.Ordinal))
                ?? throw new KeyNotFoundException(L(localizer, "Mail connection not found."));
            if (!conn.Enabled)
            {
                throw new InvalidDataException(L(localizer, "Enable this connection before assigning it as primary or fallback."));
            }
        }

        if (asPrimary)
        {
            draft.PrimaryConnectionId = clear ? "" : connectionId;
            if (!clear && string.Equals(draft.FallbackConnectionId, connectionId, StringComparison.Ordinal))
            {
                draft.FallbackConnectionId = "";
            }
        }
        else
        {
            if (!clear && string.Equals(draft.PrimaryConnectionId, connectionId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(L(localizer, "Fallback connection cannot be the same as the primary connection."));
            }

            draft.FallbackConnectionId = clear ? "" : connectionId;
        }

        ValidateRouting(draft);
        return await SaveInternalAsync(draft, cancellationToken);
    }

    /// <summary>解析通道明文密钥（部署环境变量优先于加密存储）。</summary>
    public string? ResolveSecret(MailerConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var envKey = _configuration?[$"Mailer:Connections:{connection.Id}:Secret"]?.Trim();
        if (!string.IsNullOrEmpty(envKey))
        {
            return envKey;
        }

        if (string.IsNullOrWhiteSpace(connection.ProtectedSecret))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(connection.ProtectedSecret);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "解密邮件通道 {ConnectionId} 的密钥失败，请重新保存密钥。", connection.Id);
            return null;
        }
    }

    /// <summary>判断某通道是否由部署环境变量接管密钥。</summary>
    public bool HasDeploymentSecret(string connectionId) =>
        !string.IsNullOrWhiteSpace(_configuration?[$"Mailer:Connections:{connectionId}:Secret"]);

    /// <summary>构造只读视图（隐去所有敏感密钥）。</summary>
    public MailerSettingsView ToView(MailerSettings settings, bool canManage, bool hostConfigured, string hostTransportName, string activeTransportName)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new MailerSettingsView
        {
            Version = settings.Version,
            CanManage = canManage,
            HostTransportConfigured = hostConfigured,
            HostTransportName = hostTransportName,
            ActiveTransportName = activeTransportName,
            PrimaryConnectionId = settings.PrimaryConnectionId,
            FallbackConnectionId = settings.FallbackConnectionId,
            DefaultFromEmail = settings.DefaultFromEmail,
            DefaultFromName = settings.DefaultFromName,
            ForceFromEmail = settings.ForceFromEmail,
            ForceFromName = settings.ForceFromName,
            DefaultReplyTo = settings.DefaultReplyTo,
            EnableLogging = settings.EnableLogging,
            StoreBodyInLogs = settings.StoreBodyInLogs,
            LogRetentionDays = settings.LogRetentionDays,
            Connections = settings.Connections.Select(c => new MailerConnectionView
            {
                Id = c.Id,
                Name = c.Name,
                Provider = c.Provider,
                Enabled = c.Enabled,
                IsPrimary = string.Equals(c.Id, settings.PrimaryConnectionId, StringComparison.Ordinal),
                IsFallback = string.Equals(c.Id, settings.FallbackConnectionId, StringComparison.Ordinal),
                FromEmail = c.FromEmail,
                FromName = c.FromName,
                SenderMatch = c.SenderMatch,
                SmtpHost = c.SmtpHost,
                SmtpPort = c.SmtpPort,
                SmtpSecurity = c.SmtpSecurity,
                SmtpAuth = c.SmtpAuth,
                SmtpUserName = c.SmtpUserName,
                ApiDomain = c.ApiDomain,
                ApiRegion = c.ApiRegion,
                ApiAccountId = c.ApiAccountId,
                HasSecret = !string.IsNullOrEmpty(ResolveSecret(c)),
                HasDeploymentSecret = HasDeploymentSecret(c.Id),
                TimeoutSeconds = c.TimeoutSeconds,
            }).ToList(),
        };
    }

    private async Task<MailerSettings> ReadRawAsync(CancellationToken cancellationToken)
    {
        var raw = await _store.GetAsync(MailerIds.SettingsKey, cancellationToken);
        if (raw is not { } element)
        {
            return new MailerSettings();
        }

        try
        {
            return Normalize(element.Deserialize(MailerJson.Default.MailerSettings) ?? new MailerSettings());
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "读取邮件插件配置失败，将回退至默认配置。");
            return new MailerSettings();
        }
    }

    private async Task<MailerSettings> SaveInternalAsync(MailerSettings settings, CancellationToken cancellationToken)
    {
        settings.Version = checked(settings.Version + 1);
        var element = JsonSerializer.SerializeToElement(settings, MailerJson.Default.MailerSettings);
        await _store.SaveAsync(MailerIds.SettingsKey, element, MailerIds.Plugin, cancellationToken);
        _runtimeState.Update(settings, force: true);
        return settings;
    }

    private static MailerSettings Normalize(MailerSettings settings)
    {
        settings.Connections ??= [];
        settings.PrimaryConnectionId ??= "";
        settings.FallbackConnectionId ??= "";
        settings.DefaultFromEmail ??= "";
        settings.DefaultFromName ??= "";
        settings.DefaultReplyTo ??= "";
        if (settings.LogRetentionDays < 0)
        {
            settings.LogRetentionDays = 30;
        }

        return settings;
    }

    private static void ValidateRouting(MailerSettings settings)
    {
        if (!string.IsNullOrEmpty(settings.PrimaryConnectionId)
            && !settings.Connections.Any(c => string.Equals(c.Id, settings.PrimaryConnectionId, StringComparison.Ordinal)))
        {
            settings.PrimaryConnectionId = "";
        }

        if (!string.IsNullOrEmpty(settings.FallbackConnectionId)
            && (!settings.Connections.Any(c => string.Equals(c.Id, settings.FallbackConnectionId, StringComparison.Ordinal))
                || string.Equals(settings.FallbackConnectionId, settings.PrimaryConnectionId, StringComparison.Ordinal)))
        {
            settings.FallbackConnectionId = "";
        }
    }

    internal static string ValidateOptionalEmail(string? raw, string errorMessage)
    {
        var trimmed = SanitizeSingleLine(raw, 254);
        if (trimmed.Length == 0)
        {
            return "";
        }

        if (!IsValidEmail(trimmed))
        {
            throw new InvalidDataException(errorMessage);
        }

        return trimmed;
    }

    internal static bool IsValidEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || email.Any(char.IsWhiteSpace) || email.Any(char.IsControl))
        {
            return false;
        }

        try
        {
            var parsed = new MailAddress(email);
            return string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase) && email.Contains('@', StringComparison.Ordinal);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string ValidateSenderMatch(string? raw, IStringLocalizer? localizer)
    {
        var trimmed = SanitizeSingleLine(raw, 254).ToLowerInvariant();
        if (trimmed.Length == 0)
        {
            return "";
        }

        if (trimmed.StartsWith('@'))
        {
            var domain = trimmed[1..];
            if (domain.Length == 0 || !domain.Contains('.', StringComparison.Ordinal) || domain.Any(char.IsWhiteSpace))
            {
                throw new InvalidDataException(L(localizer, "Sender domain route is invalid (example: @alerts.example.com)."));
            }

            return trimmed;
        }

        if (!IsValidEmail(trimmed))
        {
            throw new InvalidDataException(L(localizer, "Sender route must be a full email address or @domain."));
        }

        return trimmed;
    }

    private static string SanitizeSingleLine(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var clean = value.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal).Trim();
        return clean.Length <= maxLength ? clean : clean[..maxLength];
    }

    private static string L(IStringLocalizer? localizer, string key) =>
        localizer is not null ? localizer[key].Value : key;
}
