using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

public sealed partial class TemplateOverrideStore
{
    internal Task<IReadOnlyList<ArchivedVisualTemplate>> ReadHistoryAsync(long id, CancellationToken cancellationToken) =>
        ThemeBlockHistory.ReadAsync(_db, HistoryKey(id), cancellationToken);

    private Task<SettingRecord> StagePreviousAsync(ThemeTemplateRecord row, CancellationToken cancellationToken) =>
        ThemeBlockHistory.StageAsync(_db, HistoryKey(row.Id), new(row.Version, Utc(row.UpdatedAt), row.Content), cancellationToken);

    internal static string HistoryKey(long id) => "netpress.template.history." + id.ToString(CultureInfo.InvariantCulture);

    internal static bool IsVisualPath(string path) => path.EndsWith(".json", StringComparison.Ordinal) && VisualTemplateSource.IsTopLevelTemplate(path);
}

/// <summary>将旧的主题区块文档与当前实体的更新放在同一次数据库提交中。</summary>
internal static class ThemeBlockHistory
{
    private const int MaximumRevisions = 12;
    private const int MaximumHistoryCharacters = 6 * 1024 * 1024;

    internal static async Task<IReadOnlyList<ArchivedVisualTemplate>> ReadAsync(NetPressDbContext db, string key, CancellationToken cancellationToken) =>
        Revisions(await db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == key, cancellationToken));

    internal static async Task<SettingRecord> StageAsync(NetPressDbContext db, string key, ArchivedVisualTemplate previous, CancellationToken cancellationToken)
    {
        var history = await db.Settings.SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        var versions = Revisions(history);
        versions.Insert(0, previous);
        var characters = 0;
        var kept = versions.Take(MaximumRevisions).TakeWhile(version => (characters += version.Source.Length) <= MaximumHistoryCharacters).ToList();
        var json = JsonSerializer.Serialize(kept, TemplateHistoryJsonContext.Default.ListArchivedVisualTemplate);
        if (history is null)
        {
            history = new SettingRecord { Key = key, Value = json };
            db.Settings.Add(history);
        }
        else
        {
            history.Value = json;
        }
        return history;
    }

    private static List<ArchivedVisualTemplate> Revisions(SettingRecord? history) => history is null ? [] :
        JsonSerializer.Deserialize(history.Value, TemplateHistoryJsonContext.Default.ListArchivedVisualTemplate) ?? [];
}

internal sealed record ArchivedVisualTemplate(int Version, DateTimeOffset SavedAt, string Source);

[System.Text.Json.Serialization.JsonSerializable(typeof(List<ArchivedVisualTemplate>))]
internal sealed partial class TemplateHistoryJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
