using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NetPress.Settings;

namespace NetPress.Data;

/// <summary><see cref="IGeneralSettings"/>：设置键 <see cref="GeneralSettings.Key"/> 的 JSON 对象里取已知属性；存回去时只改这几个属性，别人放进去的原样保留。</summary>
public sealed class GeneralSettingsStore : IGeneralSettings
{
    private readonly ISettingStore _settings;

    /// <summary>创建。</summary>
    /// <param name="settings">设置存储。</param>
    public GeneralSettingsStore(ISettingStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <inheritdoc />
    public async Task<GeneralSettings> GetAsync(CancellationToken cancellationToken = default)
    {
        var element = await _settings.GetAsync(GeneralSettings.Key, cancellationToken);
        if (element is not { ValueKind: JsonValueKind.Object } value)
        {
            return new GeneralSettings();
        }

        GeneralSettingsJson? json;
        try
        {
            json = value.Deserialize(GeneralSettingsJsonContext.Default.GeneralSettingsJson);
        }
        catch (JsonException)
        {
            json = null;
        }

        if (json is null)
        {
            return new GeneralSettings();
        }

        var defaults = new GeneralSettings();
        return new GeneralSettings
        {
            AdminEmail = string.IsNullOrWhiteSpace(json.AdminEmail) ? null : json.AdminEmail.Trim(),
            Membership = json.Membership ?? defaults.Membership,
            DefaultRole = string.IsNullOrWhiteSpace(json.DefaultRole) ? defaults.DefaultRole : json.DefaultRole.Trim(),
            DateFormat = string.IsNullOrWhiteSpace(json.DateFormat) ? defaults.DateFormat : json.DateFormat,
            TimeFormat = string.IsNullOrWhiteSpace(json.TimeFormat) ? defaults.TimeFormat : json.TimeFormat,
            WeekStart = json.WeekStart is >= 0 and <= 6 ? (DayOfWeek)json.WeekStart.Value : defaults.WeekStart,
        };
    }

    /// <inheritdoc />
    public async Task SaveAsync(GeneralSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var existing = await _settings.GetAsync(GeneralSettings.Key, cancellationToken);
        var node = existing is { ValueKind: JsonValueKind.Object } value ? JsonNode.Parse(value.GetRawText()) as JsonObject ?? new JsonObject() : new JsonObject();
        if (settings.AdminEmail is null)
        {
            node.Remove("adminEmail");
        }
        else
        {
            node["adminEmail"] = settings.AdminEmail;
        }

        node["membership"] = settings.Membership;
        node["defaultRole"] = settings.DefaultRole;
        node["dateFormat"] = settings.DateFormat;
        node["timeFormat"] = settings.TimeFormat;
        node["weekStart"] = (int)settings.WeekStart;
        using var document = JsonDocument.Parse(node.ToJsonString());
        await _settings.SaveAsync(GeneralSettings.Key, document.RootElement.Clone(), owner: null, cancellationToken);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(GeneralSettingsJson))]
internal sealed partial class GeneralSettingsJsonContext : JsonSerializerContext;

internal sealed class GeneralSettingsJson
{
    public string? AdminEmail { get; set; }

    public bool? Membership { get; set; }

    public string? DefaultRole { get; set; }

    public string? DateFormat { get; set; }

    public string? TimeFormat { get; set; }

    public int? WeekStart { get; set; }
}
