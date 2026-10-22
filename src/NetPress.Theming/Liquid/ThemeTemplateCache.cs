using System.Collections.Concurrent;
using Fluid;

namespace NetPress.Theming.Liquid;

/// <summary><c>{% render %}</c> / <c>{% include %}</c> 的片段缓存：按路径与修改时间精确匹配（Fluid 自带的按「不早于」判断，覆盖层的时间可能比主题文件早）；运行时失效时整个换掉。</summary>
public sealed class ThemeTemplateCache : ITemplateCache
{
    private readonly ConcurrentDictionary<string, (DateTimeOffset LastModified, IFluidTemplate Template)> _templates = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public bool TryGetTemplate(string subpath, DateTimeOffset lastModified, out IFluidTemplate? template)
    {
        if (_templates.TryGetValue(subpath, out var cached) && cached.LastModified == lastModified)
        {
            template = cached.Template;
            return true;
        }

        template = null;
        return false;
    }

    /// <inheritdoc />
    public void SetTemplate(string subpath, DateTimeOffset lastModified, IFluidTemplate template) => _templates[subpath] = (lastModified, template);
}
