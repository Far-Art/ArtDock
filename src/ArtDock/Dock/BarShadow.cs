using System.Windows;

namespace ArtDock.Dock;

/// <summary>
/// The bar's drop shadow: rounded rectangles stacked outward from the bar, their alpha adding up
/// towards it, laid out so that together they are a real blurred shadow.
/// </summary>
/// <remarks>
/// <para>
/// Two passes, the way light actually falls on an object held a little above a surface. The
/// contact pass is the shade right where the bar meets the desktop: tight, barely displaced,
/// darkest at the edge, and what keeps the bar from looking pasted on. The key pass is the
/// shadow of the light from above: soft, pushed downward and drawn in a little, so it falls
/// mostly below the bar, less beside it, and hardly at all above it.
/// </para>
/// <para>
/// Each pass is a Gaussian blur of the bar's shape, as a shadow is. Its rings are evenly
/// spaced, each painted at whatever alpha brings the stack to that blur's falloff — so the
/// stack follows the blur's own curve rather than a ramp of its own invention, and no ring is
/// a wide band of one shade with a hard edge, which on a plain desktop read as an outline round
/// the shadow. Rings that would lie wholly under the bar, where nothing of them is seen, are
/// left out.
/// </para>
/// <para>
/// The strength asked for is an opacity over the whole of what is laid out here
/// (<see cref="Opacity"/>), so the shape never changes with it. The slider's full strength is
/// the whole of the layout (<see cref="Strongest"/>).
/// </para>
/// <para>
/// Described here rather than where it is drawn because it is drawn in two places, which must
/// agree: by the dock itself when the blur is off, and by the acrylic sheet behind the bar when
/// the blur is on — the sheet draws the whole bar then, so that nothing of its outline can
/// arrive on screen a frame apart from the blur it sits on.
/// </para>
/// </remarks>
public static class BarShadow
{
    /// <summary>One blurred shadow of the bar, built from rings.</summary>
    public sealed class Pass
    {
        /// <param name="sigma">The blur's standard deviation, in DIPs.</param>
        /// <param name="offsetY">Downward displacement, as if lit from above.</param>
        /// <param name="spread">How much larger than the bar the shape being blurred is;
        /// negative draws it in.</param>
        /// <param name="peak">The opacity the pass reaches where it is darkest, at full strength.</param>
        /// <param name="step">How far apart the rings are, in DIPs.</param>
        public Pass(double sigma, double offsetY, double spread, double peak, double step)
        {
            Sigma = sigma;
            OffsetY = offsetY;
            Spread = spread;
            Peak = peak;

            // From where the falloff fades below two steps of alpha — one at the strength a dock
            // starts with, and past it a tail no one sees and the window would need room for — in
            // to where a ring would lie wholly under the bar: drawn in by more than the pass is
            // pushed down, nothing of it reaches out from behind the bar on any side.
            var outer = -sigma * InverseNormal(2.0 / 255 / peak);
            var spreads = new List<double>();
            var alphas = new List<byte>();
            var covered = 0.0;
            for (var past = outer; spread + past + offsetY > 0; past -= step)
            {
                // Inside this ring and outside the next, the stack should be what the blur is
                // midway between them. Each ring's alpha is whatever takes the stack there from
                // what the rings outside it have made, to the nearest step of alpha it can be
                // painted in — and what one rounds off, the next makes up, so in the faint tail
                // a ring is left out wherever the blur has not yet grown by a whole step.
                var target = peak * Normal(-(past - (step / 2)) / sigma);
                var alpha = (byte)Math.Clamp(Math.Round((1 - ((1 - target) / (1 - covered))) * 255), 0, 255);
                if (alpha == 0)
                {
                    continue;
                }

                covered = 1 - ((1 - covered) * (1 - (alpha / 255.0)));
                spreads.Add(spread + past);
                alphas.Add(alpha);
            }

            Spreads = spreads;
            Alphas = alphas;
        }

        public double Sigma { get; }
        public double OffsetY { get; }
        public double Spread { get; }

        /// <summary>The opacity the pass reaches where it is darkest, at full strength.</summary>
        public double Peak { get; }

        /// <summary>How far past the bar each ring reaches, outermost first, in DIPs.</summary>
        public IReadOnlyList<double> Spreads { get; }

