using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data.Sqlite;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Testing;
using SkiaSharp;

namespace NetPress.Contents.Tests;

/// <summary>显式运行的真实 S3 兼容存储站点验收；由 eng/smoke-s3-media.ps1 提供隔离端点和进程凭证。</summary>
public sealed class S3MediaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 真实S3原子写入派生编辑还原与切换存储()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("NETPRESS_S3_SMOKE") == "1", "仅通过 eng/smoke-s3-media.ps1 运行隔离 S3 验收");
        var endpoint = new Uri(Environment.GetEnvironmentVariable("NETPRESS_S3_ENDPOINT")!);
        Assert.Equal("http", endpoint.Scheme);
        Assert.Equal("127.0.0.1", endpoint.Host);
        Assert.NotEmpty(Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID")!);
        Assert.NotEmpty(Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY")!);
        var bucket = "netpress-smoke-" + Guid.NewGuid().ToString("N");
        using var client = new AmazonS3Client(new AmazonS3Config { ServiceURL = endpoint.AbsoluteUri, AuthenticationRegion = "us-east-1", ForcePathStyle = true });
        await client.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, Ct);
        try
        {
            await using var factory = new SiteFactory();
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Media:Storage"] = "local",
                ["Media:S3:Bucket"] = bucket,
                ["Media:S3:Region"] = "us-east-1",
                ["Media:S3:Endpoint"] = endpoint.AbsoluteUri,
                ["Media:S3:PublicBaseUrl"] = endpoint.AbsoluteUri.TrimEnd('/') + "/" + bucket,
                ["Media:S3:ForcePathStyle"] = "true",
                ["Media:S3:KeyPrefix"] = "site assets/中文",
            }).Build();
            var options = new MediaOptions { UploadsDirectory = factory.Uploads };
            configuration.GetSection("Media").Bind(options);
            await using var site = await factory.CreateAsync([typeof(PostsPlugin)], null, null, null, true, Ct,
                services => services.AddSingleton(options));

            MediaItem local;
            await using (var scope = site.CreateScope())
            {
                var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
                local = await UploadAsync(library, "local.png");
                Assert.Equal("local", local.Storage);
            }

            options.Storage = "s3";
            Assert.True((await site.ReloadAsync([typeof(PostsPlugin)], Ct)).Succeeded);
            MediaItem remote;
            await using (var scope = site.CreateScope())
            {
                var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
                var store = Assert.IsAssignableFrom<IAtomicFileStore>(scope.ServiceProvider.GetRequiredService<IFileStore>());
                Assert.Equal("s3", store.Name);
                const string path = "folder space/中文 +#%.bin";
                Assert.Equal(endpoint.AbsoluteUri.TrimEnd('/') + "/" + bucket + "/site%20assets/%E4%B8%AD%E6%96%87/folder%20space/%E4%B8%AD%E6%96%87%20%2B%23%25.bin", store.PublicUrl(path));
                Assert.False(await store.ExistsAsync(path, Ct));
                Assert.Null(await store.OpenReadAsync(path, Ct));
                using var first = new MemoryStream("first"u8.ToArray());
                await store.SaveAsync(path, first, Ct);
                Assert.True(first.CanRead);
                Assert.Equal("first"u8.ToArray(), await ReadAsync(store, path));
                using var replacement = new MemoryStream("replacement"u8.ToArray());
                await store.SaveAsync(path, replacement, Ct);
                Assert.Equal("replacement"u8.ToArray(), await ReadAsync(store, path));
                await store.DeleteAsync(path, Ct);
                await store.DeleteAsync(path, Ct);
                Assert.False(await store.ExistsAsync(path, Ct));
                Assert.Null(await store.OpenReadAsync(path, Ct));

                // 同一对象的并发条件写必须恰好一方成功，败方不覆盖胜方。
                using var left = new MemoryStream("left"u8.ToArray());
                using var right = new MemoryStream("right"u8.ToArray());
                var winners = await Task.WhenAll(store.TryCreateAsync(path, left, Ct), store.TryCreateAsync(path, right, Ct));
                Assert.Single(winners, static won => won);
                Assert.Equal(winners[0] ? "left"u8.ToArray() : "right"u8.ToArray(), await ReadAsync(store, path));
                using var loser = new MemoryStream("loser"u8.ToArray());
                Assert.False(await store.TryCreateAsync(path, loser, Ct));
                Assert.Equal(winners[0] ? "left"u8.ToArray() : "right"u8.ToArray(), await ReadAsync(store, path));
                await store.DeleteAsync(path, Ct);

                // 两个请求同时上传同名但不同字节，数据库记录及两个原件都必须保留。
                await using (var secondRequest = site.CreateScope())
                {
                    var red = Png();
                    var blue = Png(SKColors.Blue);
                    var concurrent = await Task.WhenAll(UploadAsync(library, "race.png", red),
                        UploadAsync(secondRequest.ServiceProvider.GetRequiredService<IMediaLibrary>(), "race.png", blue));
                    Assert.NotEqual(concurrent[0].Path, concurrent[1].Path);
                    Assert.Equal(red, await ReadAsync(store, concurrent[0].Path));
                    Assert.Equal(blue, await ReadAsync(store, concurrent[1].Path));
                    Assert.NotNull(await library.GetAsync(concurrent[0].Id, Ct));
                    Assert.NotNull(await library.GetAsync(concurrent[1].Id, Ct));
                }

                remote = await UploadAsync(library, "remote.png");
                var occupied = await UploadAsync(library, "logo-150x150.png");
                var logo = await UploadAsync(library, "logo.png");
                Assert.NotEqual(occupied.Path, logo.Variants["thumbnail"].Path);
                Assert.Equal(Png(), await ReadAsync(store, occupied.Path));
                var duplicate = await UploadAsync(library, "remote.png");
                Assert.Equal("s3", remote.Storage);
                Assert.NotEqual(remote.Path, duplicate.Path);
                Assert.Equal(Png(), await ReadAsync(store, remote.Path));
                Assert.Equal(Png(), await ReadAsync(store, duplicate.Path));
                Assert.Equal(["medium", "thumbnail"], remote.Variants.Keys.Order(StringComparer.Ordinal));
                Assert.Equal(remote, await library.GetAsync(remote.Id, Ct));
                Assert.Equal(store.PublicUrl(remote.Path), library.UrlFor(remote));
                foreach (var variant in remote.Variants.Values)
                    Assert.Equal((variant.Width, variant.Height), MediaSniffer.ReadDimensions(await ReadAsync(store, variant.Path), "image/png"));

                // 同站显式开启 SVG，直接读取隔离桶原件，确保对象与数据库均只表示清洗后的字节。
                options.AllowSvg = true;
                const string unsafeSvg = """
                    <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 60" onload="alert('svg-load')">
                      <rect width="30" height="20" fill="#123456"/>
                      <script>alert('svg-script')</script><use href="https://svg.invalid/remote.svg#shape"/>
                      <rect width="2" height="2" style="filter:url(https://svg.invalid/filter)"/>
                    </svg>
                    """;
                var vector = await UploadAsync(library, "static.svg", Encoding.UTF8.GetBytes(unsafeSvg));
                using (var response = await client.GetObjectAsync(bucket, "site assets/中文/" + vector.Path, Ct))
                {
                    using var buffer = new MemoryStream();
                    await response.ResponseStream.CopyToAsync(buffer, Ct);
                    var safeBytes = buffer.ToArray();
                    var safeSvg = Encoding.UTF8.GetString(safeBytes);
                    var document = XDocument.Parse(safeSvg);
                    XNamespace svg = "http://www.w3.org/2000/svg";
                    Assert.Equal(svg + "svg", document.Root!.Name);
                    Assert.Equal("0 0 100 60", document.Root.Attribute("viewBox")!.Value);
                    Assert.Contains(document.Descendants(svg + "rect"), element => element.Attribute("fill")?.Value == "#123456" && element.Attribute("width")?.Value == "30");
                    Assert.Empty(document.Descendants(svg + "script"));
                    Assert.DoesNotContain(document.Root.DescendantsAndSelf().Attributes(), attribute => attribute.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase));
                    Assert.DoesNotContain("svg.invalid", safeSvg, StringComparison.Ordinal);
                    Assert.NotEqual(unsafeSvg, safeSvg);
                    Assert.Equal(safeBytes, await ReadAsync(store, vector.Path));
                    Assert.Equal(safeBytes.LongLength, vector.Size);
                    Assert.Equal(safeBytes.LongLength, response.Headers.ContentLength);
                    Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(safeBytes)), vector.Sha256);
                    Assert.Equal("image/svg+xml", response.Headers.ContentType);
                }
                Assert.Equal("s3", vector.Storage);
                Assert.Equal("image/svg+xml", vector.MimeType);
                Assert.Empty(vector.Variants);
                Assert.Null(vector.OriginalPath);
                Assert.Equal(store.PublicUrl(vector.Path), vector.Url);
                Assert.Equal(vector, await library.GetAsync(vector.Id, Ct));
                await EditRestoreAsync(library, local);
                Assert.True(File.Exists(Path.Combine(factory.Uploads, local.Path)));
                Assert.False(await store.ExistsAsync(local.Path, Ct));
                Assert.True(await library.DeleteAsync(duplicate.Id, Ct));
                Assert.False(await store.ExistsAsync(duplicate.Path, Ct));
                foreach (var variant in duplicate.Variants.Values)
                    Assert.False(await store.ExistsAsync(variant.Path, Ct));
            }

            options.Storage = "local";
            Assert.True((await site.ReloadAsync([typeof(PostsPlugin)], Ct)).Succeeded);
            await using (var scope = site.CreateScope())
            {
                var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
                var localStore = scope.ServiceProvider.GetRequiredService<IFileStore>();
                Assert.Equal("local", localStore.Name);
                var edited = await EditRestoreAsync(library, remote);
                Assert.False(await localStore.ExistsAsync(edited.Path, Ct));
                Assert.Equal(remote.Url, edited.Url);
                Assert.Equal(remote.Url, library.UrlFor(edited));
                Assert.Equal(local.Url, library.UrlFor((await library.GetAsync(local.Id, Ct))!));
                await scope.ServiceProvider.GetRequiredService<ISiteOptions>().SaveMediaAsync(new MediaSettings
                {
                    ThumbnailWidth = 96,
                    ThumbnailHeight = 96,
                    ThumbnailCrop = true,
                    MediumWidth = 0,
                    MediumHeight = 0,
                    LargeWidth = 0,
                    LargeHeight = 0,
                }, Ct);
                var redone = (await library.RegenerateAsync(remote.Id, Ct))!;
                Assert.Single(redone.Variants);
                Assert.Equal((96, 96), (redone.Variants["thumbnail"].Width, redone.Variants["thumbnail"].Height));
                foreach (var old in edited.Variants.Values)
                    Assert.False(await ObjectExistsAsync(client, bucket, old.Path));
                Assert.True(await ObjectExistsAsync(client, bucket, redone.Variants["thumbnail"].Path));
                Assert.True(await library.DeleteAsync(remote.Id, Ct));
                Assert.False(await ObjectExistsAsync(client, bucket, remote.Path));
                Assert.False(await ObjectExistsAsync(client, bucket, redone.Variants["thumbnail"].Path));
                Assert.True(await library.DeleteAsync(local.Id, Ct));
                Assert.False(await localStore.ExistsAsync(local.Path, Ct));
            }
            if (Environment.GetEnvironmentVariable("NETPRESS_S3_VERIFY_RESTORE") == "1")
                await VerifyRestoreAsync(client, endpoint);
        }
        finally
        {
            // 仅清理由本场景创建的随机桶，分页兼容后续增加的对象数量。
            ListObjectsV2Response page;
            do
            {
                page = await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, CancellationToken.None);
                foreach (var entry in page.S3Objects ?? [])
                    await client.DeleteObjectAsync(bucket, entry.Key, CancellationToken.None);
            } while (page.IsTruncated == true);
            await client.DeleteBucketAsync(bucket, CancellationToken.None);
        }
    }

    /// <summary>本机冷备恢复：数据、上传、持久化密钥及整个对象前缀一同搬到空目录和独立桶。</summary>
    private static async Task VerifyRestoreAsync(AmazonS3Client client, Uri endpoint)
    {
        var root = Path.Combine(Path.GetTempPath(), "netpress-tests", "s3-restore-" + Guid.NewGuid().ToString("N"));
        var sourceRoot = Path.Combine(root, "source");
        var backupRoot = Path.Combine(root, "backup");
        var restoredRoot = Path.Combine(root, "restored");
        var sourceBucket = "netpress-restore-source-" + Guid.NewGuid().ToString("N");
        var restoredBucket = "netpress-restore-target-" + Guid.NewGuid().ToString("N");
        const string prefix = "restore assets/中文/";
        var buckets = new List<string>();
        await using var fixture = new ShellFixture();
        TestSite? source = null;
        try
        {
            foreach (var bucket in new[] { sourceBucket, restoredBucket })
            {
                await client.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, Ct);
                buckets.Add(bucket);
            }
            var sourceOptions = RestoreOptions(sourceRoot, sourceBucket, endpoint, prefix);
            sourceOptions.Storage = "local";
            source = await StartRestoreSiteAsync(fixture, sourceRoot, sourceOptions);
            var local = await UploadAsync(source.Media, "backup-local.png");
            sourceOptions.Storage = "s3";
            Assert.True((await source.ReloadAsync([typeof(PostsPlugin)], Ct)).Succeeded);
            var remote = await UploadAsync(source.Media, "backup-remote.png");
            remote = await source.Media.EditImageAsync(remote.Id, new ImageEdit([new ImageOperation { Rotate = 90 }]), Ct);
            Assert.NotNull(remote.OriginalPath);
            var article = (await source.Content.SaveAsync(new ContentDraft("post")
            {
                Title = "S3 cold backup",
                Slug = "s3-cold-backup",
                Status = ContentStatus.Published,
                FeaturedMediaId = remote.Id,
                Body = BlockTree.FromText(local.Url + " " + remote.Url),
            }, Ct)).Content!;
            local = await source.Media.AttachAsync(local.Id, article.Id, Ct);
            remote = await source.Media.AttachAsync(remote.Id, article.Id, Ct);
            var token = source.HostServices.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector("s3-restore-smoke").Protect("same-machine-key-check");

            // 宿主容器、请求作用域及 SQLite 连接全部关闭后才复制，绝不复制运行中的库。
            await source.DisposeAsync();
            source = null;
            var manifest = new List<BackupEntry>();
            foreach (var file in Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sourceRoot, file).Replace('\\', '/');
                var target = OwnedPath(Path.Combine(backupRoot, "site"), relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
                var entry = Describe("site", relative, await File.ReadAllBytesAsync(file, Ct));
                Assert.Equal(entry, Describe("site", relative, await File.ReadAllBytesAsync(target, Ct)));
                manifest.Add(entry);
            }
            foreach (var key in await ObjectKeysAsync(client, sourceBucket, prefix))
            {
                using var response = await client.GetObjectAsync(sourceBucket, key, Ct);
                using var buffer = new MemoryStream();
                await response.ResponseStream.CopyToAsync(buffer, Ct);
                var relative = key[prefix.Length..];
                var target = OwnedPath(Path.Combine(backupRoot, "objects"), relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target, buffer.ToArray(), Ct);
                manifest.Add(Describe("s3", relative, buffer.ToArray(), response.Headers.ContentType));
            }
            Assert.Contains(manifest, static e => e.Kind == "site" && e.Path == "netpress.db");
            Assert.Contains(manifest, static e => e.Kind == "site" && e.Path.StartsWith("keys/", StringComparison.Ordinal));
            Assert.Contains(manifest, static e => e.Kind == "site" && e.Path.StartsWith("uploads/", StringComparison.Ordinal));
            Assert.Contains(manifest, e => e.Kind == "s3" && e.Path == remote.OriginalPath);
            Assert.Contains(manifest, e => e.Kind == "s3" && e.Path == remote.Path);
            Assert.All(remote.Variants.Values, v => Assert.Contains(manifest, e => e.Kind == "s3" && e.Path == v.Path));

            source = await StartRestoreSiteAsync(fixture, sourceRoot, sourceOptions);
            var after = await UploadAsync(source.Media, "source-after-backup.png", Png(SKColors.Blue));
            var afterArticle = (await source.Content.SaveAsync(new ContentDraft("post")
            {
                Title = "Source after backup",
                Slug = "source-after-backup",
                Status = ContentStatus.Published,
            }, Ct)).Content!;
            Assert.Equal(200, (await source.SendAsync("/source-after-backup", Ct)).StatusCode);

            Assert.False(Directory.Exists(restoredRoot));
            foreach (var entry in manifest)
            {
                var bytes = await File.ReadAllBytesAsync(OwnedPath(Path.Combine(backupRoot, entry.Kind == "site" ? "site" : "objects"), entry.Path), Ct);
                Assert.Equal(entry, Describe(entry.Kind, entry.Path, bytes, entry.ContentType));
                if (entry.Kind == "site")
                {
                    var target = OwnedPath(restoredRoot, entry.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await File.WriteAllBytesAsync(target, bytes, Ct);
                    Assert.Equal(entry, Describe("site", entry.Path, await File.ReadAllBytesAsync(target, Ct)));
                }
                else
                {
                    using var stream = new MemoryStream(bytes);
                    await client.PutObjectAsync(new PutObjectRequest
                    {
                        BucketName = restoredBucket,
                        Key = prefix + entry.Path,
                        InputStream = stream,
                        ContentType = entry.ContentType,
                    }, Ct);
                }
            }
            Assert.Equal(manifest.Count(static e => e.Kind == "s3"), (await ObjectKeysAsync(client, restoredBucket, prefix)).Count);
            foreach (var entry in manifest.Where(static e => e.Kind == "s3"))
            {
                using var response = await client.GetObjectAsync(restoredBucket, prefix + entry.Path, Ct);
                using var buffer = new MemoryStream();
                await response.ResponseStream.CopyToAsync(buffer, Ct);
                Assert.Equal(entry, Describe("s3", entry.Path, buffer.ToArray(), response.Headers.ContentType));
            }
            var restoredOptions = RestoreOptions(restoredRoot, restoredBucket, endpoint, prefix);
            await using (var restored = await StartRestoreSiteAsync(fixture, restoredRoot, restoredOptions))
            {
                Assert.Equal("same-machine-key-check", restored.HostServices.GetRequiredService<IDataProtectionProvider>()
                    .CreateProtector("s3-restore-smoke").Unprotect(token));
                Assert.Equal(local, await restored.Media.GetAsync(local.Id, Ct));
                Assert.Equal(remote, await restored.Media.GetAsync(remote.Id, Ct));
                Assert.Equal(remote.Id, (await restored.Content.GetAsync(article.Id, Ct))!.FeaturedMediaId);
                Assert.Equal(article.Id, (await restored.Media.GetAsync(local.Id, Ct))!.AttachedTo);
                Assert.Equal(article.Id, (await restored.Media.GetAsync(remote.Id, Ct))!.AttachedTo);
                Assert.Equal(200, (await restored.SendAsync("/s3-cold-backup", Ct)).StatusCode);
                Assert.Equal(404, (await restored.SendAsync("/source-after-backup", Ct)).StatusCode);
                Assert.Null(await restored.Content.GetAsync(afterArticle.Id, Ct));
                Assert.Null(await restored.Media.GetAsync(after.Id, Ct));
                Assert.False(await restored.Services.GetRequiredService<IFileStore>().ExistsAsync(after.Path, Ct));
                Assert.Equal(remote.Url, restored.Media.UrlFor(remote));
                Assert.Equal(local.Url, restored.Media.UrlFor(local));
                Assert.Equal(Png(), await File.ReadAllBytesAsync(OwnedPath(Path.Combine(restoredRoot, "uploads"), local.Path), Ct));

                // 恢复站编辑还原及新上传只写恢复桶；源站的媒体记录和原件保持原样。
                var recovered = await restored.Media.RestoreOriginalAsync(remote.Id, Ct);
                Assert.Equal(remote.OriginalPath, recovered.Path);
                Assert.Equal("s3", recovered.Storage);
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Png())), recovered.Sha256);
                var targetOnly = await UploadAsync(restored.Media, "restored-only.png");
                Assert.False(await source.Services.GetRequiredService<IFileStore>().ExistsAsync(targetOnly.Path, Ct));
                Assert.Equal(remote, await source.Media.GetAsync(remote.Id, Ct));
                Assert.True(await restored.Media.DeleteAsync(local.Id, Ct));
                Assert.NotNull(await source.Media.GetAsync(local.Id, Ct));
                Assert.True(File.Exists(OwnedPath(Path.Combine(sourceRoot, "uploads"), local.Path)));
                Assert.True(await source.Media.DeleteAsync(remote.Id, Ct));
                Assert.True(await restored.Services.GetRequiredService<IFileStore>().ExistsAsync(recovered.Path, Ct));
                Assert.NotNull(await restored.Media.GetAsync(remote.Id, Ct));
                Assert.NotNull(await source.Media.GetAsync(after.Id, Ct));
            }
            var evidence = Path.GetFullPath(Environment.GetEnvironmentVariable("NETPRESS_S3_EVIDENCE")!);
            var artifacts = Path.GetFullPath(Path.Combine(SiteFactory.BundledThemesPath, "..", "artifacts")) + Path.DirectorySeparatorChar;
            Assert.StartsWith(artifacts, evidence + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            await File.WriteAllTextAsync(Path.Combine(evidence, "restore-manifest.json"), JsonSerializer.Serialize(manifest), Ct);
            await File.WriteAllTextAsync(Path.Combine(evidence, "restore-result.log"),
                $"PASS same-machine SQLite/local/keys/S3 cold restore; files={manifest.Count(static e => e.Kind == "site")}; objects={manifest.Count(static e => e.Kind == "s3")}; source and restored writes isolated; post-backup content 404; hashes verified. Raw backup and keys removed after run.", Ct);
        }
        finally
        {
            if (source is not null)
                await source.DisposeAsync();
            foreach (var bucket in buckets)
            {
                foreach (var key in await ObjectKeysAsync(client, bucket, ""))
                    await client.DeleteObjectAsync(bucket, key, CancellationToken.None);
                await client.DeleteBucketAsync(bucket, CancellationToken.None);
            }
            var ownedRoot = Path.GetFullPath(root);
            var parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "netpress-tests")) + Path.DirectorySeparatorChar;
            Assert.StartsWith(parent, ownedRoot, StringComparison.OrdinalIgnoreCase);
            if (Directory.Exists(ownedRoot))
                Directory.Delete(ownedRoot, recursive: true);
        }
    }

    private static MediaOptions RestoreOptions(string root, string bucket, Uri endpoint, string prefix)
    {
        var options = new MediaOptions { UploadsDirectory = Path.Combine(root, "uploads"), Storage = "s3" };
        options.S3.Bucket = bucket;
        options.S3.Endpoint = endpoint.AbsoluteUri;
        options.S3.Region = "us-east-1";
        options.S3.ForcePathStyle = true;
        options.S3.KeyPrefix = prefix;
        // 模拟部署保持同一公开 CDN 地址，只切后台桶；不请求此域名。
        options.S3.PublicBaseUrl = "https://s3-restore.invalid/assets";
        return options;
    }

    private static Task<TestSite> StartRestoreSiteAsync(ShellFixture fixture, string root, MediaOptions media) =>
        fixture.CreateSiteAsync(new TestSiteOptions
        {
            DatabasePath = Path.Combine(root, "netpress.db"),
            Database = (new SqliteDatabaseProvider(), $"Data Source={Path.Combine(root, "netpress.db")};Pooling=False"),
            UploadsDirectory = media.UploadsDirectory,
            ThemesPath = SiteFactory.ThemesPath,
            Theme = "aurora",
        }, [typeof(PostsPlugin)], hostServices: services =>
        {
            services.AddSingleton(media);
            services.AddSingleton(DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "keys")),
                builder => builder.SetApplicationName("NetPress.S3RestoreSmoke")));
        }, cancellationToken: Ct);

    private sealed record BackupEntry(string Kind, string Path, long Length, string Sha256, string? ContentType);

    private static BackupEntry Describe(string kind, string path, byte[] bytes, string? contentType = null) =>
        new(kind, path, bytes.LongLength, Convert.ToHexStringLower(SHA256.HashData(bytes)), contentType);

    private static string OwnedPath(string root, string relative)
    {
        var target = Path.GetFullPath(Path.Combine(root, LocalFileStore.Normalize(relative)));
        Assert.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, target, StringComparison.OrdinalIgnoreCase);
        return target;
    }

    private static async Task<List<string>> ObjectKeysAsync(AmazonS3Client client, string bucket, string prefix)
    {
        var keys = new List<string>();
        string? token = null;
        do
        {
            var page = await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = prefix, ContinuationToken = token }, CancellationToken.None);
            keys.AddRange((page.S3Objects ?? []).Select(static o => o.Key));
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        } while (token is not null);
        return keys;
    }

    private static async Task<MediaItem> UploadAsync(IMediaLibrary library, string name, byte[]? bytes = null)
    {
        using var stream = new MemoryStream(bytes ?? Png());
        return Assert.IsType<MediaItem>((await library.UploadAsync(new MediaUpload { FileName = name, Content = stream }, Ct)).Item);
    }

    private static async Task<MediaItem> EditRestoreAsync(IMediaLibrary library, MediaItem item)
    {
        var edited = await library.EditImageAsync(item.Id, new ImageEdit([new ImageOperation { Rotate = 90 }]), Ct);
        Assert.Equal(item.Storage, edited.Storage);
        Assert.Equal(item.Path, edited.OriginalPath);
        Assert.Equal((200, 400), (edited.Width, edited.Height));
        Assert.NotEqual(item.Url, library.UrlFor(edited));
        var restored = await library.RestoreOriginalAsync(item.Id, Ct);
        Assert.Equal(item.Path, restored.Path);
        Assert.Equal((400, 200), (restored.Width, restored.Height));
        Assert.Null(restored.OriginalPath);
        Assert.Equal(item.Url, restored.Url);
        return restored;
    }

    private static async Task<byte[]> ReadAsync(IFileStore store, string path)
    {
        await using var stream = await store.OpenReadAsync(path, Ct);
        Assert.NotNull(stream);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, Ct);
        return buffer.ToArray();
    }

    private static async Task<bool> ObjectExistsAsync(AmazonS3Client client, string bucket, string path)
    {
        var objects = await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "site assets/中文/" + path }, Ct);
        return objects.S3Objects?.Any(entry => entry.Key == "site assets/中文/" + path) == true;
    }

    private static byte[] Png(SKColor? color = null)
    {
        using var bitmap = new SKBitmap(400, 200);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(color ?? SKColors.Red);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
