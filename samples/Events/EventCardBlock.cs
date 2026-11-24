using System.Globalization;
using System.Text;
using System.Text.Json;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Routing;

namespace NetPress.Samples.Events;

/// <summary>活动卡片的属性。</summary>
/// <param name="Event">活动的内容 ID（<c>ref</c> 属性，目标 <c>content:event</c>）；没选活动时为空。</param>
/// <param name="ShowMap">显示地图。</param>
public sealed record EventCardAttrs(long? Event, bool? ShowMap);

/// <summary>
/// <c>netpress.samples.events/event-card</c> 的渲染器：挑一条活动，输出标题链接与「开始时间 · 地点」，
/// 可选一块地图占位。示例里连一行 JS 都不用写——编辑界面由属性 schema 自动生成，预览走服务端渲染。
/// </summary>
/// <remarks>
/// 渲染器从请求作用域解析，所以可以像这样直接注入作用域服务（内容存储、固定链接路由）。
/// 失效标签由定义的 <c>cache.tags</c>（<c>content:{attrs.event}</c>）给出，这里不再重复添加；
/// 没选活动、或活动已经不存在时什么都不输出。
/// </remarks>
/// <param name="contents">内容存储。</param>
/// <param name="router">固定链接路由。</param>
public sealed class EventCardBlock(IContentStore contents, IPermalinkRouter router) : BlockRenderer<EventCardAttrs>
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext<EventCardAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TypedAttrs?.Event is not { } id || id <= 0)
        {
            return Html.Empty;
        }

        var content = await contents.GetAsync(id, context.CancellationToken).ConfigureAwait(false);
        if (content is null || !string.Equals(content.Type, EventsPlugin.EventType, StringComparison.Ordinal)
            || !content.IsPublished || content.IsProtected)
        {
            return Html.Empty;
        }

        var html = new StringBuilder(192);
        html.Append("<div").Append(context.Wrapper("ev-card")).Append("><h3><a href=\"")
            .Append(Html.Escape(router.PermalinkFor(content) ?? "#")).Append("\">")
            .Append(Html.Escape(content.Title)).Append("</a></h3>");

        var venue = Text(content.Fields, "venue");
        var starts = UpcomingEvents.Time(content.Fields, EventsPlugin.StartsAtField) is { } time
            ? time.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture)
            : null;
        var line = (starts, venue) switch
        {
            ({ Length: > 0 } at, { Length: > 0 } place) => at + " · " + place,
            ({ Length: > 0 } at, _) => at,
            (_, { Length: > 0 } place) => place,
            _ => null,
        };
        if (line is not null)
        {
            html.Append("<p>").Append(Html.Escape(line)).Append("</p>");
        }

        if (context.TypedAttrs.ShowMap == true && venue is { Length: > 0 })
        {
            // 真地图要外部服务，示例只留占位与地点，主题样式按 data-place 自己接
            html.Append("<div class=\"ev-card__map\" data-place=\"").Append(Html.Escape(venue)).Append("\">地图</div>");
        }

        return new Html(html.Append("</div>\n").ToString());
    }

    private static string? Text(IReadOnlyDictionary<string, JsonElement> fields, string name) =>
        fields.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
