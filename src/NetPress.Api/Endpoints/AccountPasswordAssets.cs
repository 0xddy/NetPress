using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Api.Endpoints;

/// <summary>前台设密表单的渐进增强，经页面资源队列带 CSP nonce 输出。</summary>
internal static class AccountPasswordAssets
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var stream = typeof(AccountPasswordAssets).Assembly.GetManifestResourceStream("NetPress.Api.AccountPassword.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    internal static void Enqueue(IServiceProvider services) => services.GetService<IAssetQueue>()?.AddInlineScript(Script.Value);
}
