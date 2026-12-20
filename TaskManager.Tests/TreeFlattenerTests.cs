using Xunit;

namespace TaskManager.Tests;

public class TreeFlattenerTests
{
    private sealed record Node(int Id, int? Parent, string Name);

    private static List<TreeRow<Node>> Flatten(IReadOnlyList<Node> nodes, params int[] collapsed) =>
        TreeFlattener.Flatten(
            nodes,
            node => node.Id,
            node => node.Parent,
            collapsed.ToHashSet(),
            (left, right) => string.CompareOrdinal(left.Name, right.Name));

    [Fact]
    public void Builds_nested_rows_in_sorted_order()
    {
        var rows = Flatten([
            new Node(1, null, "root"),
            new Node(3, 1, "b-child"),
            new Node(2, 1, "a-child"),
            new Node(4, 2, "grandchild"),
        ]);

        Assert.Equal(["root", "a-child", "grandchild", "b-child"], rows.Select(row => row.Item.Name));
        Assert.Equal([0, 1, 2, 1], rows.Select(row => row.Depth));
        Assert.True(rows[0].HasChildren);
        Assert.False(rows[3].HasChildren);
    }

    [Fact]
    public void Two_node_parent_cycle_shows_each_node_once_and_terminates()
    {
        // PID reuse: 10's parent is 20, and 20's parent is 10.
        var rows = Flatten([
            new Node(10, 20, "explorer"),
            new Node(20, 10, "reused"),
            new Node(30, 20, "child-of-reused"),
        ]);

        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows.Select(row => row.Item.Id).Distinct().Count());
        Assert.Equal(0, rows[0].Depth);
    }

    [Fact]
    public void Three_node_cycle_is_broken_and_all_nodes_survive()
    {
        var rows = Flatten([
            new Node(1, 3, "a"),
            new Node(2, 1, "b"),
            new Node(3, 2, "c"),
        ]);

        Assert.Equal(["a", "b", "c"], rows.Select(row => row.Item.Name));
        Assert.Equal([0, 1, 2], rows.Select(row => row.Depth));
    }

    [Fact]
    public void Self_parent_and_missing_parent_become_roots()
    {
        var rows = Flatten([
            new Node(5, 5, "self"),
            new Node(6, 999, "orphan"),
        ]);

        Assert.All(rows, row => Assert.Equal(0, row.Depth));
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public void Collapsed_node_hides_descendants_but_reports_children()
    {
        var rows = Flatten(
            [
                new Node(1, null, "root"),
                new Node(2, 1, "child"),
                new Node(3, 2, "grandchild"),
            ],
            collapsed: 1);

        var root = Assert.Single(rows);
        Assert.True(root.HasChildren);
        Assert.False(root.IsExpanded);
    }

    [Fact]
    public void Collapsed_cycle_member_does_not_leak_its_subtree_as_extra_roots()
    {
        var rows = Flatten(
            [
                new Node(10, 20, "a"),
                new Node(20, 10, "b"),
                new Node(30, 20, "c"),
            ],
            collapsed: 10);

        Assert.Single(rows);
    }
}
