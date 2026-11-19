using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Routing;
using NetPress.Sites;

namespace NetPress.Blocks;

/// <summary>本站文章只通过当前站点的固定链接路由和存储解析，不向作者提供的地址发送请求。</summary>
internal sealed class LocalEmbedResolver(EmbedResolver external, WordPressTvEmbedResolver wordPressTv, IServiceProvider services,
    ReverbNationEmbedResolver? reverbNation = null, VisualEmbedResolver? visual = null, SocialEmbedResolver? social = null,
    PublicationEmbedResolver? publication = null, DiscoveredEmbedResolver? discovered = null) : IEmbedResolver
{
    internal EmbedResult? ResolveBackground(string url) => external.Resolve(url);

    public async ValueTask<EmbedResult?> ResolveAsync(string url, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (external.Resolve(url) is { } known)
        {
            if (known.Provider == "mixcloud" && services.GetService<IEmbedPlaybackReader>() is { } playback)
            {
                // 已确认不存在的节目在访客页回退成链接。网络波动仍使用固定播放器地址。
                try
                {
                    await playback.ReadAsync(known, cancellationToken).ConfigureAwait(false);
                }
                catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    return null;
                }
            }
            return known;
        }
        if (await wordPressTv.ResolveAsync(url, cancellationToken).ConfigureAwait(false) is { } video)
        {
            return video;
        }
        if (reverbNation is not null && await reverbNation.ResolveAsync(url, cancellationToken).ConfigureAwait(false) is { } widget)
        {
            return widget;
        }
        if (visual is not null && await visual.ResolveAsync(url, cancellationToken).ConfigureAwait(false) is { } media)
        {
            return media;
        }
        if (publication is not null && await publication.ResolveAsync(url, cancellationToken).ConfigureAwait(false) is { } document)
        {
            return document;
        }
        if (social is not null && await social.ResolveAsync(url, cancellationToken).ConfigureAwait(false) is { } post)
        {
            return post;
        }
        if (string.IsNullOrWhiteSpace(url) || url.Contains('\\', StringComparison.Ordinal) ||
            services.GetService<IPermalinkRouter>() is not { } router ||
            services.GetService<IContentStore>() is not { } store ||
            services.GetService<IContentTypeRegistry>() is not { } types)
        {
            return null;
        }

        var request = services.GetService<IHttpContextAccessor>()?.HttpContext?.Request;
        var bases = new List<Uri>();
        if (request is not null && Uri.TryCreate($"{request.Scheme}://{request.Host}{request.PathBase}/", UriKind.Absolute, out var requested))
        {
            bases.Add(requested);
        }
        if (services.GetService<ISiteInfo>()?.Current is { } site && Uri.TryCreate(site.Url.TrimEnd('/') + "/", UriKind.Absolute, out var configured))
        {
            bases.Add(configured);
        }
        if (bases.Count == 0 || !Uri.TryCreate(bases[0], url.Trim(), out var target) ||
            target.Scheme is not ("http" or "https") || target.UserInfo.Length != 0)
        {
            return null;
        }

        var siteBase = bases.FirstOrDefault(candidate => candidate.Scheme == target.Scheme && candidate.Authority == target.Authority &&
            PathString.FromUriComponent(target).StartsWithSegments(new PathString(candidate.AbsolutePath.TrimEnd('/'))));
        if (siteBase is null)
        {
            // 本站同源地址始终走本地内容授权，包括站点配置在子目录的情况。
            return discovered is not null && !bases.Any(candidate => candidate.IdnHost == target.IdnHost)
                ? await discovered.ResolveAsync(url, cancellationToken).ConfigureAwait(false) : null;
        }
        PathString.FromUriComponent(target).StartsWithSegments(new PathString(siteBase.AbsolutePath.TrimEnd('/')), out var path);
        var route = router.Match(path.HasValue ? path : new PathString("/"), new QueryCollection(QueryHelpers.ParseQuery(target.Query)));
        if (route.Kind != RouteKind.Singular)
        {
            return null;
        }
        var page = await store.QueryAsync(ContentQuery.FromRoute(route), cancellationToken).ConfigureAwait(false);
        var content = page.Items.Count == 0 ? null : page.Items[0];
        if (content is null || content.Status != ContentStatus.Published || types.Find(content.Type)?.IsPublic != true || router.PermalinkFor(content) is not { } permalink)
        {
            return null;
        }

        // iframe 每次请求重新检查公开状态；草稿、私密或非公开类型不会留下可访问的快照。
        var outputBase = bases[0].GetLeftPart(UriPartial.Path).TrimEnd('/');
        var canonical = outputBase + permalink;
        var secret = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var src = outputBase + "/api/v1/embeds/" + content.Id.ToString(CultureInfo.InvariantCulture) + "#?secret=" + secret;
        var html = new Html($"<iframe class=\"wp-embedded-content\" data-secret=\"{secret}\" src=\"{Html.Escape(src)}\" width=\"500\" height=\"282\" title=\"{Html.Escape(content.Title)}\" sandbox=\"allow-scripts\" loading=\"lazy\" referrerpolicy=\"no-referrer\" frameborder=\"0\"></iframe>");
        return new EmbedResult("wordpress", html, content.Title, canonical);
    }
}
