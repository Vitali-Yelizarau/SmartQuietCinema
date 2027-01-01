using System.Collections.Concurrent;
using System.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Supplies endpoints, sessions, simulated default outputs, and a simulated recovery store to a controller, and records every created
/// route and published state. It never touches the audio routing of the computer that runs the tests.
/// </summary>
internal sealed class AudioProcessingFixture : IAudioOutputDeviceProvider, IAudioRouteSessionFactory
{
    public const string VirtualId = "virtual";
    public const string OutputId = "output";
    /// <summary>Generous limit for thread-pool work, so a deadlock fails the test instead of hanging the run.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    /// <summary>Step of the simulated clock in <see cref="AdvanceUntilAsync"/>. Small compared to every waiting period of the application.</summary>
    private static readonly TimeSpan ClockStep = TimeSpan.FromMilliseconds(100);
    public static readonly AudioOutputDevice Output = new(OutputId, "Speakers", IsRouteTarget: true);

    private readonly ConcurrentQueue<AudioProcessingState> _states = new();

    /// <summary>Creates the controller under test and starts recording its states.</summary>
    /// <param name="defaults">Default outputs shared with another fixture, or null for new ones.</param>
    /// <param name="store">Recovery store shared with another fixture, or null for an empty one.</param>
    /// <param name="applications">Simulated applications, or null for a system that does not support their routing.</param>
    public AudioProcessingFixture(ManualDefaultEndpoints? defaults = null, MemoryRecoveryStore? store = null, ManualApplicationParts? applications = null)
    {
        Defaults = defaults ?? new ManualDefaultEndpoints();
        Store = store ?? new MemoryRecoveryStore();
        Controller = new AudioProcessingController(this, this, Defaults, Store, Monitor, Power, Time, Log, applications?.Ports);
        Controller.StatusChanged += () => _states.Enqueue(Controller.Status.State);
    }

    public AudioProcessingController Controller { get; }
    public ManualDefaultEndpoints Defaults { get; }
    public MemoryRecoveryStore Store { get; }
    public ManualEndpointMonitor Monitor { get; } = new();
    public ManualPowerMonitor Power { get; } = new();
    public ManualTimeProvider Time { get; } = new();
    public MemoryDiagnosticLog Log { get; } = new();
    public AudioEndpointSnapshot Endpoints { get; set; } = Snapshot(1, Output);
    public List<Route> Routes { get; } = [];
    public IEnumerable<AudioProcessingState> States => _states;
    public Action? OnPlaybackStart { get; set; }
    public Func<IAudioProcessor> CreateProcessor { get; init; } = () => new DoublingProcessor();
    public Exception? CaptureStartException { get; set; }
    public Exception? PlaybackStartException { get; set; }
    public Func<Task>? CaptureDisposeHook { get; init; }
    public Exception? DiscoveryException { get; set; }
    public Action? OnQuery { get; set; }
    public Exception? CreateException { get; init; }

    /// <summary>Returns the configured endpoints or throws the configured discovery error.</summary>
    public AudioEndpointSnapshot GetActiveEndpoints()
    {
        OnQuery?.Invoke();
        return DiscoveryException is null ? Endpoints : throw DiscoveryException;
    }

    /// <summary>Creates a real session over manual streams and records it, or throws the configured creation error.</summary>
    public AudioRouteSession Create(string captureEndpointId, string playbackEndpointId)
    {
        if (CreateException is not null) throw CreateException;
        var route = new Route(captureEndpointId, playbackEndpointId, new ManualCapture { StartException = CaptureStartException, DisposeHook = CaptureDisposeHook }, new ManualPlayback { OnStart = OnPlaybackStart, StartException = PlaybackStartException });
        Routes.Add(route);
        return new AudioRouteSession(route.Capture, route.Playback, CreateProcessor());
    }

    /// <summary>
    /// Simulates that the selected output disappears and its stream fails with the error type of the Windows playback stream. The notification of
    /// Windows can come before or after that error, so a test that needs it raises it at a defined moment.
    /// </summary>
    public void Disconnect()
    {
        RemoveFromList(Output);
        Routes[^1].Playback.Fail(new AudioRoutePlaybackException(new IOException("The device was removed.")));
    }

    /// <summary>Simulates that Windows no longer lists an output, without an error of its stream and without a notification.</summary>
    /// <param name="output">The output that disappears.</param>
    public void RemoveFromList(AudioOutputDevice output)
    {
        Defaults.Disconnected.Add(output.Id);
        Endpoints = Endpoints with { OutputDevices = [.. Endpoints.OutputDevices.Where(device => device.Id != output.Id)] };
    }

    /// <summary>Simulates that an output is available again, or appears for the first time, and Windows reports it.</summary>
    /// <param name="output">The output that appears.</param>
    public void Connect(AudioOutputDevice output)
    {
        Defaults.Disconnected.Remove(output.Id);
        Endpoints = Endpoints with { OutputDevices = [.. Endpoints.OutputDevices, output] };
        Monitor.Raise();
    }

