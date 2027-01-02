namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>
/// The functions of Windows that <see cref="WindowsVbCableDeviceEnabler"/> needs in addition to the queries of <see cref="IWindowsDeviceSource"/>. The tests replace them, so
/// no test can change a real device.
/// </summary>
internal interface IWindowsDeviceControl
{
    /// <summary>Gets the handle of a device that exists now.</summary>
    /// <param name="instanceId">The instance ID.</param>
    /// <param name="node">The handle.</param>
    /// <returns>The <c>CONFIGRET</c> result.</returns>
    uint Locate(string instanceId, out uint node);

    /// <summary>Enables a device. This is the only function of the application that changes one.</summary>
    /// <param name="node">The handle.</param>
    /// <returns>The <c>CONFIGRET</c> result.</returns>
    uint Enable(uint node);

    /// <summary>Converts a result to the error code of Windows with the same meaning. It changes nothing.</summary>
    /// <param name="result">The <c>CONFIGRET</c> result.</param>
    /// <param name="fallback">The error for a result without an equivalent.</param>
    /// <returns>The Win32 error.</returns>
    uint ToWindowsError(uint result, uint fallback);
}
