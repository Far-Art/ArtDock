using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ArtDock.Services;

/// <summary>What a report sent from the feedback dialog is about.</summary>
public enum FeedbackKind
{
    Bug,
    Feature,
    Message
}

/// <summary>
/// A report from the feedback dialog, and the address of the GitHub issue it opens.
/// </summary>
/// <remarks>
/// <para>
/// The dock sends nothing itself. It opens a new issue in the browser, filled in, and the user
/// posts it there or does not. An installed dock cannot carry a token (see the project file's
/// <c>ArtDockReleasesRepository</c>), and an address it opens needs none: the browser is
/// already signed in to GitHub, or asks.
/// </para>
/// <para>
/// The issue forms in the repository (<c>tools/issue-templates</c>) have the fields this fills
/// by id — <c>description</c>, <c>system</c> and, for a bug, <c>crash</c> — which GitHub
/// fills from the address's query. The forms give each kind its label, which an address
/// cannot do for anyone without triage rights on the repository.
/// </para>
/// <para>
/// In English whatever the dock's language: it is read by whoever looks after the dock, and
/// the details are names and numbers rather than prose.
/// </para>
/// </remarks>
public static class FeedbackReport
{
    /// <summary>
    /// The longest address opened. GitHub refuses one much past 8 KB, and a browser handing it
    /// over can be shorter still; what does not fit is cut, longest field first.
    /// </summary>
    public const int MaxUrlLength = 7500;

    /// <summary>What ends a field that had to be cut to fit the address.</summary>
    public const string CutNote = "\n\n[Cut short to fit the address. The full report was copied to the clipboard; paste it here.]";

