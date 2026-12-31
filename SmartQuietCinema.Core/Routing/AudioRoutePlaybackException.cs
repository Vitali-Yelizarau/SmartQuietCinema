namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Reports that the selected output could not be opened or started, or that it ended a running stream, as opposed to a capture or
    /// processing failure. The user can then be told to choose another output, and processing can wait for the same one.
    /// </summary>
    public sealed class AudioRoutePlaybackException : InvalidOperationException
    {
        /// <summary>Wraps a platform error and keeps its message and HRESULT for diagnostics.</summary>
        /// <param name="innerException">The error reported by the platform audio API.</param>
        public AudioRoutePlaybackException(Exception innerException) : base(innerException?.Message, innerException)
        {
            ArgumentNullException.ThrowIfNull(innerException);
            HResult = innerException.HResult;
        }
    }
}