    /// <summary>Completes when the controller has published a state, also when that happened before the call.</summary>
    /// <param name="state">The expected state.</param>
    public async Task WaitForStateAsync(AudioProcessingState state)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check() { if (Controller.Status.State == state) reached.TrySetResult(); }
        Controller.StatusChanged += Check;
        Check();
        await reached.Task.WaitAsync(Timeout);
        Controller.StatusChanged -= Check;
    }

    /// <summary>
    /// Moves the simulated clock in small steps until a condition holds. For tests that care about the result and not about the exact time.
    /// </summary>
    /// <param name="condition">The expected condition.</param>
    /// <returns>A task that completes when the condition holds. It fails after the general test timeout.</returns>
    public async Task AdvanceUntilAsync(Func<bool> condition)
    {
        long started = Stopwatch.GetTimestamp();
        while (!condition())
        {
            Assert.True(Stopwatch.GetElapsedTime(started) < Timeout, "The condition was not reached.");
            Time.Advance(ClockStep);
            await Task.Delay(1);
        }
    }

    /// <summary>Completes at the next published Off state.</summary>
    public Task WaitForOffAsync()
    {
        var off = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Controller.StatusChanged += () => { if (Controller.Status.State == AudioProcessingState.Off) off.TrySetResult(); };
        return off.Task;
    }

    /// <summary>Creates a snapshot with a number of virtual endpoints and the given outputs.</summary>
    public static AudioEndpointSnapshot Snapshot(int virtualEndpoints, params AudioOutputDevice[] outputs)
        => new([.. Enumerable.Range(0, virtualEndpoints).Select(index => index == 0 ? VirtualId : $"{VirtualId}-{index}")], outputs, OutputId);

    /// <summary>One created session with its endpoint pair and test streams.</summary>
    internal sealed record Route(string CaptureId, string PlaybackId, ManualCapture Capture, ManualPlayback Playback)
    {
        /// <summary>Gets whether both streams were disposed.</summary>
        public bool IsReleased => Capture.Disposed && Playback.Disposed;
    }
}

/// <summary>Everything that the routing of single applications needs, simulated. A second fixture over the same parts is the next start of the application.</summary>
internal sealed class ManualApplicationParts : IAudioSessionMonitor, IFullscreenState
{
    private readonly List<Action> _observers = [];

    /// <summary>Gets the simulated applications.</summary>
    public ManualApplications Applications { get; } = new();

    /// <summary>Gets the stored original outputs of applications.</summary>
    public MemoryRecoveryStore Store { get; init; } = new();

    /// <summary>Gets the parts for the controller.</summary>
    public ApplicationRoutingPorts Ports => new(Applications, Store, this, this);

    /// <inheritdoc />
    public bool IsFullscreen { get; set; }

    /// <summary>Gets how many registrations for new audio sessions exist.</summary>
    public int Observers { get { lock (_observers) return _observers.Count; } }

    /// <summary>Reports a new audio session of any application.</summary>
    public void RaiseSession()
    {
        Action[] observers;
        lock (_observers) observers = [.. _observers];
        foreach (Action observer in observers) observer();
    }

    /// <inheritdoc />
    public IDisposable Watch(Action onSessionCreated)
    {
        lock (_observers) _observers.Add(onSessionCreated);
        return new Registration(this, onSessionCreated);
    }

    /// <summary>A registration that ends once.</summary>
    /// <param name="owner">The owner.</param>
    /// <param name="observer">The registered action.</param>
    private sealed class Registration(ManualApplicationParts owner, Action observer) : IDisposable
    {
        /// <summary>Removes the registration.</summary>
        public void Dispose() { lock (owner._observers) owner._observers.Remove(observer); }
    }
}

/// <summary>Device notifications raised by the test on the calling thread.</summary>
internal sealed class ManualEndpointMonitor : IAudioEndpointMonitor
{
    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>Gets whether somebody still listens, so a test can detect a subscription that was never removed.</summary>
    public bool IsObserved => Changed is not null;

    /// <summary>Reports that the endpoints may have changed.</summary>
    public void Raise() => Changed?.Invoke();

    /// <summary>Has nothing to release.</summary>
    public void Dispose() { }
}

/// <summary>Power notifications raised by the test on the calling thread, and a simulated sleep clock. The computer never sleeps.</summary>
internal sealed class ManualPowerMonitor : ISystemPowerMonitor
{
    private long _sleepTicks;

    /// <inheritdoc />
    public event Action<SystemPowerEvent>? Changed;

    /// <inheritdoc />
    public TimeSpan SleepTime => TimeSpan.FromTicks(Volatile.Read(ref _sleepTicks));

    /// <summary>Gets whether somebody still listens, so a test can detect a subscription that was never removed.</summary>
    public bool IsObserved => Changed is not null;

    /// <summary>Raises a notification without changing the sleep clock.</summary>
    /// <param name="change">The notification.</param>
    public void Raise(SystemPowerEvent change) => Changed?.Invoke(change);

    /// <summary>Lets the sleep clock advance without a notification, like a sleep that Windows did not announce.</summary>
    /// <param name="duration">How long the computer slept.</param>
    public void SleepSilently(TimeSpan duration) => Interlocked.Add(ref _sleepTicks, duration.Ticks);

