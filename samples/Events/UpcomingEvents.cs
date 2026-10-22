using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Liquid;
using NetPress.Routing;

namespace NetPress.Samples.Events;

/// <summary>接口与模板标签返回的一条活动。</summary>
/// <param name="Id">内容 ID。</param>
/// <param name="Title">标题。</param>
/// <param name="Url">固定链接。</param>
/// <param name="StartsAt">开始时间。</param>
public sealed record UpcomingEvent(long Id, string Title, string Url, DateTimeOffset StartsAt);

/// <summary>「即将开始的活动」：一次查询，接口与 <c>{% upcoming_events %}</c> 共用。</summary>
internal static class UpcomingEvents
{
    /// <summary>默认取多少条。</summary>
    public const int DefaultLimit = 10;

    /// <summary>最多取多少条。</summary>
    public const int MaxLimit = 20;

    /// <summary>已发布、开始时间不早于当前时间的活动，按开始时间正序。</summary>
    /// <param name="services">请求作用域的服务。</param>
    /// <param name="limit">取多少条。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>活动。</returns>
    public static async Task<UpcomingEvent[]> QueryAsync(IServiceProvider services, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);

        // 时间一律从 TimeProvider 取；starts_at 是可查询字段，过滤与排序都交给查询
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var query = ContentQuery.For(EventsPlugin.EventType)
            .WithStatus(ContentStatus.Published)
            .WhereField(EventsPlugin.StartsAtField, FieldOp.GreaterOrEqual, now)
            .OrderByFieldValue(EventsPlugin.StartsAtField)
            .Paged(1, Math.Clamp(limit, 1, MaxLimit));

        var page = await services.GetRequiredService<IContentStore>().QueryAsync(query, cancellationToken);
        var router = services.GetRequiredService<IPermalinkRouter>();
        return [.. page.Items.Select(c => new UpcomingEvent(c.Id, c.Title, router.PermalinkFor(c) ?? "#", Time(c.Fields, EventsPlugin.StartsAtField) ?? c.UpdatedAt))];
    }

    /// <summary><c>{% upcoming_events limit: 3 %}</c>：一个链接列表；没有即将开始的活动时什么都不输出。</summary>
    /// <param name="arguments">标签参数。</param>
    /// <param name="context">模板环境。</param>
    /// <returns>HTML。</returns>
    public static async ValueTask<string> RenderAsync(LiquidArguments arguments, LiquidContext context)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Services is not { } services)
        {
            return "";
        }

        var limit = decimal.TryParse(arguments.Text("limit", 0), NumberStyles.Number, CultureInfo.InvariantCulture, out var given) ? (int)given : DefaultLimit;
        var items = await QueryAsync(services, limit, context.CancellationToken);
        if (items.Length == 0)
        {
            return "";
        }

        // 标签返回的 HTML 原样写进页面，所以自己转义
        var html = new StringBuilder("<ul class=\"upcoming-events\">");
        foreach (var item in items)
        {
            html.Append("<li><a href=\"").Append(WebUtility.HtmlEncode(item.Url)).Append("\">").Append(WebUtility.HtmlEncode(item.Title)).Append("</a></li>");
        }

        return html.Append("</ul>").ToString();
    }

    /// <summary>读一个日期时间字段（校验后以 ISO 8601 字符串存着）。</summary>
    /// <param name="fields">字段值。</param>
    /// <param name="name">字段名。</param>
    /// <returns>时间；没有或不是时间为 <see langword="null"/>。</returns>
    public static DateTimeOffset? Time(IReadOnlyDictionary<string, JsonElement> fields, string name)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return fields.TryGetValue(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed
                : null;
    }
}

/// <summary>接口响应的 JSON 源生成上下文（不走反射，可裁剪、可 AOT）。</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(UpcomingEvent[]))]
internal sealed partial class EventsJsonContext : JsonSerializerContext;
