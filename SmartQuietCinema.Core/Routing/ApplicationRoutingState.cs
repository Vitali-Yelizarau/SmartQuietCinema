using System.Text.Json;
using System.Text.Json.Serialization;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>What must happen to one role of an application when processing ends.</summary>
    /// <param name="OriginalEndpointId">The own output that the user had assigned.</param>
    /// <param name="TemporaryEndpointId">What SmartQuietCinema assigned instead: an endpoint, or null for the default output. Only this value may be replaced later.</param>
    internal sealed record ApplicationRoleRecovery(string OriginalEndpointId, string? TemporaryEndpointId);

    /// <summary>
    /// The unfinished restoration of one application. A role without an entry is not owned. That includes a role that had the default output or a missing device:
    /// it does not bypass processing, so it is never changed and needs no restoration.
    /// </summary>
    /// <param name="Application">The application.</param>
    /// <param name="DisplayName">The name for the user, because a closed application cannot be asked for it. It must not be used to recognize the application.</param>
    /// <param name="Evidence">What was known about the program, to recognize another one at the same path.</param>
    /// <param name="RecordedUtc">When the outputs were taken over. For the information of the user; no entry expires by itself.</param>
    /// <param name="Console">The console role, or null when it is not owned or is resolved.</param>
    /// <param name="Multimedia">The multimedia role, or null when it is not owned or is resolved.</param>
    internal sealed record ApplicationRecoveryEntry(ApplicationIdentity Application, string DisplayName, ApplicationEvidence Evidence, DateTimeOffset RecordedUtc, ApplicationRoleRecovery? Console, ApplicationRoleRecovery? Multimedia)
    {
        /// <summary>Gets the recovery information of a role, or null when it is not owned.</summary>
        /// <param name="role">The role.</param>
        public ApplicationRoleRecovery? this[RoutedRenderRole role] => role == RoutedRenderRole.Console ? Console : Multimedia;

        /// <summary>Gets whether no role is owned anymore.</summary>
        [JsonIgnore]
        public bool IsResolved => Console is null && Multimedia is null;

        /// <summary>Replaces the recovery information of a role.</summary>
        /// <param name="role">The role.</param>
        /// <param name="recovery">The new information, or null when the role is resolved.</param>
        /// <returns>The changed entry.</returns>
        public ApplicationRecoveryEntry With(RoutedRenderRole role, ApplicationRoleRecovery? recovery) => role == RoutedRenderRole.Console ? this with { Console = recovery } : this with { Multimedia = recovery };
    }

    /// <summary>
    /// Everything another process needs to give the applications their outputs back. It is stored before the first change. The file contains paths of
    /// applications, so an entry is removed as soon as it is resolved. It is separate from <see cref="RoutingRecoveryState"/>, because an application that
    /// is closed can keep its entry much longer than the default outputs of the system.
    /// </summary>
    /// <param name="Version">The format version.</param>
    /// <param name="Entries">The unfinished restorations, one per application.</param>
    internal sealed record ApplicationRoutingState(int Version, IReadOnlyList<ApplicationRecoveryEntry> Entries)
    {
        /// <summary>The only supported format version. Increase it when the meaning of a stored value changes.</summary>
        public const int CurrentVersion = 1;

        /// <summary>A state without any entry.</summary>
        public static readonly ApplicationRoutingState Empty = new(CurrentVersion, []);

        /// <summary>Finds the entry of an application.</summary>
        /// <param name="application">The application.</param>
        /// <returns>The entry, or null.</returns>
        public ApplicationRecoveryEntry? Find(ApplicationIdentity application) => Entries.FirstOrDefault(entry => entry.Application == application);

        /// <summary>Adds or replaces the entry of its application. A resolved entry is removed.</summary>
        /// <param name="entry">The entry.</param>
        /// <returns>The changed state.</returns>
        public ApplicationRoutingState With(ApplicationRecoveryEntry entry)
        {
            IEnumerable<ApplicationRecoveryEntry> others = Entries.Where(other => other.Application != entry.Application);
            return this with { Entries = entry.IsResolved ? [.. others] : [.. others, entry] };
        }

        /// <summary>Converts the state to the stored text.</summary>
        /// <returns>The JSON text.</returns>
        public string Serialize() => JsonSerializer.Serialize(this, ApplicationRoutingJson.Default.ApplicationRoutingState);

        /// <summary>Reads stored text and rejects anything that could lead to a wrong restoration.</summary>
        /// <param name="content">The stored text.</param>
        /// <returns>The validated state.</returns>
        /// <exception cref="InvalidDataException">The text is damaged, incomplete, contradictory, or has an unsupported version.</exception>
        public static ApplicationRoutingState Parse(string content)
        {
            ApplicationRoutingState? state;
            // The message of the JSON error is left out of the text, because it can quote the content.
            try { state = JsonSerializer.Deserialize(content, ApplicationRoutingJson.Default.ApplicationRoutingState); }
            catch (JsonException) { throw new InvalidDataException("The application routing state is not readable."); }

            if (state is null) throw new InvalidDataException("The application routing state is empty.");
            if (state.Version != CurrentVersion) throw new InvalidDataException($"The application routing state has the unsupported version {state.Version}.");
            foreach (ApplicationRecoveryEntry? entry in state.Entries)
            {
                // The serializer checks neither the elements of a list nor the range of an enumeration.
                if (entry is null || !Enum.IsDefined(entry.Application.Kind) || string.IsNullOrWhiteSpace(entry.Application.Key)) throw new InvalidDataException("The application routing state does not name an application.");
                if (entry.IsResolved) throw new InvalidDataException("The application routing state contains an entry without a role.");
                foreach (ApplicationRoleRecovery role in new[] { entry.Console, entry.Multimedia }.OfType<ApplicationRoleRecovery>())
                {
                    if (string.IsNullOrWhiteSpace(role.OriginalEndpointId)) throw new InvalidDataException("The application routing state does not name an original output.");
                    if (role.TemporaryEndpointId is not null && string.IsNullOrWhiteSpace(role.TemporaryEndpointId)) throw new InvalidDataException("The application routing state contains an empty temporary output.");
                    if (AudioEndpointSnapshot.IsSameEndpoint(role.OriginalEndpointId, role.TemporaryEndpointId)) throw new InvalidDataException("The application routing state names the temporary output as the original one.");
                }
            }

            if (state.Entries.DistinctBy(entry => entry.Application).Count() != state.Entries.Count) throw new InvalidDataException("The application routing state names an application twice.");
            return state;
        }
    }

    /// <summary>Generated serializer for the application routing state. It rejects missing and null values instead of filling in defaults.</summary>
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, UseStringEnumConverter = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(ApplicationRoutingState))]
    internal sealed partial class ApplicationRoutingJson : JsonSerializerContext;
}
