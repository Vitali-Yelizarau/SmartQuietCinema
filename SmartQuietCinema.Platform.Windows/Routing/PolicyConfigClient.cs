using System.Runtime.InteropServices;

namespace SmartQuietCinema.Platform.Windows.Routing
{
    /// <summary>The only place that calls <c>IPolicyConfig</c>, the interface behind the default device selection of the Windows sound settings.</summary>
    /// <remarks>
    /// Microsoft does not document this interface and offers no supported replacement for desktop applications, so any Windows update may
    /// remove it, change its method order, or change its behavior. The declaration matches the layout used since Windows 7 except in early
    /// Windows 10 releases, which used other interface IDs and therefore fail the interface query below. Success must be confirmed with the
    /// documented MMDevice API.
    /// </remarks>
    internal static class PolicyConfigClient
    {
        /// <summary>Assigns one default device role to an endpoint for the current user.</summary>
        /// <param name="endpointId">The MMDevice endpoint ID.</param>
        /// <param name="role">The native <c>ERole</c> value.</param>
        /// <exception cref="PlatformNotSupportedException">This Windows version does not provide the expected class or interface.</exception>
        /// <exception cref="COMException">Windows rejected the request.</exception>
        public static void SetDefaultEndpoint(string endpointId, int role) => Marshal.ThrowExceptionForHR(Call(policy => policy.SetDefaultEndpoint(endpointId, role)));

        /// <summary>Enables an endpoint that is disabled in the sound settings. Disabling one is deliberately not offered.</summary>
        /// <param name="endpointId">The MMDevice endpoint ID.</param>
        /// <returns>The HRESULT. A success must be confirmed with the documented MMDevice API.</returns>
        /// <exception cref="PlatformNotSupportedException">This Windows version does not provide the expected class or interface.</exception>
        /// <remarks>
        /// The documented MMDevice API can only read the state of an endpoint, and Microsoft names the sound settings as the place to change it. They use this method.
        /// </remarks>
        public static int EnableEndpoint(string endpointId) => Call(policy => policy.SetEndpointVisibility(endpointId, isVisible: 1));

        /// <summary>Creates the component for one call and releases it.</summary>
        /// <param name="call">The call.</param>
        /// <returns>The HRESULT of the call.</returns>
        /// <exception cref="PlatformNotSupportedException">This Windows version does not provide the expected class or interface.</exception>
        private static int Call(Func<IPolicyConfig, int> call)
        {
            object client;
            try { client = new PolicyConfigClass(); }
            catch (COMException exception) { throw new PlatformNotSupportedException("This Windows version does not provide the audio policy component.", exception); }

            try
            {
                // The cast queries the interface ID, so a different layout under another ID is never called.
                if (client is not IPolicyConfig policy) throw new PlatformNotSupportedException("This Windows version does not support changing audio devices.");
                return call(policy);
            }
            finally
            {
                Marshal.FinalReleaseComObject(client);
            }
        }

        /// <summary>The system class <c>CPolicyConfigClient</c>, implemented in AudioSes.dll.</summary>
        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
        private class PolicyConfigClass;

        /// <summary>
        /// The method table of <c>IPolicyConfig</c>. COM calls methods by position: the unused entries keep the last two methods at their slots and must never be called,
        /// removed, or reordered.
        /// </summary>
        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            void UnusedGetMixFormat();
            void UnusedGetDeviceFormat();
            void UnusedResetDeviceFormat();
            void UnusedSetDeviceFormat();
            void UnusedGetProcessingPeriod();
            void UnusedSetProcessingPeriod();
            void UnusedGetShareMode();
            void UnusedSetShareMode();
            void UnusedGetPropertyValue();
            void UnusedSetPropertyValue();

            /// <summary>Assigns a role to an endpoint.</summary>
            /// <param name="endpointId">The endpoint ID.</param>
            /// <param name="role">The native <c>ERole</c> value.</param>
            /// <returns>The HRESULT.</returns>
            [PreserveSig]
            int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string endpointId, int role);

            /// <summary>Enables or disables an endpoint. It directly follows the method above in every known layout.</summary>
            /// <param name="endpointId">The endpoint ID.</param>
            /// <param name="isVisible">A native BOOL: 1 enables the endpoint.</param>
            /// <returns>The HRESULT.</returns>
            [PreserveSig]
            int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string endpointId, int isVisible);
        }
    }
}
