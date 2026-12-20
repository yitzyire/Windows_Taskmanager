namespace TaskManager;

internal readonly record struct TreeRow<T>(T Item, int Depth, bool HasChildren, bool IsExpanded);

/// <summary>
/// Turns parent/child records into display rows. It is safe against parent cycles: Windows reuses
/// PIDs, so a "parent" can turn out to be a descendant. Any node not reachable from a natural root
/// is promoted to a root instead of disappearing or looping forever.
/// </summary>
internal static class TreeFlattener
{
    public static List<TreeRow<T>> Flatten<T, TKey>(
        IReadOnlyList<T> items,
        Func<T, TKey> keyOf,
        Func<T, TKey?> parentKeyOf,
        ISet<TKey> collapsedKeys,
        Comparison<T> compare)
        where TKey : struct
    {
        var keys = new HashSet<TKey>();
        foreach (var item in items)
        {
            keys.Add(keyOf(item));
        }

        var childrenByParent = new Dictionary<TKey, List<T>>();
        var roots = new List<T>();
        foreach (var item in items)
        {
            var key = keyOf(item);
            var parentKey = parentKeyOf(item);
            if (parentKey is null || EqualityComparer<TKey>.Default.Equals(parentKey.Value, key) || !keys.Contains(parentKey.Value))
            {
                roots.Add(item);
                continue;
            }

            if (!childrenByParent.TryGetValue(parentKey.Value, out var children))
            {
                children = [];
                childrenByParent[parentKey.Value] = children;
            }

            children.Add(item);
        }

        roots.Sort(compare);
        foreach (var children in childrenByParent.Values)
        {
            children.Sort(compare);
        }

        var rows = new List<TreeRow<T>>(items.Count);
        var reached = new HashSet<TKey>();
        foreach (var root in roots)
        {
            Visit(root, 0, visible: true);
        }

        // Whatever is left sits on a parent cycle. Break each cycle at its first member in sort order.
        if (reached.Count < keys.Count)
        {
            var orphaned = items.Where(item => !reached.Contains(keyOf(item))).ToList();
            orphaned.Sort(compare);
            foreach (var item in orphaned)
            {
                if (!reached.Contains(keyOf(item)))
                {
                    Visit(item, 0, visible: true);
                }
            }
        }

        return rows;

        void Visit(T item, int depth, bool visible)
        {
            var key = keyOf(item);
            if (!reached.Add(key))
            {
                return;
            }

            childrenByParent.TryGetValue(key, out var children);
            var unvisitedChildren = children?.Where(child => !reached.Contains(keyOf(child))).ToList() ?? [];
            var hasChildren = unvisitedChildren.Count > 0;
            var isExpanded = hasChildren && !collapsedKeys.Contains(key);
            if (visible)
            {
                rows.Add(new TreeRow<T>(item, depth, hasChildren, isExpanded));
            }

            foreach (var child in unvisitedChildren)
            {
                // Collapsed subtrees are still walked (but not emitted) so they count as reached.
                Visit(child, depth + 1, visible && isExpanded);
            }
        }
    }
}
