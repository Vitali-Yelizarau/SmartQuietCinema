using System.Diagnostics;
using System.Globalization;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Platform.Windows.Diagnostics;

namespace SmartQuietCinema.Maui.WinUI;

/// <summary>Where an unhandled exception was reported. The log writes the name of the value.</summary>
public enum FatalErrorSource
{
    /// <summary>The user interface framework.</summary>
    UserInterface,

    /// <summary>The runtime, for any thread.</summary>
    Runtime,
}

/// <summary>What happened to the changed outputs directly after a fatal error. The log writes the name of the value.</summary>
public enum CrashRestoration
{
    /// <summary>Nothing was changed, so nothing had to be restored.</summary>
    NotNeeded,

    /// <summary>All original outputs are in use again.</summary>
    Restored,

    /// <summary>Something still waits for a device, a program or a decision of the user.</summary>
    Pending,

    /// <summary>The restoration failed or took too long. The stored recovery information is unchanged.</summary>
    Failed,
}

/// <summary>
/// One run of the application: records its beginning and its end, recognizes an interrupted previous run, and reacts to an error that nobody has handled.
/// </summary>
/// <remarks>
/// <para>
/// A fatal error never leads to further normal work. The application writes the error, gives the outputs back with the same restoration as at a normal end, tells
/// the user, and then lets Windows end the process. Every step has a time limit, and a failing step does not prevent the next one. The stored recovery information
/// is not touched here, so the next start continues whatever was not possible.
/// </para>
/// <para>
/// Some ends cannot be intercepted by any code in the process: a stack overflow, damaged memory, a crash in native code, and a process that is ended from outside.
/// Then only the marker and the recovery information of the routing are left for the next start.
/// </para>
/// </remarks>
/// <param name="localization">The selected language.</param>
/// <param name="log">The log.</param>
/// <param name="flush">Writes the waiting entries within a time limit and returns whether that succeeded.</param>
/// <param name="marker">The marker of the run.</param>
/// <param name="showMessage">Shows a title and a message until the user closes it. Must need neither the window nor its thread.</param>
/// <param name="onFatal">Called once after a fatal error was written, so a later start waits for the end of this process instead of activating its window.</param>
public sealed class ApplicationRun(LocalizationService localization, IDiagnosticLog log, Func<TimeSpan, bool> flush, SessionMarker marker, Action<string, string> showMessage, Action onFatal)
{
    /// <summary>The longest time for writing the log. A disk normally needs some milliseconds.</summary>
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(2);

    /// <summary>The longest time for the restoration after a fatal error, as at a normal end.</summary>
    internal static readonly TimeSpan RestorationTimeout = TimeSpan.FromSeconds(5);

    private AudioProcessingController? _controller;
    // 0 while the application works, 1 after it ended normally, 2 after a fatal error. Only the first change counts.
    private int _end;

    /// <summary>Gets how the previous run ended. Known after <see cref="Begin"/>.</summary>
    public PreviousSession Previous { get; private set; } = new(PreviousSessionEnd.Completed);

    /// <summary>Gets the log.</summary>
    public IDiagnosticLog Log => log;

    /// <summary>Gets the selected language.</summary>
    public LocalizationService Localization => localization;

