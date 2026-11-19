using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;

namespace NetPress.Samples.Events;

/// <summary>活动文本的可写编辑与同值只读投影；写回通过文章的常规字段保存管线。</summary>
internal static class EventTextBindings
{
    private static readonly (string Key, string Label)[] Fields = [("binding_text", "绑定文本"), ("binding_url", "绑定图片地址"), ("binding_alt", "绑定替代文本")];

    internal static void Register(IShellBuilder shell)
    {
        foreach (var readOnly in new[] { false, true })
        {
            shell.Bindings.Add(new BlockBindingSource
            {
                Name = readOnly ? "netpress.samples.events/text-readonly" : "netpress.samples.events/text",
                Label = readOnly ? "活动文本（只读）" : "活动文本",
                Editor = readOnly ? "binding-text-readonly.js" : "binding-text.js",
                UsesContext = [BlockContextKeys.Content, BlockContextKeys.ContentId, BlockContextKeys.ContentType],
                GetValue = static async input =>
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    var key = input.Arg("key");
                    var text = Fields.Any(field => field.Key == key) ? await ValueAsync(key!, input.Context, input.Services, input.CancellationToken).ConfigureAwait(false) : null;
                    return text is { ValueKind: JsonValueKind.String } value ? BlockBindingValue.Text(value.GetString()!) : null;
                },
                GetFields = static async input =>
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    if (!IsEvent(input.Context))
                        return [];
                    var result = new List<BlockBindingField>();
                    foreach (var (key, label) in Fields)
                    {
                        using var args = JsonDocument.Parse($$"""{"key":"{{key}}"}""");
                        result.Add(new()
                        {
                            Name = key,
                            Label = label,
                            Type = BlockAttributeType.Text,
                            Args = args.RootElement.Clone(),
                            Value = await ValueAsync(key, input.Context, input.Services, input.CancellationToken).ConfigureAwait(false),
                        });
                    }
                    return result;
                },
            });
        }
    }

    private static bool IsEvent(IReadOnlyDictionary<string, object?> context) =>
        context.TryGetValue(BlockContextKeys.Content, out var value) && value is Content content
            ? content.Type == EventsPlugin.EventType
            : context.TryGetValue(BlockContextKeys.ContentType, out var type) && type is EventsPlugin.EventType;

    private static async ValueTask<JsonElement?> ValueAsync(string key, IReadOnlyDictionary<string, object?> context, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (!IsEvent(context))
            return null;
        var content = context.TryGetValue(BlockContextKeys.Content, out var current) ? current as Content : null;
        // 前台通常只提供当前文章的 ID/类型；预览提供的草稿快照优先，不能改从绑定参数读取其它文章。
        if (content is null && context.TryGetValue(BlockContextKeys.ContentId, out var reference))
        {
            var id = reference switch { long number => number, int number => number, _ => 0 };
            if (id > 0)
                content = await services.GetRequiredService<IContentStore>().GetAsync(id, cancellationToken).ConfigureAwait(false);
        }
        return content is { Type: EventsPlugin.EventType } && content.Fields.TryGetValue(key, out var field) && field.ValueKind == JsonValueKind.String ? field.Clone() : null;
    }
}
