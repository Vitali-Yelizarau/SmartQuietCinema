using System.Collections.Concurrent;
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
    public static readonly AudioOutputDevice Output = new(OutputId, "Speakers", IsRouteTarget: true);

    private readonly ConcurrentQueue<AudioProcessingState> _states = new();

    /// <summary>Creates the controller under test and starts recording its states.</summary>
    /// <param name="defaults">Default outputs shared with another fixture, or null for new ones.</param>
    /// <param name="store">Recovery store shared with another fixture, or null for an empty one.</param>
    public AudioProcessingFixture(ManualDefaultEndpoints? defaults = null, MemoryRecoveryStore? store = null)
    {
        Defaults = defaults ?? new ManualDefaultEndpoints();
        Store = store ?? new MemoryRecoveryStore();
        Controller = new AudioProcessingController(this, this, Defaults, Store);
        Controller.StatusChanged += () => _states.Enqueue(Controller.Status.State);
    }

    public AudioProcessingController Controller { get; }
    public ManualDefaultEndpoints Defaults { get; }
    public MemoryRecoveryStore Store { get; }
    public AudioEndpointSnapshot Endpoints { get; init; } = Snapshot(1, Output);
    public List<Route> Routes { get; } = [];
    public IEnumerable<AudioProcessingState> States => _states;
    public Action? OnPlaybackStart { get; init; }
    public Exception? CaptureStartException { get; set; }
    public Exception? PlaybackStartException { get; set; }
    public Func<Task>? CaptureDisposeHook { get; init; }
    public Exception? DiscoveryException { get; init; }
    public Exception? CreateException { get; init; }

    /// <summary>Returns the configured endpoints or throws the configured discovery error.</summary>
    public AudioEndpointSnapshot GetActiveEndpoints() => DiscoveryException is null ? Endpoints : throw DiscoveryException;

    /// <summary>Creates a real session over manual streams and records it, or throws the configured creation error.</summary>
    public AudioRouteSession Create(string captureEndpointId, string playbackEndpointId)
    {
        if (CreateException is not null) throw CreateException;
        var route = new Route(captureEndpointId, playbackEndpointId, new ManualCapture { StartException = CaptureStartException, DisposeHook = CaptureDisposeHook }, new ManualPlayback { OnStart = OnPlaybackStart, StartException = PlaybackStartException });
        Routes.Add(route);
        return new AudioRouteSession(route.Capture, route.Playback, new DoublingProcessor());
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

    /// <summary>Treats every endpoint as active unless the test disconnected it.</summary>
    public bool IsActive(string endpointId) => !Disconnected.Contains(endpointId);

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

    /// <summary>Grants the ownership unless another controller holds it.</summary>
    public IRoutingRecoveryLease? TryAcquire() => Interlocked.Exchange(ref _isOwned, 1) == 0 ? new Lease(this) : null;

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
