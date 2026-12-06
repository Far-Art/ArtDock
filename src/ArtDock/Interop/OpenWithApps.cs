using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using ArtDock.Services;

namespace ArtDock.Interop;

/// <summary>
/// One app Windows offers to open a type of file with, as its <em>Open with</em> list has it.
/// </summary>
/// <param name="Name">The app's name, as the list shows it.</param>
/// <param name="Program">
/// What the list knows the app by: the program's full path, or, for a Store app with no program
/// of its own, its name again — <c>Photo Viewer</c>.
/// </param>
/// <param name="IconLocation">Where its icon is: <c>file,index</c>, or a Store app's <c>@{…}</c> resource; null for none.</param>
/// <param name="IsRecommended">Whether Windows recommends it for the type, as the list's first part.</param>
/// <param name="IsDefault">Whether it is the one Windows opens the type with.</param>
public sealed record OpenWithChoice(
    string Name, string Program, string? IconLocation, bool IsRecommended, bool IsDefault)
{
    /// <summary>The app as a pin keeps it.</summary>
    public OpenWithApp ToApp() => new() { Name = Name, Program = Program };
}

/// <summary>
/// Opens a file with an app of the user's choosing — one of the apps Windows' <em>Open with</em>
/// list offers for its type, or any program — as Explorer's <em>Open with</em> menu does.
/// </summary>
/// <remarks>
/// <para>
/// The list is the shell's own (<c>SHAssocEnumHandlers</c>), and an app on it is started the way
/// Explorer starts it, through the handler, which carries the file to a Store app as much as to a
/// program. Read here on 2026-12-05: a program is known by its path —
/// <c>C:\Program Files\Notepad++\notepad++.exe</c> — and so, mostly, is a Store app, inside its
/// package's folder; but Photos and Media Player, which have no program of their own, by their
/// names, <c>Photo Viewer</c> and <c>Media Player</c>. A Store app's folder is named for its
/// version (<c>Microsoft.WindowsNotepad_11.2609.11.0_x64__8wekyb3d8bbwe</c>), so an app kept by
/// its path is found again after an update by its name and its program's file name together
/// (<see cref="Matches"/>).
/// </para>
/// <para>
/// The list's order is not the default first — for <c>.jpg</c> here, Snipping Tool, Paint, then
/// Photos, the default. The default is the one whose program or name is what the association
/// says (<see cref="IsDefaultFor"/>).
/// </para>
/// <para>
/// A program picked from disk that the list does not have is started with the file as its
/// argument, in the file's folder.
/// </para>
/// </remarks>
public static class OpenWithApps
{
    /// <summary>The lists read, by extension; forgotten with the associations (<see cref="Forget"/>).</summary>
    private static readonly ConcurrentDictionary<string, IReadOnlyList<OpenWithChoice>> Lists =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The icons read, by where they are.</summary>
    private static readonly ConcurrentDictionary<string, ImageSource?> Icons =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The side the icons are read at, in pixels: twice the picker's, for a display at 200%.</summary>
    public const int IconPixels = 64;

    /// <summary>
    /// The apps Windows offers for a type of file: the default first, then the rest it recommends,
    /// then the others, each in the list's own order. Empty for a type with none, or no extension.
    /// </summary>
    /// <param name="extension">The extension, with its dot: <c>.pdf</c>.</param>
    public static IReadOnlyList<OpenWithChoice> For(string? extension) =>
        extension is { Length: > 1 } && extension[0] == '.'
            ? Lists.GetOrAdd(extension, Read)
            : [];

    /// <summary>The app Windows opens a type of file with, or null when it has none on its list.</summary>
    public static OpenWithChoice? DefaultFor(string? extension) =>
        For(extension) is [{ IsDefault: true } first, ..] ? first : null;

    /// <summary>Forgets what was read, once Windows' associations have changed.</summary>
    public static void Forget()
    {
        Lists.Clear();
        Icons.Clear();
    }

