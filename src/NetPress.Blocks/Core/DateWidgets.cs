using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>文章日期归档，四种粒度共用数据库日期桶。</summary>
public sealed class ArchivesBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var type = context.Block.GetString("type") ?? "monthly";
        var dropdown = context.Block.GetBoolean("displayAsDropdown");
        var showCounts = context.Block.GetBoolean("showPostCounts");
        var settings = await DateWidgetData.SettingsAsync(context).ConfigureAwait(false);
        var translator = PostData.Translator(context.Services);
        var router = context.Services.GetRequiredService<IPermalinkRouter>();
        var culture = DateWidgetData.Culture(context);
        var values = type is "yearly" or "monthly" or "weekly" or "daily"
            ? await DateWidgetData.ReadAsync(context, type == "yearly" ? ContentDateUnit.Year : type == "monthly" ? ContentDateUnit.Month : ContentDateUnit.Day).ConfigureAwait(false)
            : [];
        var items = new List<(string Url, string Label, int Count, bool Selected)>();
        var route = context.Services.GetService<IRequestContext>()?.Route;
        if (type == "weekly")
        {
            foreach (var group in values.Select(value => (Value: value, Week: DateArchive.WeekNumberFor(value.Date, settings.WeekStart)))
                .Where(static value => value.Week is not null).GroupBy(static value => (value.Value.Date.Year, Week: value.Week!.Value))
                .OrderByDescending(static group => group.Key.Year).ThenByDescending(static group => group.Key.Week))
            {
                var representative = group.Min(static value => value.Value.Date);
                var offset = ((int)representative.DayOfWeek - (int)settings.WeekStart + 7) % 7;
                var start = DateOnly.FromDayNumber(Math.Max(0, representative.DayNumber - offset));
                var end = DateOnly.FromDayNumber(Math.Min(DateOnly.MaxValue.DayNumber, representative.DayNumber - offset + 6));
                var label = await DateWidgetData.FormatDayAsync(context, start, settings.DateFormat).ConfigureAwait(false) + "–" +
                    await DateWidgetData.FormatDayAsync(context, end, settings.DateFormat).ConfigureAwait(false);
                items.Add((router.WeekArchiveFor(group.Key.Year, group.Key.Week), label, group.Sum(static value => value.Value.Count),
                    route is { Kind: RouteKind.DateArchive } && route.Year == group.Key.Year && route.Week == group.Key.Week));
            }
        }
        else
        {
            foreach (var value in values)
            {
                var date = value.Date;
                var label = type switch
                {
                    "yearly" => date.Year.ToString(CultureInfo.InvariantCulture),
                    "monthly" => translator["ArchivesBlock.MonthLabel", DateWidgetData.MonthName(culture, date.Month, false), date.Year].Value,
                    _ => await DateWidgetData.FormatDayAsync(context, date, settings.DateFormat).ConfigureAwait(false),
                };
                var archive = type == "yearly" ? new DateArchive(date.Year) : type == "monthly" ? new DateArchive(date.Year, date.Month) : new DateArchive(date.Year, date.Month, date.Day);
                items.Add((router.DateArchiveFor(archive), label, value.Count,
                    route is { Kind: RouteKind.DateArchive } && route.Year == date.Year && (type == "yearly" || route.Month == date.Month && (type == "monthly" || route.Day == date.Day))));
            }
        }
        var classes = "np-block-archives wp-block-archives wp-block-archives-" + (dropdown ? "dropdown" : "list");
        var html = new StringBuilder(dropdown || items.Count == 0 ? "<div" : "<ul").Append(context.Wrapper(classes)).Append('>');
        if (dropdown)
        {
            var id = "np-archives-" + Guid.NewGuid().ToString("N");
            html.Append("<label for=\"").Append(id).Append("\" class=\"wp-block-archives__label")
                .Append(context.Block.GetBoolean("showLabel", true) ? "" : " screen-reader-text").Append("\">").Append(Html.Escape(translator["ArchivesBlock.Title"].Value))
                .Append("</label><select class=\"np-archives-select\" id=\"").Append(id).Append("\" name=\"archive-dropdown\"><option value=\"\">")
                .Append(Html.Escape(translator[type switch
                {
                    "yearly" => NetPress.Localization.I18n.Mark("ArchivesBlock.SelectYear"),
                    "weekly" => NetPress.Localization.I18n.Mark("ArchivesBlock.SelectWeek"),
                    "daily" => NetPress.Localization.I18n.Mark("ArchivesBlock.SelectDay"),
                    _ => NetPress.Localization.I18n.Mark("ArchivesBlock.SelectMonth"),
                }].Value)).Append("</option>");
            foreach (var item in items)
                html.Append("<option value=\"").Append(Html.Escape(item.Url)).Append(item.Selected ? "\" selected>" : "\">").Append(Html.Escape(item.Label)).Append(Count(item.Count)).Append("</option>");
            html.Append("</select></div>\n");
            if (!context.Options.Preview)
                context.Services.GetService<CategoriesAssets>()?.Enqueue();
        }
        else if (items.Count == 0)
        {
            html.Append(Html.Escape(translator["ArchivesBlock.Empty"].Value)).Append("</div>\n");
        }
        else
        {
            foreach (var item in items)
                html.Append("<li><a href=\"").Append(Html.Escape(item.Url)).Append("\">").Append(Html.Escape(item.Label)).Append("</a>").Append(Count(item.Count)).Append("</li>");
            html.Append("</ul>\n");
        }
        return new Html(html.ToString());

        string Count(int value) => showCounts ? "\u00a0(" + value.ToString(CultureInfo.InvariantCulture) + ")" : "";
    }
}

