using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Kernel.Themes;
using NetPress.Settings;
using NetPress.Themes;

namespace NetPress.Admin.Services;

/// <summary>撰写设置与新文章编辑页共用的 WordPress 文章形式。</summary>
public sealed class WritingSettingsService(IThemeCatalog themes, AdminContext admin, ISettingStore settings, ITermStore terms, ISettingBatch batch, IStringLocalizer translator, IServiceProvider services)
{
    private const string Setting = "netpress.default-post-format";

    /// <summary>当前主题或父主题为此内容类型提供的形式。</summary>
    public IReadOnlyList<string> Supported(string? type) => type == "post"
        ? ThemeChains.Resolve(themes, admin.Descriptor.Theme).Select(static theme => theme.PostFormats).FirstOrDefault(static formats => formats is not null) ?? []
        : [];

    /// <summary>设置中的默认形式；旧站未保存时使用标准。</summary>
    public async Task<string> DefaultAsync(CancellationToken cancellationToken)
    {
        var value = await settings.GetAsync(Setting, cancellationToken);
        return value is { ValueKind: JsonValueKind.String } && value.Value.GetString() is { } format && PostFormats.All.Contains(format, StringComparer.Ordinal)
            ? format : PostFormats.Standard;
    }

    /// <summary>在同一个事务中保存提交的分类和文章形式。术语已失效时退回该分类法，先前的写入也会撤销。</summary>
    public Task<string?> SaveAsync(IReadOnlyDictionary<string, long> defaults, string? format, CancellationToken cancellationToken) =>
        SaveAsync(defaults, format, null, cancellationToken);

    internal async Task<string?> SaveAsync(IReadOnlyDictionary<string, long> defaults, string? format, ClassicEditorSettings? editorSettings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        if (format is not null && format != PostFormats.Standard && !PostFormats.All.Contains(format, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(format));
        if (defaults.Count == 0 && format is null && editorSettings is null)
            return null;

        string? current = null;
        try
        {
            await batch.ExecuteAsync(async token =>
            {
                foreach (var (taxonomy, termId) in defaults)
                {
                    current = taxonomy;
                    await terms.SetDefaultAsync(taxonomy, termId, token);
                }
                current = null;
                if (format is not null)
                    await settings.SaveAsync(Setting, JsonSerializer.SerializeToElement(format, FieldJsonContext.Default.String), cancellationToken: token);
                if (editorSettings is not null)
                    await services.GetRequiredService<IClassicEditor>().SaveSettingsAsync(editorSettings, token);
            }, cancellationToken);
        }
        catch (ContentException) when (current is not null)
        {
            return current;
        }
        return null;
    }

    /// <summary>文章形式名称；静态键供翻译提取。</summary>
    public string Label(string format) => format switch
    {
        "aside" => translator["PostFormat.Aside"].Value,
        "audio" => translator["PostFormat.Audio"].Value,
        "chat" => translator["PostFormat.Chat"].Value,
        "gallery" => translator["Classic.FormatGallery"].Value,
        "image" => translator["PostFormat.Image"].Value,
        "link" => translator["PostFormat.Link"].Value,
        "quote" => translator["PostFormat.Quote"].Value,
        "status" => translator["PostFormat.Status"].Value,
        "video" => translator["PostFormat.Video"].Value,
        _ => translator["PostFormat.Standard"].Value,
    };
}
