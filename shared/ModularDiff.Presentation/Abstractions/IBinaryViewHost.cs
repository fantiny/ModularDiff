namespace ModularDiff.Presentation.Abstractions;

/// <summary>
/// The two binary surfaces of a file tab — the hex dump and the side-by-side picture — as a view
/// model drives them. Loading bytes and images, and the unsaved byte edits of the hex pane, belong
/// to the view that shows them; this is what it can do for the view model.
/// </summary>
public interface IBinaryViewHost
{
    /// <summary>Whether the hex pane holds edits that were not saved to the file.</summary>
    bool IsHexDirty { get; }

    /// <summary>How many bytes the hex pane shows on its longer side (none when it is empty).</summary>
    long HexLength { get; }

    /// <summary>Writes the hex pane's edits to the file; false when that failed.</summary>
    bool SaveHex();

    /// <summary>Drops the hex pane's unsaved edits.</summary>
    void DiscardHexEdits();

    /// <summary>Shows the pair as a hex dump with the differing byte segments marked; the left file is
    /// the one that can be edited. Fails with the reason when a file cannot be read, and with
    /// <see cref="OperationCanceledException"/> when cancelled.</summary>
    Task ShowHexAsync(string leftPath, string rightPath, IReadOnlyList<(long Offset, long Length)> differences, CancellationToken token);

    /// <summary>Shows the pair as two pictures, with differing pixels marked when <paramref name="markDifferences"/>
    /// is set; fails with the reason when an image cannot be read.</summary>
    Task ShowPictureAsync(string leftPath, string rightPath, bool markDifferences);

    /// <summary>Hides both binary panes (the tab shows text or the empty state).</summary>
    void HideBinary();

    /// <summary>Shows a binary pane again as it is — it still holds the tab's bytes or images, which
    /// is how unsaved hex edits survive a tab switch.</summary>
    void ShowBinaryPane(bool picture);
}

/// <summary>Files dragged onto the window, and whether the pointer was on its left half.</summary>
public sealed record FileDrop(string[] Paths, bool OnLeftHalf);

/// <summary>A side of the comparison, as the view models name it.</summary>
public enum EditSide { Left, Right }

/// <summary>Where the view should put a pane's caret.</summary>
/// <param name="Side">The pane.</param>
/// <param name="Offset">The character offset in that side's text.</param>
/// <param name="Extend">Extends the selection from its anchor instead of collapsing it.</param>
/// <param name="Focus">Gives the pane the keyboard focus first.</param>
public sealed record CaretRequest(EditSide Side, int Offset, bool Extend, bool Focus);
