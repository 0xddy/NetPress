using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Admin.Components.Shared;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 内容列表与编辑页脚本用的几个小动作（照 WordPress admin-ajax 的 inline-save / sample-permalink / ajax-tag-search / get-tagcloud）。
/// 写的两个要防伪令牌（表单里的 __RequestVerificationToken）；读的两个只要登录并能给这个分类法挂术语。地址见 <see cref="ContentEditEndpoints"/>。
/// </summary>
internal static class ContentInlineEndpoints
{
    /// <summary>
    /// 快速编辑保存：字段同列表行内的快速编辑表单（<c>type</c>、<c>id</c>、<c>version</c>、<c>title</c>、<c>slug</c>、<c>aa</c>…<c>mn</c> + <c>origDate</c>、
    /// <c>authorId</c>、<c>keepPrivate</c>、<c>status</c>、<c>parentId</c>、<c>sortOrder</c>、<c>template</c>、<c>terms.*</c>、<c>returnUrl</c>）。
    /// 成功回 <c>{ row }</c>：用列表页同一个组件（<see cref="ContentRowView"/>）渲染的新的一行；失败回 <c>{ error }</c>（一句话）。
    /// </summary>
    public static async Task InlineSaveAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IContentTypeRegistry types,
        IContentStore contents,
        ContentEditService edit,
        ContentListService lists,
        ILoggerFactory loggerFactory,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, new InlineResponse(null, translator["AccountAction.TheFormHasExpiredPleaseRefreshThePage"].Value), cancellationToken);
            return;
        }

        if (types.Find(form["type"].ToString()) is not { ShowInAdmin: true } type
            || !long.TryParse(form["id"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            || await contents.GetAsync(id, cancellationToken) is not { } existing
            || existing.Type != type.Name)
        {
            await WriteAsync(http, StatusCodes.Status404NotFound, new InlineResponse(null, translator["ContentEdit.TheContentDoesNotExist"].Value), cancellationToken);
            return;
        }

        var outcome = await edit.InlineSaveAsync(type, existing, form, http.User, cancellationToken);
        if (outcome is not ContentEditOutcome.Saved saved)
        {
            var message = outcome switch
            {
                ContentEditOutcome.Invalid invalid => string.Join(translator["Punctuation.Semicolon"].Value, invalid.Errors.Concat(invalid.FieldErrors.Values)),
                ContentEditOutcome.Conflicted conflicted => translator["ContentInline.ChangedThisItemAfterYouOpenedTheListRefreshAnd", conflicted.Conflict.Who].Value,
                ContentEditOutcome.Denied => translator["ContentInline.SorryYouAreNotAllowedToEditThisItem"].Value,
                _ => translator["Inlineedit.AnErrorOccurredWhileSavingYourChanges"].Value,
            };
            await WriteAsync(http, StatusCodes.Status200OK, new InlineResponse(null, message.Length > 0 ? message : translator["Inlineedit.AnErrorOccurredWhileSavingYourChanges"].Value), cancellationToken);
            return;
        }

        var query = ListQuery.Parse(AdminPaths.Local(form["returnUrl"].ToString()) ?? AdminPaths.ContentList(type.Name));
        if (await lists.LoadRowAsync(type, query, saved.Content, cancellationToken) is not { } loaded)
        {
            await WriteAsync(http, StatusCodes.Status403Forbidden, new InlineResponse(null, translator["ContentInline.SorryYouAreNotAllowedToEditThisItem"].Value), cancellationToken);
            return;
        }

        var screen = AdminScreenOptions.Read(http, "content." + type.Name);
        var hidden = screen.IsSaved ? screen.Hidden : loaded.DefaultHiddenColumns;
        await using var renderer = new HtmlRenderer(http.RequestServices, loggerFactory);
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ContentRowView.Definition)] = type,
                [nameof(ContentRowView.Columns)] = loaded.Columns,
                [nameof(ContentRowView.Hidden)] = hidden,
                [nameof(ContentRowView.Query)] = query,
                [nameof(ContentRowView.InTrash)] = false,
                [nameof(ContentRowView.Row)] = loaded.Row,
            });
            var output = await renderer.RenderComponentAsync<ContentRowView>(parameters);
            return output.ToHtmlString();
        });
        await WriteAsync(http, StatusCodes.Status200OK, new InlineResponse(html, null), cancellationToken);
    }

    /// <summary>固定链接的样子：回 <c>{ slug }</c>（干净、不重复的别名），不保存。</summary>
    public static async Task SamplePermalinkAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IContentTypeRegistry types,
        ContentEditService edit,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (types.Find(form["type"].ToString()) is not { ShowInAdmin: true } type)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        long? id = long.TryParse(form["id"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        var slug = await edit.SampleSlugAsync(type, id, form["slug"].ToString(), form["title"].ToString(), cancellationToken);
        http.Response.Headers.CacheControl = "no-store";
        await http.Response.WriteAsJsonAsync(new SampleResponse(slug), InlineJsonContext.Default.SampleResponse, cancellationToken: cancellationToken);
    }

    /// <summary>标签联想：名字里含 <c>q</c> 的前 20 个（<c>q</c> 至少两个字，同 WordPress 的 term_search_min_chars）。</summary>
    public static async Task TagSearchAsync(HttpContext http, ITaxonomyRegistry taxonomies, ITermStore terms, ICapabilityChecker capabilities, CancellationToken cancellationToken)
    {
        if (await AllowedAsync(http, taxonomies, capabilities, cancellationToken) is not { } taxonomy)
        {
            return;
        }

        var q = http.Request.Query["q"].ToString().Trim();
        IReadOnlyList<string> names = [];
        if (q.Length >= 2)
        {
            var page = await terms.QueryAsync(new TermQuery { Taxonomy = taxonomy.Name, Search = q, PageSize = 20, Order = TermOrder.Name }, cancellationToken);
            names = [.. page.Items.Select(static t => t.Name)];
        }

        http.Response.Headers.CacheControl = "no-store";
        await http.Response.WriteAsJsonAsync(names, InlineJsonContext.Default.IReadOnlyListString, cancellationToken: cancellationToken);
    }

    /// <summary>常用标签：用得最多的 45 个，按名字排（WordPress get-tagcloud → wp_generate_tag_cloud）。</summary>
    public static async Task TagCloudAsync(HttpContext http, ITaxonomyRegistry taxonomies, ITermStore terms, ICapabilityChecker capabilities, CancellationToken cancellationToken)
    {
        if (await AllowedAsync(http, taxonomies, capabilities, cancellationToken) is not { } taxonomy)
        {
            return;
        }

        var page = await terms.QueryAsync(new TermQuery { Taxonomy = taxonomy.Name, PageSize = 45, Order = TermOrder.CountDescending }, cancellationToken);
        var cloud = page.Items.Select(static t => new CloudTerm(t.Name, t.Count)).OrderBy(static t => t.Name, StringComparer.CurrentCulture).ToList();
        http.Response.Headers.CacheControl = "no-store";
        await http.Response.WriteAsJsonAsync(cloud, InlineJsonContext.Default.ListCloudTerm, cancellationToken: cancellationToken);
    }

    private static async Task<TaxonomyDefinition?> AllowedAsync(HttpContext http, ITaxonomyRegistry taxonomies, ICapabilityChecker capabilities, CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return null;
        }

        if (taxonomies.Find(http.Request.Query["taxonomy"].ToString()) is not { } taxonomy)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return null;
        }

        if (!await capabilities.HasAsync(http.User, Capabilities.Terms(taxonomy.Name, Capabilities.Assign), cancellationToken)
            && !await capabilities.HasAsync(http.User, Capabilities.Terms(taxonomy.Name, Capabilities.Manage), cancellationToken))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return null;
        }

        return taxonomy;
    }

    private static Task WriteAsync(HttpContext http, int status, InlineResponse body, CancellationToken cancellationToken)
    {
        http.Response.StatusCode = status;
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.WriteAsJsonAsync(body, InlineJsonContext.Default.InlineResponse, cancellationToken: cancellationToken);
    }
}

/// <summary>快速编辑的响应。</summary>
/// <param name="Row">新的一行（<c>tr</c> 的 HTML）。</param>
/// <param name="Error">没保存成的原因。</param>
internal sealed record InlineResponse(string? Row, string? Error);

/// <summary>固定链接样子的响应。</summary>
/// <param name="Slug">干净、不重复的别名。</param>
internal sealed record SampleResponse(string Slug);

/// <summary>常用标签里的一个。</summary>
/// <param name="Name">名字。</param>
/// <param name="Count">用了几次。</param>
internal sealed record CloudTerm(string Name, int Count);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InlineResponse))]
[JsonSerializable(typeof(SampleResponse))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(List<CloudTerm>))]
internal sealed partial class InlineJsonContext : JsonSerializerContext;
