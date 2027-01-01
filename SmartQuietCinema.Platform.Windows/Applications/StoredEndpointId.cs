namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>
    /// Converts between the endpoint IDs of the MMDevice API and the form in which Windows stores the output of an application: a device interface path with
    /// the ID in the middle.
    /// </summary>
    /// <remarks>
    /// Only the exact form that was observed is accepted. Nothing is lost by the conversion, so the original text can be rebuilt from the ID. Every other text is
    /// unknown, which is not the same as the default output.
    /// </remarks>
    internal static class StoredEndpointId
    {
        private const string PathPrefix = @"\\?\SWD#MMDEVAPI#";
        private const string RenderInterfaceSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}"; // DEVINTERFACE_AUDIO_RENDER
        private const string RenderIdPrefix = "{0.0.0.00000000}."; // The recording endpoints begin with {0.0.1.00000000}.

        /// <summary>Converts an endpoint ID to the stored form.</summary>
        /// <param name="endpointId">The ID of a render endpoint.</param>
        /// <returns>The stored form.</returns>
        /// <exception cref="ArgumentException">The ID does not name a render endpoint, for example because it is a recording device.</exception>
        public static string Create(string endpointId)
            => IsRenderId(endpointId) ? PathPrefix + endpointId + RenderInterfaceSuffix : throw new ArgumentException("The ID does not name a render endpoint.", nameof(endpointId));

        /// <summary>Extracts the endpoint ID from the stored form.</summary>
        /// <param name="stored">The stored text. An empty one is not accepted, because it means the default output.</param>
        /// <returns>The ID, or null for every unknown form.</returns>
        public static string? TryParse(string stored)
        {
            if (!stored.StartsWith(PathPrefix, StringComparison.Ordinal) || !stored.EndsWith(RenderInterfaceSuffix, StringComparison.Ordinal) || stored.Length <= PathPrefix.Length + RenderInterfaceSuffix.Length) return null;
            string id = stored[PathPrefix.Length..^RenderInterfaceSuffix.Length];
            return IsRenderId(id) ? id : null;
        }

        /// <summary>Checks for the ID of a render endpoint: the prefix for the direction and a GUID in braces.</summary>
        private static bool IsRenderId(string id) => id.StartsWith(RenderIdPrefix, StringComparison.Ordinal) && Guid.TryParseExact(id.AsSpan(RenderIdPrefix.Length), "B", out _);
    }
}
