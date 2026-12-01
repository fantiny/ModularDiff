namespace ModularDiff.Presentation.Folders;

/// <summary>
/// What one side of the folder view has selected, and how that answers input and a new row set.
/// It is the only place the selection is kept: the list draws it and forwards the gestures to it,
/// so the rules hold wherever the selection is changed from, and are tested without a window.
/// </summary>
public sealed class FolderSelection : ICollection<FolderNode>
{
    private readonly List<FolderNode> _nodes = [];

    /// <summary>The selected nodes, in the order they were selected.</summary>
    public IReadOnlyList<FolderNode> Nodes => _nodes;

    /// <summary>The node the keyboard acts on: the first that was selected.</summary>
    public FolderNode? Primary => _nodes.FirstOrDefault();

    /// <summary>Where a Shift+click or a Shift+arrow range starts. It need not be selected itself:
    /// Ctrl+clicking a selected row away makes it the anchor all the same.</summary>
    public FolderNode? Anchor { get; private set; }

    /// <summary>Raised when the selection was changed by hand — a click, a key, a call. Not when it
    /// merely followed a new row set (<see cref="Retain"/>): that change belongs to the rows, which
    /// are announced with them.</summary>
    public event EventHandler? Changed;

    /// <summary>How many changes were announced — what a listener would have been told, whether or not one is listening.</summary>
    public int Changes { get; private set; }

    public bool Contains(FolderNode node) => _nodes.Contains(node);

    /// <summary>A plain click: this row, and nothing else.</summary>
    public void Select(FolderNode node) => Replace([node], node, announce: true);

    /// <summary>Ctrl+click: a selected row is let go, any other is added; either way a range starts here.</summary>
    public void Toggle(FolderNode node)
    {
        var next = _nodes.ToList();
        if (!next.Remove(node)) next.Add(node);
        Replace(next, node, announce: true);
    }

    /// <summary>Shift+click: the rows from the anchor to this one, in the order of <paramref name="rows"/>.
    /// Without an anchor that is listed — none was ever set, or it was filtered out — it is a plain click.</summary>
    public void ExtendTo(FolderNode node, IReadOnlyList<FolderNode> rows)
    {
        int from = IndexOf(rows, Anchor), to = IndexOf(rows, node);
        if (from < 0 || to < 0) { Select(node); return; }
        Replace(Range(rows, from, to), Anchor, announce: true);
    }

    /// <summary>Replaces the selection: everything, or a range the keyboard reached.</summary>
    public void Set(IReadOnlyList<FolderNode> nodes, FolderNode? anchor) => Replace(nodes, anchor, announce: true);

    public void Clear() => Replace([], null, announce: true);

    /// <summary>Keeps what is still listed after the row set changed. When nothing is left,
    /// <paramref name="fallback"/> is selected if it is listed, else the first row; no rows at all
    /// clears the selection.</summary>
    public void Retain(IReadOnlyList<FolderNode> rows, FolderNode? fallback)
    {
        // Rows.Contains is linear. A selection kept across a large list — everything selected in a tree of
        // 100,000 files — would otherwise cost their product, seconds per keystroke, to drop what is gone.
        HashSet<FolderNode>? listed = (long)_nodes.Count * rows.Count > 1_000_000 ? new HashSet<FolderNode>(rows) : null;
        var kept = _nodes.Where(node => listed?.Contains(node) ?? rows.Contains(node)).ToList();
        if (kept.Count > 0)
        {
            Replace(kept, Anchor is { } anchor && kept.Contains(anchor) ? anchor : kept[0], announce: false);
            return;
        }
        FolderNode? next = fallback is not null && rows.Contains(fallback) ? fallback : rows.Count > 0 ? rows[0] : null;
        Replace(next is null ? [] : [next], next, announce: false);
    }

    private void Replace(IEnumerable<FolderNode> nodes, FolderNode? anchor, bool announce)
    {
        _nodes.Clear();
        _nodes.AddRange(nodes);
        Anchor = anchor;
        if (!announce) return;
        Changes++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static IEnumerable<FolderNode> Range(IReadOnlyList<FolderNode> rows, int from, int to) =>
        from <= to ? rows.Skip(from).Take(to - from + 1) : rows.Skip(to).Take(from - to + 1);

    /// <summary>By reference: two nodes are the same row only if they are the same object.</summary>
    private static int IndexOf(IReadOnlyList<FolderNode> rows, FolderNode? node)
    {
        if (node is null) return -1;
        for (int i = 0; i < rows.Count; i++) if (ReferenceEquals(rows[i], node)) return i;
        return -1;
    }

    int ICollection<FolderNode>.Count => _nodes.Count;
    bool ICollection<FolderNode>.IsReadOnly => false;
    void ICollection<FolderNode>.Add(FolderNode item)
    {
        if (!Contains(item)) Toggle(item);
    }
    bool ICollection<FolderNode>.Remove(FolderNode item)
    {
        if (!Contains(item)) return false;
        var next = _nodes.ToList();
        next.Remove(item);
        Replace(next, next.FirstOrDefault(), announce: true);
        return true;
    }
    public void CopyTo(FolderNode[] array, int arrayIndex) => _nodes.CopyTo(array, arrayIndex);
    public IEnumerator<FolderNode> GetEnumerator() => _nodes.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