        /// <summary>The alpha each ring is painted at, in the order of <see cref="Spreads"/>.</summary>
        public IReadOnlyList<byte> Alphas { get; }

        /// <summary>How many rings the pass is made of.</summary>
        public int Layers => Spreads.Count;
    }

    /// <summary>
    /// A shadow's shape: its passes, and the rings they come to. The bar's is <see cref="Bar"/>;
    /// a menu, which is a different object in a different light, has its own
    /// (<see cref="Menu"/>).
    /// </summary>
    public sealed class Profile
    {
        public Profile(params Pass[] passes)
        {
            Passes = passes;
            Reach = passes.Max(pass => pass.Spreads[0] + pass.OffsetY) + 2;
            RingCount = passes.Sum(pass => pass.Layers);
        }

        /// <summary>The passes, in the order they are painted.</summary>
        public IReadOnlyList<Pass> Passes { get; }

        /// <summary>The furthest any pass reaches past the shape, offset included, and a little more.</summary>
        public double Reach { get; }

        /// <summary>How many rings the shadow is made of.</summary>
        public int RingCount { get; }

        /// <summary>Every layer of the shadow of a shape — see <see cref="BarShadow.Rings"/>.</summary>
        /// <param name="rings">At least <see cref="RingCount"/> long.</param>
        public void Rings(Rect bar, double radius, double scale, Span<Ring> rings)
        {
            var index = 0;
            for (var pass = 0; pass < Passes.Count; pass++)
            {
                for (var layer = 0; layer < Passes[pass].Layers; layer++)
                {
                    rings[index++] = Layer(bar, radius, scale, pass, layer);
                }
            }
        }

        /// <summary>The outermost ring of one pass — the edge of what that pass covers.</summary>
        public Ring Outermost(Rect bar, double radius, int pass) => Layer(bar, radius, 1, pass, 0);

        /// <summary>
        /// The alpha to paint each ring's band at — the ring less the next one in, or the whole
        /// of the innermost — for the shadow to come out at <paramref name="opacity"/> of its full
        /// self, in the order <see cref="Rings"/> lays the rings out.
        /// </summary>
        /// <remarks>
        /// <para>
        /// For the sheet, which draws the shadow as bands that do not overlap rather than rings
        /// stacked one on another, each band at what the whole stack comes to there. Found on
        /// 2026-11-28, both ways the stack can be drawn there go wrong on the monitor, and in no
        /// screenshot. Faded with an opacity over all the rings, the compositor draws them
        /// through a layer of its own, and the monitor showed that layer out of place: a soft
        /// second edge round the bar, gone with the shadow set to nothing. Each ring faded on its
        /// own instead, most are a step of alpha or two, and the monitor showed the shadow far
        /// fainter than the dock's: a step of black over a dark pixel is lost to rounding, ring
        /// after ring. A band is laid down once, at the whole stack's alpha, and comes out as
        /// the dock's own does.
        /// </para>
        /// <para>
        /// A pass's rings are nested, so inside a ring and outside the next every ring outside it
        /// is laid down too, and the stack is the pass's at that ring. The two passes are bands
        /// each, one over the other, as their rings were.
        /// </para>
        /// </remarks>
        public byte[] BandAlphas(double opacity)
        {
            opacity = double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 1;
            var alphas = new byte[RingCount];
            var index = 0;
            foreach (var pass in Passes)
            {
                // How much of what is behind shows through the pass's stack, so far in.
                var through = 1.0;
                for (var layer = 0; layer < pass.Layers; layer++)
                {
                    through *= 1 - (pass.Alphas[layer] / 255.0);
                    alphas[index++] = (byte)Math.Clamp(Math.Round(opacity * (1 - through) * 255), 0, 255);
                }
            }

            return alphas;
        }

        private Ring Layer(Rect bar, double radius, double scale, int pass, int layer)
        {
            var grow = Passes[pass].Spreads[layer] * scale;
            var width = Math.Max(0, bar.Width + (grow * 2));
            var height = Math.Max(0, bar.Height + (grow * 2));
            return new Ring(
                new Rect(
                    bar.X + ((bar.Width - width) / 2),
                    bar.Y + ((bar.Height - height) / 2) + (Passes[pass].OffsetY * scale),
                    width,
                    height),
                Math.Max(0, radius + grow),
                pass,
                Passes[pass].Alphas[layer]);
        }
    }

