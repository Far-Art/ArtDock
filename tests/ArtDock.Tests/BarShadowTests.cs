using System.Windows;
using System.Windows.Media;
using ArtDock.Controls;
using ArtDock.Dock;

namespace ArtDock.Tests;

/// <summary>
/// Covers the shape of the bar's shadow, which two things draw and must agree on: the dock
/// itself while the blur is off, and the acrylic sheet behind it while the blur is on.
/// </summary>
public class BarShadowTests
{
    private static readonly Rect Bar = new(100, 60, 400, 70);
    private const double Radius = 28;

    private static BarShadow.Ring[] Rings(Rect bar, double radius, double scale)
    {
        var rings = new BarShadow.Ring[BarShadow.RingCount];
        BarShadow.Rings(bar, radius, scale, rings);
        return rings;
    }

    [Fact]
    public void ThereIsARingForEveryLayerOfEveryPass()
    {
        Assert.Equal(BarShadow.Passes.Sum(pass => pass.Layers), BarShadow.RingCount);

        var rings = Rings(Bar, Radius, 1);
        for (var pass = 0; pass < BarShadow.Passes.Count; pass++)
        {
            Assert.Equal(BarShadow.Passes[pass].Layers, rings.Count(ring => ring.Pass == pass));
        }
    }

    [Fact]
    public void EachPassIsPaintedFromItsOutermostRingInward()
    {
        var rings = Rings(Bar, Radius, 1);
        for (var i = 1; i < rings.Length; i++)
        {
            if (rings[i].Pass == rings[i - 1].Pass)
            {
                Assert.True(rings[i].Bounds.Width < rings[i - 1].Bounds.Width, $"ring {i} is wider than the one before it");
            }
        }
    }

    /// <summary>
    /// The sheet is the same size as the dock's window and draws the shadow while the blur is
    /// on, so the room the window keeps around the bar is all the room the shadow has: any of
    /// it past the window's edge would be cut off in a hard line.
    /// </summary>
    [Fact]
    public void TheWindowsSlack_HoldsTheWholeShadow()
    {
        foreach (var ring in Rings(Bar, Radius, 1))
        {
            Assert.True(ring.Bounds.Left >= Bar.Left - DockBar.SideInset, $"a ring reaches {Bar.Left - ring.Bounds.Left} past the bar's left end");
            Assert.True(ring.Bounds.Right <= Bar.Right + DockBar.SideInset, $"a ring reaches {ring.Bounds.Right - Bar.Right} past the bar's right end");
            Assert.True(ring.Bounds.Bottom <= Bar.Bottom + DockBar.BottomInset, $"a ring reaches {ring.Bounds.Bottom - Bar.Bottom} below the bar");
            Assert.True(ring.Bounds.Bottom <= Bar.Bottom + BarShadow.Reach);
        }
    }

    /// <summary>
    /// What the dock paints, invisibly, while the sheet draws the bar is the bar and the
    /// outermost ring of each pass. That is the whole of what the shadow covered when the dock
    /// drew it — the area that took clicks and drops then, and must go on taking them.
    /// </summary>
    [Fact]
    public void TheOutermostRings_CoverEveryRingOfTheirPass()
    {
        foreach (var ring in Rings(Bar, Radius, 1))
        {
            var outermost = BarShadow.Outermost(Bar, Radius, ring.Pass);
            Assert.True(outermost.Bounds.Contains(ring.Bounds), $"a ring of pass {ring.Pass} lies outside that pass's outermost");
            Assert.True(outermost.Radius >= ring.Radius);
        }
    }

    [Fact]
    public void TheOutermostRing_IsTheFirstPaintedOfItsPass()
    {
        var rings = Rings(Bar, Radius, 1);
        for (var pass = 0; pass < BarShadow.Passes.Count; pass++)
        {
            var first = rings.First(ring => ring.Pass == pass);
            var outermost = BarShadow.Outermost(Bar, Radius, pass);
            Assert.Equal(outermost.Bounds, first.Bounds);
            Assert.Equal(outermost.Radius, first.Radius, 9);
        }
    }

    /// <summary>
    /// The sheet draws in device pixels, the dock in DIPs; at 150% the sheet's shadow has to be
    /// the dock's, one and a half times the size, and nothing else.
    /// </summary>
    [Fact]
    public void InDevicePixels_TheShadowIsTheSameShapeScaled()
    {
        const double scale = 1.5;
        var dips = Rings(Bar, Radius, 1);
        var pixels = Rings(new Rect(Bar.X * scale, Bar.Y * scale, Bar.Width * scale, Bar.Height * scale), Radius * scale, scale);

        for (var i = 0; i < dips.Length; i++)
        {
            Assert.Equal(dips[i].Bounds.X * scale, pixels[i].Bounds.X, 9);
            Assert.Equal(dips[i].Bounds.Y * scale, pixels[i].Bounds.Y, 9);
            Assert.Equal(dips[i].Bounds.Width * scale, pixels[i].Bounds.Width, 9);
            Assert.Equal(dips[i].Bounds.Height * scale, pixels[i].Bounds.Height, 9);
            Assert.Equal(dips[i].Radius * scale, pixels[i].Radius, 9);
        }
    }

