namespace SmartQuietCinema.Core.Models
{
    /// <summary>
    /// One audio session of a process. A process can keep several: after a change of its output, Windows leaves the old session on the former output as an
    /// inactive one. A session therefore shows where an application has played, and only an active one where it plays now.
    /// </summary>
    /// <param name="EndpointId">The opaque ID of the output.</param>
    /// <param name="IsActive">Whether a stream of the session runs. It can still be silent.</param>
    public sealed record ApplicationSession(string EndpointId, bool IsActive);
}
