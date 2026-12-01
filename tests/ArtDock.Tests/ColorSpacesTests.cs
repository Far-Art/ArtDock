using System.Runtime.ExceptionServices;
using System.Windows.Media;
using ArtDock.Controls;
using ArtDock.Dock;

namespace ArtDock.Tests;

/// <summary>
/// Holds the colour sliders' maths: each model reads a colour and gives it back, Oklab agrees
/// with its published values, a colour past the screen's reach is brought back by its chroma
/// alone, and a grey keeps the hue it had.
/// </summary>
public class ColorSpacesTests
{
    /// <summary>
    /// For HSL, a grey and each channel at the top, light and dark. RGB is the bytes over 255, and
    /// OKLCH is held over thousands of colours by <see cref="OklchStorageTests"/>: a few of each.
    /// </summary>
    public static TheoryData<ColorModel, string> Colours()
    {
        var data = new TheoryData<ColorModel, string>();
        foreach (var hex in new[] { "#000000", "#FFFFFF", "#808080", "#FF0000", "#00FF00", "#0000FF",
                     "#CCD2FF", "#FF8800", "#123456", "#FEDCBA" })
        {
            data.Add(ColorModel.Hsl, hex);
        }

        foreach (var model in new[] { ColorModel.Oklch, ColorModel.Rgb })
        {
            foreach (var hex in new[] { "#000000", "#FFFFFF", "#123456" })
            {
                data.Add(model, hex);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Colours))]
    public void EveryModel_GivesBackTheColourItRead(ColorModel model, string hex)
    {
        var color = BarPalette.Parse(hex);
        var (a, b, c) = ColorSpaces.FromColor(model, color);

        Assert.Equal(color, ColorSpaces.ToColor(model, a, b, c));
    }

    /// <summary>Ottosson's own figures for sRGB red: L 0.628, C 0.2577, h 29.23°.</summary>
    [Fact]
    public void Oklch_AgreesWithItsPublishedRed()
    {
        var (l, chroma, hue) = ColorSpaces.ToOklch(1, 0, 0);

        Assert.Equal(0.6280, l, 3);
        Assert.Equal(0.2577, chroma, 3);
        Assert.Equal(29.23, hue, 1);
    }

    [Fact]
    public void Oklch_WhiteIsFullLightness_WithNoChroma()
    {
        var (l, chroma, _) = ColorSpaces.ToOklch(1, 1, 1);

        Assert.Equal(1, l, 4);
        Assert.Equal(0, chroma, 4);
    }

    /// <summary>A green brighter than any screen shows comes back as the most of it there is, at its lightness and hue.</summary>
    [Fact]
    public void AColourPastTheScreen_LosesChroma_AndKeepsItsLightnessAndHue()
    {
        var (r, g, b) = ColorSpaces.FromOklch(0.5, ColorSpaces.MaxChroma, 145);

        foreach (var component in new[] { r, g, b })
        {
            Assert.InRange(component, 0, 1);
        }

        var (l, chroma, hue) = ColorSpaces.ToOklch(r, g, b);
        Assert.Equal(0.5, l, 2);
        Assert.Equal(145, hue, 0);
        Assert.InRange(chroma, 0.05, ColorSpaces.MaxChroma);
    }

    [Theory]
    [InlineData("#FF0000", 0, 100, 50)]
    [InlineData("#00FF00", 120, 100, 50)]
    [InlineData("#0000FF", 240, 100, 50)]
    [InlineData("#FFFFFF", 0, 0, 100)]
    public void Hsl_ReadsTheTextbookValues(string hex, double h, double s, double l)
    {
        var (hue, saturation, lightness) = ColorSpaces.FromColor(ColorModel.Hsl, BarPalette.Parse(hex));

        Assert.Equal(h, hue, 3);
        Assert.Equal(s, saturation, 3);
        Assert.Equal(l, lightness, 3);
    }

    [Theory]
    [InlineData(ColorModel.Hsl)]
    [InlineData(ColorModel.Oklch)]
    public void AGrey_KeepsTheHueItHad(ColorModel model)
    {
        var channels = ColorSpaces.FromColor(model, Color.FromRgb(0x80, 0x80, 0x80), hue: 200);

        var hue = ColorSpaces.HueChannel(model) switch
        {
            0 => channels.A,
            _ => channels.C
        };
        Assert.Equal(200, hue);
    }

    [Fact]
    public void EveryChannel_HasARange_AndALabel()
    {
        foreach (var model in new[] { ColorModel.Oklch, ColorModel.Hsl, ColorModel.Rgb })
        {
            var channels = ColorSpaces.Channels(model);
            Assert.Equal(3, channels.Count);
            Assert.All(channels, channel =>
            {
                Assert.True(channel.Max > channel.Min);
                Assert.StartsWith("Settings.Appearance.Picker.", channel.Key);
            });
        }
    }

    /// <summary>
    /// The control's own promise: told the colour it already makes, it keeps its channels — so a
    /// colour taken to grey and back keeps its hue rather than turning red.
    /// </summary>
    [Fact]
    public void TheSliders_TakingAColourToGreyAndBack_KeepItsHue() => OnStaThread(() =>
    {
        var picker = new ColorChannels { Model = ColorModel.Hsl, Color = BarPalette.Parse("#3366CC") };
        Color? picked = null;
        picker.ColorPicked += (_, color) => picked = color;

        // Told its own colour, it says nothing and changes nothing.
        picker.Color = BarPalette.Parse("#3366CC");
        Assert.Null(picked);

        var hue = picker.Channels.A;
        Assert.Equal(220, hue, 0);

        // The colour going grey from outside — the hex box, a swatch — keeps the hue on its slider.
        picker.Color = Color.FromRgb(0x80, 0x80, 0x80);
        Assert.Equal(hue, picker.Channels.A);
        Assert.Equal(0, picker.Channels.B, 3);

        // And across a change of model, OKLCH having a hue of its own.
        picker.Model = ColorModel.Oklch;
        Assert.Equal(hue, picker.Channels.C);
        Assert.Null(picked);
    });

    private static void OnStaThread(Action body)
    {
        ExceptionDispatchInfo? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        failure?.Throw();
    }
}
