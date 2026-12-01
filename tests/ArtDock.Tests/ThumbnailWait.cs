using System.Windows.Media;
using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Loads a pin's icon as the dock comes to show it: a thumbnail not to be had at once is made
/// on a thread of its own, and the icon is read again once it is there.
/// </summary>
internal static class ThumbnailWait
{
    /// <summary>The pin's icon once its thumbnail has been made, or as it is if none comes in time.</summary>
    public static ImageSource? IconOnceMade(DockItem pin)
    {
        // Not disposed: the thread that makes thumbnails may still be telling it as the wait ends.
        var made = new ManualResetEventSlim();
        void OnMade(string path)
        {
            if (string.Equals(path, pin.TargetPath, StringComparison.OrdinalIgnoreCase))
            {
                made.Set();
            }
        }

        PinnedAppsService.ThumbnailDrawn += OnMade;
        try
        {
            if (PinnedAppsService.ThumbnailFor(pin) is null)
            {
                made.Wait(TimeSpan.FromSeconds(20));
            }

            return PinnedAppsService.LoadIcon(pin);
        }
        finally
        {
            PinnedAppsService.ThumbnailDrawn -= OnMade;
        }
    }
}
