using NAudio.CoreAudioApi;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Routing;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>Reads all six default roles with the documented MMDevice API and returns them with <see cref="PolicyConfigClient"/>.</summary>
public sealed class WindowsAudioDefaultRoles : IAudioDefaultRoles
{
    /// <inheritdoc />
    public string? Read(AudioDefaultRole role)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.TryGetDefaultAudioEndpoint(GetFlow(role), GetRole(role), out MMDevice? device)) return null;
        using (device) return device?.ID;
    }

    /// <inheritdoc />
    public bool IsActive(string endpointId)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);
        for (int i = 0; i < endpoints.Count; i++)
        {
            using var device = endpoints[i];
            if (string.Equals(device.ID, endpointId, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <inheritdoc />
    public bool IsVbCable(string endpointId) => EndpointIdentity.IsVbCable(endpointId, out _, out _);

    /// <inheritdoc />
    public void Set(AudioDefaultRole role, string endpointId) => PolicyConfigClient.SetDefaultEndpoint(endpointId, (int)GetRole(role));

    /// <summary>Gets the direction of a role.</summary>
    /// <param name="role">The role.</param>
    /// <returns>The direction.</returns>
    private static DataFlow GetFlow(AudioDefaultRole role) => role is AudioDefaultRole.PlaybackConsole or AudioDefaultRole.PlaybackMultimedia or AudioDefaultRole.PlaybackCommunications ? DataFlow.Render : DataFlow.Capture;

    /// <summary>Gets the native role.</summary>
    /// <param name="role">The role.</param>
    /// <returns>The native role.</returns>
    private static Role GetRole(AudioDefaultRole role) => role switch
    {
        AudioDefaultRole.PlaybackConsole or AudioDefaultRole.RecordingConsole => Role.Console,
        AudioDefaultRole.PlaybackMultimedia or AudioDefaultRole.RecordingMultimedia => Role.Multimedia,
        _ => Role.Communications,
    };
}
