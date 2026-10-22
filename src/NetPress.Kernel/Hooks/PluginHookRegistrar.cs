using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Hooks;

namespace NetPress.Kernel.Hooks;

/// <summary>某个插件视角的注册器：ID 自动加插件前缀，登记记到插件名下。</summary>
internal sealed class PluginHookRegistrar(HookTableBuilder builder, PluginContext plugin, int pluginOrder) : IHookRegistrar
{
    private int _anonymous;

    public void On<TArgs>(ActionHook<TArgs> hook, ActionHandler<TArgs> handler, int priority = HookPriority.Default, string? id = null, IReadOnlyList<string>? before = null, IReadOnlyList<string>? after = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        builder.Add(new ActionRegistration<TArgs>(Describe(hook, HookKind.Action, priority, id, before, after), handler));
    }

    public void On<TArgs, THandler>(ActionHook<TArgs> hook, int priority = HookPriority.Default, string? id = null, IReadOnlyList<string>? before = null, IReadOnlyList<string>? after = null)
        where THandler : class, IActionHandler<TArgs>
    {
        On<TArgs>(
            hook,
            static (args, context) => ActivatorUtilities.GetServiceOrCreateInstance<THandler>(context.Services).HandleAsync(args, context),
            priority,
            id ?? typeof(THandler).Name,
            before,
            after);
    }

    public void Filter<TValue, TArgs>(FilterHook<TValue, TArgs> hook, FilterHandler<TValue, TArgs> handler, int priority = HookPriority.Default, string? id = null, IReadOnlyList<string>? before = null, IReadOnlyList<string>? after = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        builder.Add(new FilterRegistration<TValue, TArgs>(Describe(hook, HookKind.Filter, priority, id, before, after), handler));
    }

    public void FilterAsync<TValue, TArgs>(AsyncFilterHook<TValue, TArgs> hook, AsyncFilterHandler<TValue, TArgs> handler, int priority = HookPriority.Default, string? id = null, IReadOnlyList<string>? before = null, IReadOnlyList<string>? after = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        builder.Add(new AsyncFilterRegistration<TValue, TArgs>(Describe(hook, HookKind.AsyncFilter, priority, id, before, after), handler));
    }

    public void Takeover<TArgs, TResult>(TakeoverHook<TArgs, TResult> hook, TakeoverHandler<TArgs, TResult> handler, int priority = HookPriority.Default, string? id = null, IReadOnlyList<string>? before = null, IReadOnlyList<string>? after = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        builder.Add(new TakeoverRegistration<TArgs, TResult>(Describe(hook, HookKind.Takeover, priority, id, before, after), handler));
    }

    public void Remove(string handlerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handlerId);
        builder.Remove(handlerId, plugin.Id);
    }

    private HookHandlerInfo Describe(HookKey hook, HookKind kind, int priority, string? id, IReadOnlyList<string>? before, IReadOnlyList<string>? after)
    {
        ArgumentNullException.ThrowIfNull(hook);
        string fullId;
        if (id is null)
        {
            // 没给 ID 的处理器生成一个，带 # 以免与插件起的名字撞上；别人无法引用它
            fullId = string.Create(CultureInfo.InvariantCulture, $"{plugin.Id}.{hook}#{++_anonymous}");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(id) || id.Contains('#', StringComparison.Ordinal) || id.Any(char.IsWhiteSpace))
            {
                throw new ArgumentException("处理器 ID 不能为空，不能含空白字符或「#」", nameof(id));
            }

            fullId = $"{plugin.Id}.{id}";
        }

        return new HookHandlerInfo
        {
            Id = fullId,
            PluginId = plugin.Id,
            Hook = hook,
            Kind = kind,
            Priority = priority,
            Before = before is null ? [] : [.. before],
            After = after is null ? [] : [.. after],
            PluginOrder = pluginOrder,
            RegistrationOrder = builder.NextRegistrationOrder(),
        };
    }
}
