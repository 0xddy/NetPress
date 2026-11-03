namespace NetPress.Transfer.Wxr;

/// <summary>把互为必填的源内容分为强连通分量，先返回被引用的分量。迭代遍历避免长链耗尽调用栈。</summary>
internal static class WxrRequiredGroups
{
    internal static IEnumerable<IReadOnlyList<int>> Order(long[] ids, long[][] references)
    {
        if (ids.Length == 0)
            yield break;
        var byId = new Dictionary<long, int>();
        for (var i = 0; i < ids.Length; i++)
        {
            if (ids[i] > 0 && !byId.TryAdd(ids[i], i))
                byId[ids[i]] = -1;
        }
        var dependencies = new List<int>[ids.Length];
        var dependants = new List<int>[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            dependencies[i] = [];
            dependants[i] = [];
        }
        for (var i = 0; i < references.Length; i++)
        {
            foreach (var target in references[i])
            {
                if (!byId.TryGetValue(target, out var j) || j < 0)
                    continue;
                dependencies[i].Add(j);
                dependants[j].Add(i);
            }
        }
        var seen = new bool[ids.Length];
        var finished = new List<int>(ids.Length);
        var stack = new Stack<(int Node, bool Finish)>();
        for (var start = 0; start < ids.Length; start++)
        {
            stack.Push((start, false));
            while (stack.TryPop(out var frame))
            {
                if (frame.Finish)
                {
                    finished.Add(frame.Node);
                    continue;
                }
                if (seen[frame.Node])
                    continue;
                seen[frame.Node] = true;
                stack.Push((frame.Node, true));
                foreach (var child in dependants[frame.Node])
                    stack.Push((child, false));
            }
        }
        Array.Clear(seen);
        var pending = new Stack<int>();
        for (var i = finished.Count - 1; i >= 0; i--)
        {
            if (seen[finished[i]])
                continue;
            var group = new List<int>();
            pending.Push(finished[i]);
            while (pending.TryPop(out var node))
            {
                if (seen[node])
                    continue;
                seen[node] = true;
                group.Add(node);
                foreach (var target in dependencies[node])
                    pending.Push(target);
            }
            group.Sort();
            yield return group;
        }
    }
}
