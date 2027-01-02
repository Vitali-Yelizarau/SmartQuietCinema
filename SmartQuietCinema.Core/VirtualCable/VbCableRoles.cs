using System.Text.Json;
using System.Text.Json.Serialization;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>The six default roles of Windows.</summary>
    public enum AudioDefaultRole
    {
        /// <summary>Playback of games and system sounds.</summary>
        PlaybackConsole,

        /// <summary>Playback of music and movies.</summary>
        PlaybackMultimedia,

        /// <summary>Playback of calls.</summary>
        PlaybackCommunications,

        /// <summary>Recording for games and voice commands.</summary>
        RecordingConsole,

        /// <summary>Recording of music and movies.</summary>
        RecordingMultimedia,

        /// <summary>The microphone for calls.</summary>
        RecordingCommunications,
    }

    /// <summary>The default devices before an operation of the driver. It is stored, because the operation can need a restart.</summary>
    /// <param name="Version">The format version.</param>
    /// <param name="SystemStartedUtc">When Windows was started, to recognize the first start after a restart.</param>
    /// <param name="Endpoints">The opaque endpoint ID of every role that had a device.</param>
    public sealed record VbCableRoleRecord(int Version, DateTimeOffset SystemStartedUtc, IReadOnlyDictionary<AudioDefaultRole, string> Endpoints)
    {
        /// <summary>The only supported format version.</summary>
        public const int CurrentVersion = 1;

        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter<AudioDefaultRole>() } };

        /// <summary>Converts the record to text.</summary>
        /// <returns>The JSON text.</returns>
        public string Serialize() => JsonSerializer.Serialize(this, Options);

        /// <summary>Reads stored text.</summary>
        /// <param name="content">The text.</param>
        /// <returns>The record, or null when it is damaged or has another version. Then nothing is known, so nothing is restored.</returns>
        public static VbCableRoleRecord? Parse(string content)
        {
            try { return JsonSerializer.Deserialize<VbCableRoleRecord>(content, Options) is { Version: CurrentVersion, Endpoints: not null } record ? record : null; }
            catch (Exception exception) when (exception is JsonException or NotSupportedException) { return null; }
        }
    }

    /// <summary>What happened to the default devices after an operation of the driver.</summary>
    /// <param name="Restored">The roles that were returned to their device.</param>
    /// <param name="Unrestored">The roles that still have VB-CABLE, for example because the device is not connected.</param>
    public sealed record VbCableRoleResult(IReadOnlyList<AudioDefaultRole> Restored, IReadOnlyList<AudioDefaultRole> Unrestored)
    {
        /// <summary>Nothing had to be restored.</summary>
        public static readonly VbCableRoleResult Unchanged = new([], []);
    }

    /// <summary>
    /// Returns default devices that the setup or the activation of VB-CABLE moved to one of its endpoints. On the physical computer of the project owner the official setup changed
    /// five of the six roles, which made the speakers and the microphone silent.
    /// </summary>
    /// <remarks>
    /// Only a role that names an endpoint of VB-CABLE now and named another device before is changed, and only back to that device. Every other device is a choice of the user.
    /// This is the only place that can change a recording or a communications role. It never does that for the routing of the processing.
    /// </remarks>
    /// <param name="roles">Reads and changes the roles.</param>
    /// <param name="timeProvider">Measures the wait for the confirmation.</param>
    public sealed class VbCableRoleProtection(IAudioDefaultRoles roles, TimeProvider timeProvider)
    {
        /// <summary>How long Windows may take to show a change.</summary>
        private static readonly TimeSpan VerificationTimeout = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan VerificationInterval = TimeSpan.FromMilliseconds(50);

        /// <summary>Records the present devices, except the ones of VB-CABLE: those were chosen before and are kept by never being mentioned.</summary>
        /// <param name="systemStartedUtc">When Windows was started.</param>
        /// <returns>The record.</returns>
        public VbCableRoleRecord Record(DateTimeOffset systemStartedUtc)
            => new(VbCableRoleRecord.CurrentVersion, systemStartedUtc, Enum.GetValues<AudioDefaultRole>().Select(role => (role, id: roles.Read(role))).Where(item => item.id is not null && !roles.IsVbCable(item.id)).ToDictionary(item => item.role, item => item.id!));

        /// <summary>Finds the roles that moved to VB-CABLE since the record. It only reads.</summary>
        /// <param name="record">The record.</param>
        /// <returns>The roles.</returns>
        public IReadOnlyList<AudioDefaultRole> FindMoved(VbCableRoleRecord record) => [.. record.Endpoints.Keys.Where(role => roles.Read(role) is string id && !AudioEndpointSnapshot.IsSameEndpoint(id, record.Endpoints[role]) && roles.IsVbCable(id))];

        /// <summary>Returns every moved role to its device and confirms it. A device that is not available is not replaced by another one.</summary>
        /// <param name="record">The record.</param>
        /// <returns>The result.</returns>
        public async Task<VbCableRoleResult> RestoreAsync(VbCableRoleRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            List<AudioDefaultRole> restored = [], unrestored = [];
            foreach (AudioDefaultRole role in FindMoved(record))
            {
                string target = record.Endpoints[role];
                try
                {
                    // Windows can have returned the role together with another one, and the user can have selected a device meanwhile.
                    if (roles.Read(role) is not string current || !roles.IsVbCable(current)) continue;
                    if (roles.IsActive(target))
                    {
                        roles.Set(role, target);
                        if (await IsConfirmedAsync(role, target).ConfigureAwait(false))
                        {
                            restored.Add(role);
                            continue;
                        }
                    }
                }
                catch (Exception) { } // The role is reported as not restored, and the next attempt checks everything again.

                unrestored.Add(role);
            }

            return new(restored, unrestored);
        }

        /// <summary>Waits until Windows shows a requested device.</summary>
        /// <param name="role">The role.</param>
        /// <param name="endpointId">The requested device.</param>
        /// <returns>Whether it was confirmed.</returns>
        private async Task<bool> IsConfirmedAsync(AudioDefaultRole role, string endpointId)
        {
            long started = timeProvider.GetTimestamp();
            while (!AudioEndpointSnapshot.IsSameEndpoint(roles.Read(role), endpointId))
            {
                if (timeProvider.GetElapsedTime(started) >= VerificationTimeout) return false;
                await Task.Delay(VerificationInterval, timeProvider).ConfigureAwait(false);
            }

            return true;
        }
    }
}
