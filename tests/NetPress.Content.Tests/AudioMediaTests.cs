using System.Data.Common;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Data;
using NetPress.Data.Sqlite;
using NetPress.Kernel.Shells;
using NetPress.Media;
using NetPress.Modules.Posts;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>在同一站点以真实短音频验证标签、封面、资料编辑与降级存储。</summary>
public sealed class AudioMediaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 真实音频的标签封面批量读取和资料更新遵守媒体契约()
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

        var sql = new SqlCapture();
        await using var factory = new SiteFactory(new SceneProvider(new SqliteDatabaseProvider(), sql));
        var resizer = new SceneResizer();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(AudioHookPlugin)],
            configure: null, theme: null, themesPath: null, install: true, cancellationToken: Ct,
            hostServices: services => services.AddSingleton<IShellServiceContributor>(
                new DelegateShellServiceContributor((shell, _) => shell.AddSingleton<IImageResizer>(resizer))));
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var library = services.GetRequiredService<IMediaLibrary>();
        var editor = Assert.IsAssignableFrom<IMediaImageCopies>(library);
        var contents = services.GetRequiredService<IContentStore>();
        var store = services.GetRequiredService<IFileStore>();
        var parent = (await contents.SaveAsync(new ContentDraft("post") { Title = "音频场景", AuthorId = users.Author.GetUserId() }, Ct)).Content!;
        var items = new Dictionary<string, MediaItem>(StringComparer.Ordinal);

        async Task<MediaItem> Upload(string fixture, string? name = null, byte[]? replacement = null, string? title = null, bool extractArtwork = true)
        {
            using var stream = new MemoryStream(replacement ?? await Bytes(fixture));
            var result = await library.UploadAsync(new MediaUpload
            {
                FileName = name ?? fixture,
                Content = stream,
                ContentType = "application/octet-stream",
                Title = title,
                ExtractEmbeddedArtwork = extractArtwork,
                AttachedTo = parent.Id,
                AuthorId = users.Author.GetUserId(),
            }, Ct);
            Assert.False(result.Vetoed, string.Join("; ", result.Messages));
            return Assert.IsType<MediaItem>(result.Item);
        }

        // 在首次成功创建封面之前触发失败和否决，避免 SHA-256 复用跳过钩子。
        foreach (var prefix in new[] { "cover-failure", "cover-veto" })
        {
            await Check(prefix + "不阻止原音频", async () =>
            {
                resizer.FailNext = prefix == "cover-failure";
                var item = await Upload("tone.mp3", prefix + ".mp3");
                Assert.False(resizer.FailNext);
                if (prefix == "cover-failure")
                    Assert.Equal(1, resizer.Failures);
                if (prefix == "cover-veto")
                    Assert.Contains("audio-cover-veto", factory.Recorder.Events);
                Assert.Null(item.Artwork);
                Assert.Equal("音频场景", item.Title);
                Assert.Equal("测试艺术家", item.Artist);
                using var saved = await store.OpenReadAsync(item.Path, Ct);
                Assert.Equal(await Bytes("tone.mp3"), await Read(saved));
                Assert.NotNull(await library.GetAsync(item.Id, Ct));
            });
        }

        await Check("延后补图失败否决均回滚且不覆盖音频资料", async () =>
        {
            foreach (var prefix in new[] { "cover-failure", "cover-veto", "ensure-veto" })
            {
                var item = await Upload("tone.mp3", prefix + ".mp3", title: prefix == "ensure-veto" ? "补图否决" : null, extractArtwork: false);
                Assert.Null(item.Artwork);
                var db = services.GetRequiredService<NetPressDbContext>();
                var count = await db.MediaFiles.CountAsync(Ct);
                var contentCount = await db.Contents.CountAsync(Ct);
                var files = Directory.GetFiles(factory.Uploads, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
                resizer.FailNext = prefix == "cover-failure";
                Assert.Equal(item, await library.EnsureAudioArtworkAsync(item.Id, Ct));
                Assert.Equal(count, await db.MediaFiles.CountAsync(Ct));
                Assert.Equal(contentCount, await db.Contents.CountAsync(Ct));
                Assert.Equal(files, Directory.GetFiles(factory.Uploads, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray());
                Assert.Equal(item, await library.GetAsync(item.Id, Ct));
            }
        });

        foreach (var (extension, mime) in new[] { ("mp3", "audio/mpeg"), ("flac", "audio/flac"), ("ogg", "audio/ogg"), ("m4a", "audio/mp4"), ("wav", "audio/wav"), ("aac", "audio/aac") })
        {
            await Check(extension + "真实文件标签与时长", async () =>
            {
                var item = await Upload("tone." + extension, "disguised-" + extension + ".bin");
                items[extension] = item;
                Assert.Equal(mime, item.MimeType);
                Assert.Equal(parent.Id, item.AttachedTo);
                Assert.Equal(await Bytes("tone." + extension), await Read(await store.OpenReadAsync(item.Path, Ct)));
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(await Bytes("tone." + extension))), item.Sha256);
                Assert.NotNull(item.DurationSeconds);
                Assert.InRange(item.DurationSeconds.Value, 0.20, 0.40);
                if (extension == "aac")
                {
                    Assert.Equal("disguised-aac", item.Title);
                    Assert.Null(item.Artist);
                    Assert.Null(item.Album);
                    Assert.Null(item.Artwork);
                }
                else
                {
                    Assert.Equal("音频场景", item.Title);
                    Assert.Equal("测试艺术家", item.Artist);
                    Assert.Equal("原创测试专辑", item.Album);
                    var content = (await contents.GetAsync(item.Id, Ct))!;
                    Assert.Equal("测试艺术家", content.Fields.GetText(MediaContentType.ArtistField));
                    Assert.Equal("原创测试专辑", content.Fields.GetText(MediaContentType.AlbumField));
                    Assert.True(content.Fields.ContainsKey(MediaContentType.DurationField));
                    if (extension != "wav")
                    {
                        Assert.NotNull(item.Artwork);
                        Assert.Equal((16, 16), (item.Artwork.Width, item.Artwork.Height));
                    }
                }
            });
        }

        await Check("API上传显式标题优先且相同封面复用", async () =>
        {
            var (body, contentType) = ApiClient.Multipart("file", "second.mp3", await Bytes("second.mp3"), "audio/mpeg", ("title", "显式标题"));
            var response = await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = body, ContentType = contentType, User = users.Author }, Ct);
            Assert.Equal(201, response.StatusCode);
            var json = ApiClient.Json(response);
            var item = (await library.GetAsync(json.GetProperty("id").GetInt64(), Ct))!;
            items["second"] = item;
            Assert.Equal("显式标题", json.GetProperty("title").GetString());
            Assert.Equal("测试艺术家", json.GetProperty("artist").GetString());
            Assert.Equal("原创测试专辑", json.GetProperty("album").GetString());
            Assert.InRange(json.GetProperty("durationSeconds").GetDouble(), 0.20, 0.40);
            Assert.NotNull(item.Artwork);
            Assert.Equal(item.Artwork.Id, json.GetProperty("artwork").GetProperty("id").GetInt64());
            Assert.Equal(item.Artwork.Url, json.GetProperty("artwork").GetProperty("url").GetString());
            Assert.Equal("", json.GetProperty("artwork").GetProperty("alt").GetString());
            Assert.Equal(16, json.GetProperty("artwork").GetProperty("width").GetInt32());
            Assert.Equal(16, json.GetProperty("artwork").GetProperty("height").GetInt32());
            if (items.TryGetValue("mp3", out var first))
                Assert.Equal(first.Artwork?.Id, item.Artwork.Id);
            var cover = (await library.GetAsync(item.Artwork.Id, Ct))!;
            Assert.True(cover.IsImage);
            Assert.Null(cover.AttachedTo);
            Assert.Equal(await Bytes("cover.png"), await Read(await store.OpenReadAsync(cover.Path, Ct)));
        });

        await Check("完整标签经SDK字段和API回读并参与值相等", async () =>
        {
            var item = await Upload("metadata.mp3");
            Assert.Equal("音频场景", item.Title);
            Assert.Equal("测试艺术家", item.Artist);
            Assert.Equal("原创测试专辑", item.Album);
            Assert.Equal(2024, item.Year);
            Assert.Equal("3/12", item.TrackNumber);
            Assert.Equal("原创流派", item.Genre);
            Assert.Null(item.Description);
            var content = (await contents.GetAsync(item.Id, Ct))!;
            Assert.Equal(2024, content.Fields[MediaContentType.YearField].GetInt32());
            Assert.Equal("3/12", content.Fields.GetText(MediaContentType.TrackNumberField));
            Assert.Equal("原创流派", content.Fields.GetText(MediaContentType.GenreField));
            var json = ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/media/{item.Id}", users.Author, cancellationToken: Ct));
            Assert.Equal(2024, json.GetProperty("year").GetInt32());
            Assert.Equal("3/12", json.GetProperty("trackNumber").GetString());
            Assert.Equal("原创流派", json.GetProperty("genre").GetString());
            Assert.Equal(item, item with { });
            Assert.NotEqual(item, item with { Year = 2025 });
            Assert.NotEqual(item, item with { TrackNumber = "4/12" });
            Assert.NotEqual(item, item with { Genre = "其他" });

            var deferred = await Upload("metadata.mp3", "deferred.mp3", extractArtwork: false);
            Assert.Null(deferred.Artwork);
            var completed = (await library.EnsureAudioArtworkAsync(deferred.Id, Ct))!;
            Assert.Equal(deferred with { Artwork = item.Artwork }, completed);
            Assert.Equal(completed, await library.EnsureAudioArtworkAsync(deferred.Id, Ct));
            var custom = await Upload("cover.png", "自选封面.png", ApiClient.Pixel);
            var artworkPath = $"/api/v1/media/{deferred.Id}/artwork";
            var forbidden = await ApiClient.SendAsync(site, "PUT", artworkPath, new { mediaId = custom.Id }, users.Subscriber, cancellationToken: Ct);
            Assert.Equal(403, forbidden.StatusCode);
            var wrongType = await ApiClient.SendAsync(site, "PUT", artworkPath, new { mediaId = item.Id }, users.Author, cancellationToken: Ct);
            Assert.Equal(422, wrongType.StatusCode);
            Assert.Equal(completed, await library.GetAsync(deferred.Id, Ct));
            var replacement = await ApiClient.SendAsync(site, "PUT", artworkPath, new { mediaId = custom.Id }, users.Author, cancellationToken: Ct);
            Assert.Equal(204, replacement.StatusCode);
            var chosen = (await library.GetAsync(deferred.Id, Ct))!;
            Assert.Equal(custom.Id, chosen.Artwork?.Id);
            Assert.Equal(chosen, await library.EnsureAudioArtworkAsync(deferred.Id, Ct));
            var removed = await ApiClient.SendAsync(site, "PUT", artworkPath, new { mediaId = (long?)null }, users.Author, cancellationToken: Ct);
            Assert.Equal(204, removed.StatusCode);
            Assert.Equal(chosen with { Artwork = null }, await library.GetAsync(deferred.Id, Ct));
            Assert.Equal(custom, await library.EnsureAudioArtworkAsync(custom.Id, Ct));
            Assert.Null(await library.EnsureAudioArtworkAsync(long.MaxValue, Ct));
        });

        await Check("经典上传显式生成中英文原生描述且尊重作者输入", async () =>
        {
            var settings = services.GetRequiredService<SiteStore>();
            var original = (await settings.LoadAsync(Ct))!;
            try
            {
                foreach (var locale in new[] { "zh-CN", "en-US" })
                {
                    await settings.SaveAsync(original.Name, original.PrimaryUrl, locale, original.TimeZone, original.Description, Ct);
                    services.GetRequiredService<SiteSnapshotProvider>().Refresh();
                    var expected = locale == "zh-CN"
                        ? "“音频场景”来自原创测试专辑，由测试艺术家创作。 发行年份：2024。 第 3 首，共 12 首。 流派：原创流派。"
                        : "\"音频场景\" from 原创测试专辑 by 测试艺术家. Released: 2024. Track 3 of 12. Genre: 原创流派.";
                    foreach (var mode in new[] { "classic", "editor", "empty", "explicit", "image" })
                    {
                        var fields = new List<(string, string)> { ("caption", "独立说明") };
                        if (mode != "editor")
                            fields.Add(("generateAudioDescription", "true"));
                        if (mode is "empty" or "explicit")
                            fields.Add(("description", mode == "empty" ? "" : "作者描述"));
                        var fixture = mode == "image" ? "cover.png" : "metadata.mp3";
                        var (body, type) = ApiClient.Multipart("file", fixture, await Bytes(fixture), "application/octet-stream", fields.ToArray());
                        var response = await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", RawBody = body, ContentType = type, User = users.Author }, Ct);
                        Assert.Equal(201, response.StatusCode);
                        var json = ApiClient.Json(response);
                        if (mode != "image")
                        {
                            Assert.Equal(2024, json.GetProperty("year").GetInt32());
                            Assert.Equal("3/12", json.GetProperty("trackNumber").GetString());
                            Assert.Equal("原创流派", json.GetProperty("genre").GetString());
                        }
                        var item = (await library.GetAsync(json.GetProperty("id").GetInt64(), Ct))!;
                        Assert.Equal("独立说明", item.Caption);
                        Assert.Equal(mode switch { "classic" => expected, "explicit" => "作者描述", _ => null }, item.Description);
                    }
                }
            }
            finally
            {
                await settings.SaveAsync(original.Name, original.PrimaryUrl, original.Locale, original.TimeZone, original.Description, Ct);
                services.GetRequiredService<SiteSnapshotProvider>().Refresh();
            }
        });

        await Check("五类缺省音频及播放列表按内容存储过滤且保持原字节", async () =>
        {
            var ids = new List<long>();
            foreach (var (extension, mime) in new[] { ("wma", "audio/x-ms-wma"), ("mka", "audio/x-matroska"), ("ra", "audio/x-realaudio"), ("mid", "audio/midi"), ("ram", "audio/x-realaudio"), ("wax", "audio/x-ms-wax") })
            {
                var item = await Upload("tone." + extension, extension is "ram" or "wax" ? "tone." + extension : "hidden-" + extension + ".bin");
                ids.Add(item.Id);
                Assert.Equal(mime, item.MimeType);
                Assert.Equal(await Bytes("tone." + extension), await Read(await store.OpenReadAsync(item.Path, Ct)));
                Assert.Null(item.Description);
                Assert.False(item.IsImage);
            }
            var filtered = await library.QueryAsync(new MediaQuery { Ids = ids, MimePrefix = "audio/", PageSize = 20 }, Ct);
            Assert.Equal(ids.Count, filtered.Total);
            Assert.Equal(ids.Order(), filtered.Items.Select(item => item.Id).Order());
            Assert.Equal(0, (await library.QueryAsync(new MediaQuery { Ids = ids, MimePrefix = "image/" }, Ct)).Total);
            // 接受存储不代表浏览器可解码，也不要求这些格式具备可读标签。
            foreach (var (name, bytes) in new[] {
                ("fake.wma", Encoding.UTF8.GetBytes("claimed audio only")),
                ("fake.mka", Encoding.UTF8.GetBytes("claimed audio only")),
                ("fake.mid", Encoding.UTF8.GetBytes("claimed audio only")),
                ("fake.ra", Encoding.UTF8.GetBytes("claimed audio only")),
                ("fake.ram", Encoding.UTF8.GetBytes("not a playlist")),
                ("fake.wax", Encoding.UTF8.GetBytes("<html/>")),
                ("wrong.bin", await Bytes("tone.ram")),
                ("wrong.bin", await Bytes("tone.wax")),
                ("entity.wax", Encoding.UTF8.GetBytes("<!DOCTYPE asx [<!ENTITY remote SYSTEM 'https://example.invalid/remote'>]><asx><entry><ref href='&remote;'/></entry></asx>")) })
            {
                using var input = new MemoryStream(bytes);
                var rejected = await library.UploadAsync(new MediaUpload { FileName = name, ContentType = "audio/x-ms-wma", Content = input }, Ct);
                Assert.True(rejected.Vetoed, name);
                Assert.Null(rejected.Item);
            }
            // 在真实容器中把音轨类型改成视频，伪装后缀不得让它混入音频库。
            foreach (var extension in new[] { "wma", "mka" })
            {
                var bytes = await Bytes("tone." + extension);
                if (extension == "wma")
                {
                    var marker = new Guid("F8699E40-5B4D-11CF-A8FD-00805F5C442B").ToByteArray();
                    var offset = bytes.AsSpan().IndexOf(marker);
                    Assert.True(offset >= 0);
                    new Guid("BC19EFC0-5B4D-11CF-A8FD-00805F5C442B").ToByteArray().CopyTo(bytes, offset);
                }
                else
                {
                    var offset = bytes.AsSpan().IndexOf(new byte[] { 0x83, 0x81, 0x02 });
                    Assert.True(offset >= 0);
                    bytes[offset + 2] = 1;
                }
                using var input = new MemoryStream(bytes);
                var result = await library.UploadAsync(new MediaUpload { FileName = "video." + extension, ContentType = "audio/" + extension, Content = input }, Ct);
                if (result.Item is { } video)
                    Assert.StartsWith("video/", video.MimeType, StringComparison.Ordinal);
                else
                    Assert.True(result.Vetoed);
            }
        });

        if (items.TryGetValue("mp3", out var mp3))
        {
            await Check("SDK编辑标签并保持时长封面", async () =>
            {
                var updated = await editor.UpdateDetailsAsync(mp3.Id, new ImageCopyMetadata(null, null, null, null) { Artist = " 修改艺术家 ", Album = "修改专辑" }, Ct);
                Assert.Equal("修改艺术家", updated.Artist);
                Assert.Equal("修改专辑", updated.Album);
                Assert.Equal(mp3.DurationSeconds, updated.DurationSeconds);
                Assert.Equal(mp3.Artwork, updated.Artwork);
            });
            await Check("API空值省略及空串清除", async () =>
            {
                var path = $"/api/v1/media/{mp3.Id}";
                var changed = await ApiClient.SendAsync(site, "PATCH", path, new { artist = "API艺术家", album = "API专辑" }, users.Author, cancellationToken: Ct);
                Assert.Equal(200, changed.StatusCode);
                Assert.Equal("API艺术家", ApiClient.Json(changed).GetProperty("artist").GetString());
                var retained = await ApiClient.SendAsync(site, "PATCH", path, new { artist = (string?)null, title = "更新标题" }, users.Author, cancellationToken: Ct);
                Assert.Equal(200, retained.StatusCode);
                Assert.Equal("API艺术家", ApiClient.Json(retained).GetProperty("artist").GetString());
                Assert.Equal("API专辑", ApiClient.Json(retained).GetProperty("album").GetString());
                var cleared = await ApiClient.SendAsync(site, "PATCH", path, new { artist = "", album = "" }, users.Author, cancellationToken: Ct);
                Assert.Equal(200, cleared.StatusCode);
                var item = (await library.GetAsync(mp3.Id, Ct))!;
                Assert.Null(item.Artist);
                Assert.Null(item.Album);
                var content = (await contents.GetAsync(mp3.Id, Ct))!;
                Assert.False(content.Fields.ContainsKey(MediaContentType.ArtistField));
                Assert.False(content.Fields.ContainsKey(MediaContentType.AlbumField));
                var fetched = ApiClient.Json(await ApiClient.GetAsync(site, path, users.Author, cancellationToken: Ct));
                Assert.Equal(mp3.DurationSeconds, fetched.GetProperty("durationSeconds").GetDouble());
            });
        }

        await Check("封面固定批量SQL不随音轨数量增加", async () =>
        {
            var audio = items.Values.Where(item => item.Artwork is not null).ToArray();
            Assert.True(audio.Length >= 4, "需要至少四条带封面的真实音轨");
            async Task<int> Count(IReadOnlyList<long> ids)
            {
                sql.Commands.Clear();
                sql.Active = true;
                try
                {
                    var batch = await library.ForIdsAsync(ids, Ct);
                    Assert.Equal(ids.Distinct().Count(), batch.Count);
                    Assert.All(batch.Values, item => Assert.NotNull(item.Artwork));
                }
                finally { sql.Active = false; }
                return sql.Commands.Count(command => command.Contains("media_files", StringComparison.OrdinalIgnoreCase));
            }
            var single = await Count([audio[0].Id]);
            var multiple = await Count(audio.Select(item => item.Id).Append(audio[0].Id).ToArray());
            Assert.Equal(2, single);
            Assert.Equal(single, multiple);
        });

        if (items.TryGetValue("second", out var second) && second.Artwork is { } artwork)
        {
            await Check("非音频拒绝艺术家专辑且不改资料", async () =>
            {
                var before = await library.GetAsync(artwork.Id, Ct);
                await Assert.ThrowsAsync<ContentException>(() => editor.UpdateDetailsAsync(artwork.Id, new ImageCopyMetadata("不应写入", null, null, null) { Artist = "非法" }, Ct));
                var response = await ApiClient.SendAsync(site, "PATCH", $"/api/v1/media/{artwork.Id}", new { album = "非法" }, users.Author, cancellationToken: Ct);
                Assert.Equal(422, response.StatusCode);
                Assert.Equal(before, await library.GetAsync(artwork.Id, Ct));
            });
            await Check("删除音频保留独立复用封面", async () =>
            {
                await library.DeleteAsync(second.Id, Ct);
                Assert.Null(await library.GetAsync(second.Id, Ct));
                var cover = (await library.GetAsync(artwork.Id, Ct))!;
                Assert.NotNull(cover);
                using var file = await store.OpenReadAsync(cover.Path, Ct);
                Assert.Equal(await Bytes("cover.png"), await Read(file));
                if (items.TryGetValue("mp3", out var first))
                    Assert.Equal(artwork.Id, (await library.GetAsync(first.Id, Ct))!.Artwork?.Id);
            });
        }

        await Check("损坏真实ID3标签退回文件名仍保存原字节", async () =>
        {
            var corrupt = await Bytes("tone.mp3");
            // 保留真实 MPEG 音频，令第一个 ID3 帧声明不可能的长度。
            corrupt[14] = 0x7f;
            corrupt[15] = 0xff;
            corrupt[16] = 0xff;
            corrupt[17] = 0xff;
            var item = await Upload("tone.mp3", "broken-tags.mp3", corrupt);
            Assert.Equal("broken-tags", item.Title);
            Assert.Null(item.Artist);
            Assert.Null(item.Album);
            Assert.Null(item.Artwork);
            Assert.Equal(corrupt, await Read(await store.OpenReadAsync(item.Path, Ct)));
        });
        await Check("通用MP4品牌仍按真实音轨识别", async () =>
        {
            var generic = await Bytes("tone.m4a");
            "isom"u8.CopyTo(generic.AsSpan(8, 4));
            var item = await Upload("tone.m4a", "generic.mp4", generic);
            Assert.Equal("audio/mp4", item.MimeType);
            Assert.Equal("音频场景", item.Title);
            Assert.Equal("测试艺术家", item.Artist);
            Assert.NotNull(item.DurationSeconds);
            Assert.InRange(item.DurationSeconds.Value, 0.20, 0.40);
        });
        await Check("音频内容否决回滚新封面记录和全部文件", async () =>
        {
            var db = services.GetRequiredService<NetPressDbContext>();
            var beforeContents = await db.Contents.CountAsync(Ct);
            var beforeMedia = await db.MediaFiles.CountAsync(Ct);
            var beforeFiles = Directory.GetFiles(factory.Uploads, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
            using var stream = new MemoryStream(await Bytes("rollback.mp3"));
            var result = await library.UploadAsync(new MediaUpload { FileName = "rollback.mp3", Content = stream, Title = "否决音频", AuthorId = users.Author.GetUserId() }, Ct);
            Assert.True(result.Vetoed);
            Assert.Contains("audio-cover-prepared", factory.Recorder.Events);
            Assert.Null(result.Item);
            Assert.Equal(beforeContents, await db.Contents.CountAsync(Ct));
            Assert.Equal(beforeMedia, await db.MediaFiles.CountAsync(Ct));
            Assert.Equal(beforeFiles, Directory.GetFiles(factory.Uploads, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray());
        });
        await Check("损坏容器长度保留原件并跳过资料解析", async () =>
        {
            foreach (var extension in new[] { "wav", "flac", "ogg", "m4a" })
            {
                var bytes = await Bytes("tone." + extension);
                if (extension is "wav" or "m4a")
                {
                    var offset = extension == "wav" ? 4 : 0;
                    bytes.AsSpan(offset, 4).Fill(0x7F);
                }
                else if (extension == "flac")
                {
                    bytes.AsSpan(5, 3).Fill(0xFF);
                }
                else
                {
                    var comment = bytes.AsSpan().IndexOf("\x03vorbis"u8);
                    Assert.True(comment >= 0);
                    bytes.AsSpan(comment + 7, 4).Fill(0xFF);
                }
                using var stream = new MemoryStream(bytes);
                var result = await library.UploadAsync(new MediaUpload { FileName = "broken-" + extension + "." + extension, Content = stream }, Ct);
                Assert.False(result.Vetoed);
                var item = Assert.IsType<MediaItem>(result.Item);
                Assert.Equal("broken-" + extension, item.Title);
                Assert.Null(item.Artist);
                Assert.Null(item.Album);
                Assert.Null(item.DurationSeconds);
                Assert.Null(item.Artwork);
                Assert.Equal(bytes, await Read(await store.OpenReadAsync(item.Path, Ct)));
            }
        });
        await Check("取消传播", async () =>
        {
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            await canceled.CancelAsync();
            using var stream = new MemoryStream(await Bytes("tone.mp3"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.UploadAsync(new MediaUpload { FileName = "canceled.mp3", Content = stream }, canceled.Token));
        });

        Assert.True(checks >= 16, "集中场景分支数量不足");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine + Environment.NewLine, failures));
    }

    private static Task<byte[]> Bytes(string name) => File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "audio", name), Ct);
    private static async Task<byte[]> Read(Stream? stream)
    {
        Assert.NotNull(stream);
        using (stream)
        using (var buffer = new MemoryStream())
        {
            await stream.CopyToAsync(buffer, Ct);
            return buffer.ToArray();
        }
    }

    /// <summary>只对场景指定的独立封面触发失败及否决。</summary>
    public sealed class AudioHookPlugin : Plugin
    {
        /// <inheritdoc />
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.Hooks.On(ContentHooks.Saving, static (saving, context) =>
            {
                if (saving.Draft.Title == "rollback-image")
                    context.Services.GetRequiredService<Recorder>().Add("audio-cover-prepared");
                if (saving.Draft.Title == "否决音频" || saving.Draft.Title == "补图否决" && saving.Draft.FeaturedMediaId is not null)
                    saving.Veto("场景否决音频内容");
                return ValueTask.CompletedTask;
            }, id: "audio-content-veto");
            shell.Hooks.On(MediaHooks.Uploading, static (uploading, context) =>
            {
                if (uploading.FileName == "cover-veto-image.png")
                {
                    context.Services.GetRequiredService<Recorder>().Add("audio-cover-veto");
                    uploading.Veto("场景否决可选封面");
                }
                return ValueTask.CompletedTask;
            }, id: "audio-cover-scene");
        }
    }

    private sealed class SceneResizer : IImageResizer
    {
        private readonly SkiaImageResizer _inner = new(NullLogger<SkiaImageResizer>.Instance);
        public bool FailNext { get; set; }
        public int Failures { get; private set; }
        public bool Supports(string mimeType) => _inner.Supports(mimeType);
        public Task<ImageResizeSet> ResizeAsync(ReadOnlyMemory<byte> source, string mimeType, IReadOnlyList<ImageSize> sizes, CancellationToken cancellationToken = default)
        {
            if (FailNext)
            {
                FailNext = false;
                Failures++;
                throw new IOException("场景模拟可选封面解码失败");
            }
            return _inner.ResizeAsync(source, mimeType, sizes, cancellationToken);
        }
        public Task<ImageResizeResult?> TransformAsync(ReadOnlyMemory<byte> source, string mimeType, IReadOnlyList<ImageOperation> operations, CancellationToken cancellationToken = default) =>
            _inner.TransformAsync(source, mimeType, operations, cancellationToken);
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
