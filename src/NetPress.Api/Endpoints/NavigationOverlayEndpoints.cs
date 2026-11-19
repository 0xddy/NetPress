using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Shells;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary>当前主题的导航覆盖层模板。沿用主题管理权限与文章的修订、清洗和乐观并发管线。</summary>
internal static class NavigationOverlayEndpoints
{
    internal static void Map(RouteGroupBuilder themes)
    {
        themes.MapGet("/active/navigation-overlays", ListAsync).WithName("ListNavigationOverlays");
        themes.MapPost("/{theme}/navigation-overlays", CreateAsync).WithName("CreateNavigationOverlay");
        themes.MapGet("/{theme}/navigation-overlays/{slug}", GetAsync).WithName("GetNavigationOverlay");
        themes.MapPut("/{theme}/navigation-overlays/{slug}", SaveAsync).WithName("SaveNavigationOverlay");
        themes.MapPost("/{theme}/navigation-overlays/{slug}/duplicate", DuplicateAsync).WithName("DuplicateNavigationOverlay");
        themes.MapDelete("/{theme}/navigation-overlays/{slug}", DeleteAsync).WithName("DeleteNavigationOverlay");
    }

    private static async Task<IResult> ListAsync(ShellDescriptor descriptor, IContentStore contents, HttpContext http, CancellationToken cancellationToken)
    {
        if (descriptor.Theme is not { } theme)
            return Results.NotFound();
        var files = http.RequestServices.GetService<INavigationOverlayFiles>();
        var items = files is null ? new Dictionary<string, string>(StringComparer.Ordinal) :
            new Dictionary<string, string>(await files.ListAsync(theme, cancellationToken), StringComparer.Ordinal);
        var query = new ContentQuery { Types = [NavigationOverlayTemplate.Type], Statuses = ContentStatus.All, Order = ContentOrder.TitleAscending, PageSize = ContentQuery.MaxPageSize }
            .WhereField(NavigationOverlayTemplate.ThemeField, FieldOp.Equal, theme);
        ContentPage page;
        do
        {
            page = await contents.QueryAsync(query, cancellationToken);
            foreach (var item in page.Items)
            {
                if (item.Fields.TryGetValue(NavigationOverlayTemplate.SlugField, out var value) && value.ValueKind == JsonValueKind.String &&
                    NavigationOverlayTemplate.ResolveSlug(value.GetString(), theme) is { } slug && item.Slug == NavigationOverlayTemplate.StorageSlug(theme, slug))
                {
                    if (item is { Status: ContentStatus.Published, Password: null or "" })
                        items[slug] = item.Title;
                    else
                        items.Remove(slug);
                }
            }
            query = query with { Page = query.Page + 1 };
        }
        while (page.HasNext);
        return Results.Ok(new NavigationOverlayIndex(theme, [.. items.OrderBy(static pair => pair.Value, StringComparer.Ordinal).ThenBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => new NavigationOverlaySummary(pair.Key, pair.Value))]));
    }

    private static async Task<IResult> CreateAsync(string theme, ShellDescriptor descriptor, IContentStore contents, HttpContext http,
        IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (descriptor.Theme != theme)
            return Results.NotFound();
        var patterns = http.RequestServices.GetService<IBlockPatterns>();
        var pattern = patterns is null ? null : (await patterns.ListAsync(cancellationToken: cancellationToken))
            .FirstOrDefault(static item => item.Name == "core/navigation-overlay");
        // 与原生创建流程一致，使用当前站点注册的默认设计；没有设计时才回落空段落。
        var body = pattern is null ? new BlockTree { Blocks = [new Block { Type = "core/paragraph" }] }
            : BlockTree.Parse(pattern.Content.ToJson());
        return await CreateRecordAsync(theme, translator["Navigation.OverlayTemplateTitle"].Value, body, contents, http, cancellationToken);
    }

    private static async Task<IResult> CreateRecordAsync(string theme, string title, BlockTree body, IContentStore contents, HttpContext http, CancellationToken cancellationToken)
    {
        var slug = "wp-custom-part-" + Guid.NewGuid().ToString("N");
        var draft = Draft(theme, slug, title, body, http);
        var result = await contents.SaveAsync(draft, cancellationToken);
        return result.Content is { } item
            ? Results.Created($"{http.Request.PathBase}/api/v1/admin/themes/{Uri.EscapeDataString(theme)}/navigation-overlays/{slug}", Describe(theme, slug, item))
            : Results.UnprocessableEntity(result.Messages);
    }

    private static ContentDraft Draft(string theme, string slug, string title, BlockTree body, HttpContext http) =>
        new(NavigationOverlayTemplate.Type)
        {
            Title = title,
            AuthorId = http.User.GetUserId(),
            Slug = NavigationOverlayTemplate.StorageSlug(theme, slug),
            Status = ContentStatus.Published,
            Fields = new Dictionary<string, JsonElement>
            {
                [NavigationOverlayTemplate.ThemeField] = JsonSerializer.SerializeToElement(theme),
                [NavigationOverlayTemplate.SlugField] = JsonSerializer.SerializeToElement(slug),
            },
            Body = body,
        };

    private static async Task<IResult> GetAsync(string theme, string slug, ShellDescriptor descriptor, IContentStore contents, HttpContext http, CancellationToken cancellationToken)
    {
        var record = await ReadAsync(theme, slug, descriptor, contents, http, cancellationToken);
        return record is null ? Results.NotFound() : Results.Ok(record);
    }

    private static async Task<NavigationOverlayRecord?> ReadAsync(string theme, string slug, ShellDescriptor descriptor, IContentStore contents, HttpContext http, CancellationToken cancellationToken)
    {
        if (descriptor.Theme != theme || NavigationOverlayTemplate.ResolveSlug(slug, theme) != slug)
            return null;
        if (await contents.FindAsync(NavigationOverlayTemplate.Type, NavigationOverlayTemplate.StorageSlug(theme, slug), cancellationToken) is { } item)
            return item is { Status: ContentStatus.Published, Password: null or "" } ? Describe(theme, slug, item) : null;
        var files = http.RequestServices.GetService<INavigationOverlayFiles>();
        if (files is null || await files.ReadAsync(theme, slug, cancellationToken) is not { } body)
            return null;
        var titles = await files.ListAsync(theme, cancellationToken);
        return new NavigationOverlayRecord(theme, slug, titles.GetValueOrDefault(slug) ?? slug, body, 0);
    }

    private static async Task<IResult> DuplicateAsync(string theme, string slug, NavigationOverlayWriteRequest request, ShellDescriptor descriptor,
        IContentStore contents, HttpContext http, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var record = await ReadAsync(theme, slug, descriptor, contents, http, cancellationToken);
        if (record is null)
            return Results.NotFound();
        if (request.Version != record.Version)
            return Results.Conflict();
        return await CreateRecordAsync(theme, request.Title ?? translator["Navigation.OverlayCopyTitle", record.Title].Value,
            request.Body ?? record.Body, contents, http, cancellationToken);
    }

    private static async Task<IResult> DeleteAsync(string theme, string slug, int version, ShellDescriptor descriptor, IContentStore contents, CancellationToken cancellationToken)
    {
        if (descriptor.Theme != theme || NavigationOverlayTemplate.ResolveSlug(slug, theme) != slug)
            return Results.NotFound();
        var item = await contents.FindAsync(NavigationOverlayTemplate.Type, NavigationOverlayTemplate.StorageSlug(theme, slug), cancellationToken);
        if (item is not { Status: ContentStatus.Published, Password: null or "" })
            return Results.NotFound();
        if (version != WireVersion(item))
            return Results.Conflict();
        if (contents is not IVersionedContentDeletion deletion)
            return Results.StatusCode(StatusCodes.Status501NotImplemented);
        return await deletion.DeleteVersionAsync(item.Id, item.Version, cancellationToken) ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> SaveAsync(string theme, string slug, NavigationOverlayWriteRequest body, ShellDescriptor descriptor, IContentStore contents,
        HttpContext http, CancellationToken cancellationToken)
    {
        if (body.Body is null || body.Version < 0)
            return Results.BadRequest();
        if (descriptor.Theme != theme || NavigationOverlayTemplate.ResolveSlug(slug, theme) != slug)
            return Results.NotFound();
        var storageSlug = NavigationOverlayTemplate.StorageSlug(theme, slug);
        var item = await contents.FindAsync(NavigationOverlayTemplate.Type, storageSlug, cancellationToken);
        ContentDraft draft;
        if (item is null)
        {
            if (body.Version != 0 || http.RequestServices.GetService<INavigationOverlayFiles>() is not { } files ||
                await files.ReadAsync(theme, slug, cancellationToken) is null)
            {
                return Results.NotFound();
            }
            var titles = await files.ListAsync(theme, cancellationToken);
            draft = Draft(theme, slug, body.Title ?? titles.GetValueOrDefault(slug) ?? slug, body.Body, http);
        }
        else
        {
            if (item is not { Status: ContentStatus.Published, Password: null or "" })
                return Results.NotFound();
            if (WireVersion(item) != body.Version)
                return Results.Conflict();
            draft = item.ToDraft() with { Body = body.Body, Title = body.Title ?? item.Title };
        }

        try
        {
            var result = await contents.SaveAsync(draft, cancellationToken);
            if (result.Content is { } saved)
                return Results.Ok(Describe(theme, slug, saved));
            if (body.Version == 0 && await contents.FindAsync(NavigationOverlayTemplate.Type, storageSlug, cancellationToken) is not null)
                return Results.Conflict();
            return Results.UnprocessableEntity(result.Messages);
        }
        catch (ContentException) when (body.Version == 0)
        {
            if (await contents.FindAsync(NavigationOverlayTemplate.Type, storageSlug, cancellationToken) is not null)
                return Results.Conflict();
            throw;
        }
    }

    // 0 专用于尚未覆盖的主题文件，内容存储的新记录从 0 起算。
    private static int WireVersion(Content item) => checked(item.Version + 1);

    private static NavigationOverlayRecord Describe(string theme, string slug, Content item) => new(theme, slug, item.Title, item.Body, WireVersion(item), item.UpdatedAt);
}
