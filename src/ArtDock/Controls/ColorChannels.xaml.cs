using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ArtDock.Dock;
using ArtDock.Localization;

namespace ArtDock.Controls;

/// <summary>
/// A colour picked on three sliders in a chosen model — OKLCH, HSL or RGB — each track painted
/// with the colours its channel runs through, and a box beside each for an exact value.
/// </summary>
/// <remarks>
/// <para>
/// The channels are held here, as numbers finer than the colour they make: the colour is stored
/// as <c>#RRGGBB</c>, and re-reading the channels from that on every step would walk a slider
/// away from the pointer — and lose the hue of a grey altogether. So a colour set from outside
/// that is the one the channels already make leaves them alone, and a grey keeps the hue it had.
/// </para>
/// <para>
/// Real <see cref="Slider"/>s, restyled, so the arrow keys, Page Up and Down, Home and End and a
/// screen reader all work as they do on every other slider in the dialog. A press anywhere on a
/// track puts the thumb there and goes on dragging it, as editing tools do.
/// </para>
/// </remarks>
public partial class ColorChannels : UserControl
{
    /// <summary>The models the list offers, in the order it shows them.</summary>
    private static readonly ColorModel[] Models = [ColorModel.Oklch, ColorModel.Hsl, ColorModel.Rgb];

    /// <summary>How many colours each track is painted with; the hue's needs more to come out round.</summary>
    private const int TrackStops = 24;

    private readonly Slider[] _sliders = new Slider[3];
    private readonly TextBox[] _boxes = new TextBox[3];
    private readonly TextBlock[] _labels = new TextBlock[3];
    private readonly double[] _values = new double[3];

    /// <summary>The square of lightness against how vivid, at the hue, beside the sliders.</summary>
    private readonly ColorPlane _plane = new();

    /// <summary>
    /// HSL's hue while the sliders are RGB's, which have none: the square shows it, and keeps it
    /// for a grey as <see cref="_hue"/> does.
    /// </summary>
    private double _rgbHue;

    private ColorModel _model = ColorModel.Oklch;

    /// <summary>
    /// The hue last shown, in degrees, kept apart from the channels because it sits in a different
    /// one in each model — and RGB has none to keep it in.
    /// </summary>
    private double _hue;
    private Color _color = BarPalette.Default;

    /// <summary>Set while the sliders are being moved by code, so they do not report it back.</summary>
    private bool _updating;

