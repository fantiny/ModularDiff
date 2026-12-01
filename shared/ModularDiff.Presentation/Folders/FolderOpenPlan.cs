namespace ModularDiff.Presentation.Folders;

/// <summary>What opening the folder view's selection comes to.</summary>
public enum FolderOpen { Nothing, ToggleFolder, Pair, OneFile }

/// <summary>
/// The rules of opening, decided away from the window so that they are tested without one
/// (WpfLogicTests). Two different files picked on the two sides are compared with each other;
/// anything else opens the one file that is picked, each side by its own path; a folder picked
/// alone — or on both sides, which is the same node — is opened or closed.
/// </summary>
/// <param name="Open">What to do.</param>
/// <param name="Left">The node to act on: the folder to toggle, the file to open by path, or the
/// left file of a pair.</param>
/// <param name="Right">The right file of a pair.</param>
public sealed record FolderOpenPlan(FolderOpen Open, FolderNode? Left, FolderNode? Right)
{
    /// <summary>The plan when there is nothing to open.</summary>
    public static FolderOpenPlan None { get; } = new(FolderOpen.Nothing, null, null);

    public static FolderOpenPlan For(FolderNode? left, FolderNode? right)
    {
        if (left is { IsDirectory: true } && (right is null || ReferenceEquals(left, right)))
            return new(FolderOpen.ToggleFolder, left, null);
        if (IsCrossPair(left, right))
            return new(FolderOpen.Pair, left, right);
        FolderNode? file = left is { IsDirectory: false } ? left : right is { IsDirectory: false } ? right : null;
        return file is null ? None : new(FolderOpen.OneFile, file, null);
    }

    /// <summary>Two different files, one picked on each side, where the left one exists on the left
    /// and the right one on the right: they are compared with each other, not each by its own path.
    /// The status line names them as the pair it will compare.</summary>
    public static bool IsCrossPair(FolderNode? left, FolderNode? right) =>
        left is { IsDirectory: false } && right is { IsDirectory: false }
        && left.LeftExists && right.RightExists
        && !string.Equals(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase);
}
