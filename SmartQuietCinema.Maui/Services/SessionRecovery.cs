using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Maui.Services;

/// <summary>What the main window tells about the recovery after an interrupted session.</summary>
public enum SessionRecoveryNotice
{
    /// <summary>Nothing: the previous session ended normally, or no output had to be restored.</summary>
    None,

    /// <summary>Everything was restored.</summary>
    Restored,

    /// <summary>Something still waits or could not be restored.</summary>
    Incomplete,

    /// <summary>Nothing waits anymore, but only a part was restored: Windows uses another device for a role, so the user should check the sound output.</summary>
    Partial,
}

/// <summary>
/// Explains the result of the recovery at the start, if the previous session was interrupted. It restores nothing itself: the routing does that at every start by
/// its own rules, and the knowledge about the interruption does not change them.
/// </summary>
/// <param name="previous">How the previous session ended.</param>
public sealed class SessionRecovery(PreviousSession previous)
{
    // Whether the notification only waits for devices or programs, so it can disappear by itself.
    private bool _isOnlyPending;

    /// <summary>Gets what the main window has to tell.</summary>
    public SessionRecoveryNotice Notice { get; private set; }

    /// <summary>Takes the result of the first recovery of this start.</summary>
    /// <param name="report">The result.</param>
    public void Report(RecoveryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!previous.IsIncomplete) return;
        Notice = report.IsIncomplete ? SessionRecoveryNotice.Incomplete : report.IsPartial ? SessionRecoveryNotice.Partial : report.IsAnythingRestored ? SessionRecoveryNotice.Restored : SessionRecoveryNotice.None;
        _isOnlyPending = report.Failure is null && !report.HasLostApplications;
    }

    /// <summary>
    /// Withdraws the notification when it is outdated: processing has started, or nothing waits anymore. The end of a wait is not announced as a success, because
    /// the user can also have selected another output or given up the restoration.
    /// </summary>
    /// <param name="status">The processing status.</param>
    /// <param name="applications">The status of single applications.</param>
    public void Update(AudioProcessingStatus status, ApplicationProcessingStatus applications)
    {
        bool isSettled = Notice == SessionRecoveryNotice.Incomplete && _isOnlyPending && status.Restoration is null && applications.Pending.Count == 0;
        if (status.State != AudioProcessingState.Off || isSettled) Dismiss();
    }

    /// <summary>Withdraws the notification because the user has read it.</summary>
    public void Dismiss() => Notice = SessionRecoveryNotice.None;
}
