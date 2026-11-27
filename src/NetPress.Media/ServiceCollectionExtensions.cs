using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using NetPress.Caching;
using NetPress.Contents;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Kernel.Http;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Media;

/// <summary>注册媒体子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>从同一份站点配置注册媒体服务，供宿主和 CLI 共用。</summary>
    public static IServiceCollection AddNetPressMedia(this IServiceCollection services, IConfiguration configuration, string dataDirectory) =>
        services.AddNetPressMedia(options =>
        {
            var section = configuration.GetSection(MediaOptions.SectionName);
            if (section.GetSection(nameof(MediaOptions.AllowedTypes)).Exists())
                options.AllowedTypes.Clear();
            section.Bind(options);
            if (string.IsNullOrWhiteSpace(options.UploadsDirectory))
                options.UploadsDirectory = Path.Combine(dataDirectory, "uploads");
        });

    /// <summary>
    /// 注册 <c>media</c> 内容类型与图片尺寸注册表（每个 Shell 一份）、本地文件存储、SkiaSharp 图像缩放与媒体库（请求作用域），
    /// 任务 <c>media.regenerate</c> 登记进任务注册表，并把上传目录挂到 <see cref="MediaOptions.PublicPath"/> 下。
    /// 要在 <c>AddNetPressJobs</c> 之后调用，以便登记派生尺寸的任务。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configure">选项：上传目录、公开路径、大小与类型限制。</param>
    /// <returns>同一个服务集合。</returns>
    public static IServiceCollection AddNetPressMedia(this IServiceCollection services, Action<MediaOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new MediaOptions();
        configure?.Invoke(options);
        options.UploadsDirectory ??= Path.Combine(Path.GetTempPath(), "netpress", "uploads");
        services.AddSingleton(options);
        services.AddSingleton<IShellRegistryContributor, MediaRegistryContributor>();
        services.AddSingleton<IShellServiceContributor>(static host => new DelegateShellServiceContributor((shell, context) =>
        {
            var settings = host.GetRequiredService<MediaOptions>();
            shell.AddSingleton(settings);
            shell.AddKeyedSingleton<IFileStore>("local", (_, _) => new LocalFileStore(settings.UploadsDirectory!, settings.PublicPath));
            if (!string.IsNullOrWhiteSpace(settings.S3.Bucket))
                shell.AddKeyedSingleton<IFileStore>("s3", (_, _) => new S3FileStore(settings.S3));

            shell.AddSingleton<IFileStoreResolver>(provider => FileStoreResolver.Build(provider, shell, settings, requireDefault: !context.IsSafeMode));
            shell.AddSingleton<IFileStore>(static provider => DefaultFileStore.For(provider.GetRequiredService<IFileStoreResolver>().Default));
            // 插件要换图像库，就在自己的 Configure 里再注册一个 IImageResizer（后注册的赢）
            shell.AddSingleton<IImageResizer, SkiaImageResizer>();
            shell.AddSingleton<PublicImageCodec>();
            shell.AddScoped<IContentCommitParticipant>(static provider => new MediaDeleteParticipant(
                provider.GetRequiredService<NetPressDbContext>(), provider.GetRequiredService<IFileStoreResolver>(),
                provider.GetRequiredService<IHooks>(), provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILogger<MediaLibrary>>(), provider.GetService<IObjectCache>()));
            shell.AddScoped<IMediaLibrary>(static provider => new MediaLibrary(
                provider.GetRequiredService<NetPressDbContext>(), provider.GetRequiredService<IFileStoreResolver>(),
                provider.GetRequiredService<IContentStore>(), provider.GetRequiredService<IHooks>(), provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<MediaOptions>(), provider.GetRequiredService<ILogger<MediaLibrary>>(),
                provider.GetService<ISiteOptions>(), provider.GetService<IImageResizer>(), provider.GetService<IImageSizeRegistry>(),
                provider.GetService<ISiteInfo>(), provider.GetService<IStringLocalizer>(),
                provider.GetService<IObjectCache>(), hasDeleteParticipant: true,
                provider.GetService<ICurrentUser>(), provider.GetService<IContentTypeRegistry>(), provider.GetService<ICapabilityChecker>()));
            shell.AddScoped<IMediaUsageQuery, MediaUsageQuery>();
        }));
        services.AddSingleton<IShellPipelineContributor, UploadsPipeline>();
        return services;
    }

    /// <summary><c>media</c> 内容类型（不公开、有标题与作者；作者能上传自己的，编辑与管理员管全部）、图片尺寸注册表与重做派生尺寸的任务。</summary>
    private sealed class MediaRegistryContributor : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context)
        {
            // 任务队列是可选依赖：没装（或 AddNetPressJobs 排在 AddNetPressMedia 之后）就没有「重做派生尺寸」任务，上传时的同步生成不受影响
            if (registries.TryGet<IJobRegistry>(out var jobs))
            {
                jobs.Add<RegenerateImagesHandler, RegenerateImages>(MediaJobs.Regenerate, maxAttempts: MediaJobs.MaxAttempts);
            }

            registries.Get<IContentTypeRegistry>().Add(MediaContentType.Name, static t => t
                .Label("媒体")
                .Supports(ContentFeature.Title | ContentFeature.Author | ContentFeature.FeaturedImage | ContentFeature.Comments)
                .Fields(static fields => fields.Textarea(MediaContentType.DescriptionField, I18n.Mark("Media.AttachmentDescription"))
                    .Text(MediaContentType.ArtistField, I18n.Mark("Media.Artist"), maxLength: 4096)
                    .Text(MediaContentType.AlbumField, I18n.Mark("Media.Album"), maxLength: 4096)
                    .Integer(MediaContentType.YearField, I18n.Mark("Media.Year"), min: 1, max: 9999)
                    .Text(MediaContentType.TrackNumberField, I18n.Mark("Media.TrackNumber"), maxLength: 4096)
                    .Text(MediaContentType.GenreField, I18n.Mark("Media.Genre"), maxLength: 4096)
                    .Decimal(MediaContentType.DurationField, I18n.Mark("Media.Duration"), min: 0))
                .Capabilities(authors: [CoreRoles.Author], contributors: [])
                // 后台有自己的媒体库页（/admin/media），不走通用的内容列表 / 编辑页
                .Admin(icon: "media", show: false)
                .Internal());
            registries.Add(typeof(IImageSizeRegistry), new ImageSizeRegistry(), RegistrySet.CorePluginId);
        }
    }

    /// <summary>上传目录按 <see cref="MediaOptions.PublicPath"/> 对外：只出已知类型、长期缓存、禁嗅探；上传目录里不执行任何内容。</summary>
    private sealed class UploadsPipeline(MediaOptions options) : IShellPipelineContributor
    {
        private const string DefaultCacheControl = "public,max-age=604800";
        private const string SvgType = "image/svg+xml";

        public int Order => 110;

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            // 插件服务已登记，查验媒体配置。安全模式仍可启动，但无法写入未注册的默认存储。
            try
            {
                _ = app.ApplicationServices.GetRequiredService<IFileStoreResolver>();
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                throw new ShellBuildException(ShellBuildStep.Freeze, null, $"媒体存储校验失败：{error.Message}", error);
            }
            if (context.HostServices.GetService<IWebHostEnvironment>() is null)
            {
                return;
            }

            var root = options.UploadsDirectory!;
            Directory.CreateDirectory(root);
            var files = new PhysicalFileProvider(root);
            var publicPath = new PathString(options.PublicPath.TrimEnd('/'));
            var types = NativeMediaTypes.ContentTypes();
            var policies = app.ApplicationServices.GetRequiredService<IServiceProviderIsService>();
            var svgCache = new ConcurrentDictionary<(string Path, long Length, DateTimeOffset Modified), byte[]>();
            // 历史站点曾允许原样保存 SVG。访客、WXR 下载与范围请求都只能取到清洗后的表示。
            app.Use(async (http, next) =>
            {
                if (!(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
                    || !http.Request.Path.StartsWithSegments(publicPath, out var relative)
                    || relative.Value?.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) != true)
                {
                    await next(http);
                    return;
                }
                var file = files.GetFileInfo(relative.Value);
                if (!file.Exists || file.IsDirectory)
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                var key = (relative.Value, file.Length, file.LastModified);
                if (!svgCache.TryGetValue(key, out var bytes))
                {
                    await using var stream = file.CreateReadStream();
                    bytes = file.Length <= options.MaxSize ? SvgSanitizer.Clean(stream, options.MaxSize) : null;
                    if (bytes is null)
                    {
                        http.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                        http.Response.Headers.CacheControl = "no-store";
                        return;
                    }

                    if (svgCache.Count >= 256)
                    {
                        svgCache.Clear();
                    }

                    svgCache[key] = bytes;
                }
                http.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'; style-src 'unsafe-inline'; img-src data:";
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                http.Response.Headers.TryAdd(HeaderNames.CacheControl, DefaultCacheControl);
                var rule = await PublicResponseDelivery.SelectAsync(http, PublicResponseKind.Media, http.RequestAborted);
                var tag = rule is { ETag: false } ? null :
                    new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(bytes))}\"", WeakValidator(http, rule, SvgType));
                var output = Results.File(bytes, SvgType, lastModified: rule is { LastModified: false } ? null : file.LastModified,
                    entityTag: tag, enableRangeProcessing: AllowsRange(http, rule));
                await PublicResponseDelivery.ExecuteAsync(http, rule, output.ExecuteAsync);
            });
            var imageVariants = policies.IsService(typeof(IPublicImageVariantPolicy));
            if (policies.IsService(typeof(IPublicResponsePolicy)) || imageVariants)
            {
                app.Use(async (http, next) =>
                {
                    if ((!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)) ||
                        http.GetEndpoint()?.RequestDelegate is not null ||
                        !http.Request.Path.StartsWithSegments(publicPath, out var relative) ||
                        !types.TryGetContentType(relative.Value ?? "", out var mime) ||
                        files.GetFileInfo(relative.Value ?? "") is not { Exists: true, IsDirectory: false } file)
                    {
                        await next(http);
                        return;
                    }
                    if (imageVariants && await PublicImageDelivery.TryServeAsync(http, file, mime, DefaultCacheControl))
                        return;
                    if (await PublicResponseDelivery.SelectAsync(http, PublicResponseKind.Media, http.RequestAborted) is not { } rule)
                    {
                        await next(http);
                        return;
                    }

                    // 沿用静态文件中间件的时间和长度验证器。FileResult 按范围从现有文件流传输。
                    Stream stream;
                    try
                    {
                        stream = file.CreateReadStream();
                    }
                    catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
                    {
                        await next(http);
                        return;
                    }
                    await using (stream)
                    {
                        var modified = file.LastModified;
                        var version = (modified.ToFileTime() - modified.Ticks % TimeSpan.TicksPerSecond) ^ stream.Length;
                        var tag = rule.ETag ? new EntityTagHeaderValue($"\"{Convert.ToString(version, 16)}\"", WeakValidator(http, rule, mime)) : null;
                        http.Response.Headers.TryAdd(HeaderNames.CacheControl, DefaultCacheControl);
                        SetFileSafetyHeaders(http.Response, mime);
                        // 原静态文件管线只处理 GET 的范围请求，HEAD 仍声明所支持的单位。
                        var head = HttpMethods.IsHead(http.Request.Method);
                        if (head)
                            http.Response.Headers.AcceptRanges = "bytes";
                        var output = Results.File(stream, mime, lastModified: rule.LastModified ? modified : null,
                            entityTag: tag, enableRangeProcessing: !head && AllowsRange(http, rule));
                        await PublicResponseDelivery.ExecuteAsync(http, rule, output.ExecuteAsync);
                    }
                });
            }
            app.UseStaticFiles(new StaticFileOptions
            {
                RequestPath = publicPath,
                FileProvider = files,
                ContentTypeProvider = types,
                ServeUnknownFileTypes = false,
                OnPrepareResponse = static response =>
                {
                    response.Context.Response.Headers.TryAdd(HeaderNames.CacheControl, DefaultCacheControl);
                    SetFileSafetyHeaders(response.Context.Response, response.Context.Response.ContentType ?? "");
                },
            });
        }

        private static bool WeakValidator(HttpContext http, PublicResponseRule? rule, string mime) =>
            rule is { Gzip: true } or { Brotli: true } &&
            (mime == SvgType || ResponseCompressionDefaults.MimeTypes.Contains(mime, StringComparer.OrdinalIgnoreCase)) &&
            !http.Request.Headers.ContainsKey(HeaderNames.Range) && !http.Request.Headers.ContainsKey(HeaderNames.IfMatch);

        private static bool AllowsRange(HttpContext http, PublicResponseRule? rule) =>
            http.Request.GetTypedHeaders().IfRange is not { } validator ||
            (validator.EntityTag is not null ? rule is not { ETag: false } : rule is not { LastModified: false });

        private static void SetFileSafetyHeaders(HttpResponse response, string mime)
        {
            response.Headers["X-Content-Type-Options"] = "nosniff";
            if (NativeMediaTypes.DownloadOnly(mime))
            {
                response.Headers.ContentDisposition = "attachment";
            }
            else if (!response.Headers.ContainsKey(HeaderNames.ContentSecurityPolicy) &&
                (mime.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ||
                 mime.Equals("text/css", StringComparison.OrdinalIgnoreCase) ||
                 (!mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                  !mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) &&
                  !mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase) &&
                  !mime.StartsWith("font/", StringComparison.OrdinalIgnoreCase))))
            {
                response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            }
        }
    }
}