    public ColorChannels()
    {
        InitializeComponent();

        PlaneHost.Content = _plane;
        _plane.Moved += (_, at) => OnPlaneMoved(at);

        for (var i = 0; i < 3; i++)
        {
            var row = i + 1;
            var index = i;

            _labels[i] = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
            Grid.SetRow(_labels[i], row);

            _sliders[i] = new Slider
            {
                Style = (Style)Resources["ChannelSlider"],
                Margin = new Thickness(12, 12, 12, 0)
            };
            Grid.SetRow(_sliders[i], row);
            Grid.SetColumn(_sliders[i], 1);
            _sliders[i].ValueChanged += (_, e) => OnSliderMoved(index, e.NewValue);
            _sliders[i].PreviewMouseLeftButtonDown += OnTrackPressed;

            _boxes[i] = new TextBox
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 0),
                TextAlignment = TextAlignment.Right
            };
            Grid.SetRow(_boxes[i], row);
            Grid.SetColumn(_boxes[i], 2);
            _boxes[i].LostKeyboardFocus += (_, _) => CommitBox(index);
            _boxes[i].KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    CommitBox(index);
                    _boxes[index].SelectAll();
                    e.Handled = true;
                }
            };

            Rows.Children.Add(_labels[i]);
            Rows.Children.Add(_sliders[i]);
            Rows.Children.Add(_boxes[i]);
        }

        FillModelBox();
        ModelBox.SelectedIndex = Array.IndexOf(Models, _model);
        ModelBox.SelectionChanged += (_, _) =>
        {
            if (ModelBox.SelectedIndex >= 0 && Models[ModelBox.SelectedIndex] != _model)
            {
                Model = Models[ModelBox.SelectedIndex];
            }
        };

        ShowModel();

        // The list and the labels are said again in a new language; the XAML's follow by themselves.
        Loaded += (_, _) => Localizer.LanguageChanged += OnLanguageChanged;
        Unloaded += (_, _) => Localizer.LanguageChanged -= OnLanguageChanged;
    }

    /// <summary>Raised when the user moves a slider or types a value — never when <see cref="Color"/> is set.</summary>
    public event EventHandler<Color>? ColorPicked;

    /// <summary>The colour the channels make.</summary>
    /// <remarks>
    /// Setting the colour they already make changes nothing, so the channels keep the finer values
    /// the colour was rounded from.
    /// </remarks>
    public Color Color
    {
        get => _color;
        set
        {
            var opaque = Color.FromRgb(value.R, value.G, value.B);
            if (opaque == _color)
            {
                return;
            }

            _color = opaque;
            ReadChannels();
            ShowValues();
        }
    }

    /// <summary>
    /// The colour exactly as the channels have it, in OKLCH — lightness 0 to 1, chroma, hue in
    /// degrees — for the settings file, which keeps it unrounded (<see cref="BarPalette.ToOklch"/>).
    /// </summary>
    /// <remarks>
    /// In OKLCH, the channels themselves, even past what sRGB shows: what was chosen, kept for a
    /// display that can show it. In the other models, the colour they make before it is rounded
    /// to eight bits; and a grey keeps the hue the sliders have.
    /// </remarks>
    public (double L, double C, double H) Oklch
    {
        get
        {
            if (_model == ColorModel.Oklch)
            {
                return (_values[0] / 100, _values[1], _values[2]);
            }

            var (r, g, b) = ColorSpaces.ToRgb(_model, _values[0], _values[1], _values[2]);
            var (l, chroma, hue) = ColorSpaces.ToOklch(r, g, b);
            return (l, chroma, chroma < 1e-4 ? _hue : hue);
        }
    }

    /// <summary>
    /// Sets the colour from OKLCH, exactly: unlike <see cref="Color"/>, nothing is rounded on the
    /// way to the OKLCH sliders. Raises nothing.
    /// </summary>
    public void SetOklch(double lightness, double chroma, double hue)
    {
        _color = ColorSpaces.ToColor(ColorModel.Oklch, lightness * 100, chroma, hue);
        _hue = hue;

        if (_model == ColorModel.Oklch)
        {
            _values[0] = Math.Clamp(lightness, 0, 1) * 100;
            _values[1] = Math.Clamp(chroma, 0, ColorSpaces.MaxChroma);
            _values[2] = hue;
        }
        else
        {
            ReadChannels();
        }

        ShowValues();
    }

    /// <summary>The three channels as they stand, in the model's order — finer than <see cref="Color"/>.</summary>
    public (double A, double B, double C) Channels => (_values[0], _values[1], _values[2]);

    /// <summary>The model the sliders pick in.</summary>
    public ColorModel Model
    {
        get => _model;
        set
        {
            if (value == _model)
            {
                return;
            }

            _model = value;
            ModelBox.SelectedIndex = Array.IndexOf(Models, value);

            // The colour stays; only the sliders that describe it change.
            ShowModel();
        }
    }

    /// <summary>Lays the sliders out for the model, and reads the colour into them.</summary>
    private void ShowModel()
    {
        var channels = ColorSpaces.Channels(_model);
        _updating = true;
        for (var i = 0; i < 3; i++)
        {
            var channel = channels[i];
            var slider = _sliders[i];
            slider.Minimum = channel.Min;
            slider.Maximum = channel.Max;
            slider.SmallChange = channel.Step;
            slider.LargeChange = (channel.Max - channel.Min) / 10;
        }

        _updating = false;
        Relabel();

        // The hue a grey keeps is carried across models, since both that have one measure it in degrees.
        ReadChannels();
        ShowValues();
    }

    /// <summary>Reads the colour into the channels, keeping the hue they had if the colour has none.</summary>
    private void ReadChannels()
    {
        var (a, b, c) = ColorSpaces.FromColor(_model, _color, _hue);
        _values[0] = a;
        _values[1] = b;
        _values[2] = c;
        KeepHue();
    }

    /// <summary>Notes the hue the channels hold, where the model has one.</summary>
    private void KeepHue()
    {
        if (ColorSpaces.HueChannel(_model) is var at and >= 0)
        {
            _hue = _values[at];
        }
    }

    private void OnSliderMoved(int index, double value)
    {
        if (_updating)
        {
            return;
        }

        SetChannel(index, value);
    }

    /// <summary>Takes a channel's new value from the user, and says what colour it makes.</summary>
    private void SetChannel(int index, double value)
    {
        var channel = ColorSpaces.Channels(_model)[index];
        _values[index] = Math.Clamp(value, channel.Min, channel.Max);
        KeepHue();
        _color = ColorSpaces.ToColor(_model, _values[0], _values[1], _values[2]);
        ShowValues();
        ColorPicked?.Invoke(this, _color);
    }

    /// <summary>Puts the channels on the sliders and in the boxes, and repaints the tracks.</summary>
    private void ShowValues()
    {
        var channels = ColorSpaces.Channels(_model);
        _updating = true;
        for (var i = 0; i < 3; i++)
        {
            _sliders[i].Value = _values[i];

            // Not under the user's typing: the box is theirs until they leave it or press Enter.
            if (!_boxes[i].IsKeyboardFocusWithin)
            {
                _boxes[i].Text = Format(channels[i], _values[i]);
            }

            _sliders[i].Background = Track(i);
        }

        _updating = false;
        ShowPlane();
    }

    /// <summary>Puts the square at the hue the sliders have, and its ring on the colour.</summary>
    private void ShowPlane()
    {
        switch (_model)
        {
            case ColorModel.Oklch:
                _plane.Show(oklch: true, _values[2], new Point(_values[1] / ColorSpaces.MaxChroma, 1 - (_values[0] / 100)));
                break;

            case ColorModel.Hsl:
                _plane.Show(oklch: false, _values[0], new Point(_values[1] / 100, 1 - (_values[2] / 100)));
                break;

            default:
            {
                var (hue, saturation, lightness) = ColorSpaces.HslOf(_values[0] / 255, _values[1] / 255, _values[2] / 255);
                if (saturation > 1e-6)
                {
                    _rgbHue = hue;
                }

                _plane.Show(oklch: false, _rgbHue, new Point(saturation, 1 - lightness));
                break;
            }
        }
    }

    /// <summary>
    /// The square pressed or dragged: lightness, and chroma or saturation, from where the ring
    /// is, at the hue the square shows.
    /// </summary>
    private void OnPlaneMoved(Point at)
    {
        var lightness = (1 - at.Y) * 100;
        switch (_model)
        {
            case ColorModel.Oklch:
                _values[0] = lightness;
                _values[1] = at.X * ColorSpaces.MaxChroma;
                break;

            case ColorModel.Hsl:
                _values[1] = at.X * 100;
                _values[2] = lightness;
                break;

            default:
            {
                var (r, g, b) = ColorSpaces.ToRgb(ColorModel.Hsl, _rgbHue, at.X * 100, lightness);
                _values[0] = r * 255;
                _values[1] = g * 255;
                _values[2] = b * 255;
                break;
            }
        }

        _color = ColorSpaces.ToColor(_model, _values[0], _values[1], _values[2]);
        KeepHue();
        ShowValues();
        ColorPicked?.Invoke(this, _color);
    }

    /// <summary>The colours one channel runs through, the other two held where they are.</summary>
    private LinearGradientBrush Track(int index)
    {
        var channel = ColorSpaces.Channels(_model)[index];
        var stops = new GradientStopCollection(TrackStops);
        Span<double> values = [_values[0], _values[1], _values[2]];
        for (var s = 0; s < TrackStops; s++)
        {
            var at = s / (double)(TrackStops - 1);
            values[index] = channel.Min + (at * (channel.Max - channel.Min));
            stops.Add(new GradientStop(ColorSpaces.ToColor(_model, values[0], values[1], values[2]), at));
        }

        var brush = new LinearGradientBrush(stops, new Point(0, 0.5), new Point(1, 0.5));
        brush.Freeze();
        return brush;
    }

    /// <summary>Reads what was typed into a box; anything that is not a number puts the value back.</summary>
    private void CommitBox(int index)
    {
        var channel = ColorSpaces.Channels(_model)[index];
        var text = _boxes[index].Text.Trim();
        if (channel.Unit.Length > 0)
        {
            text = text.Replace(channel.Unit, "", StringComparison.Ordinal).Trim();
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
            || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            if (Math.Abs(value - _values[index]) > 1e-9)
            {
                SetChannel(index, value);
                _boxes[index].Text = Format(channel, _values[index]);
                return;
            }
        }

        _boxes[index].Text = Format(channel, _values[index]);
    }

    private static string Format(ColorChannel channel, double value) =>
        value.ToString("F" + channel.Decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture) + channel.Unit;

    /// <summary>
    /// A press on a track away from the thumb: the thumb goes there, and the press becomes a drag
    /// of it, so the colour follows the pointer until the button is let go.
    /// </summary>
    private void OnTrackPressed(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || slider.Template.FindName("PART_Track", slider) is not Track track
            || track.Thumb is not { } thumb || thumb.IsMouseOver)
        {
            return;
        }

        slider.Focus();
        slider.Value = track.ValueFromPoint(e.GetPosition(track));

        // Laid out at once, so the thumb is under the pointer before it is told it was pressed.
        thumb.UpdateLayout();
        thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
        {
            RoutedEvent = MouseLeftButtonDownEvent,
            Source = thumb
        });
        e.Handled = true;
    }

    private void FillModelBox()
    {
        var selected = ModelBox.SelectedIndex;
        ModelBox.Items.Clear();
        foreach (var model in Models)
        {
            ModelBox.Items.Add(model switch
            {
                ColorModel.Hsl => Localizer.Get("Settings.Appearance.Picker.Hsl"),
                ColorModel.Rgb => Localizer.Get("Settings.Appearance.Picker.Rgb"),
                _ => Localizer.Get("Settings.Appearance.Picker.Oklch")
            });
        }

        ModelBox.SelectedIndex = selected;
    }

    /// <summary>Names each slider and box after its channel, on screen and for a screen reader.</summary>
    private void Relabel()
    {
        var channels = ColorSpaces.Channels(_model);
        for (var i = 0; i < 3; i++)
        {
            var name = Localizer.Get(channels[i].Key);
            _labels[i].Text = name;
            AutomationProperties.SetName(_sliders[i], name);
            AutomationProperties.SetName(_boxes[i], name);
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            FillModelBox();
            Relabel();
            ShowValues();
        });
}