    /// <summary>The repository feedback goes to, as the project file's <c>ArtDockFeedbackRepository</c> sets it.</summary>
    public static string Repository =>
        typeof(FeedbackReport).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "FeedbackRepository")?.Value ?? "";

    /// <summary>The issue form each kind opens, in the repository's <c>.github/ISSUE_TEMPLATE</c>.</summary>
    public static string Template(FeedbackKind kind) => kind switch
    {
        FeedbackKind.Bug => "bug.yml",
        FeedbackKind.Feature => "feature.yml",
        _ => "message.yml"
    };

    /// <summary>The title an issue is given when the user left it empty: the description's first line.</summary>
    public static string TitleOrFirstLine(string title, string description)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            return title.Trim();
        }

        var first = description.Trim().Split('\n', 2)[0].Trim();
        return first.Length <= 80 ? first : first[..77].TrimEnd() + "…";
    }

    /// <summary>
    /// The address of a new issue in <paramref name="repository"/>, filled in.
    /// </summary>
    /// <param name="cut">True when a field had to be cut to fit <see cref="MaxUrlLength"/>.</param>
    public static Uri IssueUrl(
        string repository,
        FeedbackKind kind,
        string title,
        string description,
        string? system,
        string? crash,
        out bool cut)
    {
        var fields = new List<(string Name, string Value)>
        {
            ("description", description.Trim()),
            ("system", system?.Trim() ?? ""),
            ("crash", crash?.Trim() ?? "")
        };
        fields.RemoveAll(f => f.Value.Length == 0);

        // GitHub's own limit on a title is 256; a title that long is a description anyway.
        title = title.Trim();
        if (title.Length > 200)
        {
            title = title[..199].TrimEnd() + "…";
        }

        cut = false;
        var url = Build(repository, kind, title, fields);

        // Cut the crash first, then the details, and what the user wrote only if those were not
        // enough — each to the most that still fits. By search rather than by arithmetic: an
        // escaped character is anything from one character (a Latin letter) to nine (a CJK
        // one), so no one ratio of what is over to what to cut is right for every report.
        foreach (var name in new[] { "crash", "system", "description" })
        {
            if (url.Length <= MaxUrlLength)
            {
                break;
            }

            var index = fields.FindIndex(f => f.Name == name);
            if (index < 0)
            {
                continue;
            }

            // A field no longer than the note saying it was cut gains nothing by cutting.
            var value = fields[index].Value;
            if (Uri.EscapeDataString(value).Length <= Uri.EscapeDataString(CutNote).Length)
            {
                continue;
            }

            string Cut(int keep)
            {
                // Never between the halves of a surrogate pair, which cannot be escaped.
                if (keep > 0 && char.IsHighSurrogate(value[keep - 1]))
                {
                    keep--;
                }

                return value[..keep].TrimEnd() + CutNote;
            }

            int low = 0, high = value.Length;
            while (low < high)
            {
                var mid = (low + high + 1) / 2;
                fields[index] = (name, Cut(mid));
                if (Build(repository, kind, title, fields).Length <= MaxUrlLength)
                {
                    low = mid;
                }
                else
                {
                    high = mid - 1;
                }
            }

            fields[index] = (name, Cut(low));
            cut = true;
            url = Build(repository, kind, title, fields);
        }

        return new Uri(url);
    }

    private static string Build(
        string repository, FeedbackKind kind, string title, List<(string Name, string Value)> fields)
    {
        var url = new StringBuilder(repository.TrimEnd('/'))
            .Append("/issues/new?template=").Append(Template(kind))
            .Append("&title=").Append(Uri.EscapeDataString(title));

        foreach (var (name, value) in fields)
        {
            url.Append('&').Append(name).Append('=').Append(Uri.EscapeDataString(value));
        }

        return url.ToString();
    }

    /// <summary>The whole report as text, for the clipboard: what the issue would have said, uncut.</summary>
    public static string AsText(FeedbackKind kind, string title, string description, string? system, string? crash)
    {
        var text = new StringBuilder()
            .Append(kind switch
            {
                FeedbackKind.Bug => "Bug report",
                FeedbackKind.Feature => "Feature request",
                _ => "Message"
            })
            .Append(": ").AppendLine(title)
            .AppendLine()
            .AppendLine(description.Trim());

        if (!string.IsNullOrWhiteSpace(system))
        {
            text.AppendLine().AppendLine("System").AppendLine(system.Trim());
        }

        if (!string.IsNullOrWhiteSpace(crash))
        {
            text.AppendLine().AppendLine("Crash report").AppendLine(crash.Trim());
        }

        return text.ToString();
    }

    /// <summary>
    /// The system details a report can carry: the dock's version and build, Windows, the
    /// processor and graphics, the displays, and the settings most likely to matter to a bug.
    /// </summary>
    /// <remarks>
    /// Nothing personal: no paths (the settings folder's has the user's name in it), no names of
    /// pinned items or programs, no account. The dialog shows exactly this before it is sent.
    /// </remarks>
    public static string SystemDetails(DockSettings settings)
    {
        var lines = new List<string>
        {
            $"ArtDock {AppVersion} ({BuildConfiguration}{(IsInstalled() ? ", installed" : ", not installed")})",
            $"Windows {Environment.OSVersion.Version} · {RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()} · .NET {Environment.Version}",
            Processor()
        };

        lines.AddRange(Graphics(GraphicsAdapters()));
        lines.Add($"Language: {settings.Language ?? CultureInfo.CurrentUICulture.Name} · theme {settings.Theme}");

        try
        {
            var screens = Screens.All();
            lines.Add($"Displays: {screens.Count}");
            lines.AddRange(screens.Select(DisplayLine));
        }
        catch (Exception e) when (e is ExternalException or InvalidOperationException)
        {
            // A report without the displays is still worth sending.
        }

        lines.Add(Settings(settings));
        return string.Join("\n", lines);
    }

    /// <summary>The settings line of <see cref="SystemDetails"/>.</summary>
    public static string Settings(DockSettings s) =>
        $"Dock: {s.Edge} edge, size {s.BaseSize:0}, {s.PinnedApps.Count} items, " +
        $"auto-hide {OnOff(s.AutoHide)}, blur {OnOff(s.BlurBackground)}, no GPU {OnOff(s.NoGpu)}, " +
        $"previews {OnOff(s.WindowPreviews)}, performance {s.Performance}";

    /// <summary>The processor line of <see cref="SystemDetails"/>: its name, as Windows has it, and its threads.</summary>
    public static string Processor()
    {
        string? name = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            name = (key?.GetValue("ProcessorNameString") as string)?.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // A report without the name is still worth sending.
        }

        return $"CPU: {(string.IsNullOrEmpty(name) ? "unknown" : name)} · {Environment.ProcessorCount} threads";
    }

    /// <summary>
    /// The graphics lines of <see cref="SystemDetails"/>: one for each adapter, by name, with
    /// its driver's version where there is one.
    /// </summary>
    /// <remarks>
    /// An adapter is listed once for each of its outputs; it is named once here.
    /// </remarks>
    public static IEnumerable<string> Graphics(IEnumerable<(string Name, string? Driver)> adapters)
    {
        var lines = adapters
            .Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .Select(a => $"GPU: {a.Name.Trim()}{(string.IsNullOrWhiteSpace(a.Driver) ? "" : $" · driver {a.Driver.Trim()}")}")
            .Distinct()
            .ToList();

        return lines.Count > 0 ? lines : ["GPU: unknown"];
    }

    /// <summary>
    /// The adapters the desktop is drawn on, which are the ones the dock draws with: on a
    /// laptop with two, the one the displays are on.
    /// </summary>
    private static List<(string Name, string? Driver)> GraphicsAdapters()
    {
        var found = new List<(string, string?)>();
        var device = new Interop.NativeMethods.DisplayDevice { cb = Marshal.SizeOf<Interop.NativeMethods.DisplayDevice>() };

        for (uint i = 0; Interop.NativeMethods.EnumDisplayDevices(null, i, ref device, 0); i++)
        {
            if ((device.StateFlags & AttachedToDesktop) != 0 && (device.StateFlags & MirroringDriver) == 0)
            {
                found.Add((device.DeviceString, DriverVersion(device.DeviceKey)));
            }
        }

        return found;
    }

    /// <summary>DISPLAY_DEVICE_ATTACHED_TO_DESKTOP, on an output rather than a monitor.</summary>
    private const uint AttachedToDesktop = 0x1;

    /// <summary>DISPLAY_DEVICE_MIRRORING_DRIVER: a remote-control or capture program's pretend adapter.</summary>
    private const uint MirroringDriver = 0x8;

    /// <summary>
    /// The driver version under an output's key, which Windows gives as a path from
    /// <c>\Registry\Machine</c>.
    /// </summary>
    private static string? DriverVersion(string? deviceKey)
    {
        const string Machine = @"\Registry\Machine\";
        if (deviceKey is null || !deviceKey.StartsWith(Machine, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(deviceKey[Machine.Length..]);
            return key?.GetValue("DriverVersion") as string;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static string DisplayLine(ScreenInfo screen)
    {
        var scale = Interop.MonitorDpi.ScaleAt(
            (int)(screen.Bounds.X + screen.Bounds.Width / 2), (int)(screen.Bounds.Y + screen.Bounds.Height / 2));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"  {screen.Bounds.Width:0}×{screen.Bounds.Height:0} at {scale * 100:0}%{(screen.IsPrimary ? ", main" : "")}");
    }

    private static string OnOff(bool on) => on ? "on" : "off";

    /// <summary>The version the About page shows, without the commit a build may add to it.</summary>
    public static string AppVersion =>
        typeof(FeedbackReport).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? "unknown";

    private const string BuildConfiguration =
#if DEBUG
        "Debug";
#else
        "Release";
#endif

    private static bool IsInstalled()
    {
        try
        {
            return new AppUpdater().IsInstalled;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }
}
