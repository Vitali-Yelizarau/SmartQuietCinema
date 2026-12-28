using System.Text.Json;
using System.Text.Json.Serialization;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>What must happen to one role when processing ends.</summary>
    /// <param name="OriginalEndpointId">The endpoint of the role before SmartQuietCinema took it over. It equals the virtual endpoint when the role already used it.</param>
    /// <param name="RestorePending">Whether SmartQuietCinema changed the role, or was about to, and has not confirmed its restoration yet.</param>
    internal sealed record RoutingRecoveryRole(string OriginalEndpointId, bool RestorePending);

    /// <summary>
    /// Everything another process needs to undo an interrupted activation. It is stored before the first default output changes, so a
    /// crash at any later moment leaves enough information behind.
    /// </summary>
    /// <param name="Version">The format version.</param>
    /// <param name="OwnerProcessId">The process that activated processing. Diagnostic only: ownership is decided by the store lease.</param>
    /// <param name="ActivatedUtc">When processing was activated. Diagnostic only.</param>
    /// <param name="VirtualEndpointId">The virtual endpoint used by this activation. Its ID can change when the driver is reinstalled.</param>
    /// <param name="Console">The console role.</param>
    /// <param name="Multimedia">The multimedia role.</param>
    internal sealed record RoutingRecoveryState(int Version, int OwnerProcessId, DateTimeOffset ActivatedUtc, string VirtualEndpointId, RoutingRecoveryRole Console, RoutingRecoveryRole Multimedia)
    {
        /// <summary>The only supported format version. Increase it when the meaning of a stored value changes.</summary>
        public const int CurrentVersion = 1;

        /// <summary>Gets the recovery information of one role.</summary>
        /// <param name="role">The role to look up.</param>
        public RoutingRecoveryRole this[RoutedRenderRole role] => role == RoutedRenderRole.Console ? Console : Multimedia;

        /// <summary>Gets whether at least one role still has to be restored.</summary>
        [JsonIgnore]
        public bool HasPendingRoles => Console.RestorePending || Multimedia.RestorePending;

        /// <summary>Marks a role as restored or replaced by the user, so later recoveries leave it alone.</summary>
        /// <param name="role">The resolved role.</param>
        /// <returns>The updated state.</returns>
        public RoutingRecoveryState WithResolved(RoutedRenderRole role)
            => role == RoutedRenderRole.Console ? this with { Console = Console with { RestorePending = false } } : this with { Multimedia = Multimedia with { RestorePending = false } };

        /// <summary>Converts the state to the stored text.</summary>
        /// <returns>The JSON text.</returns>
        public string Serialize() => JsonSerializer.Serialize(this, RoutingRecoveryJson.Default.RoutingRecoveryState);

        /// <summary>Reads stored text and rejects anything that could lead to a wrong restoration.</summary>
        /// <param name="content">The stored text.</param>
        /// <returns>The validated state.</returns>
        /// <exception cref="InvalidDataException">The text is damaged, incomplete, contradictory, or has an unsupported version.</exception>
        public static RoutingRecoveryState Parse(string content)
        {
            RoutingRecoveryState? state;
            try { state = JsonSerializer.Deserialize(content, RoutingRecoveryJson.Default.RoutingRecoveryState); }
            catch (JsonException exception) { throw new InvalidDataException("The routing recovery state is not readable.", exception); }

            if (state is null) throw new InvalidDataException("The routing recovery state is empty.");
            if (state.Version != CurrentVersion) throw new InvalidDataException($"The routing recovery state has the unsupported version {state.Version}.");
            if (string.IsNullOrWhiteSpace(state.VirtualEndpointId)) throw new InvalidDataException("The routing recovery state does not name the virtual endpoint.");
            foreach (RoutingRecoveryRole role in new[] { state.Console, state.Multimedia })
            {
                if (string.IsNullOrWhiteSpace(role.OriginalEndpointId)) throw new InvalidDataException("The routing recovery state does not name an original endpoint.");
                // Restoring such a role would keep the silent virtual endpoint and report success.
                if (role.RestorePending && AudioEndpointSnapshot.IsSameEndpoint(role.OriginalEndpointId, state.VirtualEndpointId))
                    throw new InvalidDataException("The routing recovery state names the virtual endpoint as the original one.");
            }

            return state;
        }
    }

    /// <summary>Generated serializer for the recovery state. It rejects missing and null values instead of filling in defaults.</summary>
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(RoutingRecoveryState))]
    internal sealed partial class RoutingRecoveryJson : JsonSerializerContext;
}
