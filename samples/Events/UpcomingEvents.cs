using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Liquid;
using NetPress.Samples.Events.Contracts;

namespace NetPress.Samples.Events;

/// <summary>「即将开始的活动」的出口：<c>{% upcoming_events %}</c> 标签与字段读取；查询本身在 <see cref="EventCalendar"/> 里。</summary>
internal static class UpcomingEvents
{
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

        var limit = decimal.TryParse(arguments.Text("limit", 0), NumberStyles.Number, CultureInfo.InvariantCulture, out var given) ? (int)given : EventCalendar.DefaultLimit;
        var items = await services.GetRequiredService<IEventCalendar>().UpcomingAsync(limit, context.CancellationToken);
        if (items.Count == 0)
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

/// <summary>报名接口的响应。</summary>
/// <param name="Event">活动的 slug。</param>
/// <param name="Registrations">该活动当前的报名数。</param>
internal sealed record RegistrationResult(string Event, int Registrations);

/// <summary>接口响应的 JSON 源生成上下文（不走反射，可裁剪、可 AOT）。</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(EventSummary[]))]
[JsonSerializable(typeof(RegistrationResult))]
internal sealed partial class EventsJsonContext : JsonSerializerContext;
