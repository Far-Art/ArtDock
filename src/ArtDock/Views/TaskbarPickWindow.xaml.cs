using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using ArtDock.IconSets;
using ArtDock.Localization;
using ArtDock.Services;

namespace ArtDock.Views;

/// <summary>
/// The Items page's <em>Add from taskbar</em>: what is pinned to Windows' taskbar, to tick what
/// the dock should have.
/// </summary>
/// <remarks>
/// Asked for on 2026-11-30, in place of adding the whole taskbar at once: everything is ticked to
/// begin with, so Add straight away is what the button did before; what the dock has already is
/// greyed, unticked, and says so, so the list is the taskbar's whole and nothing is offered
/// twice. Nothing is pinned until Add, and nothing is taken off the taskbar.
/// </remarks>
public sealed partial class TaskbarPickWindow : Window
{
    private readonly List<Row> _rows;

    public TaskbarPickWindow(IReadOnlyList<TaskbarPin> pins, IconSet? iconSet)
    {
        InitializeComponent();

        _rows = [.. pins.Select(pin => new Row(pin, iconSet))];
        foreach (var row in _rows)
        {
            row.PropertyChanged += (_, _) => UpdateAddButton();
        }

        PinList.ItemsSource = _rows;
        AddButton.Click += (_, _) => DialogResult = true;
        UpdateAddButton();
    }

    /// <summary>The pins ticked, in the taskbar's order.</summary>
    public IReadOnlyList<PinnedAppSetting> Chosen =>
        [.. _rows.Where(row => row.IsAvailable && row.IsChecked).Select(row => row.Pin)];

    private void UpdateAddButton() => AddButton.IsEnabled = _rows.Any(row => row.IsAvailable && row.IsChecked);

    /// <summary>One app of the taskbar's, as the list shows it.</summary>
    private sealed class Row : INotifyPropertyChanged
    {
        private bool _isChecked;

        public Row(TaskbarPin pin, IconSet? iconSet)
        {
            Pin = pin.Pin;
            IsAvailable = !pin.OnDock;
            _isChecked = IsAvailable;
            Icon = PinnedAppsService.LoadIcon(PinnedAppsService.ToDockItem(pin.Pin), iconSet);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public PinnedAppSetting Pin { get; }

        public string Label => Pin.Label;

        public ImageSource? Icon { get; }

        /// <summary>Whether it can be ticked: not when the dock has it.</summary>
        public bool IsAvailable { get; }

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
