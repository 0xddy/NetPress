using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Rendering;

namespace NetPress.Contents.Tests;

public sealed class ContentImageRendererTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 匿名单页图片观测包含绑定依赖并反映媒体提交()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ImageBindingPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var media = services.GetRequiredService<IMediaLibrary>();
        using var stream = new MemoryStream(ApiClient.Pixel);
        var upload = await media.UploadAsync(new MediaUpload
        {
            FileName = "bridge.png",
            Content = stream,
            Alt = "Stone bridge",
        }, Ct);
        var photo = Assert.IsType<MediaItem>(upload.Item);
        var saved = await site.Content.SaveAsync(new ContentDraft("post")
        {
            Title = "River walk",
            Slug = "river-walk",
            Status = ContentStatus.Published,
            Body = new BlockTree
            {
                Blocks =
                [
                    new Block { Type = "core/image", Attrs = JsonSerializer.SerializeToElement(new { media = photo.Id }) },
                    new Block
                    {
                        Type = "core/image",
                        Attrs = JsonSerializer.SerializeToElement(new { src = "/river.png" }),
                        Bindings = new Dictionary<string, BlockBinding>(StringComparer.Ordinal)
                        {
                            ["alt"] = new() { Source = "test/image" },
                        },
                    },
                ],
            },
        }, Ct);
        var entry = Assert.IsType<Content>(saved.Content);
        var renderer = services.GetRequiredService<IContentImageRenderer>();
        var before = await renderer.RenderAsync(entry, Ct);
        Assert.Equal(["Stone bridge", "A boat on the river"], before.Images.Select(static image => image.Alt));
        Assert.Contains(BlockBindingHooks.TagFor("test/image", "river"), before.CacheTags);
        var updated = await media.UpdateAsync(photo.Id, alt: "A stone bridge above the river", cancellationToken: Ct);
        var change = Assert.Single(services.GetRequiredService<MediaChanges>().Items);
        Assert.Equal(photo, change.Before);
        Assert.Equal(updated, change.After);
        Assert.Equal("A stone bridge above the river", (await renderer.RenderAsync(entry, Ct)).Images[0].Alt);
    }

    private sealed class MediaChanges
    {
        public List<MediaUpdated> Items { get; } = [];
    }

    public sealed class ImageBindingPlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) => services.AddSingleton<MediaChanges>();

        public override void Configure(IShellBuilder shell)
        {
            shell.Bindings.Add(new BlockBindingSource
            {
                Name = "test/image",
                Label = "Test image",
                GetValue = static input =>
                {
                    input.TrackDependency?.Invoke("river");
                    return ValueTask.FromResult<BlockBindingValue?>(BlockBindingValue.Text("A boat on the river"));
                },
            });
            shell.Hooks.On(MediaHooks.Updated, static (args, context) =>
            {
                context.Services.GetRequiredService<MediaChanges>().Items.Add(args);
                return ValueTask.CompletedTask;
            });
        }
    }
}
