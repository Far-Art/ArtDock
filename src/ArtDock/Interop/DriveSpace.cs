using System.IO;

namespace ArtDock.Interop;

/// <summary>
/// Pins that open a whole drive, and how full each drive is — for the bar such a pin shows
/// under its icon, as File Explorer's This PC does.
/// </summary>
public static class DriveSpace
{
    /// <summary>
    /// How full a drive is before its bar turns red: Explorer's own mark for a drive running
    /// out of space.
    /// </summary>
    public const double LowSpaceShare = 0.9;

    /// <summary>
    /// The drive a target opens, as <c>C:\</c>, or null for anything that is not a drive's
    /// root — <c>C:</c>, <c>c:\</c> and <c>C:/</c> all count, a folder on it does not.
    /// </summary>
    public static string? RootOf(string? target)
    {
        if (target is null)
        {
            return null;
        }

        var path = target.Trim();
        return path.Length is 2 or 3
            && char.IsAsciiLetter(path[0])
            && path[1] == ':'
            && (path.Length == 2 || path[2] is '\\' or '/')
                ? $"{char.ToUpperInvariant(path[0])}:\\"
                : null;
    }

    /// <summary>
    /// How much of a drive is used, 0 to 1, or null when it cannot be read — not there, a disc
    /// drive with nothing in it, a share that does not answer.
    /// </summary>
    /// <remarks>Can take seconds for a network drive: ask it off the dock's thread.</remarks>
    public static double? UsedShare(string root)
    {
        try
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize <= 0)
            {
                return null;
            }

            return Math.Clamp(1 - ((double)drive.TotalFreeSpace / drive.TotalSize), 0, 1);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
