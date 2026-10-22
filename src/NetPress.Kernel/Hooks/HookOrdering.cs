using NetPress.Hooks;

namespace NetPress.Kernel.Hooks;

/// <summary>
/// 处理器排序：先按优先级（越小越早），同优先级内满足 before / after 约束，仍然并列时按插件加载顺序、再按注册顺序。
/// 实现是带优先队列的拓扑排序：约束是边，优先级与顺序是出队的键，所以显式约束总能胜过数字优先级，结果完全确定。
/// </summary>
internal static class HookOrdering
{
    public static List<HookRegistration> Sort(HookKey hook, List<HookRegistration> items, List<string> warnings)
    {
        var count = items.Count;
        var index = new Dictionary<string, int>(count, StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            index[items[i].Info.Id] = i;
        }

        var edges = new List<int>?[count];
        var indegree = new int[count];
        for (var i = 0; i < count; i++)
        {
            var info = items[i].Info;
            foreach (var target in info.Before)
            {
                if (index.TryGetValue(target, out var j))
                {
                    AddEdge(edges, indegree, i, j);
                }
                else
                {
                    warnings.Add($"钩子 {hook} 的处理器「{info.Id}」要求排在「{target}」之前，但该处理器不在此钩子上（未注册或已被移除），约束已忽略");
                }
            }

            foreach (var target in info.After)
            {
                if (index.TryGetValue(target, out var j))
                {
                    AddEdge(edges, indegree, j, i);
                }
                else
                {
                    warnings.Add($"钩子 {hook} 的处理器「{info.Id}」要求排在「{target}」之后，但该处理器不在此钩子上（未注册或已被移除），约束已忽略");
                }
            }
        }

        var queue = new PriorityQueue<int, (int Priority, int PluginOrder, int RegistrationOrder)>(count);
        for (var i = 0; i < count; i++)
        {
            if (indegree[i] == 0)
            {
                queue.Enqueue(i, Key(items[i]));
            }
        }

        var result = new List<HookRegistration>(count);
        while (queue.TryDequeue(out var i, out _))
        {
            result.Add(items[i]);
            if (edges[i] is not { } next)
            {
                continue;
            }

            foreach (var j in next)
            {
                if (--indegree[j] == 0)
                {
                    queue.Enqueue(j, Key(items[j]));
                }
            }
        }

        if (result.Count < count)
        {
            var cycle = new List<string>();
            for (var i = 0; i < count; i++)
            {
                if (indegree[i] > 0)
                {
                    cycle.Add(items[i].Info.Id);
                }
            }

            throw new HookBuildException($"钩子 {hook} 的 before / after 约束成环，涉及：{string.Join("、", cycle)}", items[index[cycle[0]]].Info.PluginId);
        }

        return result;
    }

    private static (int Priority, int PluginOrder, int RegistrationOrder) Key(HookRegistration registration) =>
        (registration.Info.Priority, registration.Info.PluginOrder, registration.Info.RegistrationOrder);

    private static void AddEdge(List<int>?[] edges, int[] indegree, int from, int to)
    {
        (edges[from] ??= []).Add(to);
        indegree[to]++;
    }
}