    /// <summary>The bar's shadow: the contact pass, then the key pass.</summary>
    public static Profile Bar { get; } = new(
        new Pass(sigma: 1.5, offsetY: 0.75, spread: 0, peak: 0.18, step: 0.5),
        new Pass(sigma: 16, offsetY: 12, spread: -6, peak: 0.5, step: 1.25));

    /// <summary>
    /// A menu's shadow: the same contact pass, and a key pass that stays close and goes all
    /// round — tighter, less pushed down and not drawn in.
    /// </summary>
    /// <remarks>
    /// The bar's own shadow was tried under a menu first, and was reported as no shadow at all:
    /// it is made to fall below a wide, low bar and hardly beside it, and beside a menu it
    /// measured ten levels in 255 — while what is below a menu on the dock is the dock. This one
    /// is near what the theme cast from a menu before the menu's ground was taken away for the
    /// material (a blur of 20 DIPs, 6 down, at a half): drawn at full strength
    /// (<see cref="Strongest"/>) it is a quarter black at the menu's sides, more below and less
    /// above.
    /// </remarks>
    public static Profile Menu { get; } = new(
        new Pass(sigma: 1.5, offsetY: 0.75, spread: 0, peak: 0.18, step: 0.5),
        new Pass(sigma: 7, offsetY: 6, spread: 0, peak: 0.85, step: 0.75));

    /// <summary>The bar's passes: the contact pass, then the key pass.</summary>
    public static IReadOnlyList<Pass> Passes { get; } = Bar.Passes;

    /// <summary>
    /// The opacity the shadow laid out here is drawn at when the setting is at full strength:
    /// the whole of the layout.
    /// </summary>
    /// <remarks>
    /// It was 60% for part of 2026-11-28, chosen on the dock while the blur's sheet still drew
    /// the shadow through a layer the monitor showed out of place — a dark second edge that read
    /// as more shadow than there was. With that gone the shadow was reported faint below and
    /// round the bar, in both modes, and the whole of the layout looked right.
    /// </remarks>
    public const double Strongest = 1.0;

    /// <summary>The strength a dock starts with, 0 to 1: a half since 2026-11-30, as asked.</summary>
    public const double DefaultStrength = 0.5;

    /// <summary>
    /// The strength a window preview's card casts its shadow at, whatever the bar's is: the
    /// dock's own default until 2026-11-30, kept when that was lowered.
    /// </summary>
    public const double CardStrength = 0.85;

    /// <summary>
    /// The opacity at full strength for the shadows under a menu and a window preview's card,
    /// which were not what was found faint and are kept as they were: 60% of their layout.
    /// </summary>
    public const double CardStrongest = 0.6;

    /// <summary>The opacity the shadow is drawn at for a strength of 0 to 1.</summary>
    public static double Opacity(double strength) => Math.Clamp(strength, 0, 1) * Strongest;

    /// <summary>
    /// The furthest any pass reaches past the bar, offset included, and a little more — the room
    /// a window has to keep below the bar for the shadow not to be sliced off in a hard line.
    /// </summary>
    public static double Reach { get; } = Bar.Reach;

    /// <summary>How many rings the bar's shadow is made of.</summary>
    public static int RingCount { get; } = Bar.RingCount;

    /// <summary>One layer of the shadow.</summary>
    /// <param name="Bounds">The rounded rectangle's bounds.</param>
    /// <param name="Radius">Its corner radius.</param>
    /// <param name="Pass">Which of <see cref="Passes"/> it belongs to.</param>
    /// <param name="Alpha">The alpha it is painted at, in black, at full strength.</param>
    public readonly record struct Ring(Rect Bounds, double Radius, int Pass, byte Alpha);

    /// <summary>
    /// Every layer of the shadow of a bar, in the order they are painted: each pass from its
    /// outermost ring inward.
    /// </summary>
    /// <param name="bar">The bar, in whatever units <paramref name="scale"/> says a DIP is.</param>
    /// <param name="radius">The bar's corner radius, in the same units.</param>
    /// <param name="scale">How many of those units make a DIP: 1 to draw in WPF, the display's
    /// scale to draw in device pixels.</param>
    /// <param name="rings">At least <see cref="RingCount"/> long.</param>
    public static void Rings(Rect bar, double radius, double scale, Span<Ring> rings) =>
        Bar.Rings(bar, radius, scale, rings);