/// <summary>文章日历；月份、最近邻月及有效日期均从日期投影取得。</summary>
public sealed class CalendarBlock : BlockRenderer
{
    /// <inheritdoc />
    public override async ValueTask<Html> RenderAsync(BlockRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var months = await DateWidgetData.ReadAsync(context, ContentDateUnit.Month).ConfigureAwait(false);
        var translator = PostData.Translator(context.Services);
        if (months.Count == 0)
        {
            if (context.Options.Preview)
                return new Html("<div" + context.Wrapper("np-block-calendar wp-block-calendar") + "><div class=\"npe-date-widget-empty\">" + Html.Escape(translator["CalendarBlock.NoPosts"].Value) + "</div></div>");
            return context.Services.GetService<ICurrentUser>()?.Principal.Identity?.IsAuthenticated == true
                ? new Html("<div>" + Html.Escape(translator["CalendarBlock.Hidden"].Value) + "</div>") : Html.Empty;
        }
        var settings = await DateWidgetData.SettingsAsync(context).ConfigureAwait(false);
        var now = SiteTime.LocalClock((context.Services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow(), DateWidgetData.Zone(context));
        var year = now.Year;
        var month = now.Month;
        var route = context.Services.GetService<IRequestContext>()?.Route;
        if (route is { Kind: RouteKind.DateArchive, Year: { } routeYear })
        {
            year = routeYear;
            var dayOffset = route.Week is > 0 and var week ? (week - 1) * 7 + 6 : 0;
            month = route.Month ?? (dayOffset >= (DateTime.IsLeapYear(year) ? 366 : 365) ? 1 : new DateOnly(year, 1, 1).AddDays(dayOffset).Month);
        }
        var structure = context.Services.GetService<PermalinkSettingsProvider>()?.Current.Structure ?? "";
        if (structure.Contains("%year%", StringComparison.Ordinal) && structure.Contains("%monthnum%", StringComparison.Ordinal))
        {
            var selectedYear = context.Block.GetInt32("year");
            var selectedMonth = context.Block.GetInt32("month");
            if (context.Options.Preview && await PostData.CurrentAsync(context.Options.Context, context.Services, context.CancellationToken).ConfigureAwait(false) is { Type: "post" } outer)
            {
                var edited = SiteTime.LocalClock(outer.PublishedAt ?? outer.CreatedAt, DateWidgetData.Zone(context));
                selectedYear = edited.Year;
                selectedMonth = edited.Month;
            }
            if (selectedYear is >= 1 and <= 9999 && selectedMonth is >= 1 and <= 12)
                (year, month) = (selectedYear, selectedMonth);
        }
        var first = new DateOnly(year, month, 1);
        var days = await DateWidgetData.ReadAsync(context, ContentDateUnit.Day, year, month).ConfigureAwait(false);
        var active = days.Select(static value => value.Date.Day).ToHashSet();
        var culture = DateWidgetData.Culture(context);
        var router = context.Services.GetRequiredService<IPermalinkRouter>();
        var colors = new List<string>();
        var colorStyle = BlockColors.Build(context.Definition, context.Attrs, colors);
        var styles = (context.WrapperAttributes.Style ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var declaration in (colorStyle ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            styles.Remove(declaration);
        var own = (context.Block.GetString("className") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var outerAttrs = context.WrapperAttributes with { Classes = [.. context.WrapperAttributes.Classes.Where(value => own.Contains(value) || !colors.Contains(value, StringComparer.Ordinal))], Style = string.Join(';', styles) };
        var html = new StringBuilder("<div").Append(outerAttrs.ToAttributes("np-block-calendar wp-block-calendar")).Append("><table id=\"wp-calendar\" class=\"wp-calendar-table ").Append(Html.Escape(string.Join(' ', colors))).Append('"');
        if (colorStyle is not null)
            html.Append(" style=\"").Append(Html.Escape(colorStyle)).Append('"');
        html.Append("><caption>").Append(Html.Escape(translator["CalendarBlock.Caption", DateWidgetData.MonthName(culture, month, false), year].Value)).Append("</caption><thead><tr>");
        for (var index = 0; index < 7; index++)
        {
            var day = (DayOfWeek)(((int)settings.WeekStart + index) % 7);
            var name = culture.DateTimeFormat.GetDayName(day);
            var initial = culture.TwoLetterISOLanguageName == "zh" ? name[^1..] : name[..1];
            html.Append("<th scope=\"col\" aria-label=\"").Append(Html.Escape(name)).Append("\">").Append(Html.Escape(initial)).Append("</th>");
        }
        html.Append("</tr></thead><tbody><tr>");
        var padding = ((int)first.DayOfWeek - (int)settings.WeekStart + 7) % 7;
        if (padding > 0)
            Pad(padding);
        var last = DateTime.DaysInMonth(year, month);
        for (var day = 1; day <= last; day++)
        {
            if (day > 1 && (padding + day - 1) % 7 == 0)
                html.Append("</tr><tr>");
            html.Append(day == now.Day && month == now.Month && year == now.Year ? "<td id=\"today\">" : "<td>");
            if (active.Contains(day))
            {
                var date = new DateOnly(year, month, day);
                var label = translator["CalendarBlock.PublishedOn", await DateWidgetData.FormatDayAsync(context, date, settings.DateFormat).ConfigureAwait(false)].Value;
                html.Append("<a href=\"").Append(Html.Escape(router.DateArchiveFor(new DateArchive(year, month, day)))).Append("\" aria-label=\"").Append(Html.Escape(label)).Append("\">").Append(day.ToString(CultureInfo.InvariantCulture)).Append("</a>");
            }
            else
            {
                html.Append(day.ToString(CultureInfo.InvariantCulture));
            }
            html.Append("</td>");
        }
        var remainder = (padding + last) % 7;
        if (remainder != 0)
            Pad(7 - remainder);
        html.Append("</tr></tbody></table><nav class=\"wp-calendar-nav\" aria-label=\"").Append(Html.Escape(translator["CalendarBlock.Navigation"].Value)).Append("\"><span class=\"wp-calendar-nav-prev\">");
        var previous = months.FirstOrDefault(value => value.Date < first);
        var next = months.LastOrDefault(value => value.Date > first);
        Nav(previous, true);
        html.Append("</span><span class=\"pad\">\u00a0</span><span class=\"wp-calendar-nav-next\">");
        Nav(next, false);
        return new Html(html.Append("</span></nav></div>\n").ToString());

        void Pad(int count) => html.Append("<td class=\"pad\" colspan=\"").Append(count.ToString(CultureInfo.InvariantCulture)).Append("\">\u00a0</td>");
        void Nav(ContentDateCount? value, bool previousMonth)
        {
            if (value is null)
            {
                html.Append('\u00a0');
            }
            else
            {
                html.Append("<a href=\"").Append(Html.Escape(router.DateArchiveFor(new DateArchive(value.Date.Year, value.Date.Month)))).Append("\">").Append(previousMonth ? "« " : "")
                    .Append(Html.Escape(DateWidgetData.MonthName(culture, value.Date.Month, true))).Append(previousMonth ? "" : " »").Append("</a>");
            }
        }
    }
}

internal static class DateWidgetData
{
    internal static async Task<IReadOnlyList<ContentDateCount>> ReadAsync(BlockRenderContext context, ContentDateUnit unit, int? year = null, int? month = null)
    {
        context.AddCacheTag(CacheTags.Contents);
        context.AddCacheTag(CacheTags.Type("post"));
        context.AddCacheTag(CacheTags.Settings(GeneralSettings.Key));
        return context.Services.GetService<IContentStore>() is IContentDateStore store
            ? await store.QueryDateCountsAsync(ContentQuery.For("post").WithStatus(ContentStatus.Published) with { Year = year, Month = month }, unit, context.CancellationToken).ConfigureAwait(false) : [];
    }

    internal static Task<GeneralSettings> SettingsAsync(BlockRenderContext context) => context.Services.GetService<IGeneralSettings>()?.GetAsync(context.CancellationToken) ?? Task.FromResult(new GeneralSettings());
    internal static string Zone(BlockRenderContext context) => context.Services.GetService<ISiteInfo>()?.Current.TimeZone ?? "UTC";
    internal static CultureInfo Culture(BlockRenderContext context)
    {
        try
        { return CultureInfo.GetCultureInfo(context.Services.GetService<ISiteInfo>()?.Current.Locale ?? "en-US"); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }
    /// <summary>中文沿用原生数字月份与间隔，月份单位来自区域数据；其他语言保留完整或缩写月名。</summary>
    internal static string MonthName(CultureInfo culture, int month, bool abbreviated)
    {
        if (culture.TwoLetterISOLanguageName != "zh")
        {
            return abbreviated ? culture.DateTimeFormat.GetAbbreviatedMonthName(month) : culture.DateTimeFormat.GetMonthName(month);
        }

        var number = month.ToString(CultureInfo.InvariantCulture);
        var name = culture.DateTimeFormat.GetAbbreviatedMonthName(month);
        return name.StartsWith(number, StringComparison.Ordinal) ? name.Insert(number.Length, " ") : name;
    }
    internal static Task<string> FormatDayAsync(BlockRenderContext context, DateOnly day, string format) => PostData.FormatDateAsync(context.Services,
        new DateTimeOffset(SiteTime.StartUtc(day, Zone(context))), format, context.CancellationToken);
}
