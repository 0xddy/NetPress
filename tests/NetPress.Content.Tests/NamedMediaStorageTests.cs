using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Media;
using NetPress.Settings;
using SkiaSharp;

namespace NetPress.Contents.Tests;

/// <summary>通过真实 Shell 验证插件存储的注册、写入与已有附件的后续访问。</summary>
public sealed class NamedMediaStorageTests
{
    private const string StoreName = "fixture.media";
    private const string PublicBaseUrl = "https://objects.example.invalid/media/";
    private const string BlockedUploadMessage = "场景拒绝上传";

    [Fact]
    public async Task 具名存储切换后仍按附件记录读写和删除()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new SiteFactory();
        await using var host = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory }).Build();
        var options = new MediaOptions { UploadsDirectory = factory.Uploads };
        var objects = new FixtureObjects();
        await using var site = await factory.CreateAsync([typeof(NamedStorePlugin)],
            kernel => kernel.ConfigureShell(shell => shell.ForwardedServices.Add(typeof(FixtureObjects))),
            null, null, install: true, ct, services => services.AddSingleton(options).AddSingleton(objects).AddSingleton<IWebHostEnvironment>(host.Environment));

        using var bitmap = new SKBitmap(400, 200);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var png = encoded.ToArray();

        MediaItem local;
        await using (var scope = site.CreateScope())
        {
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            var resolver = scope.ServiceProvider.GetRequiredService<IFileStoreResolver>();
            Assert.Same(resolver.GetRequired("local"), resolver.Default);
            var settings = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
            await settings.SaveMediaAsync(await settings.MediaAsync(ct) with { OrganizeByDate = false }, ct);
            local = Assert.IsType<MediaItem>((await UploadAsync(library, "local.png")).Item);
            Assert.Equal("local", local.Storage);
            Assert.Equal(StatusCodes.Status200OK, (await site.SendAsync(local.Url, ct)).StatusCode);
            Assert.Empty(objects.Files);
        }

        options.Storage = StoreName;
        Assert.True((await site.ReloadAsync([typeof(NamedStorePlugin)], ct)).Succeeded);
        MediaItem remote;
        await using (var scope = site.CreateScope())
        {
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            var resolver = scope.ServiceProvider.GetRequiredService<IFileStoreResolver>();
            var store = Assert.IsType<FixtureStore>(resolver.Default);
            Assert.Same(store, resolver.GetRequired(StoreName));
            Assert.Equal(StoreName, Assert.IsAssignableFrom<IAtomicFileStore>(scope.ServiceProvider.GetRequiredService<IFileStore>()).Name);

            var rejected = await UploadAsync(library, "blocked.png");
            Assert.True(rejected.Vetoed);
            Assert.Contains(BlockedUploadMessage, rejected.Messages);
            Assert.Empty(objects.Files);
            Assert.Equal(0, objects.CreateAttempts);
            Assert.Empty((await library.QueryAsync(new MediaQuery { Search = "blocked.png" }, ct)).Items);

            // 模拟后端已有同名对象，确认条件创建不会覆盖已有对象。
            var occupied = "文件名碰撞"u8.ToArray();
            Assert.True(objects.Files.TryAdd("remote.png", occupied));
            remote = Assert.IsType<MediaItem>((await UploadAsync(library, "remote.png")).Item);
            Assert.Equal(StoreName, remote.Storage);
            Assert.Equal("remote-2.png", remote.Path);
            Assert.Equal(occupied, objects.Files["remote.png"]);
            Assert.Equal(png, objects.Files[remote.Path]);
            Assert.Equal(PublicBaseUrl + remote.Path, remote.Url);
            Assert.NotEmpty(remote.Variants);
            Assert.Equal(remote.Variants.Count + 2, objects.CreateAttempts);
            foreach (var (size, variant) in remote.Variants)
            {
                Assert.True(await store.ExistsAsync(variant.Path, ct));
                Assert.Equal(PublicBaseUrl + variant.Path, library.UrlFor(remote, size));
            }

            Assert.Equivalent(local, await library.GetAsync(local.Id, ct), strict: true);
            Assert.False(await store.ExistsAsync(local.Path, ct));
            Assert.Equal(StatusCodes.Status200OK, (await site.SendAsync(local.Url, ct)).StatusCode);
            Assert.True(await library.DeleteAsync(local.Id, ct));
            Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync(local.Url, ct)).StatusCode);
        }

        // 无效配置不能替换已运行的 Shell。
        options.Storage = "fixture.missing";
        var missing = await site.ReloadAsync([typeof(NamedStorePlugin)], ct);
        Assert.False(missing.Succeeded);
        Assert.Contains("Media:Storage 指定的存储「fixture.missing」未注册", missing.Error!.ToString(), StringComparison.Ordinal);
        options.Storage = "local";
        var duplicate = await site.ReloadAsync([typeof(NamedStorePlugin), typeof(DuplicateStorePlugin)], ct);
        Assert.False(duplicate.Succeeded);
        Assert.Contains($"文件存储「{StoreName}」已注册", duplicate.Error!.ToString(), StringComparison.Ordinal);
        await using (var scope = site.CreateScope())
        {
            Assert.Equal(StoreName, scope.ServiceProvider.GetRequiredService<IFileStoreResolver>().Default.Name);
        }

        Assert.True((await site.ReloadAsync([typeof(NamedStorePlugin)], ct)).Succeeded);
        await using (var scope = site.CreateScope())
        {
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            var resolver = scope.ServiceProvider.GetRequiredService<IFileStoreResolver>();
            Assert.Equal("local", resolver.Default.Name);
            Assert.Equivalent(remote, await library.GetAsync(remote.Id, ct), strict: true);
            Assert.False(await resolver.Default.ExistsAsync(remote.Path, ct));
            var settings = scope.ServiceProvider.GetRequiredService<ISiteOptions>();
            await settings.SaveMediaAsync(await settings.MediaAsync(ct) with
            {
                ThumbnailWidth = 96,
                ThumbnailHeight = 96,
                ThumbnailCrop = true,
                MediumWidth = 0,
                MediumHeight = 0,
                LargeWidth = 0,
                LargeHeight = 0,
            }, ct);
            var regenerated = Assert.IsType<MediaItem>(await library.RegenerateAsync(remote.Id, ct));
            Assert.Equal(StoreName, regenerated.Storage);
            var thumbnail = Assert.Single(regenerated.Variants).Value;
            Assert.Equal((96, 96), (thumbnail.Width, thumbnail.Height));
            Assert.True(await resolver.GetRequired(StoreName).ExistsAsync(thumbnail.Path, ct));
            Assert.False(await resolver.Default.ExistsAsync(thumbnail.Path, ct));
            foreach (var previous in remote.Variants.Values)
                Assert.False(objects.Files.ContainsKey(previous.Path));

            Assert.True(await library.DeleteAsync(remote.Id, ct));
            Assert.Null(await library.GetAsync(remote.Id, ct));
            Assert.Equal("remote.png", Assert.Single(objects.Files).Key);
        }

        async Task<MediaSaveResult> UploadAsync(IMediaLibrary library, string name)
        {
            using var stream = new MemoryStream(png, writable: false);
            return await library.UploadAsync(new MediaUpload { FileName = name, Content = stream }, ct);
        }
    }

    public sealed class NamedStorePlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
            services.AddKeyedSingleton<IFileStore, FixtureStore>(StoreName);

        public override void Configure(IShellBuilder shell) => shell.Hooks.On(MediaHooks.Uploading, static (uploading, _) =>
        {
            if (uploading.FileName == "blocked.png")
                uploading.Veto(BlockedUploadMessage);
            return ValueTask.CompletedTask;
        }, id: "veto-fixture-upload");
    }

    public sealed class DuplicateStorePlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context) =>
            services.AddKeyedSingleton<IFileStore, FixtureStore>(StoreName);
    }

    /// <summary>模拟独立于 Shell 生命周期的对象存储。</summary>
    public sealed class FixtureObjects
    {
        internal ConcurrentDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
        internal int CreateAttempts;
    }

    public sealed class FixtureStore(FixtureObjects objects) : IAtomicFileStore
    {
        public string Name => StoreName;

        public async Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default) =>
            objects.Files[path] = await CopyAsync(content, cancellationToken);

        public async Task<bool> TryCreateAsync(string path, Stream content, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref objects.CreateAttempts);
            return objects.Files.TryAdd(path, await CopyAsync(content, cancellationToken));
        }

        public Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream?>(objects.Files.TryGetValue(path, out var bytes) ? new MemoryStream(bytes, writable: false) : null);

        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(objects.Files.ContainsKey(path));

        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            objects.Files.TryRemove(path, out _);
            return Task.CompletedTask;
        }

        public string PublicUrl(string path) => PublicBaseUrl + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

        private static async Task<byte[]> CopyAsync(Stream content, CancellationToken cancellationToken)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken);
            return copy.ToArray();
        }
    }
}
