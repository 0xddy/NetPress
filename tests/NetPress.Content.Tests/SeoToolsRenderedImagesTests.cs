using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Plugins.SeoTools;
using NetPress.Settings;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

public sealed class SeoToolsRenderedImagesTests
{
    private const string Api = "/api/netpress.seo-tools/v1";
    private const string BindingSource = "test/seo-alt";
    private const string BindingKey = "tests.seo-alt.harbor";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 前台实际替代文本与媒体及绑定变更同步到评分和筛选()
    {
        TypePluginSource.Entry[] plugins =
            [typeof(PostsPlugin), typeof(SeoAltBindingPlugin), new(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development)];
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(plugins, null, "twentytwentyfive", SiteFactory.BundledThemesPath, Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        const string libraryAlt = "Stone steps under the arch";
        const string libraryFileNameAlt = "IMG_3098.png";
        const string boundFallback = "Wooden boats beside the pier";
        const string boundFileNameAlt = "IMG_0042.png";
        const string coverAlt = "IMG_7030.png";
        const string ignoredAlt = "IMG_9000.png";
        const string galleryAlt = "IMG_4500.png";
        MediaItem library;
        MediaItem cover;
        MediaItem ignored;
        MediaItem galleryImage;
        await using (var scope = site.CreateScope())
        {
            var media = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            library = await UploadAsync(media, "stone-steps.png", libraryAlt);
            cover = await UploadAsync(media, "river-cover.png", coverAlt);
            ignored = await UploadAsync(media, "decorative.png", ignoredAlt);
            galleryImage = await UploadAsync(media, "gallery-river.png", galleryAlt);
        }

        var entry = await SaveAsync("post", "rendered-alt", new BlockTree
        {
            Blocks =
            [
                new Block { Type = "core/image", Attrs = JsonSerializer.SerializeToElement(new { media = library.Id }) },
                new Block { Type = "core/image", Attrs = JsonSerializer.SerializeToElement(new { media = ignored.Id, alt = "" }) },
                new Block
                {
                    Type = "core/image",
                    Attrs = JsonSerializer.SerializeToElement(new { media = ignored.Id, alt = ignoredAlt, isDecorative = true }),
                },
                new Block
                {
                    Type = "core/image",
                    Attrs = JsonSerializer.SerializeToElement(new { src = "/harbor.png", alt = boundFallback }),
                    Bindings = new Dictionary<string, BlockBinding>(StringComparer.Ordinal)
                    {
                        ["alt"] = new() { Source = BindingSource, Args = JsonSerializer.SerializeToElement(new { key = BindingKey }) },
                    },
                },
            ],
        });
        var hero = await SaveAsync("post", "rendered-cover", BlockTree.FromText("This post displays the cover."), cover.Id);
        var hiddenCover = await SaveAsync("page", "unrendered-cover", BlockTree.FromText("This page uses a template without a cover."),
            cover.Id, "page-no-title");
        var gallery = await SaveAsync("post", "attached-gallery", BlockTree.Parse("""
            {"v":1,"blocks":[{"type":"core/gallery","attrs":{"dynamicContent":{"source":"core/attached-media"}}}]}
            """));

        Assert.Equal([hero.Id], await FilterAsync(entry, hero, gallery));
        Assert.Empty(await FilterAsync(hiddenCover));
        Assert.Equal([libraryAlt, "", "", boundFallback], await MainAltsAsync(site, entry.Slug));
        Assert.Equal([coverAlt], await MainAltsAsync(site, hero.Slug));
        Assert.Empty(await MainAltsAsync(site, hiddenCover.Slug));
        Assert.Empty(await MainAltsAsync(site, gallery.Slug));
        Assert.Equal(0, DescriptionIssues(await AssessmentAsync(entry)));
        Assert.Equal(1, DescriptionIssues(await AssessmentAsync(hero)));
        Assert.Empty((await AssessmentAsync(hiddenCover)).GetProperty("images").EnumerateArray());

        await UpdateMediaAsync(libraryFileNameAlt);
        // 必须先检查 SQL 筛选。详情页惰性重算时可能让后续筛选命中。
        Assert.Equal([entry.Id], await FilterAsync(entry));
        Assert.Equal([libraryFileNameAlt, "", "", boundFallback], await MainAltsAsync(site, entry.Slug));
        Assert.Equal(1, DescriptionIssues(await AssessmentAsync(entry)));

        await UpdateMediaAsync(libraryAlt);
        Assert.Empty(await FilterAsync(entry));
        await using (var scope = site.CreateScope())
        {
            var services = scope.ServiceProvider;
            await services.GetRequiredService<ISettingStore>()
                .SaveAsync(BindingKey, JsonSerializer.SerializeToElement(boundFileNameAlt), cancellationToken: Ct);
            await services.GetRequiredService<IHooks>().DoAsync(BlockBindingHooks.Changed, new BlockBindingChanged(BindingSource, BindingKey), Ct);
        }
        Assert.Equal([entry.Id], await FilterAsync(entry));
        Assert.Equal([libraryAlt, "", "", boundFileNameAlt], await MainAltsAsync(site, entry.Slug));
        var assessment = await AssessmentAsync(entry);
        Assert.Equal(1, DescriptionIssues(assessment));
        var editor = await ApiClient.SendAsync(site, "POST", Api + "/assessment", new
        {
            entry.Id,
            entry.Type,
            entry.Title,
            entry.Slug,
            body = JsonNode.Parse(entry.Body.ToJson()),
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, editor.StatusCode);
        Assert.Equal(assessment.GetRawText(), ApiClient.Json(editor).GetRawText());
        var draft = await ApiClient.SendAsync(site, "POST", Api + "/assessment", new
        {
            hero.Id,
            hero.Type,
            hero.Title,
            hero.Slug,
            body = JsonNode.Parse(hero.Body.ToJson()),
            featuredMediaId = (long?)null,
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, draft.StatusCode);
        var draftScore = ApiClient.Json(draft);
        Assert.Equal(-1, draftScore.GetProperty("contentVersion").GetInt32());
        Assert.Empty(draftScore.GetProperty("images").EnumerateArray());
        Assert.Equal([hero.Id], await FilterAsync(hero));

        await AttachAsync(gallery.Id);
        Assert.Equal([gallery.Id], await FilterAsync(gallery));
        Assert.Equal([galleryAlt], await MainAltsAsync(site, gallery.Slug));
        Assert.Equal(1, DescriptionIssues(await AssessmentAsync(gallery)));

        await AttachAsync(hero.Id);
        Assert.Empty(await FilterAsync(gallery));
        Assert.Empty(await MainAltsAsync(site, gallery.Slug));
        Assert.Empty((await AssessmentAsync(gallery)).GetProperty("images").EnumerateArray());

        await using var verify = site.CreateScope();
        var contents = verify.ServiceProvider.GetRequiredService<IContentStore>();
        foreach (var original in new[] { entry, hero, hiddenCover, gallery })
            Assert.Equal(original.Version, (await contents.GetAsync(original.Id, Ct))?.Version);

        async Task<Content> SaveAsync(string type, string slug, BlockTree body, long? featuredId = null, string? template = null)
        {
            await using var scope = site.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft(type)
            {
                Title = slug,
                Slug = slug,
                Locale = "en-US",
                Status = ContentStatus.Published,
                Body = body,
                FeaturedMediaId = featuredId,
                Template = template,
            }, Ct);
            Assert.False(result.Vetoed);
            return Assert.IsType<Content>(result.Content);
        }

        async Task<JsonElement> AssessmentAsync(Content content)
        {
            var path = FormattableString.Invariant($"{Api}/assessment/{content.Id}");
            var response = await ApiClient.GetAsync(site, path, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            var score = ApiClient.Json(response);
            Assert.Equal(2, score.GetProperty("algorithm").GetInt32());
            Assert.Equal(content.Version, score.GetProperty("contentVersion").GetInt32());
            return score;
        }

        async Task<long[]> FilterAsync(params Content[] items)
        {
            var ids = string.Join(',', items.Select(static item => item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var response = await ApiClient.GetAsync(site, $"{Api}/bulk?type={items[0].Type}&image=alt-description&ids={ids}", users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return ApiClient.Json(response).GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("id").GetInt64()).ToArray();
        }

        async Task UpdateMediaAsync(string alt)
        {
            await using var scope = site.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().UpdateAsync(library.Id, alt: alt, cancellationToken: Ct);
        }

        async Task AttachAsync(long owner)
        {
            await using var scope = site.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().AttachAsync(galleryImage.Id, owner, Ct);
        }
    }

    private static async Task<MediaItem> UploadAsync(IMediaLibrary media, string fileName, string alt)
    {
        using var image = new MemoryStream(ApiClient.Pixel);
        var result = await media.UploadAsync(new MediaUpload { FileName = fileName, Content = image, Alt = alt }, Ct);
        return Assert.IsType<MediaItem>(result.Item);
    }

    private static async Task<string?[]> MainAltsAsync(TestSite site, string slug)
    {
        var response = await site.SendAsync("/" + slug, Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        using var document = new HtmlParser().ParseDocument(response.Body);
        return document.QuerySelectorAll("main img").Select(static image => image.GetAttribute("alt")).ToArray();
    }

    private static int DescriptionIssues(JsonElement score) =>
        Assert.Single(score.GetProperty("images").EnumerateArray(), static check => check.GetProperty("code").GetString() == "alt-description")
            .GetProperty("count").GetInt32();

    public sealed class SeoAltBindingPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell) =>
            shell.Bindings.Add(new BlockBindingSource
            {
                Name = BindingSource,
                Label = "Test alt text",
                GetValue = static async input =>
                {
                    if (input.Arg("key") is not { } key)
                        return null;

                    input.TrackDependency?.Invoke(key);
                    var value = await input.Services.GetRequiredService<ISettingStore>().GetAsync(key, input.CancellationToken);
                    return value is { ValueKind: JsonValueKind.String } text ? BlockBindingValue.Text(text.GetString()!) : null;
                },
            });
    }
}
