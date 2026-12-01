using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using ArtDock.IconSets;
using ArtDock.Localization;
using ArtDock.Services;

namespace ArtDock.Views;

/// <summary>
/// <em>Add from taskbar</em>, on the Items page and in the dock's Add menu: what is pinned to
/// Windows' taskbar, then what is open on it without a pin, to tick what the dock should have.
/// </summary>
/// <remarks>
/// Asked for on 2026-11-30, in place of adding the whole taskbar at once: from the Items page the
/// pins are ticked to begin with, so Add straight away is what the button did before (from the
/// dock's menu nothing is, and <em>Select all</em> ticks the lot); what the dock has already is
/// greyed, unticked, and says so, so the list is the taskbar's whole and nothing is offered
/// twice. Nothing is pinned until Add, and nothing is taken off the taskbar.
/// </remarks>
public sealed partial class TaskbarPickWindow : Window
{
    private readonly List<Row> _rows;

    /// <param name="pins">What the taskbar has, pinned then open.</param>
    /// <param name="iconSet">The icon set the dock draws with.</param>
    /// <param name="tickPinned">
    /// Whether the taskbar's pins start ticked. The dock's Add menu opens the list with nothing
    /// ticked, as asked for on 2026-12-01; the Items page keeps them ticked.
    /// </param>
    public TaskbarPickWindow(IReadOnlyList<TaskbarPin> pins, IconSet? iconSet, bool tickPinned = true)
    {
        InitializeComponent();

        _rows = [.. pins.Select(pin => new Row(pin, iconSet, tickPinned))];
        foreach (var row in _rows)
        {
            row.PropertyChanged += (_, _) => UpdateAddButton();
        }

        // In two lists, pinned and open, each under its heading and gone when it has nothing.
        List<Row> pinned = [.. _rows.Where(row => row.IsPinned)];
        List<Row> open = [.. _rows.Where(row => !row.IsPinned)];
        PinnedList.ItemsSource = pinned;
        OpenList.ItemsSource = open;
        PinnedSection.Visibility = pinned.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OpenSection.Visibility = open.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AddButton.Click += (_, _) => DialogResult = true;
        AllBox.Click += (_, _) => TickAll();
        UpdateAddButton();
    }

    /// <summary>The pins ticked, in the taskbar's order.</summary>
    public IReadOnlyList<PinnedAppSetting> Chosen =>
        [.. _rows.Where(row => row.IsAvailable && row.IsChecked).Select(row => row.Pin)];

    private IEnumerable<Row> Available => _rows.Where(row => row.IsAvailable);

    /// <summary>Ticks every app that can be added, or unticks them all when every one is ticked.</summary>
    private void TickAll()
    {
        var tick = !Available.All(row => row.IsChecked);
        foreach (var row in Available)
        {
            row.IsChecked = tick;
        }

        UpdateAddButton();
    }

    /// <summary>Enables Add for anything ticked, and shows on Select all how much is.</summary>
    private void UpdateAddButton()
    {
        var available = Available.ToList();
        var ticked = available.Count(row => row.IsChecked);

        AddButton.IsEnabled = ticked > 0;
        CountText.Text = ticked > 0 ? Localizer.Format("TaskbarPick.Count", ticked) : "";
        AllBox.IsEnabled = available.Count > 0;
        AllBox.IsChecked = ticked == 0 ? false : ticked == available.Count ? true : null;
    }

    /// <summary>One app of the taskbar's, as the list shows it.</summary>
    private sealed class Row : INotifyPropertyChanged
    {
        private bool _isChecked;

        public Row(TaskbarPin pin, IconSet? iconSet, bool tickPinned)
        {
            Pin = pin.Pin;
            IsAvailable = !pin.OnDock;
            IsPinned = pin.Pinned;

            // An app only open on the taskbar is often a passing window, so it waits to be ticked.
            _isChecked = IsAvailable && IsPinned && tickPinned;
            Icon = PinnedAppsService.LoadIcon(PinnedAppsService.ToDockItem(pin.Pin), iconSet);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public PinnedAppSetting Pin { get; }

        public string Label => Pin.Label;

        public ImageSource? Icon { get; }

        /// <summary>Whether it can be ticked: not when the dock has it.</summary>
        public bool IsAvailable { get; }

        /// <summary>Whether the taskbar pins it, rather than only showing it open.</summary>
        public bool IsPinned { get; }

        public string Note => IsAvailable ? "" : Localizer.Get("TaskbarPick.OnDock");

        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked != value)
                {
                    _isChecked = value;
                    Changed();
                }
            }
        }

        private void Changed([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
