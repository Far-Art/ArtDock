using System.Windows;

namespace ArtDock.Services;

/// <summary>
/// Where an item drawn by its file's thumbnail puts the file's type icon — off its bottom-right
/// corner — so a page or a frame on the dock still says what opens it.
/// </summary>
/// <remarks>
/// <para>
/// Placed against the item's own square, the one its thumbnail is fitted into, and drawn by the
/// item over the thumbnail (<c>DockItemVisual</c>): the thumbnail is left as it is, the same size
/// and in the same place as without it, and the icon is the same size on every item whatever the
/// shape of its picture.
/// </para>
/// <para>
/// It hangs a little off the square's right edge and a third of it below the bottom, over the
/// bar, without anything else moving to make room — <see cref="Place.Default"/>, chosen on the
/// dock on 2026-12-01 with sliders made for the purpose and taken out once it was.
/// </para>
/// </remarks>
public static class ThumbnailBadge
{
    /// <summary>The type icon's side, as a share of the item's square.</summary>
    public const double Share = 0.4;

    /// <summary>The gap between the type icon and the square's edges, as a share of the icon.</summary>
    public const double Margin = 0.06;

    /// <summary>
    /// Where the type icon sits, along each side of the item's square: from 0 to 1 it moves
    /// across the room it has inside the margin — 0 at the left or the top, 1 at the right or the
    /// bottom — and below 0 or above 1 on past the edge, one icon and its margins for each 1.
    /// </summary>
    public sealed record Place(double Across, double Down)
    {
        /// <summary>Where it sits on the dock: 110% across and 130% down.</summary>
        public static Place Default { get; } = new(1.1, 1.3);
    }

    /// <summary>
    /// Where the type icon's near edge falls along one side of the square, for a place along it.
    /// </summary>
    /// <param name="place">0 to 1 inside the margin; past either, on past the edge.</param>
    /// <param name="length">The square's side.</param>
    /// <param name="side">The type icon's side.</param>
    public static double Along(double place, double length, double side)
    {
        var margin = side * Margin;
        var step = side + (2 * margin);
        return place < 0 ? margin + (place * step)
            : place > 1 ? length - side - margin + ((place - 1) * step)
            : margin + (place * (length - side - (2 * margin)));
    }

    /// <summary>The type icon's rectangle on an item whose picture is fitted into <paramref name="square"/>.</summary>
    public static Rect In(Rect square, Place place)
    {
        var side = Math.Min(square.Width, square.Height) * Share;
        return new Rect(
            square.X + Along(place.Across, square.Width, side),
            square.Y + Along(place.Down, square.Height, side),
            side,
            side);
    }
}
