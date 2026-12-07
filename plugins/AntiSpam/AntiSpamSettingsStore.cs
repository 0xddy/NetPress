using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using NetPress.Settings;

namespace NetPress.Plugins.AntiSpam;

/// <summary>按站点管理反垃圾插件设置，使用跨实例锁、版本号防并发覆盖与数据保护加密 Akismet Key。</summary>
internal sealed class AntiSpamSettingsStore(
    ISettingStore store,
    IDistributedLock locks,
    IDataProtectionProvider dataProtection,
    IConfiguration? configuration = null,
    IStringLocalizerFactory? localizers = null)
{
    private readonly IDataProtector _protector = dataProtection.CreateProtector(AntiSpamIds.KeyProtectionPurpose);
    private readonly IStringLocalizer? _localizer = localizers?.Create(AntiSpamIds.Plugin, "");

    /// <summary>读取当前站点配置；无记录时返回均衡默认配置。</summary>
    public async Task<AntiSpamSettings> ReadAsync(CancellationToken cancellationToken = default)
    {
        var loaded = await store.GetAsync(AntiSpamIds.SettingsKey, AntiSpamJson.Default.AntiSpamSettings, cancellationToken);
        return Normalize(loaded ?? new AntiSpamSettings());
    }

    /// <summary>解析当前生效的 Akismet API Key（部署配置优先于后台加密存储）。</summary>
    public string? ResolveApiKey(AntiSpamSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var fromConfig = configuration?["AntiSpam:Akismet:ApiKey"]?.Trim();
        if (!string.IsNullOrEmpty(fromConfig))
        {
            return fromConfig;
        }

        if (string.IsNullOrEmpty(settings.ProtectedAkismetApiKey))
        {
            return null;
        }

        try
        {
            var raw = _protector.Unprotect(settings.ProtectedAkismetApiKey).Trim();
            return raw.Length == 0 ? null : raw;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>部署配置是否已提供 Akismet API Key。</summary>
    public bool HasDeploymentApiKey => !string.IsNullOrWhiteSpace(configuration?["AntiSpam:Akismet:ApiKey"]);

    /// <summary>解析 Akismet 基础地址（默认官方 HTTPS，仅允许由部署配置覆写，防后台 SSRF）。</summary>
    public string? DeploymentEndpointOverride => configuration?["AntiSpam:Akismet:Endpoint"]?.Trim();

    /// <summary>使用预期版本号在跨实例锁内更新配置；版本号过期返回 <see langword="null"/>。</summary>
    public async Task<AntiSpamSettings?> UpdateAsync(AntiSpamSettingsUpdateRequest edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        await using var lease = await locks.AcquireAsync(AntiSpamIds.SettingsLock, cancellationToken);
        var current = await ReadAsync(cancellationToken);
        if (edit.Version > 0 && current.Version != edit.Version)
        {
            return null;
        }

        ApplyEdit(current, edit);
        Validate(current);
        current.Version = checked(current.Version + 1);
        await SaveInternalAsync(current, cancellationToken);
        return current;
    }

    /// <summary>更新 Akismet 验证状态或扫描进度等内部运行状态（不依赖表单版本号）。</summary>
    public async Task<AntiSpamSettings> MutateAsync(Action<AntiSpamSettings> mutate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        await using var lease = await locks.AcquireAsync(AntiSpamIds.SettingsLock, cancellationToken);
        var current = await ReadAsync(cancellationToken);
        mutate(current);
        Validate(current);
        current.Version = checked(current.Version + 1);
        await SaveInternalAsync(current, cancellationToken);
        return current;
    }

    /// <summary>向指定黑白名单快捷追加一条记录（幂等去重）。</summary>
    public async Task<AntiSpamSettings> AddListEntryAsync(string listType, string rawValue, CancellationToken cancellationToken = default)
    {
        var value = rawValue.Trim().ToLowerInvariant();
        if (value.Length == 0 || value.Length > 200)
        {
            throw new InvalidDataException(L("Invalid list entry value."));
        }

        return await MutateAsync(settings =>
        {
            switch (listType)
            {
                case "allow_ip":
                    ValidateIpOrCidr(value, _localizer);
                    settings.AllowIps = AppendDistinct(settings.AllowIps, value);
                    break;
                case "block_ip":
                    ValidateIpOrCidr(value, _localizer);
                    settings.BlockIps = AppendDistinct(settings.BlockIps, value);
                    break;
                case "allow_email":
                    settings.AllowEmails = AppendDistinct(settings.AllowEmails, value);
                    break;
                case "block_email":
                    settings.BlockEmails = AppendDistinct(settings.BlockEmails, value);
                    break;
                case "block_domain":
                    settings.BlockDomains = AppendDistinct(settings.BlockDomains, NormalizeDomainEntry(value));
                    break;
                default:
                    throw new InvalidDataException(L("Unknown list type."));
            }
        }, cancellationToken);
    }

    /// <summary>应用三档灵敏度预设阈值。</summary>
    public static void ApplyPresetThresholds(AntiSpamSettings settings, string preset)
    {
        switch (preset)
        {
            case AntiSpamIds.Presets.Relaxed:
                settings.Preset = AntiSpamIds.Presets.Relaxed;
                settings.SuspectThreshold = 40;
                settings.SpamThreshold = 68;
                settings.DiscardThreshold = 88;
                break;
            case AntiSpamIds.Presets.Strict:
                settings.Preset = AntiSpamIds.Presets.Strict;
                settings.SuspectThreshold = 22;
                settings.SpamThreshold = 48;
                settings.DiscardThreshold = 75;
                break;
            case AntiSpamIds.Presets.Balanced:
                settings.Preset = AntiSpamIds.Presets.Balanced;
                settings.SuspectThreshold = 30;
                settings.SpamThreshold = 55;
                settings.DiscardThreshold = 82;
                break;
            default:
                settings.Preset = AntiSpamIds.Presets.Custom;
                break;
        }
    }

    /// <summary>构造只读后台视图。</summary>
    public AntiSpamSettingsView ToView(AntiSpamSettings settings, bool canManage, bool canModerateComments) => new()
    {
        Version = settings.Version,
        Mode = settings.Mode,
        Preset = settings.Preset,
        SuspectThreshold = settings.SuspectThreshold,
        SpamThreshold = settings.SpamThreshold,
        DiscardThreshold = settings.DiscardThreshold,
        DiscardHighConfidence = settings.DiscardHighConfidence,
        EnableLinks = settings.EnableLinks,
        EnableObfuscation = settings.EnableObfuscation,
        EnableSemantics = settings.EnableSemantics,
        EnableMetadata = settings.EnableMetadata,
        EnableBehavior = settings.EnableBehavior,
        EnableScriptMismatch = settings.EnableScriptMismatch,
        HybridCheckSuspectOnly = settings.HybridCheckSuspectOnly,
        AkismetFallback = settings.AkismetFallback,
        AkismetTestMode = settings.AkismetTestMode,
        SkipCloudOnPrivateContent = settings.SkipCloudOnPrivateContent,
        HasAkismetKey = !string.IsNullOrEmpty(ResolveApiKey(settings)),
        HasDeploymentAkismetKey = HasDeploymentApiKey,
        AkismetKeyStatus = settings.AkismetKeyStatus,
        AkismetVerifiedAt = settings.AkismetVerifiedAt,
        SpamRetentionDays = settings.SpamRetentionDays,
        LogRetentionDays = settings.LogRetentionDays,
        AllowIps = settings.AllowIps,
        AllowEmails = settings.AllowEmails,
        BlockIps = settings.BlockIps,
        BlockEmails = settings.BlockEmails,
        BlockDomains = settings.BlockDomains,
        CustomSpamPhrases = settings.CustomSpamPhrases,
        CustomDisposableDomains = settings.CustomDisposableDomains,
        CanManage = canManage,
        CanModerateComments = canModerateComments,
    };

    private void ApplyEdit(AntiSpamSettings target, AntiSpamSettingsUpdateRequest edit)
    {
        if (edit.Mode is not null)
        {
            target.Mode = edit.Mode.Trim().ToLowerInvariant();
        }

        if (edit.Preset is not null)
        {
            var preset = edit.Preset.Trim().ToLowerInvariant();
            if (preset is AntiSpamIds.Presets.Relaxed or AntiSpamIds.Presets.Balanced or AntiSpamIds.Presets.Strict)
            {
                ApplyPresetThresholds(target, preset);
            }
            else
            {
                target.Preset = preset;
            }
        }

        if (edit.SuspectThreshold is { } suspect)
        {
            target.SuspectThreshold = suspect;
        }

        if (edit.SpamThreshold is { } spam)
        {
            target.SpamThreshold = spam;
        }

        if (edit.DiscardThreshold is { } discard)
        {
            target.DiscardThreshold = discard;
        }

        target.Preset = InferPreset(target.SuspectThreshold, target.SpamThreshold, target.DiscardThreshold);

        if (edit.DiscardHighConfidence is { } discardHigh)
        {
            target.DiscardHighConfidence = discardHigh;
        }

        if (edit.EnableLinks is { } links)
            target.EnableLinks = links;
        if (edit.EnableObfuscation is { } obf)
            target.EnableObfuscation = obf;
        if (edit.EnableSemantics is { } sem)
            target.EnableSemantics = sem;
        if (edit.EnableMetadata is { } meta)
            target.EnableMetadata = meta;
        if (edit.EnableBehavior is { } beh)
            target.EnableBehavior = beh;
        if (edit.EnableScriptMismatch is { } script)
            target.EnableScriptMismatch = script;
        if (edit.HybridCheckSuspectOnly is { } suspectOnly)
            target.HybridCheckSuspectOnly = suspectOnly;
        if (edit.AkismetFallback is not null)
            target.AkismetFallback = edit.AkismetFallback.Trim().ToLowerInvariant();
        if (edit.AkismetTestMode is { } testMode)
            target.AkismetTestMode = testMode;
        if (edit.SkipCloudOnPrivateContent is { } skipPrivate)
            target.SkipCloudOnPrivateContent = skipPrivate;
        if (edit.SpamRetentionDays is { } spamDays)
            target.SpamRetentionDays = spamDays;
        if (edit.LogRetentionDays is { } logDays)
            target.LogRetentionDays = logDays;

        if (edit.ClearAkismetApiKey)
        {
            target.ProtectedAkismetApiKey = null;
            target.AkismetKeyStatus = HasDeploymentApiKey ? "unverified" : "unconfigured";
            target.AkismetVerifiedAt = null;
        }
        else if (edit.AkismetApiKey is not null)
        {
            var trimmed = edit.AkismetApiKey.Trim();
            if (trimmed.Length > 0)
            {
                if (trimmed.Length > 128 || trimmed.Any(char.IsWhiteSpace) || trimmed.Any(char.IsControl))
                {
                    throw new InvalidDataException(L("Akismet API key format is invalid."));
                }

                target.ProtectedAkismetApiKey = _protector.Protect(trimmed);
                target.AkismetKeyStatus = "unverified";
                target.AkismetVerifiedAt = null;
            }
        }

        if (edit.AllowIps is not null)
            target.AllowIps = CleanLines(edit.AllowIps, 200, lower: true);
        if (edit.AllowEmails is not null)
            target.AllowEmails = CleanLines(edit.AllowEmails, 200, lower: true);
        if (edit.BlockIps is not null)
            target.BlockIps = CleanLines(edit.BlockIps, 500, lower: true);
        if (edit.BlockEmails is not null)
            target.BlockEmails = CleanLines(edit.BlockEmails, 500, lower: true);
        if (edit.BlockDomains is not null)
            target.BlockDomains = CleanDomains(edit.BlockDomains, 500);
        if (edit.CustomSpamPhrases is not null)
            target.CustomSpamPhrases = CleanLines(edit.CustomSpamPhrases, 300, lower: false);
        if (edit.CustomDisposableDomains is not null)
            target.CustomDisposableDomains = CleanDomains(edit.CustomDisposableDomains, 300);
    }

    private async Task SaveInternalAsync(AntiSpamSettings settings, CancellationToken cancellationToken)
    {
        var element = JsonSerializer.SerializeToElement(settings, AntiSpamJson.Default.AntiSpamSettings);
        await store.SaveAsync(AntiSpamIds.SettingsKey, element, AntiSpamIds.Plugin, cancellationToken);
    }

    private static AntiSpamSettings Normalize(AntiSpamSettings settings)
    {
        settings.AllowIps ??= [];
        settings.AllowEmails ??= [];
        settings.BlockIps ??= [];
        settings.BlockEmails ??= [];
        settings.BlockDomains ??= [];
        settings.CustomSpamPhrases ??= [];
        settings.CustomDisposableDomains ??= [];
        settings.Scan ??= new AntiSpamScanState();
        if (!AntiSpamIds.Modes.IsKnown(settings.Mode))
        {
            settings.Mode = AntiSpamIds.Modes.LocalOnly;
        }

        if (!AntiSpamIds.Fallbacks.IsKnown(settings.AkismetFallback))
        {
            settings.AkismetFallback = AntiSpamIds.Fallbacks.HoldPending;
        }

        return settings;
    }

    private static string InferPreset(int suspect, int spam, int discard) => (suspect, spam, discard) switch
    {
        (40, 68, 88) => AntiSpamIds.Presets.Relaxed,
        (30, 55, 82) => AntiSpamIds.Presets.Balanced,
        (22, 48, 75) => AntiSpamIds.Presets.Strict,
        _ => AntiSpamIds.Presets.Custom,
    };

    private void Validate(AntiSpamSettings settings)
    {
        if (!AntiSpamIds.Modes.IsKnown(settings.Mode))
        {
            throw new InvalidDataException(L("Invalid engine mode."));
        }

        if (!AntiSpamIds.Presets.IsKnown(settings.Preset))
        {
            throw new InvalidDataException(L("Invalid sensitivity preset."));
        }

        if (!AntiSpamIds.Fallbacks.IsKnown(settings.AkismetFallback))
        {
            throw new InvalidDataException(L("Invalid Akismet fallback policy."));
        }

        if (!(settings.SuspectThreshold > 0
              && settings.SuspectThreshold < settings.SpamThreshold
              && settings.SpamThreshold < settings.DiscardThreshold
              && settings.DiscardThreshold <= 100))
        {
            throw new InvalidDataException(L("Thresholds must satisfy 0 < Suspect < Spam < Discard <= 100."));
        }

        if (settings.SpamRetentionDays is < 0 or > 3650)
        {
            throw new InvalidDataException(L("Spam retention days must be between 0 and 3650."));
        }

        if (settings.LogRetentionDays is < 1 or > 3650)
        {
            throw new InvalidDataException(L("Log retention days must be between 1 and 3650."));
        }

        foreach (var entry in settings.AllowIps.Concat(settings.BlockIps))
        {
            ValidateIpOrCidr(entry, _localizer);
        }
    }

    private static void ValidateIpOrCidr(string entry, IStringLocalizer? localizer)
    {
        var slash = entry.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0)
        {
            if (!IPAddress.TryParse(entry, out _))
            {
                throw new InvalidDataException(LWith(localizer, "Invalid IP address: {0}", entry));
            }

            return;
        }

        var ipPart = entry[..slash];
        var prefixPart = entry[(slash + 1)..];
        if (!IPAddress.TryParse(ipPart, out var ip) || !int.TryParse(prefixPart, out var prefix))
        {
            throw new InvalidDataException(LWith(localizer, "Invalid CIDR range: {0}", entry));
        }

        var normalized = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        var maxBits = normalized.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        if (prefix < 0 || prefix > maxBits)
        {
            throw new InvalidDataException(LWith(localizer, "Invalid CIDR prefix: {0}", entry));
        }
    }

    private string L(string key) => LWith(_localizer, key);

    private static string LWith(IStringLocalizer? localizer, string key, params object[] args)
    {
        if (localizer is not null)
        {
            return args.Length == 0 ? localizer[key].Value : localizer[key, args].Value;
        }

        return args.Length == 0 ? key : string.Format(System.Globalization.CultureInfo.InvariantCulture, key, args);
    }

    private static string[] CleanLines(IEnumerable<string> values, int maxCount, bool lower) =>
        values
            .Select(v => (v ?? string.Empty).Trim())
            .Where(static v => v.Length is > 0 and <= 200)
            .Select(v => lower ? v.ToLowerInvariant() : v)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(maxCount)
            .ToArray();

    private static string[] CleanDomains(IEnumerable<string> values, int maxCount) =>
        values
            .Select(NormalizeDomainEntry)
            .Where(static v => v.Length is > 0 and <= 200)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(maxCount)
            .ToArray();

    private static string NormalizeDomainEntry(string raw)
    {
        var value = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (value.StartsWith("http://", StringComparison.Ordinal) || value.StartsWith("https://", StringComparison.Ordinal))
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
            {
                value = uri.Host.ToLowerInvariant();
            }
        }

        value = value.TrimStart('.', '@').TrimEnd('/');
        var slash = value.IndexOf('/', StringComparison.Ordinal);
        if (slash >= 0)
        {
            value = value[..slash];
        }

        return value;
    }

    private static string[] AppendDistinct(string[] existing, string value) =>
        existing.Append(value).Distinct(StringComparer.OrdinalIgnoreCase).Take(500).ToArray();
}
