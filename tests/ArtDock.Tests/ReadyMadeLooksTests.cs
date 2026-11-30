using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Holds the ready-made looks to their design: a row for each mood of four solids and then four
/// gradients, each set exactly when clicked but for the blur, every colour well inside what the
/// screen shows, gradients between neighbouring hues, and the muted and soft rows quiet.
/// </summary>
public class ReadyMadeLooksTests
{
    private static IEnumerable<ReadyMadeLook> All => ReadyMadeLooks.All;

    /// <summary>
    /// Every colour the looks are made of but the dock's stock pair of before 2026-11-30 — Frost
    /// and the Pastel fade's end — kept among them so a click puts back the look a dock had,
    /// though the frost has blue at full, on the screen's edge, and the pastel is a little more
    /// vivid than the rest.
    /// </summary>
    private static IEnumerable<string> Designed =>
        All.SelectMany(ready => new[] { ready.Look.Color, ready.Look.GradientColor })
            .OfType<string>()
            .Where(color => color != DockSettings.FrostBarColor && color != DockSettings.DefaultBarGradientColor);

    [Fact]
    public void EachRow_IsFourSolids_ThenFourGradients()
    {
        Assert.Equal(["Muted", "Soft", "Vivid", "Blazing"], ReadyMadeLooks.Sections.Select(section => section.NameKey.Split('.')[^1]));
        Assert.All(ReadyMadeLooks.Sections.SelectMany(section => section.Looks.Take(ReadyMadeSection.SolidCount)),
            ready => Assert.False(ready.Look.Gradient));
        Assert.All(ReadyMadeLooks.Sections.SelectMany(section => section.Looks.Skip(ReadyMadeSection.SolidCount)), ready =>
        {
            Assert.True(ready.Look.Gradient);
            Assert.NotNull(ready.Look.GradientColor);
            Assert.NotEqual(BarPalette.Parse(ready.Look.Color), BarPalette.Parse(ready.Look.GradientColor));
        });
    }

    /// <summary>Clicked, a look sets its colours, gradient and opacity — everything but the blur, which is a material's.</summary>
    [Fact]
    public void EachLook_SetsItsColoursAndOpacity_AndLeavesTheBlur()
    {
        foreach (var ready in All)
        {
            Assert.NotNull(ready.Look.Opacity);
            Assert.Null(ready.Look.Blur);

            foreach (var blur in new[] { true, false })
            {
                var settings = new DockSettings { BlurBackground = blur, BarGradient = !ready.Look.Gradient!.Value, BarOpacity = 0.33 };
                ready.Look.ApplyTo(settings);

                Assert.Equal(blur, settings.BlurBackground);
                Assert.Equal(ready.Look.Gradient, settings.BarGradient);
                Assert.Equal(ready.Look.Opacity, settings.BarOpacity);
                Assert.Equal(BarPalette.Parse(ready.Look.Color), BarPalette.Parse(settings.ExactBarColor));
            }
        }
    }

    /// <summary>
    /// Every colour is one the screen shows; all but the blazing row's with room to spare — none at
    /// the edge, where it would clip. The blazing row is at the edge on purpose.
    /// </summary>
    [Fact]
    public void EveryColour_IsOnTheScreen_AndAllButTheBlazing_WellInside()
    {
        foreach (var section in ReadyMadeLooks.Sections)
        {
            var colors = section.Looks.SelectMany(ready => new[] { ready.Look.Color, ready.Look.GradientColor })
                .OfType<string>().Intersect(Designed);
            foreach (var color in colors)
            {
                var (l, c, h) = BarPalette.OklchOf(color);
                Assert.True(ColorSpaces.IsOnScreen(l, c, h), color);
                if (section.Mood != ReadyMadeMood.Blazing)
                {
                    Assert.True(c <= ColorSpaces.MaxChromaAt(l, h) * 0.9 + 1e-9, $"{color} is near the edge of what the screen shows");
                }
            }
        }
    }

    /// <summary>The blazing row is the loudest: fully opaque, and its bright colours at the screen's limit.</summary>
    [Fact]
    public void TheBlazingRow_IsOpaque_AndAtTheLimit()
    {
        var blazing = ReadyMadeLooks.Sections.Single(section => section.Mood == ReadyMadeMood.Blazing);

        Assert.All(blazing.Looks, ready => Assert.Equal(1, ready.Look.Opacity));
        foreach (var ready in blazing.Looks)
        {
            var (l, c, h) = BarPalette.OklchOf(ready.Look.Color);
            Assert.True(c >= ColorSpaces.MaxChromaAt(l, h) * 0.95, $"{ready.NameKey} is not blazing");
        }
    }

    /// <summary>
    /// The muted and soft rows are quiet, at low chroma; the vivid row is not, by design. And a
    /// fade never runs across the wheel, which goes muddy in the middle.
    /// </summary>
    [Fact]
    public void TheQuietRows_AreQuiet_AndNoFadeCrossesTheWheel()
    {
        var quiet = ReadyMadeLooks.Sections.Where(section => section.Mood == ReadyMadeMood.Quiet).SelectMany(section => section.Looks)
            .SelectMany(ready => new[] { ready.Look.Color, ready.Look.GradientColor }).OfType<string>();
        foreach (var color in quiet.Intersect(Designed))
        {
            Assert.True(BarPalette.OklchOf(color).C <= 0.07, $"{color} is louder than a bar should be");
        }

        // Vivid against each hue's own limit: cyan can have far less chroma than red, and a vivid
        // cyan at 0.095 is as far towards its limit as a vivid red at 0.17.
        var loud = ReadyMadeLooks.Sections.Where(section => section.Mood != ReadyMadeMood.Quiet)
            .SelectMany(section => section.Looks);
        foreach (var ready in loud)
        {
            var (l, c, h) = BarPalette.OklchOf(ready.Look.Color);
            Assert.True(c >= ColorSpaces.MaxChromaAt(l, h) * 0.75, ready.NameKey + " is not vivid");
        }

        foreach (var ready in All.Where(ready => ready.Look.Gradient == true))
        {
            var (_, startChroma, startHue) = BarPalette.OklchOf(ready.Look.Color);
            var (_, endChroma, endHue) = BarPalette.OklchOf(ready.Look.GradientColor);
            if (startChroma < 0.02 || endChroma < 0.02)
            {
                continue;
            }

            var apart = Math.Abs(startHue - endHue) % 360;
            Assert.True(Math.Min(apart, 360 - apart) <= 90, $"{ready.NameKey} fades across the wheel");
        }
    }

    [Fact]
    public void EachLook_HasAName_OnceEach()
    {
        var names = All.Select(ready => ready.NameKey).ToList();

        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(names, name => Assert.StartsWith("Settings.Appearance.ReadyMade.", name));
    }
}
