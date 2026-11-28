using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using ArtDock.Localization;
using ArtDock.Services;

namespace ArtDock.Views;

/// <summary>
/// The feedback dialog: a bug report, a feature request or a message, sent as a new GitHub
/// issue the user posts from the browser.
/// </summary>
/// <remarks>
/// <para>
/// Nothing leaves the machine from here. <em>Continue on GitHub</em> opens the issue's address,
/// filled in (<see cref="FeedbackReport"/>), and the user reads it and posts it there, or does
/// not; <em>Copy report</em> is for sending it any other way.
/// </para>
/// <para>
/// One at a time: opening it again brings the open one forward. Opened from the About page,
/// the tray menu, and the offer a start makes after a crash, which comes with the crash
/// attached (<see cref="CrashLog"/>).
/// </para>
/// </remarks>
public sealed partial class FeedbackWindow : Window
{
    private static FeedbackWindow? _open;

    private readonly string _system;
    private CrashRecord? _crash;

    private FeedbackWindow(DockSettings settings, CrashRecord? crash)
    {
        InitializeComponent();

        // With a crash attached it is taller than a small laptop's display; the middle scrolls
        // instead. The main display's, which is where a window without an owner opens.
        MaxHeight = SystemParameters.WorkArea.Height;

        _system = FeedbackReport.SystemDetails(settings);
        SystemText.Text = _system;

        BugRadio.Checked += (_, _) => KindChanged();
        FeatureRadio.Checked += (_, _) => KindChanged();
        MessageRadio.Checked += (_, _) => KindChanged();
        SystemCheck.Checked += (_, _) => SystemText.IsEnabled = true;
        SystemCheck.Unchecked += (_, _) => SystemText.IsEnabled = false;
        CrashCheck.Checked += (_, _) => CrashText.IsEnabled = true;
        CrashCheck.Unchecked += (_, _) => CrashText.IsEnabled = false;
        DescriptionBox.TextChanged += (_, _) => UpdateButtons();
        CancelButton.Click += (_, _) => Close();
        CopyButton.Click += (_, _) => Copy();
        SendButton.Click += (_, _) => Send();
        PreviewKeyDown += OnPreviewKeyDown;

        // Without a repository to send to — a build whose project file names none — the
        // report can still be copied.
        SendButton.Visibility = FeedbackReport.Repository.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        SetCrash(crash ?? CrashLog.Default.Latest(DateTime.Now));
        KindChanged();

        Localizer.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) =>
        {
            Localizer.LanguageChanged -= OnLanguageChanged;
            _open = null;
        };

        Loaded += (_, _) => DescriptionBox.Focus();
    }

    /// <summary>
    /// Opens the dialog, or brings forward the one already open.
    /// </summary>
    /// <param name="settings">The settings whose details a report carries.</param>
    /// <param name="owner">The window it opens over, or null for none: from the tray.</param>
    /// <param name="crash">A crash to attach, ticked; else the latest recent one is offered.</param>
    public static void Open(DockSettings settings, Window? owner, CrashRecord? crash = null)
    {
        if (_open is { } open)
        {
            if (crash is not null)
            {
                open.SetCrash(crash);
                open.BugRadio.IsChecked = true;
            }

            open.Activate();
            return;
        }

        var dialog = new FeedbackWindow(settings, crash);
        if (owner is { IsLoaded: true })
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        _open = dialog;
        dialog.Show();

        // Explicitly, because the tray icon is a background window.
        dialog.Activate();
    }

    private FeedbackKind Kind =>
        FeatureRadio.IsChecked == true ? FeedbackKind.Feature
        : MessageRadio.IsChecked == true ? FeedbackKind.Message
        : FeedbackKind.Bug;

    /// <summary>The crash to offer, and its checkbox, shown for a bug report only.</summary>
    private void SetCrash(CrashRecord? crash)
    {
        _crash = crash;
        CrashCheck.IsChecked = true;
        CrashText.Text = crash?.Text ?? "";
        LabelCrash();
        KindChanged();
    }

    private void LabelCrash()
    {
        if (_crash is { } crash)
        {
            CrashCheck.Content = Localizer.Format("Feedback.Crash", crash.When.ToString("g", Localizer.Culture));
        }
    }

    private void KindChanged()
    {
        DescriptionHint.Text = Localizer.Get(Kind switch
        {
            FeedbackKind.Bug => "Feedback.Description.Bug",
            FeedbackKind.Feature => "Feedback.Description.Feature",
            _ => "Feedback.Description.Message"
        });

        CrashPanel.Visibility = _crash is not null && Kind == FeedbackKind.Bug
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateButtons();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        KindChanged();
        LabelCrash();
    }

    private void UpdateButtons()
    {
        var ready = !string.IsNullOrWhiteSpace(DescriptionBox.Text);
        SendButton.IsEnabled = ready;
        CopyButton.IsEnabled = ready;
    }

    private string? Details => SystemCheck.IsChecked == true ? _system : null;

    private string? Crash =>
        Kind == FeedbackKind.Bug && CrashCheck.IsChecked == true ? _crash?.Text : null;

    private string Subject => FeedbackReport.TitleOrFirstLine(TitleBox.Text, DescriptionBox.Text);

    private string ReportText() =>
        FeedbackReport.AsText(Kind, Subject, DescriptionBox.Text, Details, Crash);

    private void Copy()
    {
        Say(CopyToClipboard(ReportText()) ? "Feedback.Copied" : "Feedback.CopyFailed");
    }

    private void Send()
    {
        if (string.IsNullOrWhiteSpace(DescriptionBox.Text))
        {
            return;
        }

        var url = FeedbackReport.IssueUrl(
            FeedbackReport.Repository, Kind, Subject, DescriptionBox.Text, Details, Crash, out var cut);

        // What the address could not carry is on the clipboard, and the cut field says so.
        var copied = cut && CopyToClipboard(ReportText());

        try
        {
            Process.Start(new ProcessStartInfo(url.OriginalString) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Say("Feedback.OpenFailed");
            return;
        }

        // Left open when it was cut, to say where the rest is; closed otherwise, since the
        // browser has it now.
        if (cut)
        {
            Say(copied ? "Feedback.Cut" : "Feedback.CutNotCopied");
            return;
        }

        Close();
    }

    private static bool CopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            // Another program has the clipboard open.
            return false;
        }
    }

    private void Say(string key)
    {
        StatusText.Text = Localizer.Get(key);
        StatusText.Visibility = Visibility.Visible;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
