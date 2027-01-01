using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>One open process of an application with audio. It translates between the stored form of Windows and the meaning for the rules in Core.</summary>
    /// <param name="process">The open process. This object disposes it.</param>
    /// <param name="sessions">Its playback sessions.</param>
    /// <param name="findRecording">Tells what is known about recording streams of the application. Asked only when it is needed.</param>
    /// <param name="policy">The interface of Windows.</param>
    /// <param name="isActive">Tells whether a render endpoint is active.</param>
    internal sealed class WindowsAudioApplication(IWindowsProcess process, IReadOnlyList<ApplicationSession> sessions, Func<CommunicationEvidence> findRecording, IAudioPolicyConfig policy, Func<string, bool> isActive) : IAudioApplication
    {
        /// <summary>
        /// HRESULT_FROM_WIN32(ERROR_INVALID_PARAMETER): Windows knows no application with audio behind the process. Observed for helper processes, directly after
        /// a start, after the end, and for an ID that does not exist.
        /// </summary>
        internal const int NotAnsweringResult = unchecked((int)0x80070057);
        internal const int AccessDeniedResult = unchecked((int)0x80070005); // E_ACCESSDENIED
        private const int CommunicationsRole = 2; // ERole.eCommunications. Only read, never written.
        private string? _displayName;
        private ApplicationEvidence? _evidence;
        private CommunicationEvidence? _communication;

        /// <inheritdoc />
        public ApplicationIdentity Identity => process.Identity;

        /// <inheritdoc />
        public ApplicationEvidence Evidence => _evidence ??= process.ReadEvidence();

        /// <inheritdoc />
        public string DisplayName => _displayName ??= process.ReadDisplayName();

        /// <inheritdoc />
        public IReadOnlyList<ApplicationSession> Sessions => sessions;

        /// <inheritdoc />
        public CommunicationEvidence Communication => _communication ??= findRecording() | ReadSign(isRecording: true, [0, 1, CommunicationsRole], CommunicationEvidence.RecordingAssignment) | ReadSign(isRecording: false, [CommunicationsRole], CommunicationEvidence.CommunicationsAssignment);

        /// <inheritdoc />
        public ApplicationPreference Read(RoutedRenderRole role)
        {
            AudioPolicyAnswer answer;
            try { answer = policy.Read(process.Id, isRecording: false, GetNativeRole(role)); }
            catch (PlatformNotSupportedException) { return ApplicationPreference.Unconfirmed(ApplicationPreferenceState.Unsupported); }

            // Only the exact success counts. Another positive result has no known meaning.
            if (answer.Result == 0)
            {
                if (answer.Value.Length == 0) return ApplicationPreference.Default;
                return StoredEndpointId.TryParse(answer.Value) is string id ? ApplicationPreference.ForEndpoint(id, isActive(id)) : ApplicationPreference.Unconfirmed(ApplicationPreferenceState.Unknown);
            }

            return ApplicationPreference.Unconfirmed(answer.Result switch
            {
                NotAnsweringResult => process.HasExited ? ApplicationPreferenceState.ProcessEnded : ApplicationPreferenceState.NotAnswering,
                AccessDeniedResult => ApplicationPreferenceState.AccessDenied,
                _ => ApplicationPreferenceState.Unknown,
            });
        }

        /// <inheritdoc />
        public void Assign(RoutedRenderRole role, string? endpointId)
        {
            string? stored = endpointId is null ? null : StoredEndpointId.Create(endpointId);
            // The open handle reserves the ID, so Windows cannot apply the request to another program, even if the process ends after this check.
            if (process.HasExited) throw new InvalidOperationException("The process of the application has ended.");
            Marshal.ThrowExceptionForHR(policy.Write(process.Id, role, stored));
        }

        /// <summary>Closes the process.</summary>
        public void Dispose() => process.Dispose();

        /// <summary>Converts a role to the native <c>ERole</c> value.</summary>
        /// <param name="role">The role.</param>
        /// <returns>The native value.</returns>
        internal static int GetNativeRole(RoutedRenderRole role) => role switch
        {
            RoutedRenderRole.Console => 0,
            RoutedRenderRole.Multimedia => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(role)),
        };

        /// <summary>Checks whether a device is assigned that indicates conversations.</summary>
        /// <param name="isRecording">Whether to look at recording devices.</param>
        /// <param name="roles">The native roles.</param>
        /// <param name="sign">The sign for an assigned device.</param>
        /// <returns>The sign, nothing, or an unknown result when a query failed. An unknown one only prevents the automatic selection.</returns>
        private CommunicationEvidence ReadSign(bool isRecording, int[] roles, CommunicationEvidence sign)
        {
            CommunicationEvidence found = CommunicationEvidence.None;
            foreach (int role in roles)
            {
                AudioPolicyAnswer answer;
                try { answer = policy.Read(process.Id, isRecording, role); }
                catch (Exception) { return found | CommunicationEvidence.Unknown; }
                found |= answer.Result != 0 ? CommunicationEvidence.Unknown : answer.Value.Length > 0 ? sign : CommunicationEvidence.None;
            }

            return found;
        }
    }
}
