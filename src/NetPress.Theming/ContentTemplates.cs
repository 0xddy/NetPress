using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary>
/// <see cref="IContentTemplates"/>：沿主题链（子 → 父）收 <c>theme.json</c> 里 <c>templates.custom</c> 的声明，同名先到先得，
/// 只留适用于这个类型（<c>for</c> 为空即全部公开类型）且 <c>templates/{name}.liquid</c> 在层叠文件提供者里真有的（含用户覆盖与父主题），
/// 按显示名排序。每个 Shell 一份，文件有没有是现查的。
/// </summary>
public sealed class ContentTemplates : IContentTemplates
{
    private readonly ThemeRuntime _runtime;

    /// <summary>创建清单。</summary>
    /// <param name="runtime">主题运行时（主题链与文件提供者）。</param>
    public ContentTemplates(ThemeRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentTemplate>> ForTypeAsync(string type, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ContentTemplate>();
        foreach (var theme in _runtime.Chain)
        {
            foreach (var template in theme.Manifest.Templates.Custom)
            {
                // 子主题声明过的名字遮住父主题的——哪怕子主题把它声明给别的类型
                if (!seen.Add(template.Name))
                {
                    continue;
                }

                if (template.For.Count > 0 && !template.For.Contains(type, StringComparer.Ordinal))
                {
                    continue;
                }

                if (!_runtime.Files.GetFileInfo($"templates/{template.Name}.liquid").Exists)
                {
                    continue;
                }

                result.Add(new ContentTemplate(template.Name, string.IsNullOrWhiteSpace(template.Title) ? template.Name : template.Title.Trim()));
            }
        }

        result.Sort(static (a, b) => string.CompareOrdinal(a.Title, b.Title) is var byTitle && byTitle != 0 ? byTitle : string.CompareOrdinal(a.Name, b.Name));
        return Task.FromResult<IReadOnlyList<ContentTemplate>>(result);
    }
}
