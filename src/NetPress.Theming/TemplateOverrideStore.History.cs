using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetPress.Data.Entities;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

public sealed partial class TemplateOverrideStore
{
    private const int MaximumRevisions = 12;
    private const int MaximumHistoryCharacters = 6 * 1024 * 1024;

    internal async Task<IReadOnlyList<ArchivedVisualTemplate>> ReadHistoryAsync(long id, CancellationToken cancellationToken)
    {
        var key = HistoryKey(id);
        var history = await _db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        return Revisions(history);
    }

    private async Task<SettingRecord> StagePreviousAsync(ThemeTemplateRecord row, CancellationToken cancellationToken)
    {
        var key = HistoryKey(row.Id);
        var history = await _db.Settings.SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        var versions = Revisions(history);
        versions.Insert(0, new ArchivedVisualTemplate(row.Version, Utc(row.UpdatedAt), row.Content));
        var characters = 0;
        var kept = versions.Take(MaximumRevisions).TakeWhile(version => (characters += version.Source.Length) <= MaximumHistoryCharacters).ToList();
        var json = JsonSerializer.Serialize(kept, TemplateHistoryJsonContext.Default.ListArchivedVisualTemplate);
        if (history is null)
        {
            history = new SettingRecord { Key = key, Value = json };
            _db.Settings.Add(history);
        }
        else
        {
            history.Value = json;
        }
        return history;
    }

    private static List<ArchivedVisualTemplate> Revisions(SettingRecord? history) => history is null ? [] :
        JsonSerializer.Deserialize(history.Value, TemplateHistoryJsonContext.Default.ListArchivedVisualTemplate) ?? [];

    internal static string HistoryKey(long id) => "netpress.template.history." + id.ToString(CultureInfo.InvariantCulture);

    internal static bool IsVisualPath(string path) => path.EndsWith(".json", StringComparison.Ordinal) && VisualTemplateSource.IsTopLevelTemplate(path);
}

internal sealed record ArchivedVisualTemplate(int Version, DateTimeOffset SavedAt, string Source);

[System.Text.Json.Serialization.JsonSerializable(typeof(List<ArchivedVisualTemplate>))]
internal sealed partial class TemplateHistoryJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