    /// <summary>
    /// How dark the stack of rings makes a point, at full strength: every ring that holds it,
    /// each at its own alpha, laid over one another.
    /// </summary>
    private static double Coverage(BarShadow.Ring[] rings, Point point)
    {
        var clear = 1.0;
        foreach (var ring in rings)
        {
            if (new RectangleGeometry(ring.Bounds, ring.Radius, ring.Radius).FillContains(point))
            {
                clear *= 1 - (ring.Alpha / 255.0);
            }
        }

        return 1 - clear;
    }

    /// <summary>
    /// What a real blurred shadow would make the point straight below the bar's middle, at
    /// <paramref name="below"/> DIPs under its bottom edge: each pass a Gaussian blur of the bar
    /// drawn in by its spread and pushed down by its offset, the two laid over one another.
    /// </summary>
    private static double Blurred(double below)
    {
        var clear = 1.0;
        foreach (var pass in BarShadow.Passes)
        {
            var past = below - pass.Spread - pass.OffsetY;
            clear *= 1 - (pass.Peak * BarShadow.Normal(-past / pass.Sigma));
        }

        return 1 - clear;
    }

    /// <summary>
    /// The point of the rings: below the bar, where the shadow is seen most, the stack is the
    /// blur it stands for, to within the step one ring's band can be off by.
    /// </summary>
    [Fact]
    public void BelowTheBar_TheRingsAreTheBlur()
    {
        var rings = Rings(Bar, Radius, 1);
        for (var below = 0.25; below < BarShadow.Reach; below += 0.5)
        {
            var point = new Point(Bar.X + (Bar.Width / 2), Bar.Bottom + below);
            var expected = Blurred(below);
            var actual = Coverage(rings, point);

            // Past where the rings begin, the blur is under two steps of alpha and is let go.
            Assert.True(Math.Abs(expected - actual) <= Math.Max(0.02, expected * 0.1) || expected < 2.5 / 255,
                $"{below} DIP below the bar the rings make {actual:F3} where the blur is {expected:F3}");
        }
    }

    /// <summary>
    /// Lit from above: darkest below the bar, lighter beside it, faintest above — the shadow
    /// has a direction, rather than being a halo the same all round.
    /// </summary>
    [Fact]
    public void TheShadowFallsBelow_MoreThanBeside_MoreThanAbove()
    {
        var rings = Rings(Bar, Radius, 1);
        foreach (var away in new[] { 1.0, 3, 6, 10 })
        {
            var below = Coverage(rings, new Point(Bar.X + (Bar.Width / 2), Bar.Bottom + away));
            var beside = Coverage(rings, new Point(Bar.Right + away, Bar.Y + (Bar.Height / 2)));
            var above = Coverage(rings, new Point(Bar.X + (Bar.Width / 2), Bar.Top - away));

            Assert.True(below > beside, $"{away} DIP out, below is {below:F3} and beside {beside:F3}");
            Assert.True(beside > above, $"{away} DIP out, beside is {beside:F3} and above {above:F3}");
        }
    }

    /// <summary>
    /// No ring lies wholly under the bar, where it would be drawn on every frame of the wave
    /// for nothing: each reaches out from behind it somewhere, below at least.
    /// </summary>
    [Fact]
    public void EveryRing_ShowsBelowTheBar()
    {
        foreach (var ring in Rings(Bar, Radius, 1))
        {
            Assert.True(ring.Bounds.Bottom > Bar.Bottom, $"a ring of pass {ring.Pass} ends {Bar.Bottom - ring.Bounds.Bottom} above the bar's bottom");
            Assert.True(ring.Alpha > 0);
        }
    }

    [Theory]
    [InlineData(0.001)]
    [InlineData(0.0228)]
    [InlineData(0.5)]
    [InlineData(0.8413)]
    [InlineData(0.999)]
    public void TheInverseNormal_UndoesTheNormal(double share) =>
        Assert.Equal(share, BarShadow.Normal(BarShadow.InverseNormal(share)), 6);

    public static TheoryData<string> Profiles => new() { "Bar", "Menu" };

