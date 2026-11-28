using System.IO;
using System.Runtime.InteropServices;

namespace ArtDock.Interop;

/// <summary>
/// The shell's folder of every app the Start menu lists — <c>shell:AppsFolder</c> — and what it
/// says of one.
/// </summary>
/// <remarks>
/// <para>
/// An app there is named by its app ID (<see cref="AppIds"/>), and has no path: measured on
/// 2026-11-28 by asking the folder for the data object it would drag, an app offers a
/// <c>Shell IDList Array</c> and nothing else, and a link as the only effect. Its parsing name is
/// the app ID alone — <c>Microsoft.WindowsCalculator_8wekyb3d8bbwe!App</c> for a Store app,
/// <c>Chrome</c> or <c>{6D809377-…}\JetBrains\…\rider64.exe</c> for a desktop program, the
/// second kind made up by Windows from the program's path where its shortcut names no ID.
/// </para>
/// <para>
/// A desktop program's entry stands for a shortcut in the Start menu's folders, and says what
/// that shortcut opens (<see cref="LinkTarget"/>) though not where the shortcut is. A Store app's
/// says nothing of the kind: it opens by its ID and nothing else.
/// </para>
/// </remarks>
public static class AppsFolder
{
    /// <summary>What comes before an app's ID in the name the shell parses to it.</summary>
    public const string Prefix = @"shell:AppsFolder\";

    /// <summary><c>PKEY_Link_TargetParsingPath</c>: what a shortcut opens, as the shell parses it.</summary>
    private static readonly AppIds.PropertyKey LinkTargetParsingPath =
        new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);

    /// <summary>The name the shell parses to the app with this ID.</summary>
    public static string NameOf(string appId) => Prefix + appId;

    /// <summary>The app ID in a name made by <see cref="NameOf"/>, or null for any other name.</summary>
    public static string? AppIdOf(string? name) =>
        name is not null
        && name.Length > Prefix.Length
        && name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            ? name[Prefix.Length..]
            : null;

    /// <summary>
    /// Whether an item with no path could be an app here, by its parsing name: not a place rooted
    /// in the namespace by a CLSID, and not something inside a file, which is named after the
    /// file's path.
    /// </summary>
    /// <remarks>
    /// Could be, not is: anything else the shell names without a path passes too, and is turned
    /// away when the folder is asked for it (<see cref="DisplayName"/>).
    /// </remarks>
    public static bool CouldBeAppId(string? parsingName) =>
        parsingName is { Length: > 0 }
        && !ShellIdList.IsPlace(parsingName)
        && !Path.IsPathRooted(parsingName);

    /// <summary>The name Start shows an app under, or null when there is no app with this ID.</summary>
    public static string? DisplayName(string appId) => ShellNames.DisplayName(NameOf(appId));

    /// <summary>
    /// What a desktop program's entry opens: a program's path, or a place's <c>::{CLSID}</c> —
    /// Control Panel's, File Explorer's. Null for a Store app, which has nothing of the kind, and
    /// for an ID the folder does not have.
    /// </summary>
    public static string? LinkTarget(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            return null;
        }

        AppIds.IPropertyStore? store = null;
        try
        {
            var id = typeof(AppIds.IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(NameOf(appId), 0, GpsDefault, ref id, out store) != 0
                || store is null)
            {
                return null;
            }

            return AppIds.Read(store, LinkTargetParsingPath);
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException
            or InvalidCastException or ArgumentException)
        {
            // As for ShellNames: the shell's HRESULTs arrive as whichever exception the runtime
            // maps them to, and no answer is an answer here.
            return null;
        }
        finally
        {
            if (store is not null)
            {
                Marshal.ReleaseComObject(store);
            }
        }
    }

    /// <summary><c>GPS_DEFAULT</c>: the item's properties, read-only.</summary>
    private const int GpsDefault = 0;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        nint pbc,
        int flags,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out AppIds.IPropertyStore? store);
}
