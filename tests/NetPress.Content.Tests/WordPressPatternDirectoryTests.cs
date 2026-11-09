using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NetPress.Blocks;
using NetPress.Transfer;
using NetPress.Transfer.Html;

namespace NetPress.Content.Tests;

public sealed class WordPressPatternDirectoryTests
{
    [Fact]
    public async Task 远程样板保留区块与来源_合并同名_两路独立缓存并允许调用方取消()
    {
        var clock = new FakeTimeProvider();
        var cancellationToken = TestContext.Current.CancellationToken;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var handler = new DirectoryHandler();
        using var directory = new WordPressPatternDirectory(new HtmlBlockConverter(), clock,
            NullLogger<WordPressPatternDirectory>.Instance, new BlockSanitizer(new RichTextSanitizer()), true, new HttpClient(handler));

        var first = directory.GetPatternsAsync("en-US", caller.Token).AsTask();
        var second = directory.GetPatternsAsync("en-US", cancellationToken).AsTask();
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        handler.Core.TrySetResult();

        var partial = await second;
        var banner = Assert.Single(partial);
        Assert.Equal("core/example-banner", banner.Name);
        Assert.Equal(BlockPatternSource.WordPressCore, banner.Source);
        Assert.Equal(800, banner.ViewportWidth);
        Assert.Equal(["call-to-action", "text", "posts"], banner.Categories);
        Assert.Equal(["core/image", "core/paragraph"], banner.Content.Blocks.Select(static block => block.Type));
        var image = banner.Content.Blocks[0];
        Assert.Equal("core/image", image.Type);
        Assert.Equal("https://pd.w.org/example.webp", image.GetString("src"));
        Assert.Equal(0, image.GetInt32("media"));
        Assert.Equal(1, handler.CoreRequests);
        Assert.Equal(1, handler.FeaturedRequests);

        clock.Advance(TimeSpan.FromSeconds(6));
        var retried = await directory.GetPatternsAsync("en-US", cancellationToken);
        Assert.Equal(["core/example-banner", "featured-layout"], retried.Select(static pattern => pattern.Name));
        Assert.Equal(BlockPatternSource.WordPressFeatured, retried[1].Source);
        Assert.Equal(1, handler.CoreRequests);
        Assert.Equal(2, handler.FeaturedRequests);
        clock.Advance(TimeSpan.FromHours(1));
        await directory.GetPatternsAsync("en-US", cancellationToken);
        Assert.Equal(2, handler.CoreRequests);
        Assert.Equal(3, handler.FeaturedRequests);
    }

    private sealed class DirectoryHandler : HttpMessageHandler
    {
        internal readonly TaskCompletionSource Core = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int CoreRequests;
        internal int FeaturedRequests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!;
            Assert.Equal("api.wordpress.org", address.Host);
            Assert.Contains("locale=en_US", address.Query, StringComparison.Ordinal);
            if (address.Query.Contains("pattern-keywords=11", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref CoreRequests);
                await Core.Task.WaitAsync(cancellationToken);
                return Response(
                    Item("Example banner", "<!-- wp:paragraph --><p>Earlier duplicate</p><!-- /wp:paragraph -->"),
                    Item("Example banner", """
                        <!-- wp:image {"id":42} --><figure class="wp-block-image"><img class="wp-image-42" src="https://pd.w.org/example.webp" alt="Banner"></figure><!-- /wp:image -->
                        <!-- wp:paragraph --><p></p><!-- /wp:paragraph -->
                        """));
            }

            Assert.Contains("pattern-categories=26", address.Query, StringComparison.Ordinal);
            return Interlocked.Increment(ref FeaturedRequests) == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) :
                Response(Item("Example banner", "<p>Duplicate</p>"), Item("Featured layout", "<p>Featured copy</p>"));
        }

        private static object Item(string title, string markup) => new
        {
            title = new { rendered = title },
            pattern_content = markup,
            category_slugs = new[] { "buttons", "columns", "query" },
            meta = new { wpop_viewport_width = 800, wpop_keywords = "image, banner", wpop_block_types = Array.Empty<string>() },
        };

        private static HttpResponseMessage Response(params object[] items) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(items)),
        };
    }
}
