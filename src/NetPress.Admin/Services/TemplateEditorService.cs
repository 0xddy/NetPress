using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;
using NetPress.Localization;
using NetPress.Themes;

namespace NetPress.Admin.Services;

/// <summary>校验结果里的一条：能从校验文字里认出行号的就带行号。</summary>
/// <param name="Line">行号；认不出为 <see langword="null"/>。</param>
/// <param name="Message">一句话。</param>
public sealed record TemplateIssue(int? Line, string Message);

/// <summary>模板覆盖编辑器（35 P18）的数据。</summary>
public sealed record TemplateEditorModel
{
    /// <summary>主题 ID。</summary>
    public required string ThemeId { get; init; }

    /// <summary>主题名。</summary>
    public required string ThemeName { get; init; }

    /// <summary>这个主题已有的覆盖，按路径排序。</summary>
    public IReadOnlyList<TemplateOverride> Overrides { get; init; } = [];

    /// <summary>主题链与核心兜底里可覆盖的文件（「新建覆盖」的候选）。</summary>
    public IReadOnlyList<ThemeFile> Files { get; init; } = [];

    /// <summary>正在编辑的路径；没选为 <see langword="null"/>。</summary>
    public string? Path { get; init; }

    /// <summary>编辑区里的内容：已有覆盖就是覆盖的内容，否则是主题文件的原内容。</summary>
    public string Content { get; init; } = "";

    /// <summary>正在编辑的路径已有的覆盖；还没覆盖为 <see langword="null"/>。</summary>
    public TemplateOverride? Current { get; init; }

    /// <summary>正在编辑的路径在主题里的那个文件；主题里没有（手输的新路径）为 <see langword="null"/>。</summary>
    public ThemeFile? Source { get; init; }

    /// <summary>校验错误（没有保存）。</summary>
    public IReadOnlyList<TemplateIssue> Errors { get; init; } = [];

    /// <summary>校验警告（保存了，只是提示）。</summary>
    public IReadOnlyList<TemplateIssue> Warnings { get; init; } = [];

    /// <summary>刚刚保存成功（带着警告留在页面上时显示）。</summary>
    public bool Saved { get; init; }

    /// <summary>路径本身不合法时的一句话。</summary>
    public string? PathError { get; init; }

    /// <summary>要不要画「还原到主题文件」的确认对话框。</summary>
    public bool Restoring { get; init; }

    /// <summary>内容的行数（行号列与「共 n 行」用）。</summary>
    public int LineCount => Content.Length == 0 ? 1 : Content.AsSpan().Count('\n') + 1;
}

/// <summary>
/// 组装模板覆盖编辑器（35 P18）：左栏的已覆盖列表与候选文件清单来自 <see cref="ITemplateOverrideStore"/> 与 <see cref="IThemeFileCatalog"/>；
/// 选中的路径没有覆盖时，编辑区预填主题文件的原内容。保存走 <see cref="ITemplateOverrideStore.SaveAsync"/>（它自己先校验，错误即拒绝并让改动立即生效），
/// 被拒绝时带着用户填的内容与错误回到页面；「还原到主题文件」就是删掉覆盖。请求作用域。
/// </summary>
/// <param name="themes">主题目录。</param>
/// <param name="files">主题文件清单。</param>
/// <param name="overrides">模板覆盖的存储。</param>
/// <param name="translator">翻译器。</param>
public sealed partial class TemplateEditorService(IThemeCatalog themes, IThemeFileCatalog files, ITemplateOverrideStore overrides, IStringLocalizer translator)
{
    /// <summary>打开页面：读已有的覆盖、候选文件与选中路径的内容。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="path">选中的路径；没选为 <see langword="null"/>。</param>
    /// <param name="restoring">地址里带了 <c>restore=1</c>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据；主题不存在为 <see langword="null"/>。</returns>
    public async Task<TemplateEditorModel?> LoadAsync(string themeId, string? path, bool restoring = false, CancellationToken cancellationToken = default)
    {
        if (await BaseAsync(themeId, cancellationToken) is not { } model)
        {
            return null;
        }

        if (Normalize(path) is not { } selected)
        {
            return model;
        }

        if (!IsAllowed(selected, model))
        {
            return model with { Path = selected, PathError = PathHelp };
        }

        var current = model.Overrides.FirstOrDefault(o => string.Equals(o.Path, selected, StringComparison.Ordinal));
        var content = current?.Content ?? await files.ReadAsync(themeId, selected, cancellationToken) ?? "";
        return model with
        {
            Path = selected,
            Content = content,
            Current = current,
            Source = model.Files.FirstOrDefault(f => string.Equals(f.Path, selected, StringComparison.Ordinal)),
            Restoring = restoring && current is not null,
        };
    }

