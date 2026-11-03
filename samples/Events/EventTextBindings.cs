using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;

namespace NetPress.Samples.Events;

/// <summary>活动文本的可写编辑与同值只读投影；写回通过文章的常规字段保存管线。</summary>
internal static class EventTextBindings
{
    private const string Key = "binding_text";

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
                    var text = input.Arg("key") == Key ? await ValueAsync(input.Context, input.Services, input.CancellationToken).ConfigureAwait(false) : null;
                    return text is { ValueKind: JsonValueKind.String } value ? BlockBindingValue.Text(value.GetString()!) : null;
                },
                GetFields = static async input =>
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    if (!IsEvent(input.Context))
                        return [];
                    using var args = JsonDocument.Parse("""{"key":"binding_text"}""");
                    return [new()
                    {
                        Name = Key, Label = "绑定文本", Type = BlockAttributeType.Text,
                        Args = args.RootElement.Clone(), Value = await ValueAsync(input.Context, input.Services, input.CancellationToken).ConfigureAwait(false),
                    }];
                },
            });
        }
    }

    private static bool IsEvent(IReadOnlyDictionary<string, object?> context) =>
        context.TryGetValue(BlockContextKeys.Content, out var value) && value is Content content
            ? content.Type == EventsPlugin.EventType
            : context.TryGetValue(BlockContextKeys.ContentType, out var type) && type is EventsPlugin.EventType;

    private static async ValueTask<JsonElement?> ValueAsync(IReadOnlyDictionary<string, object?> context, IServiceProvider services, CancellationToken cancellationToken)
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
        return content is { Type: EventsPlugin.EventType } && content.Fields.TryGetValue(Key, out var field) && field.ValueKind == JsonValueKind.String ? field.Clone() : null;
    }
}
