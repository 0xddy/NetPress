using Microsoft.AspNetCore.Http.Metadata;
using NetPress.Kernel.Plugins;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 收包的端点（安装插件 / 安装主题页的上传表单、主题动作端点）放开的请求体上限：Kestrel 缺省 30,000,000 字节，比
/// <see cref="PluginOptions.MaxPackageSize"/>（缺省 50 MB）小，不放开的话包还没到安装器就被 413 挡掉了。
/// 上限是包大小上限加 1 MB（multipart 的分隔行与别的字段）；multipart 正文上限（缺省 128 MB）同步放开，包上限配得更大时也跟着走。
/// 路由中间件按端点元数据设 <c>IHttpMaxRequestBodySizeFeature</c> 与表单选项，所以只作用于这几个端点。
/// </summary>
/// <param name="limit">字节数。</param>
internal sealed class PackageUploadLimit(long limit) : IRequestSizeLimitMetadata, IFormOptionsMetadata
{
    /// <summary>包大小上限之外留给表单其余部分的余量。</summary>
    private const long Slack = 1024 * 1024;

    /// <inheritdoc />
    public long? MaxRequestBodySize { get; } = limit;

    /// <inheritdoc />
    public long? MultipartBodyLengthLimit { get; } = limit;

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

    /// <summary>按插件选项算一个（没有选项时用缺省的 50 MB）。</summary>
    /// <param name="options">插件选项。</param>
    /// <returns>元数据。</returns>
    public static PackageUploadLimit For(PluginOptions? options) =>
        new(Math.Max(options?.MaxPackageSize ?? new PluginOptions().MaxPackageSize, 0) + Slack);
}
