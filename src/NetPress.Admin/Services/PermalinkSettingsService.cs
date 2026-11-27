using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Admin.Services;

/// <summary>固定链接设置页上的一组值。</summary>
/// <param name="Selection">选中的常用结构（<see cref="PermalinkSettings.Common"/> 的值），自定义为 <c>custom</c>。</param>
/// <param name="Structure">自定义结构输入框里的值。</param>
/// <param name="CategoryBase">分类前缀。</param>
/// <param name="TagBase">标签前缀。</param>
public sealed record PermalinkSettingsInput(string Selection, string Structure, string CategoryBase, string TagBase);

/// <summary>固定链接设置页的一行常用结构：值、名称、样例地址。</summary>
/// <param name="Value">结构。</param>
/// <param name="Label">名称。</param>
/// <param name="Sample">样例地址（站点地址 + 样例文章）。</param>
/// <param name="Id">单选的 id 后缀。</param>
public sealed record PermalinkChoice(string Value, string Label, string Sample, string Id);

/// <summary>
/// 设置 → 固定链接（照 WordPress options-permalink.php）：读当前值、给常用结构的样例、读表单、规范化（同 WordPress）与保存。
/// 保存写设置表的 <see cref="PermalinkSettings.Key"/>，再让路由器的设置持有者重读——不用重建 Shell。请求作用域。
/// </summary>
/// <param name="store">设置存储。</param>
/// <param name="provider">固定链接设置持有者（保存后刷新）。</param>
/// <param name="types">内容类型（文章没声明固定链接时，结构从它推）。</param>
/// <param name="site">站点信息（样例地址的前缀）。</param>
/// <param name="time">时间源（样例里的日期）。</param>
/// <param name="translator">翻译器。</param>
public sealed class PermalinkSettingsService(ISettingStore store, PermalinkSettingsProvider provider, IContentTypeRegistry types, ISiteInfo site, TimeProvider time, IStringLocalizer translator)
{
    /// <summary>自定义结构单选的值。</summary>
    public const string Custom = "custom";

    /// <summary>样例文章的别名（同 WordPress）。</summary>
    private const string SampleSlug = "sample-post";

    /// <summary>当前生效的值：没设置过时，结构从文章类型自己声明的固定链接推（<c>{slug}</c> → <c>%postname%</c>）。</summary>
    /// <returns>页面上的值。</returns>
    public PermalinkSettingsInput Current()
    {
        var settings = provider.Current;
        var structure = settings.Structure ?? DeclaredStructure();
        return new PermalinkSettingsInput(Selected(structure), structure, settings.CategoryBase ?? "", settings.TagBase ?? "");
    }

    /// <summary>常用结构与样例地址。</summary>
    /// <returns>按 WordPress 设置页的次序。</returns>
    public IReadOnlyList<PermalinkChoice> Choices()
    {
        string[] ids = ["plain", "day-name", "month-name", "numeric", "post-name"];
        return [.. PermalinkSettings.Common.Select((c, i) => new PermalinkChoice(c.Value, c.Label, Sample(c.Value), ids[i]))];
    }

    /// <summary>站点地址（自定义结构输入框前面那一截）。</summary>
    public string SiteUrl => site.Current.Url.TrimEnd('/');

    /// <summary>某个结构的样例地址：站点地址 + 样例文章（ID 123、别名 sample-post、今天）。</summary>
    /// <param name="structure">结构。</param>
    /// <returns>地址。</returns>
    public string Sample(string structure)
    {
        if (structure.Length == 0)
        {
            return SiteUrl + "/?p=123";
        }

        var now = Local(time.GetUtcNow());
        var path = structure
            .Replace("%year%", now.ToString("yyyy", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("%monthnum%", now.ToString("MM", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("%day%", now.ToString("dd", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("%hour%", now.ToString("HH", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("%minute%", now.ToString("mm", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("%second%", now.ToString("ss", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("%post_id%", "123", StringComparison.Ordinal)
            .Replace("%postname%", SampleSlug, StringComparison.Ordinal);
        return SiteUrl + path;
    }

    /// <summary>从提交的表单里读一组值。</summary>
    /// <param name="form">表单。</param>
    /// <returns>用户填的值。</returns>
    public static PermalinkSettingsInput Read(IFormCollection form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return new PermalinkSettingsInput(Field(form, "selection"), Field(form, "permalink_structure"), Field(form, "category_base"), Field(form, "tag_base"));
    }

    /// <summary>
    /// 规范化并保存（同 WordPress：选了常用结构就用它，否则用自定义框里的；非空的结构与前缀补开头斜杠、去掉 <c>#</c>、并掉连续斜杠）。
    /// 自定义结构要有结构标签，而且要有 <c>%postname%</c> 或 <c>%post_id%</c>——NetPress 靠它们找到文章。
    /// </summary>
    /// <param name="input">用户填的值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>错误（按字段）；空表示已保存。</returns>
    public async Task<IReadOnlyDictionary<string, string>> SaveAsync(PermalinkSettingsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var structure = PermalinkSettings.NormalizeStructure(input.Selection == Custom ? input.Structure : input.Selection);
        if (structure.Length > 0 && !PermalinkSettings.Tags.Any(tag => structure.Contains(tag, StringComparison.Ordinal)))
        {
            errors["permalink_structure"] = translator["PermalinkSettings.AStructureTagIsRequiredWhenUsingACustomPermalink"].Value;
        }
        else if (structure.Length > 0 && !structure.Contains("%postname%", StringComparison.Ordinal) && !structure.Contains("%post_id%", StringComparison.Ordinal))
        {
            errors["permalink_structure"] = translator["PermalinkSettings.TheStructureMustContainPostnameOrPostId"].Value;
        }
        else if (string.Equals(structure.TrimEnd('/'), "/%post_id%", StringComparison.Ordinal))
        {
            errors["permalink_structure"] = translator["PermalinkSettings.BarePostIdConflictsWithDateArchives"].Value;
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        var settings = new PermalinkSettings(structure, PermalinkSettings.NormalizeBase(input.CategoryBase), PermalinkSettings.NormalizeBase(input.TagBase));
        await store.SaveAsync(PermalinkSettings.Key, PermalinkSettingsProvider.ToJson(settings), cancellationToken: cancellationToken);
        provider.Refresh();
        return errors;
    }

    /// <summary>选中的单选：和某个常用结构一样（结尾斜杠不计）就选它，否则「自定义结构」。</summary>
    private static string Selected(string structure)
    {
        foreach (var (value, _) in PermalinkSettings.Common)
        {
            if (string.Equals(value, structure, StringComparison.Ordinal) || (value.Length > 0 && string.Equals(value.TrimEnd('/'), structure.TrimEnd('/'), StringComparison.Ordinal)))
            {
                return value;
            }
        }

        return Custom;
    }

    private string DeclaredStructure() =>
        types.Find(PermalinkSettings.PostType)?.Permalink is { } declared ? declared.Replace("{slug}", "%postname%", StringComparison.Ordinal) : "/%postname%/";

    private DateTimeOffset Local(DateTimeOffset at) =>
        !string.IsNullOrWhiteSpace(site.Current.TimeZone) && TimeZoneInfo.TryFindSystemTimeZoneById(site.Current.TimeZone, out var zone)
            ? TimeZoneInfo.ConvertTime(at, zone)
            : at;

    private static string Field(IFormCollection form, string key) => form.TryGetValue(key, out var values) && values.Count > 0 ? (values[^1] ?? "").Trim() : "";
}