    private static BarShadow.Profile Profile(string name) => name == "Menu" ? BarShadow.Menu : BarShadow.Bar;

    /// <summary>
    /// At full strength, each band is what the pass's rings stack up to inside its ring — what
    /// the dock, drawing the rings one over another, comes to there.
    /// </summary>
    [Theory]
    [MemberData(nameof(Profiles))]
    public void AtFullStrength_EachBandIsTheStackAtItsRing(string name)
    {
        var profile = Profile(name);
        var bands = profile.BandAlphas(1);
        var index = 0;
        foreach (var pass in profile.Passes)
        {
            var through = 1.0;
            foreach (var alpha in pass.Alphas)
            {
                through *= 1 - (alpha / 255.0);
                Assert.InRange(bands[index++], ((1 - through) * 255) - 0.5, ((1 - through) * 255) + 0.5);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void AtNoStrength_NoBandIsPainted(string name) =>
        Assert.All(Profile(name).BandAlphas(0), alpha => Assert.Equal(0, alpha));

    /// <summary>
    /// Faded, each band is the faded stack, to the nearest step: one fade over the whole pass, as
    /// the dock's is, with nothing lost ring by ring.
    /// </summary>
    [Theory]
    [InlineData("Bar", 0.05)]
    [InlineData("Bar", 0.51)]
    [InlineData("Menu", 0.51)]
    public void Faded_EachBandIsTheFadedStack(string name, double opacity)
    {
        var profile = Profile(name);
        var full = profile.BandAlphas(1);
        var bands = profile.BandAlphas(opacity);
        var index = 0;
        foreach (var pass in profile.Passes)
        {
            var through = 1.0;
            foreach (var alpha in pass.Alphas)
            {
                through *= 1 - (alpha / 255.0);
                var wanted = opacity * (1 - through) * 255;
                Assert.InRange(bands[index], wanted - 0.5, wanted + 0.5);
                Assert.True(bands[index] <= full[index]);
                index++;
            }
        }
    }

    /// <summary>Further in, a pass's band is never fainter: the stack only grows.</summary>
    [Theory]
    [MemberData(nameof(Profiles))]
    public void BandsDarkenInward(string name)
    {
        var profile = Profile(name);
        var bands = profile.BandAlphas(BarShadow.Opacity(BarShadow.DefaultStrength));
        var index = 0;
        foreach (var pass in profile.Passes)
        {
            for (var layer = 0; layer < pass.Layers; layer++, index++)
            {
                if (layer > 0)
                {
                    Assert.True(bands[index] >= bands[index - 1]);
                }
            }
        }
    }

    [Fact]
    public void BandAlphas_HaveOneForEveryRing() =>
        Assert.Equal(BarShadow.RingCount, BarShadow.Bar.BandAlphas(0.5).Length);

    /// <summary>
    /// A pass's rings are concentric — the same distance in from one to the next on every side —
    /// which is what lets the sheet draw the band between two as a stroke.
    /// </summary>
    [Fact]
    public void APassesRingsAreConcentric()
    {
        var rings = Rings(Bar, Radius, 1.5);
        for (var i = 0; i + 1 < rings.Length; i++)
        {
            if (rings[i + 1].Pass != rings[i].Pass)
            {
                continue;
            }

            var (outer, inner) = (rings[i].Bounds, rings[i + 1].Bounds);
            var gap = (outer.Width - inner.Width) / 2;
            Assert.Equal(gap, (outer.Height - inner.Height) / 2, 9);
            Assert.Equal(outer.X + gap, inner.X, 9);
            Assert.Equal(outer.Y + gap, inner.Y, 9);
            Assert.Equal(rings[i].Radius - gap, rings[i + 1].Radius, 9);
        }
    }

    /// <summary>
    /// The bar's shadow is cast from a device pixel in from each end, at any scale, and from the
    /// bar's own top and bottom.
    /// </summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void TheShadow_IsCastFromAPixelInFromEachEnd(double scale)
    {
        var pixel = 1 / scale;
        var cast = BarShadow.CastFrom(Bar, pixel);

        Assert.Equal(Bar.Left + pixel, cast.Left, 9);
        Assert.Equal(Bar.Right - pixel, cast.Right, 9);
        Assert.Equal(Bar.Top, cast.Top, 9);
        Assert.Equal(Bar.Bottom, cast.Bottom, 9);
    }

    [Fact]
    public void ABarNarrowerThanTheInset_CastsFromItsMiddle()
    {
        var cast = BarShadow.CastFrom(new Rect(10, 0, 1, 40), pixel: 1);
        Assert.Equal(0, cast.Width, 9);
        Assert.Equal(10.5, cast.X, 9);
    }
}
