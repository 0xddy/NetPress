using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NetPress.Data.Entities;
using NetPress.Settings;
using NetPress.Themes;

namespace NetPress.Theming;

public sealed partial class ThemeSettingsStore
{
    private const string RevisionsProperty = "_styleRevisions";
    private const int MaximumRevisions = 25;

    async Task<ThemeStyleTimeline> IThemeStyleHistory.ListAsync(string themeId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        var row = await _db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == KeyOf(themeId), cancellationToken);
        if (row is null)
            return new ThemeStyleTimeline(-1, ThemeSettings.Empty, []);

        var revisions = ReadRevisions(JsonNode.Parse(row.Value));
        var settings = Read(row);
        return new ThemeStyleTimeline(row.Version, settings, revisions.Count == 0 ? [LegacyRevision(row, settings)] : revisions);
    }

    async Task<ThemeSettingsSaveResult?> IThemeStyleHistory.SaveAsync(string themeId, ThemeSettings settings, int expectedVersion, CancellationToken cancellationToken)
    {
        var result = await ValidateAsync(themeId, settings, cancellationToken);
        if (result.Settings is not { } normalized)
            return result;

        var row = await FindForWriteAsync(themeId, cancellationToken);
        if ((row?.Version ?? -1) != expectedVersion)
            return null;

        return await WriteAsync(themeId, row, normalized, cancellationToken) is not null ? result : null;
    }

    internal Task<SettingRecord?> FindForWriteAsync(string themeId, CancellationToken cancellationToken) =>
        _db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == KeyOf(themeId), cancellationToken);

    internal static ThemeSettings Read(SettingRecord? row) => row is null ? ThemeSettings.Empty :
        JsonSerializer.Deserialize(row.Value, ThemeSettingsJsonContext.Default.ThemeSettings) ?? ThemeSettings.Empty;

    internal async Task<SettingRecord?> WriteAsync(string themeId, SettingRecord? row, ThemeSettings updated, CancellationToken cancellationToken)
    {
        var before = row is null ? (JsonElement?)null : JsonSerializer.Deserialize(row.Value, ThemeSettingsJsonContext.Default.JsonElement);
        var stored = Read(row);
        var styleChanged = stored.Variation != updated.Variation || !EqualJson(stored.Styles, updated.Styles);
        if (row is not null && !styleChanged && EqualJson(stored.Options, updated.Options))
            return row;

        var key = KeyOf(themeId);
        var root = JsonSerializer.SerializeToNode(updated, ThemeSettingsJsonContext.Default.ThemeSettings)!.AsObject();
        var revisions = before is { ValueKind: JsonValueKind.Object } json ? ReadRevisions(JsonNode.Parse(json.GetRawText())) : [];
        if (styleChanged)
        {
            var now = _clock.GetUtcNow();
            if (revisions.Count == 0)
                revisions.Add(row is null ? new ThemeStyleRevision(-1, now, null, null, null) : LegacyRevision(row, stored));
            revisions.Insert(0, new ThemeStyleRevision((row?.Version ?? -1) + 1, now, _currentUser.Principal.Identity?.Name, updated.Variation, updated.Styles));
            if (revisions.Count > MaximumRevisions)
                revisions.RemoveRange(MaximumRevisions, revisions.Count - MaximumRevisions);
        }
        if (revisions.Count != 0)
            root[RevisionsProperty] = JsonSerializer.SerializeToNode(revisions, ThemeStyleHistoryJsonContext.Default.ListThemeStyleRevision);

        var value = root.ToJsonString();
        var isNew = row is null;
        if (row is null)
        {
            row = new SettingRecord { Key = key, Value = value };
            _db.Settings.Add(row);
        }
        else
        {
            _db.Settings.Attach(row);
            row.Value = value;
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;
        }
        catch (DbUpdateException) when (isNew)
        {
            if (await _db.Settings.AsNoTracking().AnyAsync(s => s.Key == key, cancellationToken))
                return null;
            throw;
        }
        finally
        {
            _db.Entry(row).State = EntityState.Detached;
        }

        if (_runtime.Theme?.Id == themeId)
            await _runtime.RefreshStoredSettingsAsync(_settings);
        var changedHook = SettingsHooks.Changed.For(key);
        if (_hooks.HasHandlers(changedHook))
        {
            await _hooks.DoAsync(changedHook, new SettingChanged(key, before,
                JsonSerializer.Deserialize(value, ThemeSettingsJsonContext.Default.JsonElement)), cancellationToken);
        }
        return row;
    }

    private static List<ThemeStyleRevision> ReadRevisions(JsonNode? root) =>
        root is JsonObject settings && settings[RevisionsProperty] is JsonArray revisions
            ? revisions.Deserialize(ThemeStyleHistoryJsonContext.Default.ListThemeStyleRevision) ?? []
            : [];

    private static ThemeStyleRevision LegacyRevision(SettingRecord row, ThemeSettings stored) =>
        new(row.Version, new DateTimeOffset(DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc)), null, stored.Variation, stored.Styles);

    private static bool EqualJson(JsonElement? a, JsonElement? b) =>
        a is { } left && b is { } right ? JsonElement.DeepEquals(left, right) : a is null && b is null;
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[System.Text.Json.Serialization.JsonSerializable(typeof(List<ThemeStyleRevision>))]
internal sealed partial class ThemeStyleHistoryJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
