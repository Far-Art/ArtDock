namespace ArtDock.Dock;

/// <summary>
/// How a file on the dock shows its type, chosen item by item in the item editor. An item that
/// has none chosen shows <see cref="Icon"/> when apps are chosen for it to open with or on a
/// thumbnail, and <see cref="Badge"/> on a file shown by its icon — see <c>PinnedAppsService.LoadIcon</c>.
/// </summary>
/// <remarks>The order is the editor's list, top to bottom.</remarks>
public enum FileTypeMark
{
    /// <summary>Nothing: the file's picture alone.</summary>
    Hidden,

    /// <summary>
    /// What opens it, hanging off the item's bottom-right corner: the icons of the apps chosen for
    /// it to open with (<see cref="DockItem.OpenWithIcons"/>), or, with none chosen, the type's icon
    /// (<see cref="DockItem.TypeIcon"/>) — the app Windows opens it with. <em>App</em> or
    /// <em>Apps</em> in the item editor.
    /// </summary>
    Icon,

    /// <summary>The extension in a pill, where the type's icon would hang — "PDF" (<see cref="DockItem.TypeLabel"/>).</summary>
    Badge
}

/// <summary>Reading a <see cref="FileTypeMark"/> from the settings file, where it is kept by name.</summary>
public static class FileTypeMarks
{
    /// <summary>The mark a stored name means, or null — the item's own — for none or one not known.</summary>
    public static FileTypeMark? Parse(string? stored) =>
        Enum.TryParse<FileTypeMark>(stored, ignoreCase: true, out var mark) && Enum.IsDefined(mark) ? mark : null;
}
