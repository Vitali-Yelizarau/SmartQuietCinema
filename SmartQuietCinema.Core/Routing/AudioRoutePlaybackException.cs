namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Reports that the selected output could not be opened or started, as opposed to a capture or processing failure, so the user can
    /// be told to choose another output.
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
