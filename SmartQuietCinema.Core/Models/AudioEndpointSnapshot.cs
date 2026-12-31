using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Core.Models
{
    /// <summary>
    /// The active render endpoints at one point in time, with the endpoints of virtual audio devices separated from the selectable outputs.
    /// </summary>
    /// <param name="VirtualEndpointIds">Opaque IDs of every endpoint of the preferred virtual device that can be captured. Processing requires exactly one.</param>
    /// <param name="OutputDevices">All other active render endpoints. No endpoint of a known virtual device is listed here, whether it is used or not.</param>
    /// <param name="DefaultOutputId">The opaque ID of the current Windows default multimedia output, or null when there is none. It can name the virtual endpoint.</param>
    /// <param name="VirtualEndpointError">Why the only virtual endpoint cannot be used now, or null. <see cref="VirtualEndpointSelector"/> decides this.</param>
    public sealed record AudioEndpointSnapshot(IReadOnlyList<string> VirtualEndpointIds, IReadOnlyList<AudioOutputDevice> OutputDevices, string? DefaultOutputId, AudioRoutingException? VirtualEndpointError = null)
    {
        /// <summary>Gets why processing cannot be activated regardless of the selected output, or null when exactly one usable virtual endpoint exists.</summary>
        public AudioProcessingFailure? VirtualEndpointProblem => VirtualEndpointIds.Count switch
        {
            0 => AudioProcessingFailure.VirtualEndpointMissing,
            1 => VirtualEndpointError?.Failure,
            _ => AudioProcessingFailure.MultipleVirtualEndpoints,
        };

        /// <summary>
        /// Chooses the output to preselect: the current Windows default when processed audio can be played there, otherwise the only
        /// compatible output. Returns null when the choice would be a guess between several outputs.
        /// </summary>
        /// <returns>The output to preselect, or null.</returns>
        public AudioOutputDevice? FindPreferredOutput()
        {
            AudioOutputDevice[] targets = OutputDevices.Where(device => device.IsRouteTarget).ToArray();
            return targets.FirstOrDefault(device => IsSameEndpoint(device.Id, DefaultOutputId)) ?? (targets.Length == 1 ? targets[0] : null);
        }

        /// <summary>Finds a listed output by its opaque ID, whether or not it can play processed audio.</summary>
        /// <param name="outputId">The requested endpoint ID, or null.</param>
        /// <returns>The output, or null when it is absent or inactive.</returns>
        public AudioOutputDevice? FindOutput(string? outputId) => OutputDevices.FirstOrDefault(device => IsSameEndpoint(device.Id, outputId));

        /// <summary>Finds a compatible output by its opaque ID.</summary>
        /// <param name="outputId">The requested endpoint ID, or null.</param>
        /// <returns>The output, or null when it is absent, inactive, or cannot play processed audio.</returns>
        public AudioOutputDevice? FindRouteTarget(string? outputId) => OutputDevices.FirstOrDefault(device => device.IsRouteTarget && IsSameEndpoint(device.Id, outputId));

        /// <summary>Compares opaque endpoint IDs the way the Windows device APIs do.</summary>
        /// <param name="left">The first ID, or null.</param>
        /// <param name="right">The second ID, or null.</param>
        /// <returns>Whether both IDs name the same endpoint or both are null.</returns>
        internal static bool IsSameEndpoint(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