    /// <summary>
    /// The outermost ring of one pass — the edge of what that pass covers. Together, those of
    /// every pass are the whole of the shadow's footprint.
    /// </summary>
    public static Ring Outermost(Rect bar, double radius, int pass) =>
        Bar.Outermost(bar, radius, pass);

    /// <summary>How far in from each end of the bar its shadow is cast, in device pixels.</summary>
    /// <remarks>
    /// Asked for on 2026-11-28: cast from the bar's full width, the shadow's darkest part showed
    /// as a line against each end of a dark bar. Drawn in at the sides only; above and below,
    /// the shadow is cast from the bar's own edges.
    /// </remarks>
    public const double EndInset = 1;

    /// <summary>
    /// The shape the bar's shadow is cast from: <paramref name="caster"/>, drawn in by
    /// <see cref="EndInset"/> device pixels at each end.
    /// </summary>
    /// <param name="pixel">How long a device pixel is in the units of <paramref name="caster"/>.</param>
    public static Rect CastFrom(Rect caster, double pixel)
    {
        if (caster.IsEmpty)
        {
            return caster;
        }

        var inset = Math.Min(EndInset * (double.IsFinite(pixel) && pixel > 0 ? pixel : 1), caster.Width / 2);
        return new Rect(caster.X + inset, caster.Y, caster.Width - (2 * inset), caster.Height);
    }

    /// <summary>
    /// How much of a standard normal distribution lies below <paramref name="x"/> — the share
    /// of a blurred edge's shade that reaches a point <paramref name="x"/> standard deviations
    /// inside it. Through the complementary error function, by the Numerical Recipes
    /// Chebyshev fit, good to about one part in ten million.
    /// </summary>
    public static double Normal(double x)
    {
        var z = Math.Abs(x) / Math.Sqrt(2);
        var t = 1 / (1 + (z / 2));
        double[] fit = [-1.26551223, 1.00002368, 0.37409196, 0.09678418, -0.18628806, 0.27886807, -1.13520398, 1.48851587, -0.82215223, 0.17087277];
        var sum = 0.0;
        for (var i = fit.Length - 1; i >= 0; i--)
        {
            sum = (sum * t) + fit[i];
        }

        var erfc = t * Math.Exp((-z * z) + sum);
        return x >= 0 ? 1 - (erfc / 2) : erfc / 2;
    }

    /// <summary>
    /// The point below which a standard normal distribution holds <paramref name="p"/> of its
    /// weight — Acklam's rational approximation, good to about one part in a billion, which is
    /// far finer than any ring can be placed.
    /// </summary>
    public static double InverseNormal(double p)
    {
        if (p <= 0)
        {
            return double.NegativeInfinity;
        }

        if (p >= 1)
        {
            return double.PositiveInfinity;
        }

        const double low = 0.02425;
        double[] a = [-3.969683028665376e+01, 2.209460984245205e+02, -2.759285104469687e+02, 1.383577518672690e+02, -3.066479806614716e+01, 2.506628277459239e+00];
        double[] b = [-5.447609879822406e+01, 1.615858368580409e+02, -1.556989798598866e+02, 6.680131188771972e+01, -1.328068155288572e+01];
        double[] c = [-7.784894002430293e-03, -3.223964580411365e-01, -2.400758277161838e+00, -2.549732539343734e+00, 4.374664141464968e+00, 2.938163982698783e+00];
        double[] d = [7.784695709041462e-03, 3.224671290700398e-01, 2.445134137142996e+00, 3.754408661907416e+00];

        if (p < low)
        {
            var q = Math.Sqrt(-2 * Math.Log(p));
            return (((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5])
                / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }

        if (p > 1 - low)
        {
            var q = Math.Sqrt(-2 * Math.Log(1 - p));
            return -(((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5])
                / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
        }

        var r = p - 0.5;
        var s = r * r;
        return (((((a[0] * s + a[1]) * s + a[2]) * s + a[3]) * s + a[4]) * s + a[5]) * r
            / (((((b[0] * s + b[1]) * s + b[2]) * s + b[3]) * s + b[4]) * s + 1);
    }
}
