using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NetPress.Contents;

namespace NetPress.Data;

/// <summary>从同一唯一性范围内的别名中选取原名或首个可用的编号。</summary>
public static class UniqueSlug
{
    /// <summary>调用方限定内容类型、分类法等范围，并在更新时排除当前记录。</summary>
    public static async Task<string> FindAsync(IQueryable<string> slugs, string slug, CancellationToken cancellationToken)
    {
        // Int32 编号最长十位。超长别名的各个编号可能在不同位置截断，但都保有这段前缀。
        const int commonLength = Slugs.MaxLength - 1 - 10;
        var prefix = slug.Length <= commonLength ? slug + "-" : Truncate(slug, commonLength);
        var used = await slugs.Where(value => value == slug || value.StartsWith(prefix))
            .ToHashSetAsync(StringComparer.Ordinal, cancellationToken);
        if (!used.Contains(slug))
        {
            return slug;
        }

        for (var number = 2; ; number++)
        {
            var suffix = "-" + number.ToString(CultureInfo.InvariantCulture);
            var candidate = Truncate(slug, Slugs.MaxLength - suffix.Length) + suffix;
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static string Truncate(string value, int length)
    {
        if (value.Length <= length)
        {
            return value;
        }

        return value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)];
    }
}
