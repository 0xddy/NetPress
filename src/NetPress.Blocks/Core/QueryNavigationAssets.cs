using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Assets;

namespace NetPress.Blocks;

/// <summary>查询局部翻页仅在全部后代声明兼容时启用，资源随请求排队一次。</summary>
internal sealed class QueryNavigationAssets(IServiceProvider services)
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var stream = typeof(QueryNavigationAssets).Assembly.GetManifestResourceStream("NetPress.Blocks.QueryNavigation.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
    private int _enqueued;

    internal static bool Compatible(Block root, IBlockRegistry registry)
    {
        foreach (var child in root.Children)
        {
            var flag = registry.Find(child.Type)?.Supports.Interactivity;
            if (flag is not { } value || !(value.ValueKind == JsonValueKind.True ||
                value.ValueKind == JsonValueKind.Object && value.TryGetProperty("clientNavigation", out var enabled) && enabled.ValueKind == JsonValueKind.True)
                || !Compatible(child, registry))
            {
                return false;
            }
        }
        return true;
    }

    internal void Enqueue()
    {
        if (services.GetService<IAssetQueue>() is { } queue && Interlocked.Exchange(ref _enqueued, 1) == 0)
            queue.AddInlineScript(Script.Value);
    }
}
