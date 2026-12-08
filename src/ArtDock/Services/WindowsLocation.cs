namespace ArtDock.Services;

/// <summary>What asking Windows for the machine's place brought.</summary>
/// <param name="Place">Latitude and longitude, in degrees; null when none was had.</param>
/// <param name="Denied">Whether none was had because desktop apps may not have the location.</param>
public readonly record struct LocationAnswer((double Latitude, double Longitude)? Place, bool Denied);

/// <summary>
/// Where Windows' location puts the machine, when the user lets desktop apps have it — for the
/// weather (<see cref="WeatherService"/>) and the sun (<see cref="ThemeScheduler"/>). Windows asks
/// nothing of the user for this.
/// </summary>
public static class WindowsLocation
{
    /// <summary>Asks for the machine's place; a position up to <paramref name="maxAge"/> old will do.</summary>
    public static async Task<LocationAnswer> AskAsync(TimeSpan maxAge, CancellationToken stop)
    {
        try
        {
            var access = await global::Windows.Devices.Geolocation.Geolocator.RequestAccessAsync().AsTask(stop).ConfigureAwait(false);
            if (access != global::Windows.Devices.Geolocation.GeolocationAccessStatus.Allowed)
            {
                return new LocationAnswer(null, Denied: true);
            }

            var position = await new global::Windows.Devices.Geolocation.Geolocator()
                .GetGeopositionAsync(maxAge, TimeSpan.FromSeconds(10))
                .AsTask(stop).ConfigureAwait(false);
            var point = position.Coordinate.Point.Position;
            return new LocationAnswer((point.Latitude, point.Longitude), Denied: false);
        }
        catch (UnauthorizedAccessException)
        {
            return new LocationAnswer(null, Denied: true);
        }
        catch (Exception e) when (e is OperationCanceledException or System.Runtime.InteropServices.COMException)
        {
            return new LocationAnswer(null, Denied: false);
        }
    }
}
