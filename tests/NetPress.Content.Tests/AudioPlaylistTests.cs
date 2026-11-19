using System.Data.Common;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Data.Sqlite;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Theming.Assets;
using NetPress.Transfer;
using NetPress.Transfer.Html;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>同站验证音频、原生轨道快照、请求播放器资源与公开及私有迁移。</summary>
public sealed class AudioPlaylistTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 音频与播放列表遵守原生快照上下文安全和可编辑迁移契约()
    {
        var failures = new List<string>();
        var checks = 0;
        async Task Check(string name, Func<Task> action)
        {
            checks++;
            try
            { await action(); }
            catch (Exception error) { failures.Add(name + ": " + error); }
        }
        Task Sync(Action action)
        { action(); return Task.CompletedTask; }
        var sql = new SqlCapture();
        await using var factory = new SiteFactory(new SceneProvider(new SqliteDatabaseProvider(), sql));
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var renderer = services.GetRequiredService<IBlockRenderer>();
        var registry = services.GetRequiredService<IBlockRegistry>();
        var contents = services.GetRequiredService<IContentStore>();
        var library = services.GetRequiredService<IMediaLibrary>();
        var audio = new List<MediaItem>();
        foreach (var fixture in new[] { "tone.mp3", "tone.wav", "tone.aac" })
        {
            using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "audio", fixture));
            var uploaded = await library.UploadAsync(new MediaUpload { FileName = fixture, Content = stream, AuthorId = users.Admin.GetUserId() }, Ct);
            Assert.False(uploaded.Vetoed, string.Join(";", uploaded.Messages));
            audio.Add(Assert.IsType<MediaItem>(uploaded.Item));
        }
        var track = B("playlist-track", new { media = audio[0].Id, src = "https://saved.test/song.mp3?a=1&b=2", title = "保存标题", artist = "保存艺术家", album = "保存专辑", image = "https://saved.test/cover.png", imageAlt = "保存封面", length = "3:21", type = "audio", future = "track-kept" });
        track.Id = "d55276ea-2076-4c2e-abcb-708e8d787632";
        var playlist = B("playlist", new { anchor = "playlist-scene", align = "full", className = "playlist-custom", type = "audio", order = "desc", showTracklist = false, showImages = false, showPlayButtonArtwork = true, showArtists = false, showNumbers = false, showTrackLength = false, waveformStyle = "dots", waveformColor = "#123456", waveformGradient = "linear-gradient(90deg, red, blue)", waveformBackgroundColor = "#eeeeee", waveformBackgroundGradient = "linear-gradient(90deg, white, black)", caption = "列表 <em>说明</em>", future = new { keep = 7 } }, [track]);
        var second = B("playlist", new { anchor = "playlist-second", showImages = true }, [B("playlist-track", new { media = audio[1].Id, src = audio[1].Url, title = "第二列表", image = "https://saved.test/second.png", imageAlt = "第二封面" })]);
        var tree = new BlockTree { Blocks = [B("audio", new { anchor = "audio-scene", align = "wide", className = "audio-custom", media = audio[0].Id, src = "https://saved.test/audio.mp3", autoplay = true, loop = true, preload = "metadata", caption = "音频 <strong>说明</strong>", future = "audio-kept" }), .. audio.Select(item => B("audio", new { media = item.Id })), playlist, second] };
        var saved = await contents.SaveAsync(new ContentDraft("post") { Title = "音频列表场景", Slug = "audio-playlist-scene", Status = ContentStatus.Published, AuthorId = users.Admin.GetUserId(), Body = tree }, Ct);
        Assert.False(saved.Vetoed, string.Join(";", saved.Messages));
        var original = saved.Content!;

        await Check("原生定义与父子上下文", () => Sync(() =>
        {
            var coreNames = registry.All.Where(static item => item.Name.StartsWith("core/", StringComparison.Ordinal)).Select(static item => item.Name).ToArray();
            Assert.Equal(CoreBlocks.Names.Order(StringComparer.Ordinal), coreNames.Order(StringComparer.Ordinal));
            Assert.Equal(coreNames.Length, coreNames.Distinct(StringComparer.Ordinal).Count());
            var parent = registry.Find("core/playlist")!;
            var child = registry.Find("core/playlist-track")!;
            Assert.Equal(["core/playlist-track"], parent.Content.Allowed);
            Assert.Equal(["core/playlist"], child.Parent);
            Assert.Equal(["showArtists", "showImages"], parent.ProvidesContext);
            Assert.Equal(parent.ProvidesContext, child.UsesContext);
            Assert.True(parent.RendersChildren);
            Assert.Equal(BlockContentKind.None, child.Content.Kind);
            Assert.Null(registry.Find("core/audio")!.Attribute("preload")!.Default);
            Assert.Equal("bars", parent.Attribute("waveformStyle")!.Default!.Value.GetString());
            foreach (var toggle in new[] { "showTracklist", "showImages", "showArtists", "showNumbers", "showTrackLength" })
                Assert.True(parent.Attribute(toggle)!.Default!.Value.GetBoolean());
            Assert.False(parent.Attribute("showPlayButtonArtwork")!.Default!.Value.GetBoolean());
            Assert.Equal(["left", "center", "right", "wide", "full"], parent.Supports.Align);
        }));
        await Check("真实媒体资料变更不改变轨道快照且无媒体查询", async () =>
        {
            await Assert.IsAssignableFrom<IMediaImageCopies>(library).UpdateDetailsAsync(audio[0].Id, new ImageCopyMetadata("当前媒体标题", null, null, null) { Artist = "当前媒体艺术家", Album = "当前媒体专辑" }, Ct);
            sql.Commands.Clear();
            sql.Active = true;
            string html;
            try
            { html = (await renderer.RenderBlockAsync(playlist, cancellationToken: Ct)).Html.Value; }
            finally { sql.Active = false; }
            using var doc = Parse(html);
            Assert.Equal("保存标题", doc.QuerySelector(".wp-block-playlist-track__title")!.TextContent);
            Assert.Equal("保存艺术家", doc.QuerySelector(".wp-block-playlist-track__artist")!.TextContent);
            using var state = JsonDocument.Parse(doc.QuerySelector("[data-np-playlist]")!.GetAttribute("data-np-playlist")!);
            Assert.Equal("保存专辑", state.RootElement.GetProperty("tracks")[0].GetProperty("album").GetString());
            Assert.DoesNotContain(sql.Commands, command => command.Contains("media_files", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("当前媒体", html, StringComparison.Ordinal);
        });
        foreach (var show in new[] { false, true })
        {
            await Check("父图片上下文 " + show, async () =>
            {
                using var doc = Parse((await renderer.RenderBlockAsync(B("playlist", new { showImages = show }, [track]), cancellationToken: Ct)).Html.Value);
                Assert.Equal(show ? 1 : 0, doc.QuerySelectorAll("img").Length);
                if (show)
                    Assert.Equal("保存封面", doc.QuerySelector("img")!.GetAttribute("alt"));
            });
            await Check("外部图片上下文 " + show, async () =>
            {
                using var doc = Parse((await renderer.RenderBlockAsync(track, new BlockRenderOptions { Context = new Dictionary<string, object?> { ["showImages"] = show } }, Ct)).Html.Value);
                Assert.Equal(show ? 1 : 0, doc.QuerySelectorAll("img").Length);
            });
        }
        foreach (var shape in new[] { "bars", "mirror", "line", "blocks", "dots", "seekbar" })
        {
            await Check("六种原生波形 " + shape, async () =>
            {
                using var doc = Parse((await renderer.RenderBlockAsync(B("playlist", new { waveformStyle = shape }, [track]), cancellationToken: Ct)).Html.Value);
                using var data = JsonDocument.Parse(doc.QuerySelector("figure")!.GetAttribute("data-np-playlist")!);
                Assert.Equal(shape, data.RootElement.GetProperty("waveformStyle").GetString());
            });
        }
        foreach (var preload in new string?[] { null, "none", "metadata", "auto" })
        {
            await Check("可选预加载 " + preload, async () =>
            {
                using var doc = Parse((await renderer.RenderBlockAsync(B("audio", new { src = audio[0].Url, preload }), cancellationToken: Ct)).Html.Value);
                var element = Assert.Single(doc.QuerySelectorAll("audio"));
                Assert.True(element.HasAttribute("controls"));
                Assert.Equal(preload, element.GetAttribute("preload"));
                Assert.False(element.HasAttribute("autoplay"));
                Assert.False(element.HasAttribute("loop"));
            });
        }
        await Check("空源与空列表不输出", async () =>
        {
            foreach (var block in new[] { B("audio"), B("audio", new { src = "#section" }), B("audio", new { src = "javascript:alert(1)" }), B("playlist"), B("playlist", children: [B("playlist-track", new { src = audio[0].Url })]), B("playlist-track", new { media = 0 }) })
                Assert.Equal("", (await renderer.RenderBlockAsync(block, cancellationToken: Ct)).Html.Value);
        });
        await Check("原版样板的待替换音频保留播放器", async () =>
        {
            using var document = Parse((await renderer.RenderBlockAsync(B("audio", new { src = "#" }), cancellationToken: Ct)).Html.Value);
            var player = Assert.Single(document.QuerySelectorAll("figure.wp-block-audio > audio"));
            Assert.Equal("#", player.GetAttribute("src"));
            Assert.True(player.HasAttribute("controls"));
        });
        await Check("音频媒体fallback与保存地址优先", async () =>
        {
            using var fallback = Parse((await renderer.RenderBlockAsync(B("audio", new { media = audio[0].Id }), cancellationToken: Ct)).Html.Value);
            Assert.Equal(audio[0].Url, fallback.QuerySelector("audio")!.GetAttribute("src"));
            using var stored = Parse((await renderer.RenderBlockAsync(tree.Blocks[0], cancellationToken: Ct)).Html.Value);
            Assert.Equal("https://saved.test/audio.mp3", stored.QuerySelector("audio")!.GetAttribute("src"));
            Assert.True(stored.QuerySelector("audio")!.HasAttribute("autoplay"));
            Assert.True(stored.QuerySelector("audio")!.HasAttribute("loop"));
        });
        await Check("预览作用域实际不排资源且访客同请求去重", async () =>
        {
            await using var previewScope = site.CreateScope();
            var previewRenderer = previewScope.ServiceProvider.GetRequiredService<IBlockRenderer>();
            var queue = Assert.IsType<AssetQueue>(previewScope.ServiceProvider.GetRequiredService<IAssetQueue>());
            var scripts = queue.InlineScripts.Count;
            var styles = queue.InlineStyles.Count;
            var accessor = previewScope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
            var previous = accessor.HttpContext;
            accessor.HttpContext = new DefaultHttpContext { RequestServices = previewScope.ServiceProvider };
            try
            {
                await previewRenderer.RenderBlockAsync(B("group", children: tree.Blocks), new BlockRenderOptions { Preview = true }, Ct);
                Assert.Equal(scripts, queue.InlineScripts.Count);
                Assert.Equal(styles, queue.InlineStyles.Count);
                await previewRenderer.RenderBlockAsync(B("group", children: tree.Blocks), cancellationToken: Ct);
                await previewRenderer.RenderBlockAsync(B("group", children: tree.Blocks), cancellationToken: Ct);
                Assert.Equal(scripts + 1, queue.InlineScripts.Count);
                Assert.Single(queue.InlineStyles, css => css.Contains(".wp-block-playlist", StringComparison.Ordinal));
            }
            finally { accessor.HttpContext = previous; }
        });
        await Check("运行时JSON净化且无全局持久化ID", async () =>
        {
            var dangerous = B("playlist-track", new { media = audio[0].Id, src = "javascript:alert(1)", title = "</script><img src=x onerror=bad>", artist = "<b>作者</b>", album = "</script><script>bad</script>", image = "data:text/html,bad", imageAlt = "\" onload=\"bad", length = "<img src=x>" });
            using var doc = Parse((await renderer.RenderBlockAsync(B("playlist", new { waveformColor = "red;background:url(https://evil.test)" }, [dangerous]), cancellationToken: Ct)).Html.Value);
            Assert.Empty(doc.QuerySelectorAll("script, [onerror], [onload]"));
            Assert.Equal("</script><img src=x onerror=bad>", doc.QuerySelector(".wp-block-playlist-track__title")!.TextContent);
            using var data = JsonDocument.Parse(doc.QuerySelector("figure")!.GetAttribute("data-np-playlist")!);
            Assert.Equal("", data.RootElement.GetProperty("tracks")[0].GetProperty("src").GetString());
            Assert.Equal("", data.RootElement.GetProperty("tracks")[0].GetProperty("image").GetString());
            Assert.Equal(JsonValueKind.Null, data.RootElement.GetProperty("waveformColor").ValueKind);
            Assert.Empty(doc.QuerySelectorAll("[data-wp-interactive], [data-wp-context], [id]"));
        });
        await Check("列表富文本净化", async () =>
        {
            using var doc = Parse((await renderer.RenderBlockAsync(B("playlist", new { caption = "<em>保留</em><img src=x onerror=bad><script>bad</script>" }, [track]), cancellationToken: Ct)).Html.Value);
            Assert.NotNull(doc.QuerySelector("figcaption em"));
            Assert.Empty(doc.QuerySelectorAll("script, [onerror]"));
        });
        await Check("音频富文本净化", async () =>
        {
            using var audioDoc = Parse((await renderer.RenderBlockAsync(B("audio", new { src = audio[0].Url, caption = "<strong>保留</strong><script>bad</script><img src=x onerror=bad>" }), cancellationToken: Ct)).Html.Value);
            Assert.NotNull(audioDoc.QuerySelector("figcaption strong"));
            Assert.Empty(audioDoc.QuerySelectorAll("script, [onerror]"));
        });
        foreach (var preview in new[] { false, true })
        {
            await Check(preview ? "真实预览API无访客脚本" : "真实访客每请求资源一次", async () =>
            {
                string html;
                if (preview)
                {
                    var response = await ApiClient.SendAsync(site, "POST", "/api/v1/blocks/render", new { block = B("group", children: tree.Blocks), context = new { postId = original.Id, postType = "post" } }, users.Author, cancellationToken: Ct);
                    Assert.Equal(200, response.StatusCode);
                    html = ApiClient.Json(response).GetProperty("html").GetString()!;
                }
                else
                {
                    var response = await site.SendAsync("/audio-playlist-scene", Ct);
                    Assert.Equal(200, response.StatusCode);
                    html = response.Body;
                }
                using var doc = Parse(html);
                Assert.Equal(4, doc.QuerySelectorAll("audio[controls]").Length);
                Assert.Equal(2, doc.QuerySelectorAll("[data-np-playlist]").Length);
                var first = doc.QuerySelector("#playlist-scene")!;
                var list = first.QuerySelector("ol")!;
                foreach (var cls in new[] { "wp-block-playlist__tracklist-is-hidden", "wp-block-playlist__tracklist-artist-is-hidden", "wp-block-playlist__tracklist-length-is-hidden" })
                    Assert.Contains(cls, list.ClassList);
                Assert.DoesNotContain("wp-block-playlist__tracklist-show-numbers", list.ClassList);
                Assert.NotNull(list.QuerySelector(".wp-block-playlist-track__artist"));
                Assert.NotNull(list.QuerySelector(".wp-block-playlist-track__length"));
                Assert.Empty(first.QuerySelectorAll("img"));
                Assert.Single(doc.QuerySelectorAll("#playlist-second img"));
                var defaultList = doc.QuerySelector("#playlist-second ol")!;
                Assert.Contains("wp-block-playlist__tracklist-show-numbers", defaultList.ClassList);
                Assert.DoesNotContain("wp-block-playlist__tracklist-is-hidden", defaultList.ClassList);
                Assert.DoesNotContain("wp-block-playlist__tracklist-artist-is-hidden", defaultList.ClassList);
                Assert.DoesNotContain("wp-block-playlist__tracklist-length-is-hidden", defaultList.ClassList);
                using var data = JsonDocument.Parse(first.GetAttribute("data-np-playlist")!);
                Assert.True(data.RootElement.GetProperty("showPlayButtonArtwork").GetBoolean());
                Assert.Equal("#123456", data.RootElement.GetProperty("waveformColor").GetString());
                Assert.Equal("linear-gradient(90deg, red, blue)", data.RootElement.GetProperty("waveformGradient").GetString());
                Assert.Equal("#eeeeee", data.RootElement.GetProperty("backgroundColor").GetString());
                Assert.Equal("linear-gradient(90deg, white, black)", data.RootElement.GetProperty("backgroundGradient").GetString());
                Assert.Equal(preview ? 0 : 1, doc.QuerySelectorAll("script").Count(script => script.TextContent.Contains("initWaveformPlayer", StringComparison.Ordinal)));
                if (!preview)
                {
                    var script = Assert.Single(doc.QuerySelectorAll("script"), element => element.TextContent.Contains("initWaveformPlayer", StringComparison.Ordinal));
                    Assert.False(string.IsNullOrEmpty(script.GetAttribute("nonce")));
                    Assert.DoesNotContain("export { initWaveformPlayer }", script.TextContent, StringComparison.Ordinal);
                    Assert.DoesNotContain("@wordpress/interactivity", script.TextContent, StringComparison.Ordinal);
                    Assert.Single(doc.QuerySelectorAll("style"), style => style.TextContent.Contains(".wp-block-playlist", StringComparison.Ordinal));
                }
            });
        }
        await Check("原生导入媒体ID与URL映射且不混淆区块UUID", () => Sync(() =>
        {
            var imported = new HtmlBlockConverter().Convert("""
                <!-- wp:playlist {"showImages":false,"caption":"原生说明"} --><figure class="wp-block-playlist"><ol class="wp-block-playlist__tracklist"><!-- wp:playlist-track {"id":37,"src":"https://native.test/a.mp3","image":"https://native.test/a.png","title":"原生标题","artist":"原生艺术家","blob":"blob:local","future":7} /--></ol><figcaption>原生说明</figcaption></figure><!-- /wp:playlist -->
                <!-- wp:audio {"id":38,"blob":"blob:local"} --><figure class="wp-block-audio"><audio controls src="https://native.test/b.mp3" loop></audio><figcaption><em>音频说明</em></figcaption></figure><!-- /wp:audio -->
                """, new HtmlConvertOptions { MapMediaId = id => id + 1000, RewriteUrl = url => url.Replace("native.test", "mapped.test", StringComparison.Ordinal) }).Blocks;
            var child = Assert.Single(imported[0].Children);
            Assert.Equal(1037, child.Attrs!.Value.GetProperty("media").GetInt64());
            Assert.Equal("https://mapped.test/a.mp3", child.GetString("src"));
            Assert.Equal("https://mapped.test/a.png", child.GetString("image"));
            Assert.False(child.Attrs.Value.TryGetProperty("id", out _));
            Assert.False(child.Attrs.Value.TryGetProperty("blob", out _));
            Assert.Equal(1038, imported[1].Attrs!.Value.GetProperty("media").GetInt64());
            Assert.True(imported[1].GetBoolean("loop"));
            Assert.Equal("<em>音频说明</em>", imported[1].GetString("caption"));
        }));
        await Check("音频短代码和裸audio导入", () => Sync(() =>
        {
            var converter = new HtmlBlockConverter();
            var shortcode = Assert.Single(converter.Convert("[audio mp3=\"https://native.test/a.mp3\" autoplay=\"yes\" loop=\"on\" preload=\"none\"][/audio]").Blocks);
            Assert.Equal("core/audio", shortcode.Type);
            Assert.True(shortcode.GetBoolean("autoplay") && shortcode.GetBoolean("loop"));
            Assert.Equal("none", shortcode.GetString("preload"));
            var bare = Assert.Single(converter.Convert("<audio controls src=\"https://native.test/b.mp3\"></audio>").Blocks);
            Assert.Equal("core/audio", bare.Type);
            Assert.Null(bare.GetString("preload"));
        }));

        XDocument? xml = null;
        XNamespace wp = "http://wordpress.org/export/1.2/";
        XNamespace content = "http://purl.org/rss/1.0/modules/content/";
        await Check("WXR动态轨道和批量媒体fallback", async () =>
        {
            using var output = new MemoryStream();
            sql.Commands.Clear();
            sql.Active = true;
            try
            { await services.GetRequiredService<IWxrExporter>().ExportAsync(output, new WxrExportOptions { Content = "post" }, Ct); }
            finally { sql.Active = false; }
            xml = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
            var item = xml.Descendants("item").Single(item => item.Element(wp + "post_name")?.Value == original.Slug);
            xml.Descendants("item").Where(other => other != item).Remove();
            var markup = item.Element(content + "encoded")!.Value;
            Assert.Contains("<!-- wp:playlist-track ", markup, StringComparison.Ordinal);
            Assert.Contains("\"id\":" + audio[0].Id, markup, StringComparison.Ordinal);
            Assert.DoesNotContain(track.Id!, markup, StringComparison.Ordinal);
            Assert.Contains("/-->", markup, StringComparison.Ordinal);
            Assert.DoesNotContain("data-np-playlist", markup, StringComparison.Ordinal);
            Assert.DoesNotContain("blob:", markup, StringComparison.Ordinal);
            using var doc = Parse(markup);
            Assert.Equal(4, doc.QuerySelectorAll("figure.wp-block-audio audio[controls]").Length);
            Assert.Equal(2, doc.QuerySelectorAll("figure.wp-block-playlist ol").Length);
            Assert.Empty(doc.QuerySelectorAll("li, button, script"));
            foreach (var itemAudio in audio)
                Assert.Contains(doc.QuerySelectorAll("audio"), element => element.GetAttribute("src") == itemAudio.Url);
            // 只导文章：三条音频一次批量读取，再一次批量读取封面。
            var mediaReads = sql.Commands.Where(command => command.Contains("media_files", StringComparison.OrdinalIgnoreCase)).ToArray();
            Assert.Equal(2, mediaReads.Length);
        });
        foreach (var keepPrivate in new[] { false, true })
        {
            await Check(keepPrivate ? "私有WXR回读" : "公开WXR回读", async () =>
            {
                Assert.NotNull(xml);
                var incoming = new XDocument(xml);
                var item = Assert.Single(incoming.Descendants("item"));
                if (!keepPrivate)
                    item.Elements(wp + "postmeta").Where(meta => meta.Element(wp + "meta_key")?.Value.StartsWith("_netpress", StringComparison.Ordinal) == true).Remove();
                var slug = keepPrivate ? "audio-playlist-private" : "audio-playlist-public";
                item.Element(wp + "post_id")!.Value = "0";
                item.Element(wp + "post_name")!.Value = slug;
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(incoming.ToString()));
                var report = await services.GetRequiredService<IWxrImporter>().ImportAsync(input, new WxrImportOptions { FallbackAuthorId = users.Admin.GetUserId()!.Value }, Ct);
                Assert.Empty(report.Problems);
                Assert.Equal(1, report.Contents);
                var restored = (await contents.FindAsync("post", slug, Ct))!;
                AssertEditable(tree, restored.Body);
                using var doc = Parse((await site.SendAsync("/" + slug, Ct)).Body);
                Assert.Equal(4, doc.QuerySelectorAll("audio[controls]").Length);
                Assert.Equal(2, doc.QuerySelectorAll("[data-np-playlist]").Length);
                Assert.Equal("保存标题", doc.QuerySelector("#playlist-scene .wp-block-playlist-track__title")!.TextContent);
            });
        }
        Assert.True(checks >= 25);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine + Environment.NewLine, failures));
    }

    private static Block B(string name, object? attrs = null, IReadOnlyList<Block>? children = null) => new() { Type = "core/" + name, Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs), Children = children ?? [] };
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private static void AssertEditable(BlockTree expected, BlockTree actual)
    {
        Assert.Equal(expected.Blocks.Count, actual.Blocks.Count);
        for (var index = 0; index < expected.Blocks.Count; index++)
            AssertBlock(expected.Blocks[index], actual.Blocks[index]);
        static void AssertBlock(Block expectedBlock, Block actualBlock)
        {
            Assert.Equal(expectedBlock.Type, actualBlock.Type);
            foreach (var attr in expectedBlock.Attrs!.Value.EnumerateObject())
                Assert.True(actualBlock.Attrs!.Value.TryGetProperty(attr.Name, out var value) && JsonElement.DeepEquals(attr.Value, value), expectedBlock.Type + ": " + attr.Name + " expected=" + attr.Value + " actual=" + value);
            Assert.Equal(expectedBlock.Children.Count, actualBlock.Children.Count);
            for (var index = 0; index < expectedBlock.Children.Count; index++)
                AssertBlock(expectedBlock.Children[index], actualBlock.Children[index]);
        }
    }

    private sealed class SceneProvider(IDatabaseProvider inner, SqlCapture capture) : IDatabaseProvider
    {
        public string Name => inner.Name;
        public IDatabaseFeatures Features => inner.Features;
        public void Configure(DbContextOptionsBuilder options, string connectionString) { inner.Configure(options, connectionString); options.AddInterceptors(capture); }
        public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, Assembly migrationsAssembly) { inner.Configure(options, connectionString, migrationsHistoryTable, migrationsAssembly); options.AddInterceptors(capture); }
        public NetPress.Plugins.IDistributedLock? CreateLock(string connectionString) => inner.CreateLock(connectionString);
    }

    private sealed class SqlCapture : DbCommandInterceptor
    {
        public bool Active { get; set; }
        public List<string> Commands { get; } = [];
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) { if (Active) Commands.Add(command.CommandText); return result; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) { if (Active) Commands.Add(command.CommandText); return ValueTask.FromResult(result); }
    }
}
