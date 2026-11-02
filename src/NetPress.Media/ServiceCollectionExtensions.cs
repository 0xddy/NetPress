using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using NetPress.Contents;
using NetPress.Jobs;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Users;

namespace NetPress.Media;

/// <summary>注册媒体子系统。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册 <c>media</c> 内容类型与图片尺寸注册表（每个 Shell 一份）、本地文件存储、SkiaSharp 图像缩放与媒体库（请求作用域），
    /// 任务 <c>media.regenerate</c> 登记进任务注册表，并把上传目录挂到 <see cref="MediaOptions.PublicPath"/> 下。
    /// 要在 <c>AddNetPressJobs</c> 之后调用。S3 兼容存储与 SVG 清洗随后加入。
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
        services.AddSingleton<IShellServiceContributor>(static host => new DelegateShellServiceContributor((shell, _) =>
        {
            var settings = host.GetRequiredService<MediaOptions>();
            shell.AddSingleton(settings);
            shell.AddSingleton<IFileStore>(new LocalFileStore(settings.UploadsDirectory!, settings.PublicPath));
            // 插件要换图像库，就在自己的 Configure 里再注册一个 IImageResizer（后注册的赢）
            shell.AddSingleton<IImageResizer, SkiaImageResizer>();
            shell.AddScoped<IMediaLibrary, MediaLibrary>();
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
                .Supports(ContentFeature.Title | ContentFeature.Author)
                .Fields(static fields => fields.Textarea(MediaContentType.DescriptionField, I18n.Mark("Media.AttachmentDescription")))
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
        public int Order => 110;

        public void Configure(IApplicationBuilder app, ShellBuildContext context)
        {
            if (context.HostServices.GetService<IWebHostEnvironment>() is null)
            {
                return;
            }

            var root = options.UploadsDirectory!;
            Directory.CreateDirectory(root);
            var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
            types.Mappings[".vtt"] = "text/vtt";
            app.UseStaticFiles(new StaticFileOptions
            {
                RequestPath = new PathString(options.PublicPath.TrimEnd('/')),
                FileProvider = new PhysicalFileProvider(root),
                ContentTypeProvider = types,
                ServeUnknownFileTypes = false,
                OnPrepareResponse = static response =>
                {
                    response.Context.Response.Headers.CacheControl = "public,max-age=604800";
                    response.Context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                },
            });
        }
    }
}