    /// <summary>Has nothing to release.</summary>
    public void Dispose() { }
}

/// <summary>Keeps the entries of the diagnostic log.</summary>
internal sealed class MemoryDiagnosticLog : IDiagnosticLog
{
    private readonly ConcurrentQueue<(string Message, Exception? Error)> _entries = new();

    /// <summary>Gets all entries in order.</summary>
    public IReadOnlyList<(string Message, Exception? Error)> Entries => [.. _entries];

    /// <inheritdoc />
    public void Write(string message, Exception? error = null) => _entries.Enqueue((message, error));
}

/// <summary>Simulated default outputs. By default every role names the physical output and every request succeeds.</summary>
internal sealed class ManualDefaultEndpoints : IDefaultRenderEndpoints
{
    private readonly ConcurrentQueue<(RoutedRenderRole Role, string EndpointId)> _requests = new();

    /// <summary>Gets or sets the current default outputs. Setting them simulates a change made by the user or by Windows.</summary>
    public DefaultRenderEndpoints Current { get; set; } = new(AudioProcessingFixture.OutputId, AudioProcessingFixture.OutputId, AudioProcessingFixture.OutputId);

    /// <summary>Gets the endpoints that are currently disconnected.</summary>
    public HashSet<string> Disconnected { get; } = [];

    /// <summary>Gets every requested change in order, including rejected ones.</summary>
    public IReadOnlyList<(RoutedRenderRole Role, string EndpointId)> Requests => [.. _requests];

    /// <summary>
    /// Gets or sets a step that runs before a requested change. It can throw like a failed COM call, or return false to simulate a call that
    /// reports success and changes nothing.
    /// </summary>
    public Func<RoutedRenderRole, string, bool>? OnSet { get; set; }

    /// <summary>Returns the simulated outputs.</summary>
    public DefaultRenderEndpoints Read() => Current;

    /// <summary>Gets or sets a step that runs before the state of an endpoint is read, for example to keep a check waiting.</summary>
    public Action? OnIsActive { get; set; }

    /// <summary>Treats every endpoint as active unless the test disconnected it.</summary>
    public bool IsActive(string endpointId)
    {
        OnIsActive?.Invoke();
        return !Disconnected.Contains(endpointId);
    }

    /// <summary>Gets the display names that the system knows, also of disconnected devices.</summary>
    public Dictionary<string, string> Names { get; } = new() { [AudioProcessingFixture.OutputId] = AudioProcessingFixture.Output.Name };

    /// <summary>Returns the known name, or null.</summary>
    public string? GetName(string endpointId) => Names.GetValueOrDefault(endpointId);

    /// <summary>Records the request and applies it unless <see cref="OnSet"/> prevents that.</summary>
    public void SetDefault(RoutedRenderRole role, string endpointId)
    {
        _requests.Enqueue((role, endpointId));
        if (OnSet?.Invoke(role, endpointId) == false) return;
        Current = role == RoutedRenderRole.Console ? Current with { ConsoleId = endpointId } : Current with { MultimediaId = endpointId };
    }
}

/// <summary>An in-memory recovery store that several controllers can share like application instances of one user.</summary>
/// <param name="content">The initially stored text, or null.</param>
internal sealed class MemoryRecoveryStore(string? content = null) : IRoutingRecoveryStore
{
    private int _isOwned;

    /// <summary>Gets the stored text, or null.</summary>
    public string? Content { get; private set; } = content;

    /// <summary>Gets the text that was moved aside as unusable, or null.</summary>
    public string? Quarantined { get; private set; }

    /// <summary>Gets whether a controller currently holds the ownership.</summary>
    public bool IsOwned => Volatile.Read(ref _isOwned) != 0;

    /// <summary>Gets or sets the error thrown when the state is stored.</summary>
    public Exception? WriteException { get; set; }

    /// <summary>Gets or sets the error thrown when the ownership is requested, like a file that another program has opened.</summary>
    public Exception? AcquireException { get; set; }

    /// <summary>Grants the ownership unless another controller holds it.</summary>
    public IRoutingRecoveryLease? TryAcquire() => AcquireException is not null ? throw AcquireException : Interlocked.Exchange(ref _isOwned, 1) == 0 ? new Lease(this) : null;

    /// <summary>Ownership of the enclosing store.</summary>
    private sealed class Lease(MemoryRecoveryStore store) : IRoutingRecoveryLease
    {
        /// <summary>Returns the stored text.</summary>
        public string? Read() => store.Content;

        /// <summary>Replaces the stored text or throws the configured error.</summary>
        public void Write(string content) => store.Content = store.WriteException is null ? content : throw store.WriteException;

        /// <summary>Removes the stored text.</summary>
        public void Clear() => store.Content = null;

        /// <summary>Moves the stored text aside.</summary>
        public string Quarantine()
        {
            (store.Quarantined, store.Content) = (store.Content, null);
            return "quarantine";
        }

        /// <summary>Ends the ownership.</summary>
        public void Dispose() => Volatile.Write(ref store._isOwned, 0);
    }
}