    /// <summary>Records the start. Must be called once, after this process became the only instance.</summary>
    /// <param name="build">The version and the build of the application.</param>
    /// <param name="systemVersion">The version of Windows.</param>
    /// <param name="isDiagnosticMode">Whether the diagnostic mode is on.</param>
    public void Begin(BuildIdentity build, string systemVersion, bool isDiagnosticMode)
    {
        ArgumentNullException.ThrowIfNull(build);
        log.Write(LogEvents.ApplicationStarted, build.Version, systemVersion, Environment.ProcessId, build.Revision, build.Build);
        log.Write(LogEvents.LanguageAtStart, LanguageCatalog.GetNativeName(localization.Culture.Name), localization.Culture.Name);
        if (localization.StoreError is Exception storeError) log.Write(LogEvents.SettingFailed, storeError, LogOperation.InterfaceLanguage);
        log.Write(isDiagnosticMode ? LogEvents.DiagnosticModeEnabled : LogEvents.DiagnosticModeDisabled);
        Previous = marker.Begin(out Exception? error);
        if (error is not null) log.Write(LogEvents.SessionMarkerFailed, error);
        // The time is written like those of the entries, and not in the format of a language.
        if (Previous.IsIncomplete) log.Write(LogEvents.PreviousSessionIncomplete, Previous.End, Previous.StartedAt?.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture));
    }

    /// <summary>Connects the audio processing, so its outputs can be restored after a fatal error.</summary>
    /// <param name="controller">The controller.</param>
    public void Attach(AudioProcessingController controller) => Volatile.Write(ref _controller, controller);

    /// <summary>Notes that the application is closing now.</summary>
    public void BeginClosing()
    {
        // A fatal error must stay recognizable, also when the window still closes meanwhile.
        if (Volatile.Read(ref _end) == 0) TryMark(marker.MarkClosing);
    }

    /// <summary>Records the end of the run and writes the log. Without released audio devices the run counts as interrupted. Only the first call has an effect.</summary>
    /// <param name="isAudioReleased">Whether all audio devices were released. An output that waits for its device is no obstacle.</param>
    public void End(bool isAudioReleased)
    {
        if (Interlocked.CompareExchange(ref _end, 1, 0) != 0) return;
        if (isAudioReleased)
        {
            TryMark(marker.Complete);
            log.Write(LogEvents.ApplicationClosed);
        }

        flush(FlushTimeout);
    }

    /// <summary>Records an exception of a background task that nobody has observed. The runtime continues after it, and so does the application.</summary>
    /// <param name="exception">The exception.</param>
    public void ReportUnobserved(Exception exception) => log.Write(LogEvents.BackgroundTaskFailed, exception);

    /// <summary>
    /// Reacts to an exception that ends the process. Returns when the user has closed the message, and the caller then lets the process end. One error can be
    /// reported by several sources, and another one can follow: only the first one has an effect.
    /// </summary>
    /// <param name="source">Who reported it.</param>
    /// <param name="exception">The exception.</param>
    public void ReportFatal(FatalErrorSource source, Exception exception)
    {
        int end = Interlocked.Exchange(ref _end, 2);
        if (end == 2) return;
        log.Write(LogEvents.FatalError, exception, source);
        bool isLogged = flush(FlushTimeout);
        // The audio devices are released already, so the user has lost nothing and was about to leave.
        if (end == 1) return;

        try { onFatal(); }
        catch (Exception error) { Debug.WriteLine($"[SmartQuietCinema] The end of this instance was not announced: {error}"); }
        TryMark(marker.MarkFatal);
        CrashRestoration restoration = Restore();
        log.Write(LogEvents.CrashRestoration, restoration);
        isLogged &= flush(FlushTimeout);
        try { Show(localization[nameof(AppResources.CrashTitle)], GetMessage(restoration, isLogged)); }
        catch (Exception error) { Debug.WriteLine($"[SmartQuietCinema] The message about a fatal error was not shown: {error}"); }
    }

    /// <summary>Builds the message. It only promises what is true: the state of the outputs, and the log only if it was written.</summary>
    /// <param name="restoration">What happened to the outputs.</param>
    /// <param name="isLogged">Whether the log contains the error.</param>
    /// <returns>The text with empty lines between its parts.</returns>
    internal string GetMessage(CrashRestoration restoration, bool isLogged)
    {
        List<string> parts = [localization[nameof(AppResources.CrashMessage)]];
        if (restoration == CrashRestoration.Restored) parts.Add(localization[nameof(AppResources.CrashRestored)]);
        else if (restoration != CrashRestoration.NotNeeded) parts.Add(localization[nameof(AppResources.CrashPending)]);
        if (isLogged) parts.Add(localization[nameof(AppResources.CrashLogged)]);
        return string.Join(Environment.NewLine + Environment.NewLine, parts);
    }

    /// <summary>Gives all outputs back and releases the devices within the time limit.</summary>
    /// <returns>The result.</returns>
    private CrashRestoration Restore()
    {
        if (Volatile.Read(ref _controller) is not AudioProcessingController controller) return CrashRestoration.NotNeeded;
        try
        {
            // On another thread, because the present one can be the thread of the window with an unknown amount of unfinished work.
            Task<CrashRestoration> restoration = Task.Run(() => RestoreAsync(controller));
            return restoration.Wait(RestorationTimeout) ? restoration.Result : CrashRestoration.Failed;
        }
        catch (Exception error)
        {
            log.Write(LogEvents.AudioNotReleased, error);
            return CrashRestoration.Failed;
        }
    }

    /// <summary>Ends the processing in the normal way, which restores the outputs by the normal rules.</summary>
    /// <param name="controller">The controller.</param>
    /// <returns>The result.</returns>
    private static async Task<CrashRestoration> RestoreAsync(AudioProcessingController controller)
    {
        bool IsPending() => controller.Status is { Restoration: not null } or { Failure: AudioProcessingFailure.RecoveryStateInvalid } || controller.Applications?.Status.Pending.Count > 0;
        bool isNeeded = controller.Status.State != AudioProcessingState.Off || IsPending();
        await controller.DisposeAsync().ConfigureAwait(false);
        return IsPending() ? CrashRestoration.Pending : isNeeded ? CrashRestoration.Restored : CrashRestoration.NotNeeded;
    }

    /// <summary>
    /// Shows the message on its own thread and waits. The caller can be the thread of the window: a message of its own would let that window go on working.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="message">The message.</param>
    private void Show(string title, string message)
    {
        var thread = new Thread(() =>
        {
            try { showMessage(title, message); }
            catch (Exception error) { Debug.WriteLine($"[SmartQuietCinema] The message about a fatal error was not shown: {error}"); }
        }) { IsBackground = true, Name = "Fatal error message" };
        thread.Start();
        thread.Join();
    }

    /// <summary>Changes the marker. An error only means that the next start knows less.</summary>
    /// <param name="change">The change.</param>
    private void TryMark(Action change)
    {
        try { change(); }
        catch (Exception exception) { log.Write(LogEvents.SessionMarkerFailed, exception); }
    }
}
