using System.Text;
using Microsoft.AspNetCore.Http;
using NetPress.Assets;
using NetPress.Caching;
using NUglify;
using NUglify.Css;
using NUglify.Html;
using NUglify.JavaScript;

namespace NetPress.Plugins.TotalCache;

internal sealed class TotalCacheAssetPolicy(AssetDeliverySettingsStore settings)
    : IPublicAssetTransformPolicy, IPublicDocumentTransform, IPublicResponsePolicy
{
    // 同一份资源在任何节点都生成相同的表示。变换器或输出选项升级时更新版本。
    private const string Engine = "nuglify-1.23.4-r1";
    private static readonly TimeSpan VariantLifetime = TimeSpan.FromDays(1);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public async ValueTask<PublicAssetTransform?> EvaluateAsync(HttpContext http, AssetDefinition asset, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.MinifyEnabled || !IncludesType(config, asset)
            || config.ExcludedHandles.Contains(asset.Handle, StringComparer.Ordinal)
            || config.MinifyMode == "manual" && !config.IncludedHandles.Contains(asset.Handle, StringComparer.Ordinal))
        {
            return null;
        }

        return new PublicAssetTransform($"{Engine}:{config.Generation:N}", VariantLifetime)
        {
            StoreKey = config.Storage == "memory" ? null : config.Storage,
        };
    }

    public byte[]? Transform(AssetDefinition asset, ReadOnlyMemory<byte> content)
    {
        string source;
        try
        {
            var bytes = content.Span;
            source = Utf8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        var output = asset.Kind switch
        {
            AssetKind.Style => Uglify.Css(source, settings: CssOptions()),
            AssetKind.Script => Uglify.Js(source, ScriptOptions()),
            _ => default,
        };
        return !output.HasErrors && !string.IsNullOrEmpty(output.Code) ? Utf8.GetBytes(output.Code) : null;
    }

    public async ValueTask<string?> TransformAsync(HttpContext http, string html, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        if (!config.MinifyEnabled || !(config.MinifyHtml || config.MinifyInlineCss || config.MinifyInlineJavaScript))
            return null;

        var result = Uglify.Html(html, new HtmlSettings
        {
            CollapseWhitespaces = config.MinifyHtml,
            RemoveComments = false,
            RemoveOptionalTags = false,
            RemoveInvalidClosingTags = false,
            RemoveEmptyAttributes = false,
            RemoveAttributeQuotes = false,
            RemoveScriptStyleTypeAttribute = false,
            DecodeEntityCharacters = false,
            ShortBooleanAttribute = false,
            MinifyCss = config.MinifyInlineCss,
            MinifyJs = config.MinifyInlineJavaScript,
            MinifyCssAttributes = false,
            MinifyJsAttributes = false,
            CssSettings = CssOptions(),
            JsSettings = ScriptOptions(),
        });
        return !result.HasErrors && !string.IsNullOrEmpty(result.Code) && result.Code.Length < html.Length ? result.Code : null;
    }

    public async ValueTask<PublicResponseRule?> EvaluateAsync(HttpContext http, PublicResponseKind kind, CancellationToken cancellationToken = default)
    {
        var config = await settings.ReadAsync(cancellationToken);
        var browser = kind switch
        {
            PublicResponseKind.Document => config.Documents,
            PublicResponseKind.Media => config.Media,
            _ => config.Assets,
        };
        if (!config.BrowserEnabled && !browser.Gzip && !browser.Brotli)
            return null;

        return new PublicResponseRule
        {
            MaxAge = config.BrowserEnabled ? TimeSpan.FromSeconds(browser.MaxAgeSeconds) : null,
            Expires = config.BrowserEnabled && browser.Expires,
            ETag = !config.BrowserEnabled || browser.ETag,
            LastModified = !config.BrowserEnabled || browser.LastModified,
            Gzip = browser.Gzip,
            Brotli = browser.Brotli,
        };
    }

    private static bool IncludesType(AssetDeliverySettings config, AssetDefinition asset)
    {
        var path = asset.Url.AsSpan();
        var suffix = path.IndexOfAny('?', '#');
        if (suffix >= 0)
            path = path[..suffix];
        // 模块以完整 URL 标识实例。保留原链接供裸句柄与相对导入共享。
        return asset.Kind switch
        {
            AssetKind.Style => config.MinifyCss && path.EndsWith(".css", StringComparison.OrdinalIgnoreCase),
            AssetKind.Script when !asset.Attributes.TryGetValue("type", out var type) || string.Equals(type, "text/javascript", StringComparison.OrdinalIgnoreCase)
                => config.MinifyJavaScript && path.EndsWith(".js", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static CssSettings CssOptions() => new()
    {
        CommentMode = CssComment.Important,
        MinifyExpressions = false,
        DecodeEscapes = false,
    };

    private static CodeSettings ScriptOptions() => new()
    {
        LocalRenaming = LocalRenaming.KeepAll,
        EvalTreatment = EvalTreatment.MakeAllSafe,
        PreserveFunctionNames = true,
        RemoveFunctionExpressionNames = false,
        RemoveUnneededCode = false,
        ReorderScopeDeclarations = false,
        IgnorePreprocessorDefines = true,
        StripDebugStatements = false,
    };
}
