using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>The only place that calls <c>IAudioPolicyConfigFactory</c>, the interface behind the outputs of applications in the Windows volume mixer.</summary>
    /// <remarks>
    /// <para>
    /// Microsoft does not document this interface and offers no supported replacement, so any Windows update may remove or change it. Only the interface ID that
    /// was examined on a real computer is requested. Windows builds before 21390 use another ID. They count as not supported, because the position of the methods
    /// there was never verified, and a neighboring method deletes the assignments of all applications. That method is deliberately not declared.
    /// </para>
    /// <para>The interface is requested for every call, so the object belongs to no thread and holds nothing.</para>
    /// </remarks>
    [SupportedOSPlatform("windows")]
    internal sealed class AudioPolicyConfigClient : IAudioPolicyConfig
    {
        private const string ClassName = "Windows.Media.Internal.AudioPolicyConfig";
        private const int RenderFlow = 0, CaptureFlow = 1; // EDataFlow
        private const int FirstMethodSlot = 3, MethodCount = 24, WriteIndex = 22, ReadIndex = 23;

        /// <inheritdoc />
        public AudioPolicyAnswer Read(uint processId, bool isRecording, int role)
        {
            ArgumentOutOfRangeException.ThrowIfZero(processId);
            return Call(factory =>
            {
                int result = factory.GetPersistedDefaultAudioEndpoint(processId, isRecording ? CaptureFlow : RenderFlow, role, out nint text);
                try { return new AudioPolicyAnswer(result, result >= 0 && text != 0 ? Marshal.PtrToStringUni(WindowsGetStringRawBuffer(text, out uint length), (int)length) : string.Empty); }
                finally { _ = WindowsDeleteString(text); }
            });
        }

        /// <inheritdoc />
        public int Write(uint processId, RoutedRenderRole role, string? storedValue)
        {
            ArgumentOutOfRangeException.ThrowIfZero(processId);
            int nativeRole = WindowsAudioApplication.GetNativeRole(role);
            return Call(factory =>
            {
                nint text = 0; // The empty HSTRING stands for the default output.
                if (storedValue is not null) Marshal.ThrowExceptionForHR(WindowsCreateString(storedValue, storedValue.Length, out text));
                try { return factory.SetPersistedDefaultAudioEndpoint(processId, RenderFlow, nativeRole, text); }
                finally { _ = WindowsDeleteString(text); }
            });
        }

        /// <summary>
        /// Checks without a system call that both used methods have the verified position. COM calls by position, so an accidental change of the declaration below
        /// would call something else.
        /// </summary>
        /// <returns>Whether 3 methods of IInspectable and 19 unused ones come before them.</returns>
        internal static bool HasVerifiedLayout()
        {
            string[] methods = [.. typeof(IAudioPolicyConfigFactory).GetMethods().OrderBy(method => method.MetadataToken).Select(method => method.Name)];
            return Marshal.GetStartComSlot(typeof(IAudioPolicyConfigFactory)) == FirstMethodSlot && methods.Length == MethodCount
                && methods[WriteIndex] == nameof(IAudioPolicyConfigFactory.SetPersistedDefaultAudioEndpoint) && methods[ReadIndex] == nameof(IAudioPolicyConfigFactory.GetPersistedDefaultAudioEndpoint);
        }

        /// <summary>Requests the interface, uses it once and releases it.</summary>
        /// <typeparam name="T">The type of the result.</typeparam>
        /// <param name="call">The use.</param>
        /// <returns>The result of the use.</returns>
        private static T Call<T>(Func<IAudioPolicyConfigFactory, T> call)
        {
            if (!HasVerifiedLayout()) throw new PlatformNotSupportedException("The declaration of the audio policy interface was changed.");
            Guid interfaceId = typeof(IAudioPolicyConfigFactory).GUID;
            Marshal.ThrowExceptionForHR(WindowsCreateString(ClassName, ClassName.Length, out nint name));
            nint pointer = 0;
            try
            {
                // Windows compares the interface ID, so a version with another layout under another ID is never called.
                int result = RoGetActivationFactory(name, ref interfaceId, out pointer);
                if (result < 0) throw new PlatformNotSupportedException($"This Windows version does not provide the known audio policy interface (0x{result:X8}).");
                object factory = Marshal.GetObjectForIUnknown(pointer);
                try { return call((IAudioPolicyConfigFactory)factory); }
                finally { Marshal.ReleaseComObject(factory); }
            }
            finally
            {
                if (pointer != 0) Marshal.Release(pointer);
                _ = WindowsDeleteString(name);
            }
        }

        [DllImport("combase.dll")]
        private static extern int RoGetActivationFactory(nint className, ref Guid interfaceId, out nint factory);

        [DllImport("combase.dll", CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string source, int length, out nint text);

        [DllImport("combase.dll")]
        private static extern int WindowsDeleteString(nint text);

        [DllImport("combase.dll")]
        private static extern nint WindowsGetStringRawBuffer(nint text, out uint length);

        /// <summary>The method table. The unused entries keep both methods at their position and must never be called, removed or reordered.</summary>
        [ComImport, Guid("ab3d4648-e242-459f-b02f-541c70306324"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioPolicyConfigFactory
        {
            void UnusedGetIids(); void UnusedGetRuntimeClassName(); void UnusedGetTrustLevel();
            void Unused01(); void Unused02(); void Unused03(); void Unused04(); void Unused05(); void Unused06(); void Unused07();
            void Unused08(); void Unused09(); void Unused10(); void Unused11(); void Unused12(); void Unused13(); void Unused14();
            void Unused15(); void Unused16(); void Unused17(); void Unused18(); void Unused19();

            /// <summary>Stores a device for the application of a process.</summary>
            [PreserveSig]
            int SetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, nint deviceId);

            /// <summary>Reads the stored device of the application of a process.</summary>
            [PreserveSig]
            int GetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, out nint deviceId);
        }
    }
}
