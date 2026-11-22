using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Media;
using ArtDock.Controls;
using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Holds the settings file's colours in OKLCH to their promises: every colour hex could hold
/// comes back exactly, CSS's ways of writing <c>oklch()</c> are read, a file from before is read
/// as ever, and what the sliders chose is what is kept.
/// </summary>
public class OklchStorageTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));

    public OklchStorageTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test run over.
        }

        GC.SuppressFinalize(this);
    }

    private DockSettings Read(string json)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("n") + ".json");
        File.WriteAllText(path, json);
        return SettingsStore.Import(path);
    }

    private static string Stored(Color color)
    {
        var (l, c, h) = BarPalette.OklchOf(BarPalette.ToHex(color));
        return BarPalette.ToOklch(l, c, h);
    }

    /// <summary>
    /// The places written are enough: no colour a settings file could hold as hex comes back as
    /// another. Every grey, every primary and secondary, and a spread of the rest.
    /// </summary>
    [Fact]
    public void EveryHexColour_ComesBackExactly_ThroughOklch()
    {
        var random = new Random(20261122);
        var colours = new List<Color>();
        for (var v = 0; v < 256; v++)
        {
            colours.Add(Color.FromRgb((byte)v, (byte)v, (byte)v));
        }

        foreach (var r in new byte[] { 0, 255 })
        {
            foreach (var g in new byte[] { 0, 255 })
            {
                foreach (var b in new byte[] { 0, 255 })
                {
                    colours.Add(Color.FromRgb(r, g, b));
                }
            }
        }

        for (var i = 0; i < 20000; i++)
        {
            colours.Add(Color.FromRgb((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
        }

        foreach (var colour in colours)
        {
            Assert.Equal(colour, BarPalette.Parse(Stored(colour)));
        }
    }

    [Fact]
    public void TheStockColour_IsWrittenAsCssWouldWriteIt()
    {
        var stored = Stored(BarPalette.Default);

        Assert.Matches(@"^oklch\(\d+(\.\d+)?% \d(\.\d+)? \d+(\.\d+)?\)$", stored);
    }

    [Theory]
    [InlineData("oklch(62.8% 0.2577 29.23)")]
    [InlineData("oklch(0.628 0.2577 29.23)")]
    [InlineData("oklch(0.628 0.2577 29.23deg)")]
    [InlineData("OKLCH( 62.8%  64.425%  29.23 )")]
    [InlineData("oklch(62.8% 0.2577 0.0812turn)")]
    [InlineData("oklch(62.8% 0.2577 29.23 / 0.5)")]
    public void CssWaysOfWritingRed_AllReadAsRed(string written)
    {
        Assert.True(BarPalette.TryParseOklch(written, out var oklch));
        Assert.Equal(0.628, oklch.L, 3);
        Assert.Equal(0.2577, oklch.C, 3);
        Assert.Equal(29.23, oklch.H, 0);
        Assert.Equal(Color.FromRgb(0xFF, 0, 0), BarPalette.Parse(written));
    }

    [Theory]
    [InlineData("oklch(50% 0.1)")]
    [InlineData("oklch(50% 0.1 120")]
    [InlineData("oklch(fifty 0.1 120)")]
    [InlineData("oklab(50% 0.1 0.1)")]
    [InlineData("#CCD2FF")]
    public void WhatIsNotOklch_IsNotReadAsIt(string written)
    {
        Assert.False(BarPalette.TryParseOklch(written, out _));
    }

    [Fact]
    public void None_ReadsAsZero()
    {
        Assert.True(BarPalette.TryParseOklch("oklch(50% none none)", out var oklch));
        Assert.Equal((0.5, 0.0, 0.0), oklch);
    }

    /// <summary>
    /// A colour past what sRGB shows is kept as chosen, for a display that can show it; the hex
    /// beside it, and what is drawn today, is the nearest that sRGB has.
    /// </summary>
    [Fact]
    public void AColourPastSrgb_IsKept_BesideTheNearestItHas()
    {
        const string vivid = "oklch(70% 0.35 145)";
        var nearest = BarPalette.ToHex(BarPalette.Parse(vivid));

        var settings = Read($$"""{ "BarColor": "{{nearest}}", "BarColorOklch": "{{vivid}}" }""");

        Assert.Equal(vivid, settings.ExactBarColor);
        var (r, g, b) = ColorSpaces.FromOklch(0.7, 0.35, 145);
        Assert.Equal(
            Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255)),
            BarPalette.Parse(settings.BarColor));
    }

    /// <summary>
    /// The file is shared by every copy of the dock, and one from before OKLCH changes the hex and
    /// leaves the exact colour behind: the colour it chose is the one that counts.
    /// </summary>
    [Fact]
    public void AnOlderDockChangingTheColour_IsBelieved()
    {
        var settings = Read("""
            { "BarColor": "#FF8800", "BarColorOklch": "oklch(87.415% 0.06312 279.118)",
              "BarGradientColor": "#102030", "BarGradientColorOklch": "oklch(50% 0.1 120)" }
            """);

        Assert.Equal("#FF8800", settings.ExactBarColor);
        Assert.Equal("#102030", settings.ExactBarGradientColor);
    }

    [Fact]
    public void AnExactColour_StillTheOneBesideIt_IsBelieved_AndCopied()
    {
        const string exact = "oklch(87.415% 0.06312 279.118)";
        var settings = new DockSettings
        {
            BarColor = BarPalette.ToHex(BarPalette.Parse(exact)),
            BarColorOklch = exact,
            BarGradientColor = BarPalette.ToHex(BarPalette.Parse(exact)),
            BarGradientColorOklch = exact
        };

        foreach (var copy in new[] { settings, settings.Clone() })
        {
            Assert.Equal(exact, copy.ExactBarColor);
            Assert.Equal(exact, copy.ExactBarGradientColor);
        }
    }

    /// <summary>A colour written into <c>BarColor</c> as <c>oklch()</c> by hand is read too.</summary>
    [Fact]
    public void AnOklchWrittenByHand_IsRead()
    {
        var settings = Read("""{ "BarColor": "oklch(62.8% 0.2577 29.23)" }""");

        Assert.Equal(Color.FromRgb(0xFF, 0, 0), BarPalette.Parse(settings.ExactBarColor));
    }

    /// <summary>Every settings file in the wild holds hex, and its dock comes up as it was.</summary>
    [Fact]
    public void AFileOfHex_IsReadAsEver()
    {
        var settings = Read("""{ "BarColor": "#102030", "BarGradientColor": "#FF8800" }""");

        Assert.Null(settings.BarColorOklch);
        Assert.Equal("#102030", settings.ExactBarColor);
        Assert.Equal("#FF8800", settings.ExactBarGradientColor);
    }

    [Fact]
    public void ADockToldAnOklchColour_PaintsIt() => OnStaThread(() =>
    {
        var bar = new DockBar(new DockMetrics());

        bar.SetBarAppearance("oklch(62.8% 0.2577 29.23)", 1, "oklch(45.2% 0.3132 264.05)", BarPalette.GradientDirection.Horizontal);

        Assert.Equal(Color.FromArgb(255, 0xFF, 0, 0), bar.BarFill);
        Assert.Equal(Color.FromArgb(255, 0, 0, 0xFF), bar.BarGradient?.End);
    });

    /// <summary>
    /// What the dialog saves is the sliders' own numbers: set exactly, read back exactly, in
    /// OKLCH — and in HSL, unrounded too, rather than through the eight bits of hex.
    /// </summary>
    [Fact]
    public void TheSliders_KeepTheirNumbers_ForTheFile() => OnStaThread(() =>
    {
        var picker = new ColorChannels();

        picker.SetOklch(0.87415, 0.06312, 279.118);
        AssertKept(picker.Oklch);

        // The box's rounded colour coming back changes nothing.
        picker.Color = picker.Color;
        AssertKept(picker.Oklch);

        // A grey keeps the hue it was given.
        picker.SetOklch(0.6, 0, 200);
        picker.Model = ColorModel.Hsl;
        Assert.Equal(200, picker.Oklch.H, 3);
    });

    /// <summary>To well past the places the file is written to.</summary>
    private static void AssertKept((double L, double C, double H) oklch)
    {
        Assert.Equal(0.87415, oklch.L, 9);
        Assert.Equal(0.06312, oklch.C, 9);
        Assert.Equal(279.118, oklch.H, 9);
    }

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
