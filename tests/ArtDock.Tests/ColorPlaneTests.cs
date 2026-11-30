using System.Runtime.ExceptionServices;
using System.Windows.Media;
using ArtDock.Controls;
using ArtDock.Dock;

namespace ArtDock.Tests;

/// <summary>
/// Holds the colour square to what it shows: the edge of sRGB where Oklab puts it, every colour
/// inside the edge as the sliders make it, and the ring where the sliders say the colour is.
/// </summary>
public class ColorPlaneTests
{
    /// <summary>sRGB's red is on the edge: its chroma is the most there is at its lightness and hue.</summary>
    [Fact]
    public void TheEdge_PassesThroughRed()
    {
        var (l, chroma, hue) = ColorSpaces.ToOklch(1, 0, 0);

        Assert.Equal(chroma, ColorSpaces.MaxChromaAt(l, hue), 3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void BlackAndWhite_HaveNoChromaToGive(double lightness)
    {
        Assert.InRange(ColorSpaces.MaxChromaAt(lightness, 145), 0, 0.001);
    }

    [Theory]
    [InlineData(0.3, 30)]
    [InlineData(0.6, 145)]
    [InlineData(0.8, 260)]
    public void JustInsideTheEdge_IsOnTheScreen_AndJustPastIt_IsNot(double lightness, double hue)
    {
        var edge = ColorSpaces.MaxChromaAt(lightness, hue);

        var inside = ColorSpaces.FromOklch(lightness, edge * 0.99, hue);
        var (_, keptChroma, _) = ColorSpaces.ToOklch(inside.R, inside.G, inside.B);
        Assert.Equal(edge * 0.99, keptChroma, 3);

        // Past the edge the colour comes back with no more chroma than the edge has.
        var past = ColorSpaces.FromOklch(lightness, Math.Min(edge * 1.2, ColorSpaces.MaxChroma), hue);
        var (_, mappedChroma, _) = ColorSpaces.ToOklch(past.R, past.G, past.B);
        Assert.True(mappedChroma <= edge + 0.002);
    }

    /// <summary>
    /// sRGB's corners count as shown — pure blue, whose Oklab round trip misses by a few
    /// ten-millionths — and near-black colours past the edge do not, so the square dims them.
    /// </summary>
    [Fact]
    public void SrgbsCorners_AreShown_AndNoBlackPastTheEdgeIs()
    {
        foreach (var (r, g, b) in new[] { (0.0, 0.0, 1.0), (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (1.0, 1.0, 1.0) })
        {
            var (l, chroma, hue) = ColorSpaces.ToOklch(r, g, b);
            Assert.True(ColorSpaces.IsOnScreen(l, chroma, hue));
        }

        Assert.False(ColorSpaces.IsOnScreen(0.02, 0.05, 30));
    }

    [Fact]
    public void TheOklchSquare_HasAnEdge_AndTheHslSquareDoesNot() => OnStaThread(() =>
    {
        var (oklch, oklchEdge) = ColorPlane.Paint(oklch: true, hue: 260, pixels: 64);
        var (hsl, hslEdge) = ColorPlane.Paint(oklch: false, hue: 260, pixels: 64);

        Assert.Equal(64, oklch.PixelWidth);
        Assert.Equal(64, hsl.PixelHeight);
        Assert.NotNull(oklchEdge);
        Assert.Null(hslEdge);
    });

    /// <summary>
    /// The square's top-left corner is white and its bottom black, whichever square — and the
    /// HSL square's top-right is white too, its lightness all the way up.
    /// </summary>
    [Fact]
    public void TheSquare_RunsFromWhiteAtTheTop_ToBlackAtTheBottom() => OnStaThread(() =>
    {
        foreach (var oklch in new[] { true, false })
        {
            var (picture, _) = ColorPlane.Paint(oklch, hue: 30, pixels: 32);
            var pixels = new byte[32 * 32 * 4];
            picture.CopyPixels(pixels, 32 * 4, 0);

            Color At(int column, int row)
            {
                var i = (row * 32 * 4) + (column * 4);
                return Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]);
            }

            Assert.All(new[] { At(0, 0).R, At(0, 0).G, At(0, 0).B }, value => Assert.InRange(value, 235, 255));
            Assert.All(new[] { At(0, 31).R, At(0, 31).G, At(0, 31).B }, value => Assert.InRange(value, 0, 20));
        }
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
