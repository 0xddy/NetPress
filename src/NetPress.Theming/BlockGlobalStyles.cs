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

/// <summary>只合并确认过的区块样式，保留当前主题的其他设置。</summary>
internal sealed partial class BlockGlobalStyles(NetPressDbContext db, ThemeRuntime runtime, IHooks hooks, ISettingStore settings) : IBlockGlobalStyles, ISeparatorGlobalStyles
{
    private const string Separator = "core/separator";
    private static readonly string[] SeparatorKeys = ["backgroundColor", "gradient", "marginTop", "marginBottom"];
    private static readonly string[] TextKeys = ["backgroundColor", "color", "fontSize", "lineHeight", "marginTop", "marginRight", "marginBottom", "marginLeft"];
    private static readonly Dictionary<string, string[]> Supported = new(StringComparer.Ordinal)
    {
        [Separator] = SeparatorKeys,
        ["core/paragraph"] = TextKeys,
        ["core/heading"] = TextKeys,
    };
    private string ActiveTheme => runtime.Theme?.Id ?? throw new InvalidOperationException("当前站点没有可编辑的主题");

    public async Task<BlockGlobalStyleState> GetAsync(CancellationToken cancellationToken)
    {
        var row = await db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == ThemeSettingsStore.KeyOf(ActiveTheme), cancellationToken);
        return Describe(row);
    }

    public async Task<BlockGlobalStyleState?> ApplyAsync(string theme, int version, IReadOnlyDictionary<string, Dictionary<string, string>> changes, CancellationToken cancellationToken)
    {
        if (changes.Count == 0 || changes.Any(block =>
            !Supported.TryGetValue(block.Key, out var keys) || block.Value is not { Count: > 0 } ||
            block.Value.Any(pair => !keys.Contains(pair.Key, StringComparer.Ordinal) || !IsMarginReset(pair.Key, pair.Value) && !Accepts(pair.Key, pair.Value))))
        {
            throw new ArgumentException("无效的区块样式。", nameof(changes));
        }
        if (!string.Equals(theme, ActiveTheme, StringComparison.Ordinal))
            return null;
        var key = ThemeSettingsStore.KeyOf(theme);
        var row = await db.Settings.SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        if ((row?.Version ?? -1) != version)
        {
            // 写入已成功但响应丢失时，重试同一补丁不应制造冲突或再次递增版本。
            var stored = Read(row).Styles;
            if (changes.All(entry => Matches(StyleMerge.Get(stored, "styles.blocks." + entry.Key), entry.Value)))
            {
                return Describe(row);
            }
            return null;
        }
        var before = row is null ? (JsonElement?)null : JsonSerializer.Deserialize(row.Value, ThemeSettingsJsonContext.Default.JsonElement);
        var root = row is null ? new JsonObject() : JsonNode.Parse(row.Value)!.AsObject();
        var blocks = Child(Child(Child(root, "styles"), "styles"), "blocks");
        foreach (var entry in changes)
        {
            var block = Child(blocks, entry.Key);
            foreach (var (name, value) in entry.Value)
            {
                if (IsMarginReset(name, value))
                    block.Remove(name);
                else
                    block[name] = value;
            }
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

    private BlockGlobalStyleState Describe(SettingRecord? row)
    {
        var stored = Read(row);
        return new BlockGlobalStyleState
        {
            Theme = ActiveTheme,
            Version = row?.Version ?? -1,
            Values = Values(runtime.EffectiveStyles(stored)),
            Inherited = Values(runtime.EffectiveStyles(stored, includeUser: false)),
        };
    }

    private static Dictionary<string, Dictionary<string, string>> Values(JsonElement? merged)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (type, keys) in Supported)
        {
            var values = result[type] = new(StringComparer.Ordinal);
            if (StyleMerge.Get(merged, "blocks." + type) is not { ValueKind: JsonValueKind.Object } block)
                continue;
            foreach (var key in keys)
            {
                if (block.TryGetProperty(key, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    values[key] = value.ToString();
            }
        }
        return result;
    }

    private static bool Matches(JsonElement? block, Dictionary<string, string> changes) =>
        block is { ValueKind: JsonValueKind.Object } styles && changes.All(pair =>
            IsMarginReset(pair.Key, pair.Value) ? !styles.TryGetProperty(pair.Key, out _) :
            styles.TryGetProperty(pair.Key, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() == pair.Value);

    private static bool IsMarginReset(string name, string? value) =>
        name is "marginTop" or "marginRight" or "marginBottom" or "marginLeft" && value == "";

    // 保留早期 SDK 与 REST 客户端使用的分隔符单区块视图。
    async Task<SeparatorStyleState> ISeparatorGlobalStyles.GetAsync(CancellationToken cancellationToken) =>
        SeparatorState(await GetAsync(cancellationToken));

    async Task<SeparatorStyleState?> ISeparatorGlobalStyles.ApplyAsync(string theme, int version, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken)
    {
        var result = await ApplyAsync(theme, version, new Dictionary<string, Dictionary<string, string>> { [Separator] = new(changes) }, cancellationToken);
        return result is null ? null : SeparatorState(result);
    }

    private static SeparatorStyleState SeparatorState(BlockGlobalStyleState state) =>
        new() { Theme = state.Theme, Version = state.Version, Values = state.Values[Separator], Inherited = state.Inherited[Separator] };

    internal static bool Accepts(string name, string? value) => value is { Length: > 0 and <= 8192 } && name switch
    {
        "backgroundColor" or "color" => Hex().IsMatch(value) || ColorPreset().IsMatch(value),
        "gradient" => BlockGradient.IsValid(value) || GradientPreset().IsMatch(value),
        "fontSize" => FontSize().IsMatch(value),
        "lineHeight" => LineHeight().IsMatch(value),
        "marginTop" or "marginRight" or "marginBottom" or "marginLeft" => Length().IsMatch(value) || SpacingPreset().IsMatch(value),
        _ => false,
    };

    [GeneratedRegex(@"\A(?:0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|em|rem|vw|vh)|var\(--np-font-size-[a-z0-9][a-z0-9-]*\))\z")]
    private static partial Regex FontSize();
    [GeneratedRegex(@"\A(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)\z")]
    private static partial Regex LineHeight();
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
