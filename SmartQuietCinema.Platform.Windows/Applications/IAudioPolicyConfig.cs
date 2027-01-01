using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>The uninterpreted answer of Windows to a query.</summary>
    /// <param name="Result">The HRESULT.</param>
    /// <param name="Value">The stored text. Empty after an error, and also after a success when the application uses the default output.</param>
    internal readonly record struct AudioPolicyAnswer(int Result, string Value);

    /// <summary>
    /// The part of the undocumented Windows interface for the outputs of applications that SmartQuietCinema uses. Everything above it can be tested without
    /// Windows, and nothing else may depend on the real interface.
    /// </summary>
    internal interface IAudioPolicyConfig
    {
        /// <summary>Reads a stored assignment of the application that a process belongs to.</summary>
        /// <param name="processId">The process. Zero is refused, because it addresses no single application.</param>
        /// <param name="isRecording">Whether to read the assigned recording device instead of the output.</param>
        /// <param name="role">The native <c>ERole</c> value.</param>
        /// <returns>The answer. An error is returned, not thrown.</returns>
        /// <exception cref="PlatformNotSupportedException">This Windows version does not provide the known interface.</exception>
        AudioPolicyAnswer Read(uint processId, bool isRecording, int role);

        /// <summary>
        /// Stores an output for the application that a process belongs to. Recording devices and the communications role are deliberately not expressible.
        /// </summary>
        /// <param name="processId">The process. Zero is refused, because it addresses no single application.</param>
        /// <param name="role">The role.</param>
        /// <param name="storedValue">The output in the form of <see cref="StoredEndpointId"/>, or null for the default output.</param>
        /// <returns>The HRESULT. Success must be confirmed with <see cref="Read"/>.</returns>
        /// <exception cref="PlatformNotSupportedException">This Windows version does not provide the known interface.</exception>
        int Write(uint processId, RoutedRenderRole role, string? storedValue);
    }
}
