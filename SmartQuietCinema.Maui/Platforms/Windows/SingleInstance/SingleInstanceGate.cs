using System.Diagnostics;
using System.Runtime.Versioning;

namespace SmartQuietCinema.Maui.WinUI.SingleInstance;

/// <summary>What a starting process has to do.</summary>
internal enum StartupDecision
{
    /// <summary>This process owns the application in this Windows session and continues to start.</summary>
    Start,

    /// <summary>The running instance received the request to show its window. This process ends without a message.</summary>
    ActivatedExisting,

    /// <summary>
    /// Another instance is closing or stopped working and did not end in time. This process ends, because a second operating instance would be
    /// worse than a start without effect.
    /// </summary>
    TimedOut,

    /// <summary>
    /// Windows refused the synchronization objects, for example because another user or a program with other rights created them. Whether an
    /// instance is running is therefore unknown, and this process ends.
    /// </summary>
    Inaccessible,

    /// <summary>The installer is changing the application. This process ends before it uses a file or a setting. The gate itself never returns this.</summary>
    Maintenance,
}

/// <summary>
/// Lets one process per Windows session operate, regardless of its folder, file name and version. Later starts ask that process to show its window.
/// </summary>
/// <param name="name">
/// Common part of the object names. It must stay the same in all versions, because it is the only thing by which instances find each other.
/// </param>
/// <param name="onActivationRequested">Called on a pool thread when a later start asks for the window. Must return immediately.</param>
/// <param name="passForegroundRight">Called before a request is sent, so the running instance may take the foreground from this process.</param>
/// <param name="timeout">Longest time to wait for another instance that neither accepts requests nor ends.</param>
/// <remarks>
/// <para>Three kernel objects are shared by the instances. Windows deletes each of them together with its last handle.</para>
/// <list type="bullet">
/// <item><description>The mutex alone decides who operates. It belongs to the thread that acquired it, and Windows releases it when that thread ends.</description></item>
/// <item><description>The activation event (automatic reset) carries requests to show the window. Several requests can merge, which has the same result.</description></item>
/// <item><description>
/// The accepting event (manual reset) is set while the owner handles requests and reset when it starts to close. It coordinates the shutdown:
/// every waiting start observes it together with the mutex, so it learns about the end of the owner and about a new owner without polling.
/// </description></item>
/// </list>
/// <para>
/// The meaning of the three objects is a protocol between versions and must not change. A signal that a crashed owner left behind is harmless:
/// a free mutex always has priority over the accepting event, and an old request only shows the window of the new owner once more.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class SingleInstanceGate(string name, Action onActivationRequested, Action passForegroundRight, TimeSpan timeout) : IDisposable
{
    /// <summary>The name used by the application. Changing it lets old and new versions run at the same time.</summary>
    public const string DefaultName = "SmartQuietCinema.SingleInstance";

    /// <summary>
    /// Default limit for the end of another instance. It exceeds the longest regular shutdown: 5 seconds for the audio devices and 30 seconds for
    /// a message about Windows outputs that could not be restored.
    /// </summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Time after a request in which the end or the shutdown of the owner is still noticed. An owner that works receives a request within
    /// milliseconds. The request of an owner that is suspended for longer stays in the event and is handled when it continues.
    /// </summary>
    private static readonly TimeSpan ConfirmationTime = TimeSpan.FromMilliseconds(500);

    /// <summary>Longest wait for a running callback when the ownership ends. Callbacks return immediately, so this only guards the shutdown.</summary>
    private static readonly TimeSpan CallbackTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Limits the objects to the current user and the current Windows session. Windows then also rejects objects with the same name that another
    /// user or a program with lower rights created.
    /// </summary>
    private static readonly NamedWaitHandleOptions Isolation = new() { CurrentUserOnly = true, CurrentSessionOnly = true };

    /// <summary>
    /// Position of the mutex in every wait. It must be the first one: if several objects are signaled, a wait returns the first, so a free mutex
    /// wins over an accepting event that a crashed owner left behind.
    /// </summary>
    private const int MainIndex = 0;

    private Mutex? _main;
    private EventWaitHandle? _accepting;
    private EventWaitHandle? _activation;

    /// <summary>The registration that receives requests. It exists exactly while this process owns the application.</summary>
    private RegisteredWaitHandle? _activationWait;

    /// <summary>
    /// Acquires the ownership or asks its owner to show the window. Must be called once, before any other initialization, on the thread that ends
    /// last: Windows releases the ownership together with this thread.
    /// </summary>
    /// <returns>What this process has to do. Only the ownership of the mutex leads to <see cref="StartupDecision.Start"/>.</returns>
    /// <remarks>The method uses no file, setting or audio device. It returns at the latest after the limit and one confirmation time.</remarks>
    public StartupDecision Enter()
    {
        Mutex main;
        EventWaitHandle accepting, activation;
        try
        {
            // Every process opens all objects before it uses one of them, so an owner never exists without its events.
            activation = _activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activation", Isolation);
            accepting = _accepting = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Accepting", Isolation);
            main = _main = new Mutex(false, name + ".Main", Isolation);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            Debug.WriteLine($"[SmartQuietCinema] The synchronization objects cannot be used: {exception}");
            return StartupDecision.Inaccessible;
        }

        long started = Stopwatch.GetTimestamp();
        for (TimeSpan remaining = timeout; remaining > TimeSpan.Zero; remaining = timeout - Stopwatch.GetElapsedTime(started))
        {
            int signaled = WaitForAny([main, accepting], remaining);
            if (signaled == WaitHandle.WaitTimeout) break;
            if (signaled == MainIndex) return Operate(accepting, activation);

            passForegroundRight();
            activation.Set();

            // An owner that is closing resets the accepting event before it starts to ignore requests. If the event is still set after the
            // confirmation time, the request is therefore not lost.
            if (WaitForAny([main], ConfirmationTime) == MainIndex) return Operate(accepting, activation);
            if (accepting.WaitOne(TimeSpan.Zero)) return StartupDecision.ActivatedExisting;
        }

        return StartupDecision.TimedOut;
    }

    /// <summary>
    /// Announces that this instance is closing. Later starts then wait for the end of the ownership instead of sending requests. The ownership
    /// itself stays with this process until <see cref="Dispose"/> or the end of the thread. Can be called on any thread.
    /// </summary>
    public void BeginClosing() => _accepting?.Reset();

    /// <summary>
    /// Ends the ownership, if this process has it, and closes the objects. The owner must call it on the thread that called <see cref="Enter"/>,
    /// and only after everything another instance could use has been released.
    /// </summary>
    public void Dispose()
    {
        if (_activationWait is not null)
        {
            BeginClosing();

            // Stop receiving before the ownership ends: an old receiver would take requests away from the next owner.
            using var finished = new ManualResetEvent(false);
            _activationWait.Unregister(finished);
            finished.WaitOne(CallbackTimeout);
            _activationWait = null;

            _main!.ReleaseMutex();
        }

        _main?.Dispose();
        _accepting?.Dispose();
        _activation?.Dispose();
    }

    /// <summary>Waits for the first signaled object. Acquires the mutex if that is the first one.</summary>
    /// <param name="handles">The objects, starting with the mutex.</param>
    /// <param name="limit">Longest wait.</param>
    /// <returns>The index of the object, or <see cref="WaitHandle.WaitTimeout"/>.</returns>
    /// <remarks>
    /// An abandoned mutex means that its owner ended without releasing it, for example after a crash. The wait succeeded nevertheless and this
    /// thread owns the mutex. The outputs that such an owner left switched are restored by the routing recovery, which runs at every start.
    /// </remarks>
    private static int WaitForAny(WaitHandle[] handles, TimeSpan limit)
    {
        try
        {
            return WaitHandle.WaitAny(handles, limit);
        }
        catch (AbandonedMutexException)
        {
            return MainIndex;
        }
    }

    /// <summary>Starts to receive requests as the owner.</summary>
    /// <param name="accepting">The event that tells other starts to send requests.</param>
    /// <param name="activation">The event that carries the requests.</param>
    /// <returns><see cref="StartupDecision.Start"/>.</returns>
    /// <remarks>
    /// A request from the time of the previous owner is not discarded. It cannot be told apart from a new one, and the start that sent it shows
    /// no window of its own.
    /// </remarks>
    private StartupDecision Operate(EventWaitHandle accepting, EventWaitHandle activation)
    {
        _activationWait = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => ReportRequest(), null, Timeout.Infinite, executeOnlyOnce: false);
        accepting.Set();
        return StartupDecision.Start;
    }

    /// <summary>Passes a request on. An unhandled exception on a pool thread would end the process together with its audio.</summary>
    private void ReportRequest()
    {
        try
        {
            onActivationRequested();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[SmartQuietCinema] An activation request failed: {exception}");
        }
    }
}
