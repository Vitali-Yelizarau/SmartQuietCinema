using SmartQuietCinema.Platform.Windows.Routing;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>Enables an endpoint with the undocumented function of <see cref="PolicyConfigClient"/>. Never used by a test or on a development computer without the owner.</summary>
internal sealed class WindowsEndpointControl : IWindowsEndpointControl
{
    /// <inheritdoc />
    public int Enable(string endpointId) => PolicyConfigClient.EnableEndpoint(endpointId);
}
