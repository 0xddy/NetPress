using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>只合并确认过的分隔符样式，保留当前主题的其他设置。</summary>
internal sealed partial class SeparatorGlobalStyles(NetPressDbContext db, ThemeRuntime runtime, IHooks hooks, ISettingStore settings) : ISeparatorGlobalStyles
{
    private static readonly string[] Keys = ["backgroundColor", "gradient", "marginTop", "marginBottom"];
    private string ActiveTheme => runtime.Theme?.Id ?? throw new InvalidOperationException("当前站点没有可编辑的主题");

    public async Task<SeparatorStyleState> GetAsync(CancellationToken cancellationToken)
    {
        var row = await db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == ThemeSettingsStore.KeyOf(ActiveTheme), cancellationToken);
        return Describe(row);
    }

    public async Task<SeparatorStyleState?> ApplyAsync(string theme, int version, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken)
    {
        if (changes.Count == 0 || changes.Any(static pair => !IsMarginReset(pair.Key, pair.Value) && !Accepts(pair.Key, pair.Value)))
            throw new ArgumentException("无效的分隔符样式。", nameof(changes));
        if (!string.Equals(theme, ActiveTheme, StringComparison.Ordinal))
            return null;
        var key = ThemeSettingsStore.KeyOf(theme);
        var row = await db.Settings.SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        if ((row?.Version ?? -1) != version)
        {
            // 写入已成功但响应丢失时，重试同一补丁不应制造冲突或再次递增版本。
            var stored = StyleMerge.Get(Read(row).Styles, "styles.blocks.core/separator");
            if (stored is { ValueKind: JsonValueKind.Object } blockStyles && changes.All(pair =>
                IsMarginReset(pair.Key, pair.Value) ? !blockStyles.TryGetProperty(pair.Key, out _) : blockStyles.TryGetProperty(pair.Key, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() == pair.Value))
            {
                return Describe(row);
            }
            return null;
        }
        var before = row is null ? (JsonElement?)null : JsonSerializer.Deserialize(row.Value, ThemeSettingsJsonContext.Default.JsonElement);
        var root = row is null ? new JsonObject() : JsonNode.Parse(row.Value)!.AsObject();
        var block = Child(Child(Child(Child(root, "styles"), "styles"), "blocks"), "core/separator");
        foreach (var (name, value) in changes)
        {
            if (IsMarginReset(name, value))
                block.Remove(name);
            else
                block[name] = value;
        }
        var json = root.ToJsonString();
        if (row is null)
        {
            row = new SettingRecord { Key = key, Value = json };
            db.Settings.Add(row);
        }
        else
        {
            row.Value = json;
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;
        }
        catch (DbUpdateException) when (before is null)
        {
            db.Entry(row).State = EntityState.Detached;
            if (await db.Settings.AnyAsync(s => s.Key == key, cancellationToken))
                return null;
            throw;
        }

        await runtime.RefreshStoredSettingsAsync(settings);
        await hooks.DoAsync(SettingsHooks.Changed.For(key), new SettingChanged(key, before, JsonSerializer.Deserialize(json, ThemeSettingsJsonContext.Default.JsonElement)), cancellationToken);
        return Describe(row);
    }

    private static JsonObject Child(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject child)
            return child;
        var created = new JsonObject();
        parent[name] = created;
        return created;
    }

    private static ThemeSettings Read(SettingRecord? row) => row is null ? ThemeSettings.Empty :
        JsonSerializer.Deserialize(row.Value, ThemeSettingsJsonContext.Default.ThemeSettings) ?? ThemeSettings.Empty;

    private SeparatorStyleState Describe(SettingRecord? row)
    {
        var stored = Read(row);
        return new SeparatorStyleState
        {
            Theme = ActiveTheme,
            Version = row?.Version ?? -1,
            Values = Values(runtime.EffectiveStyles(stored)),
            Inherited = Values(runtime.EffectiveStyles(stored, includeUser: false)),
        };
    }

    private static Dictionary<string, string> Values(JsonElement? merged)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var block = StyleMerge.Get(merged, "blocks.core/separator");
        if (block is { ValueKind: JsonValueKind.Object } styles)
        {
            foreach (var name in Keys)
            {
                if (styles.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                    values[name] = value.GetString()!;
            }
        }
        return values;
    }

    private static bool IsMarginReset(string name, string? value) => name is "marginTop" or "marginBottom" && value == "";

    internal static bool Accepts(string name, string? value) => value is { Length: > 0 and <= 8192 } && name switch
    {
        "backgroundColor" => Hex().IsMatch(value) || ColorPreset().IsMatch(value),
        "gradient" => BlockGradient.IsValid(value) || GradientPreset().IsMatch(value),
        "marginTop" or "marginBottom" => Length().IsMatch(value) || SpacingPreset().IsMatch(value),
        _ => false,
    };

    [GeneratedRegex(@"\A#(?:[0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z")]
    private static partial Regex Hex();
    [GeneratedRegex(@"\Avar\(--np-color-[a-z0-9][a-z0-9-]*\)\z")]
    private static partial Regex ColorPreset();
    [GeneratedRegex(@"\Avar\(--wp--preset--gradient--[a-z0-9][a-z0-9-]*\)\z")]
    private static partial Regex GradientPreset();
    [GeneratedRegex(@"\Avar\(--np-spacing-[a-z0-9][a-z0-9-]*\)\z")]
    private static partial Regex SpacingPreset();
    [GeneratedRegex(@"\A(?:0|-?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh|%))\z")]
    private static partial Regex Length();
}
