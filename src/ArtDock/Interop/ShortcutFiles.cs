using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ArtDock.Interop;

/// <summary>
/// Writes Windows shortcuts — the Items page's <em>Export as shortcuts</em>.
/// </summary>
/// <remarks>
/// Through the shell's own <c>ShellLink</c> object, as anything that makes a shortcut does, so
/// the file is the one Explorer would have made. <see cref="ShellLink"/> reads them, and declares
/// only the first method of <c>IShellLinkW</c>; this one needs <c>SetPath</c>, the last, so it
/// declares the whole interface, in its order.
/// </remarks>
public static class ShortcutFiles
{
    /// <summary><c>SLDF_RUNAS_USER</c>: the shortcut asks to run as administrator.</summary>
    private const uint RunAsUser = 0x0000_2000;

    /// <summary>Writes a shortcut at <paramref name="path"/> opening <paramref name="target"/>.</summary>
    /// <exception cref="IOException">The shortcut could not be written.</exception>
    public static void Create(string path, string target, string? arguments, string? icon, bool runAsAdministrator)
    {
        object? link = null;
        try
        {
            link = new ShellLinkCoClass();
            var shellLink = (IShellLinkW)link;
            shellLink.SetPath(target);
            if (arguments is { Length: > 0 })
            {
                shellLink.SetArguments(arguments);
            }

            if (Path.GetDirectoryName(target) is { Length: > 0 } folder && Path.IsPathFullyQualified(target))
            {
                shellLink.SetWorkingDirectory(folder);
            }

            if (icon is { Length: > 0 })
            {
                shellLink.SetIconLocation(icon, 0);
            }

            if (runAsAdministrator)
            {
                var data = (IShellLinkDataList)link;
                data.GetFlags(out var flags);
                data.SetFlags(flags | RunAsUser);
            }

            ((IPersistFile)link).Save(path, true);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidCastException or ArgumentException)
        {
            throw new IOException(e.Message, e);
        }
        finally
        {
            if (link is not null)
            {
                Marshal.ReleaseComObject(link);
            }
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass
    {
    }

    /// <summary><c>IShellLinkW</c>, every method in its order; only the setters are called.</summary>
    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);

        void GetIDList(out IntPtr ppidl);

        void SetIDList(IntPtr pidl);

        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);

        void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);

        void GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);

        void GetHotkey(out short pwHotkey);

        void SetHotkey(short wHotkey);

        void GetShowCmd(out int piShowCmd);

        void SetShowCmd(int iShowCmd);

        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);

        void Resolve(IntPtr hwnd, uint fFlags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    /// <summary><c>IShellLinkDataList</c>, for the flag that asks to run as administrator.</summary>
    [ComImport]
    [Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkDataList
    {
        void AddDataBlock(IntPtr pDataBlock);

        void CopyDataBlock(uint dwSig, out IntPtr ppDataBlock);

        void RemoveDataBlock(uint dwSig);

        void GetFlags(out uint pdwFlags);

        void SetFlags(uint dwFlags);
    }

    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);

        [PreserveSig]
        int IsDirty();

        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, int dwMode);

        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
    }
}
