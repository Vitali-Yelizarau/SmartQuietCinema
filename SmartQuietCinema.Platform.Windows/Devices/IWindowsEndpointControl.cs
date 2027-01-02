namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>The function that enables a disabled audio endpoint. Separated from all queries, and replaced in every test.</summary>
internal interface IWindowsEndpointControl
{
    /// <summary>Asks Windows to enable an endpoint.</summary>
    /// <param name="endpointId">The endpoint ID from an inspection directly before.</param>
    /// <returns>The HRESULT. It is no proof of the effect.</returns>
    /// <exception cref="PlatformNotSupportedException">This Windows version does not offer the function.</exception>
    int Enable(string endpointId);
}