    /// <summary>保存之后：用用户填的内容重组页面（被拒绝时带错误，保存成功但有警告时带警告）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="path">路径。</param>
    /// <param name="content">用户填的内容。</param>
    /// <param name="result">保存的结果。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据；主题不存在为 <see langword="null"/>。</returns>
    public async Task<TemplateEditorModel?> RebuildAsync(string themeId, string path, string content, TemplateSaveResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (await BaseAsync(themeId, cancellationToken) is not { } model)
        {
            return null;
        }

        var selected = Normalize(path) ?? "";
        return model with
        {
            Path = selected,
            Content = content ?? "",
            Current = result.Override ?? model.Overrides.FirstOrDefault(o => string.Equals(o.Path, selected, StringComparison.Ordinal)),
            Source = model.Files.FirstOrDefault(f => string.Equals(f.Path, selected, StringComparison.Ordinal)),
            Errors = Issues(result.Messages),
            Warnings = Issues(result.Warnings),
            Saved = !result.Vetoed,
            PathError = result.Vetoed && selected.Length > 0 && !IsAllowed(selected, model) ? PathHelp : null,
        };
    }

    /// <summary>保存覆盖（存储自己先校验）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="path">路径。</param>
    /// <param name="content">内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public Task<TemplateSaveResult> SaveAsync(string themeId, string path, string content, CancellationToken cancellationToken = default) =>
        overrides.SaveAsync(themeId, Normalize(path) ?? "", content ?? "", cancellationToken);

    /// <summary>还原到主题文件：删掉覆盖。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="path">路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>原先有覆盖并已删除为 <see langword="true"/>。</returns>
    public Task<bool> RestoreAsync(string themeId, string path, CancellationToken cancellationToken = default) =>
        overrides.DeleteAsync(themeId, Normalize(path) ?? "", cancellationToken);

    /// <summary>层的说法（左栏与候选里标「来自哪一层」）。</summary>
    /// <param name="layer">层。</param>
    /// <returns>两三个字。</returns>
    public static string LayerLabel(ThemeFileLayer layer) => layer switch
    {
        ThemeFileLayer.Parent => I18n.Mark("TemplateEditor.ParentTheme"),
        ThemeFileLayer.Core => I18n.Mark("JobList.Core"),
        _ => I18n.Mark("Catalog.Themes"),
    };

    /// <summary>把校验文字变成带行号的条目：认出 Fluid 报的位置（<c>(行:列)</c> 或 <c>line 3</c>）就单独列出行号。</summary>
    /// <param name="messages">校验文字。</param>
    /// <returns>条目。</returns>
    public static IReadOnlyList<TemplateIssue> Issues(IReadOnlyList<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return [.. messages.Select(static m => new TemplateIssue(LineOf(m), m))];
    }

    private string PathHelp => translator["TemplateEditor.ThePathMustBeALiquidFileUnderTemplatesParts"].Value;

    private static int? LineOf(string message)
    {
        if (ParenPosition().Match(message) is { Success: true } paren && int.TryParse(paren.Groups["line"].ValueSpan, System.Globalization.CultureInfo.InvariantCulture, out var inParens))
        {
            return inParens > 0 ? inParens : null;
        }

        return NamedPosition().Match(message) is { Success: true } named
            && int.TryParse(named.Groups["line"].ValueSpan, System.Globalization.CultureInfo.InvariantCulture, out var named0)
            && named0 > 0
                ? named0
                : null;
    }

    private async Task<TemplateEditorModel?> BaseAsync(string themeId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(themeId) || themes.Find(themeId) is not { } manifest)
        {
            return null;
        }

        return new TemplateEditorModel
        {
            ThemeId = themeId,
            ThemeName = manifest.Name,
            Overrides = await overrides.ListAsync(themeId, cancellationToken),
            Files = await files.ListAsync(themeId, cancellationToken),
        };
    }

    private static bool IsAllowed(string path, TemplateEditorModel model) =>
        !path.Contains("..", StringComparison.Ordinal)
        && (AllowedPath().IsMatch(path) || model.Files.Any(f => string.Equals(f.Path, path, StringComparison.Ordinal)));

    private static string? Normalize(string? path) =>
        path?.Replace('\\', '/').Trim().TrimStart('/') is { Length: > 0 } cleaned ? cleaned : null;

    [GeneratedRegex(@"\((?<line>[0-9]+):[0-9]+\)", RegexOptions.CultureInvariant)]
    private static partial Regex ParenPosition();

    [GeneratedRegex(@"(?:line|行)[^0-9]{0,4}(?<line>[0-9]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)] // i18n: ignore（匹配校验器文字的模式，不是界面文案）
    private static partial Regex NamedPosition();

    // 与 ITemplateOverrideStore 允许的范围一致（校验器里的 AllowedPaths，不跨项目引用）
    [GeneratedRegex(@"^(?:templates|parts|layouts|blocks)/[^/].*\.liquid$|^(?:templates|patterns)/[^/].*\.json$", RegexOptions.CultureInvariant)]
    private static partial Regex AllowedPath();
}
