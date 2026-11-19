using Microsoft.Extensions.DependencyInjection;
using NetPress.Kernel.Shells;
using NetPress.Transfer.Html;
using NetPress.Transfer.Wxr;

namespace NetPress.Transfer;

/// <summary>导入导出子系统的配置（配置节 <c>Transfer</c>）。</summary>
public sealed class TransferOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Transfer";

    /// <summary>导入时下载附件的单个文件上限（字节）；缺省 64 MB。媒体库自己的大小与类型限制照样生效。</summary>
    public long MaxAttachmentBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>下载一个附件的超时。</summary>
    public TimeSpan AttachmentTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>允许从本机 / 内网地址下载附件（缺省不允许：WXR 是上传来的文件，里面的地址不可信）。测试与内网迁移时打开。</summary>
    public bool AllowPrivateAddresses { get; set; }
}

/// <summary>把导入导出子系统接进宿主。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册 WXR 导出器与导入器（请求作用域）、附件下载器与 HTML → 区块树转换器（Shell 单例）。</summary>
    /// <param name="services">宿主服务。</param>
    /// <param name="configure">改配置。</param>
    /// <returns>宿主服务。</returns>
    public static IServiceCollection AddNetPressTransfer(this IServiceCollection services, Action<TransferOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new TransferOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);
        services.AddSingleton<IShellServiceContributor>(static host => new DelegateShellServiceContributor((shell, _) =>
        {
            var options = host.GetRequiredService<TransferOptions>();
            shell.AddSingleton(options);
            shell.AddSingleton<HtmlBlockConverter>();
            shell.AddSingleton<NetPress.Blocks.IWordPressBlockReader>(static services => services.GetRequiredService<HtmlBlockConverter>());
            shell.AddSingleton<NetPress.Blocks.IBlockPatternDirectory, WordPressPatternDirectory>();
            shell.AddSingleton<IAttachmentFetcher, HttpAttachmentFetcher>();
            shell.AddScoped<WxrExporter>();
            shell.AddScoped<IWxrExporter>(static services => services.GetRequiredService<WxrExporter>());
            shell.AddScoped<NetPress.Blocks.IWordPressBlockWriter>(static services => services.GetRequiredService<WxrExporter>());
            shell.AddScoped<IWxrImporter, WxrImporter>();
        }));
        return services;
    }
}
