namespace NetPress.Contents;

/// <summary>内容与术语共享的有界父链遍历，不把环、自身或缺失边伪装为完整路径。</summary>
internal static class AncestorTraversal
{
    internal const int MaximumDepth = 256;

    internal static (List<long> Ids, bool IsComplete) Read(long start, IReadOnlyDictionary<long, long?> parents)
    {
        var visited = new HashSet<long>();
        var chain = new List<long>();
        var next = start;
        var complete = false;
        while (visited.Add(next) && parents.TryGetValue(next, out var parent))
        {
            if (next != start)
            {
                if (chain.Count == MaximumDepth)
                    break;
                chain.Add(next);
            }
            if (parent is null or 0)
            {
                complete = true;
                break;
            }
            next = parent.Value;
        }
        return (chain, complete);
    }
}
