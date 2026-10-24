using System.Globalization;
using System.Text;
using System.Text.Json;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Routing;

namespace NetPress.Samples.Events;

/// <summary>「近期活动」的属性。</summary>
/// <param name="Heading">标题；空串不出标题。</param>
/// <param name="Count">显示条数。</param>
/// <param name="ShowVenue">显示地点。</param>
public sealed record UpcomingAttrs(string? Heading, int? Count, bool? ShowVenue);

/// <summary>
/// <c>netpress.samples.events/upcoming</c> 的渲染器：列出接下来要开始的活动，每条是「标题链接 + 时间 · 地点」。
/// 查询与 <c>{% upcoming_events %}</c>、插件端点共用 <see cref="EventCalendar.QueryUpcomingAsync"/>，这里只管输出。
/// </summary>
/// <remarks>
/// 这一块的编辑界面由插件自己的 JS 模块（<c>wwwroot/admin/upcoming-block.js</c>）画，但前台与画布里的预览都走这个渲染器：
/// 服务端渲染是唯一的一份 HTML，编辑模块只是把它嵌进自己的界面里。
/// </remarks>
/// <param name="router">固定链接路由。</param>
public sealed class UpcomingBlock(IPermalinkRouter router) : BlockRenderer<UpcomingAttrs>
{
    /// <summary>缺省显示条数。</summary>
    public const int DefaultCount = 3;

    /// <summary>最多显示多少条。</summary>
    public const int MaxCount = 10;

    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<UpcomingAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var attrs = context.TypedAttrs;
        var take = Math.Clamp(attrs?.Count ?? DefaultCount, 1, MaxCount);
        var items = await EventCalendar.QueryUpcomingAsync(context.Services, take, context.CancellationToken).ConfigureAwait(false);
        if (items.Count == 0)
        {
            return new Html("<p" + context.Wrapper("ev-upcoming__empty") + ">近期没有活动。</p>\n");
        }

        var html = new StringBuilder(256);
        html.Append("<div").Append(context.Wrapper("ev-upcoming")).Append('>');
        if (attrs?.Heading is { Length: > 0 } heading)
        {
            html.Append("<h3>").Append(Html.Escape(heading)).Append("</h3>");
        }

        html.Append("<ul>");
        foreach (var item in items)
        {
            html.Append("<li><a href=\"").Append(Html.Escape(router.PermalinkFor(item) ?? "#")).Append("\">")
                .Append(Html.Escape(item.Title)).Append("</a>");
            if (Line(item, attrs?.ShowVenue ?? true) is { } line)
            {
                html.Append("<span>").Append(Html.Escape(line)).Append("</span>");
            }

            html.Append("</li>");
        }

        return new Html(html.Append("</ul></div>\n").ToString());
    }

    /// <summary>一条活动的元信息行：「M月d日 HH:mm · 地点」；两样都没有时不出这一行。</summary>
    private static string? Line(Content content, bool withVenue)
    {
        var at = UpcomingEvents.Time(content.Fields, EventsPlugin.StartsAtField) is { } time
            ? time.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture)
            : null;
        var venue = withVenue ? Text(content.Fields, "venue") : null;
        return (at, venue) switch
        {
            ({ Length: > 0 } start, { Length: > 0 } place) => start + " · " + place,
            ({ Length: > 0 } start, _) => start,
            (_, { Length: > 0 } place) => place,
            _ => null,
        };
    }

    private static string? Text(IReadOnlyDictionary<string, JsonElement> fields, string name) =>
        fields.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