    /// <summary>
    /// Whether an app a pin keeps is one on Windows' list, given as the list has it: the same
    /// program — or, for one kept by its path, the same name with a program of the same file name,
    /// which is a Store app after an update has moved it to a new folder.
    /// </summary>
    public static bool Matches(OpenWithApp app, string name, string program)
    {
        if (string.Equals(app.Program, program, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return app.Name.Length > 0
            && string.Equals(app.Name, name, StringComparison.OrdinalIgnoreCase)
            && Path.IsPathFullyQualified(app.Program)
            && Path.IsPathFullyQualified(program)
            && string.Equals(Path.GetFileName(app.Program), Path.GetFileName(program), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether an app on the list is the one the association names: by its program, or by the
    /// name the association gives it, which is how a Store app with no program is known.
    /// </summary>
    /// <param name="defaultProgram">The program the association names, or null for none.</param>
    /// <param name="defaultName">The name the association gives the app, or null for none.</param>
    public static bool IsDefaultFor(string name, string program, string? defaultProgram, string? defaultName) =>
        (defaultProgram is { Length: > 0 } && string.Equals(program, defaultProgram, StringComparison.OrdinalIgnoreCase))
        || (defaultName is { Length: > 0 } && string.Equals(name, defaultName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The apps the item editor starts a file's list with: those the pin keeps, or, keeping none,
    /// the app Windows opens the type with — there from the start, for others to be added beside
    /// and for it to be taken off. Empty only when Windows has no app for the type.
    /// </summary>
    public static List<OpenWithApp> StartingList(IEnumerable<OpenWithApp>? kept, OpenWithChoice? windowsDefault)
    {
        var apps = OpenWithApp.Tidy(kept) ?? [];
        if (apps.Count == 0 && windowsDefault is not null)
        {
            // Windows' own as it is set at the time, not the app it is set to now.
            apps.Add(OpenWithApp.WindowsDefault());
        }

        return apps;
    }

    /// <summary>
    /// The apps as a pin keeps them (<see cref="OpenWithApp.Tidy"/>) — and none, for a list of
    /// only Windows' own, or only the app Windows opens the type with: that is a file opening as
    /// Windows opens it, and kept as none it follows Windows when its default changes.
    /// </summary>
    public static List<OpenWithApp>? ToKeep(IEnumerable<OpenWithApp>? apps, OpenWithChoice? windowsDefault)
    {
        var kept = OpenWithApp.Tidy(apps);
        return kept is [var only]
            && (only.Default || (windowsDefault is not null && Matches(only, windowsDefault.Name, windowsDefault.Program)))
                ? null
                : kept;
    }

    /// <summary>
    /// An app as it stands now: itself, or, for Windows' own (<see cref="OpenWithApp.Default"/>),
    /// the app Windows opens <paramref name="extension"/> with at this moment, named and known as
    /// that app is, still marked Windows' own — or null where Windows has none for it.
    /// </summary>
    public static OpenWithApp? Resolve(OpenWithApp app, string? extension) =>
        app.Default ? Resolve(app, DefaultFor(extension)) : app;

    /// <summary>The same, given the app Windows opens the type with, or null for none.</summary>
    public static OpenWithApp? Resolve(OpenWithApp app, OpenWithChoice? windowsDefault) =>
        !app.Default ? app
        : windowsDefault is not null ? new OpenWithApp { Name = windowsDefault.Name, Program = windowsDefault.Program, Default = true }
        : null;

    /// <summary>
    /// The apps a file is offered, as they stand now: each resolved (<see cref="Resolve"/>), and
    /// once — an app chosen by name that Windows has since made its default is Windows' own,
    /// where that is chosen too, rather than standing beside it as a second of the same.
    /// </summary>
    public static IReadOnlyList<OpenWithApp> Effective(IEnumerable<OpenWithApp> apps, string? extension) =>
        Effective(apps, apps.Any(app => app.Default) ? DefaultFor(extension) : null);

    /// <summary>The same, given the app Windows opens the type with, or null for none.</summary>
    public static IReadOnlyList<OpenWithApp> Effective(IEnumerable<OpenWithApp> apps, OpenWithChoice? windowsDefault)
    {
        var resolved = apps.Select(app => Resolve(app, windowsDefault)).OfType<OpenWithApp>().ToList();
        var windows = resolved.FirstOrDefault(app => app.Default);
        var shown = new List<OpenWithApp>();
        foreach (var app in resolved)
        {
            if (!app.Default && windows is not null && Matches(app, windows.Name, windows.Program))
            {
                continue;
            }

            if (shown.Any(earlier => string.Equals(earlier.Program, app.Program, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            shown.Add(app);
        }

        return shown;
    }

    /// <summary>
    /// The choice on a type's list an app a pin keeps stands for, or null when the list has none —
    /// a program picked from disk, or an app gone.
    /// </summary>
    public static OpenWithChoice? Find(string? extension, OpenWithApp app) =>
        For(extension).FirstOrDefault(choice => Matches(app, choice.Name, choice.Program));

    /// <summary>
    /// An app for a program picked from disk: named by its own description, as Windows names a
    /// program it has not been told the name of, failing that by its file name.
    /// </summary>
    public static OpenWithApp FromProgram(string program)
    {
        string? description = null;
        try
        {
            description = FileVersionInfo.GetVersionInfo(program).FileDescription?.Trim();
        }
        catch (Exception e) when (e is FileNotFoundException or ArgumentException or IOException)
        {
            // Named by its file, below.
        }

        return new OpenWithApp
        {
            Name = description is { Length: > 0 } ? description : Path.GetFileNameWithoutExtension(program),
            Program = program
        };
    }

    /// <summary>
    /// The icon of an app a pin keeps, read once: the list's for it, where the list has it, and
    /// the program's own otherwise. Null when there is none to be had.
    /// </summary>
    public static ImageSource? IconOf(OpenWithApp app, string? extension)
    {
        if (app.Default && string.IsNullOrEmpty(app.Program))
        {
            // Windows' own, not yet resolved: the icon of the app it is now.
            return Resolve(app, extension) is { Program.Length: > 0 } now ? IconOf(now, extension) : null;
        }

        var location = Find(extension, app)?.IconLocation;
        var key = location ?? app.Program;
        return Icons.GetOrAdd(key, _ => ReadIcon(location, app.Program));
    }

    /// <summary>The icon of an app on a type's list, read once.</summary>
    public static ImageSource? IconOf(OpenWithChoice choice) =>
        Icons.GetOrAdd(choice.IconLocation ?? choice.Program, _ => ReadIcon(choice.IconLocation, choice.Program));

    /// <summary>
    /// Opens <paramref name="file"/> with <paramref name="app"/>: through Windows' list where the
    /// app is on it, and as a program given the file otherwise.
    /// </summary>
    /// <returns>True when the app was asked to open it; false when it could not be started.</returns>
    public static bool Open(string file, OpenWithApp app)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            return false;
        }

        // Windows' own: the file opened as Explorer opens it, by whichever app Windows has now.
        if (app.Default)
        {
            return OpenAsWindowsWould(file);
        }

        if (string.IsNullOrWhiteSpace(app.Program))
        {
            return false;
        }

        if (InvokeHandler(file, app))
        {
            return true;
        }

        // Not on the list: a program picked from disk, started as Explorer starts one with a file
        // dropped on it.
        if (!Path.IsPathFullyQualified(app.Program) || !File.Exists(app.Program))
        {
            return false;
        }

        try
        {
            var start = new ProcessStartInfo
            {
                FileName = app.Program,
                Arguments = $"\"{file}\"",
                UseShellExecute = true
            };

            if (Path.GetDirectoryName(file) is { Length: > 0 } folder && Directory.Exists(folder))
            {
                start.WorkingDirectory = folder;
            }

            Process.Start(start);
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            // Not there, or Windows was told no.
            return false;
        }
    }

    /// <summary>Opens a file as Explorer would, with the app Windows opens its type with.</summary>
    private static bool OpenAsWindowsWould(string file)
    {
        try
        {
            var start = new ProcessStartInfo { FileName = file, UseShellExecute = true };
            if (Path.GetDirectoryName(file) is { Length: > 0 } folder && Directory.Exists(folder))
            {
                start.WorkingDirectory = folder;
            }

            Process.Start(start);
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Shows Windows' own <em>Open with</em> dialog for a file — every app it knows of, and
    /// <em>Always use this app</em> — and opens the file with what is chosen there.
    /// </summary>
    public static bool ShowWindowsDialog(string file, nint owner)
    {
        var info = new OpenAsInfo { File = file, Flags = OaifExec | OaifAllowRegistration };
        return SHOpenWithDialog(owner, ref info) == 0;
    }

    private static IReadOnlyList<OpenWithChoice> Read(string extension)
    {
        var defaultProgram = Query(extension, AssocStrExecutable);
        var defaultName = Query(extension, AssocStrFriendlyAppName);

        var found = new List<OpenWithChoice>();
        IEnumAssocHandlers? handlers = null;
        try
        {
            if (SHAssocEnumHandlers(extension, AssocFilterNone, out handlers) != 0 || handlers is null)
            {
                return [];
            }

            var one = new IAssocHandler[1];
            while (handlers.Next(1, one, out var fetched) == 0 && fetched == 1)
            {
                var handler = one[0];
                try
                {
                    handler.GetName(out var program);
                    handler.GetUIName(out var name);
                    string? icon = null;
                    try
                    {
                        handler.GetIconLocation(out var path, out var index);
                        icon = path is not { Length: > 0 } ? null
                            : path.StartsWith('@') ? path
                            : $"{path},{index}";
                    }
                    catch (COMException)
                    {
                        // No icon of its own: the program's, when one is read.
                    }

                    if (program is { Length: > 0 } && name is { Length: > 0 })
                    {
                        found.Add(new OpenWithChoice(
                            name,
                            program,
                            icon,
                            handler.IsRecommended() == 0,
                            IsDefaultFor(name, program, defaultProgram, defaultName)));
                    }
                }
                catch (COMException)
                {
                    // One the shell cannot describe is left off, as Explorer leaves it off.
                }
                finally
                {
                    Marshal.ReleaseComObject(handler);
                }
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return [];
        }
        finally
        {
            if (handlers is not null)
            {
                Marshal.ReleaseComObject(handlers);
            }
        }

        // The default once, should the list name two apps the association matches.
        var defaultSeen = false;
        for (var i = 0; i < found.Count; i++)
        {
            if (found[i].IsDefault)
            {
                if (defaultSeen)
                {
                    found[i] = found[i] with { IsDefault = false };
                }

                defaultSeen = true;
            }
        }

        return
        [
            .. found.Where(choice => choice.IsDefault),
            .. found.Where(choice => !choice.IsDefault && choice.IsRecommended),
            .. found.Where(choice => !choice.IsDefault && !choice.IsRecommended)
        ];
    }

    /// <summary>Starts the handler on Windows' list for the app, given the file; false when the list has none.</summary>
    private static bool InvokeHandler(string file, OpenWithApp app)
    {
        IEnumAssocHandlers? handlers = null;
        IShellItem? item = null;
        try
        {
            if (SHAssocEnumHandlers(Path.GetExtension(file), AssocFilterNone, out handlers) != 0 || handlers is null)
            {
                return false;
            }

            var one = new IAssocHandler[1];
            while (handlers.Next(1, one, out var fetched) == 0 && fetched == 1)
            {
                var handler = one[0];
                try
                {
                    handler.GetName(out var program);
                    handler.GetUIName(out var name);
                    if (!Matches(app, name ?? string.Empty, program ?? string.Empty))
                    {
                        continue;
                    }

                    SHCreateItemFromParsingName(file, 0, typeof(IShellItem).GUID, out item);
                    item.BindToHandler(0, BhidDataObject, IidDataObject, out var data);
                    try
                    {
                        handler.Invoke(data);
                    }
                    finally
                    {
                        Marshal.Release(data);
                    }

                    return true;
                }
                finally
                {
                    Marshal.ReleaseComObject(handler);
                }
            }

            return false;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException
            or UnauthorizedAccessException or FileNotFoundException)
        {
            return false;
        }
        finally
        {
            if (item is not null)
            {
                Marshal.ReleaseComObject(item);
            }

            if (handlers is not null)
            {
                Marshal.ReleaseComObject(handlers);
            }
        }
    }

    /// <summary>
    /// Reads an icon: a Store app's <c>@{…}</c> resource, which names a picture in its package;
    /// a <c>file,index</c>; or, failing those, the program's own.
    /// </summary>
    private static ImageSource? ReadIcon(string? location, string program)
    {
        if (location is { Length: > 0 } && location.StartsWith('@'))
        {
            var resolved = new StringBuilder(1024);
            if (SHLoadIndirectString(location, resolved, resolved.Capacity, 0) == 0
                && resolved.ToString() is { Length: > 0 } picture
                && File.Exists(picture)
                && PinnedAppsService.LoadImageFile(picture) is { } image)
            {
                return image;
            }
        }
        else if (location is { Length: > 0 } && ShellIcons.LoadFromLocation(location, IconPixels) is { } icon)
        {
            return icon;
        }

        return Path.IsPathFullyQualified(program) && File.Exists(program)
            ? ShellIcons.Load(program, IconPixels)
            : null;
    }

    private static string? Query(string extension, int what)
    {
        var length = 1024u;
        var buffer = new StringBuilder((int)length);
        return AssocQueryString(0, what, extension, null, buffer, ref length) == 0 && buffer.Length > 0
            ? buffer.ToString()
            : null;
    }

    private const int AssocStrExecutable = 2;
    private const int AssocStrFriendlyAppName = 4;

    /// <summary>ASSOC_FILTER_NONE: every app on the list, recommended or not.</summary>
    private const int AssocFilterNone = 0;

    /// <summary>OAIF_ALLOW_REGISTRATION: the dialog's <em>Always use this app</em> box.</summary>
    private const int OaifAllowRegistration = 0x1;

    /// <summary>OAIF_EXEC: the file is opened with the app chosen.</summary>
    private const int OaifExec = 0x4;

    /// <summary>BHID_DataObject: an item as the data a handler is given.</summary>
    private static readonly Guid BhidDataObject = new("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4");

    /// <summary>IID_IDataObject.</summary>
    private static readonly Guid IidDataObject = new("0000010e-0000-0000-c000-000000000046");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string File;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? Class;

        public int Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHOpenWithDialog(nint hwndParent, ref OpenAsInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHAssocEnumHandlers(
        string extension, int filter, [MarshalAs(UnmanagedType.Interface)] out IEnumAssocHandlers? handlers);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int capacity, nint reserved);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW")]
    private static extern int AssocQueryString(
        int flags, int str, string assoc, string? extra, StringBuilder output, ref uint length);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path,
        nint bindContext,
        in Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport]
    [Guid("973810ae-9599-4b88-9e4d-6ee98c9552da")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumAssocHandlers
    {
        [PreserveSig]
        int Next(
            int count,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IAssocHandler[] handlers,
            out int fetched);
    }

    [ComImport]
    [Guid("f04061ac-1659-4a3f-a954-775aa57fc083")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAssocHandler
    {
        void GetName([MarshalAs(UnmanagedType.LPWStr)] out string name);

        void GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string name);

        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] out string path, out int index);

        [PreserveSig]
        int IsRecommended();

        void MakeDefault([MarshalAs(UnmanagedType.LPWStr)] string description);

        void Invoke(nint dataObject);

        void CreateInvoker(nint dataObject, out nint invoker);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint bindContext, in Guid handler, in Guid riid, out nint result);

        void GetParent(out IShellItem parent);

        void GetDisplayName(uint form, out nint name);

        void GetAttributes(uint mask, out uint attributes);

        void Compare(IShellItem other, uint hint, out int order);
    }
}
