using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;

namespace NetPress.Api.Endpoints;

/// <summary>
/// 包上传端点（插件与主题的 multipart 上传）的请求体上限：Kestrel 缺省只收 30,000,000 字节，比 <see cref="PluginOptions.MaxPackageSize"/>（缺省 50 MB）小，
/// 不放开的话大包在模型绑定之前就被 413 挡掉。端点路由中间件按 <see cref="IRequestSizeLimitMetadata"/> 改这个请求的 <c>IHttpMaxRequestBodySizeFeature</c>，
/// 按 <see cref="IFormOptionsMetadata"/> 换读表单的上限；两个值每次请求现读选项。包本身的大小仍由包管线按 <see cref="PluginOptions.MaxPackageSize"/> 卡（<c>too-large</c>）。
/// </summary>
/// <param name="options">插件选项（包大小上限）。</param>
internal sealed class PackageUploadLimit(IOptions<PluginOptions> options) : IRequestSizeLimitMetadata, IFormOptionsMetadata
{
    /// <summary>包之外的余量：multipart 的边界、各段的头与 sha256、force 等小字段。</summary>
    public const long Overhead = 1024 * 1024;

    /// <summary>这个端点的请求体上限：包大小上限加余量。</summary>
    public long? MaxRequestBodySize => options.Value.MaxPackageSize + Overhead;

    /// <inheritdoc />
    public bool? BufferBody => null;

    /// <inheritdoc />
    public int? MemoryBufferThreshold => null;

    /// <inheritdoc />
    public long? BufferBodyLengthLimit => null;

    /// <inheritdoc />
    public int? ValueCountLimit => null;

    /// <inheritdoc />
    public int? KeyLengthLimit => null;

    /// <inheritdoc />
    public int? ValueLengthLimit => null;

    /// <inheritdoc />
    public int? MultipartBoundaryLengthLimit => null;

    /// <inheritdoc />
    public int? MultipartHeadersCountLimit => null;

    /// <inheritdoc />
    public int? MultipartHeadersLengthLimit => null;

    /// <summary>文件段的上限：缺省 128 MB 已经够大；包上限配得更大时跟着放开。</summary>
    public long? MultipartBodyLengthLimit => Math.Max(options.Value.MaxPackageSize + Overhead, FormOptions.DefaultMultipartBodyLengthLimit);
}

/// <summary>给端点挂上 <see cref="PackageUploadLimit"/>。</summary>
internal static class PackageUploadLimitExtensions
{
    /// <summary>请求体与表单的上限按包大小上限放开（插件、主题的上传端点用）。</summary>
    /// <typeparam name="TBuilder">端点构建器。</typeparam>
    /// <param name="builder">端点。</param>
    /// <returns>同一个端点。</returns>
    public static TBuilder WithPackageUploadLimit<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(static endpoint => endpoint.Metadata.Add(new PackageUploadLimit(endpoint.ApplicationServices.GetRequiredService<IOptions<PluginOptions>>())));
        return builder;
    }
}
