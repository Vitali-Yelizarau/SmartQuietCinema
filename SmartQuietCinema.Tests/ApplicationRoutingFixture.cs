using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using Key = (SmartQuietCinema.Core.Models.ApplicationIdentity Identity, SmartQuietCinema.Core.Models.RoutedRenderRole Role);

namespace SmartQuietCinema.Tests;

/// <summary>
/// Simulates the stored outputs of applications and their processes. Like in Windows, all processes of one identity share one stored output per role. No real
/// application, audio session or stored output of the computer is read or changed. Tests of the controller change it while a background task reads, so the
/// methods can be used on several threads.
/// </summary>
internal sealed class ManualApplications : IAudioApplicationSource
{
    private readonly Lock _lock = new();
    private int _searches;
    private int _openHandles;

    /// <summary>Gets the stored outputs. A missing entry is the default output of the system.</summary>
    public Dictionary<Key, string> Stored { get; } = [];

    /// <summary>Gets answers that replace the stored output, for example a refused query.</summary>
    public Dictionary<Key, ApplicationPreference> Answers { get; } = [];

    /// <summary>Gets the running processes, with and without an audio session.</summary>
    public List<Process> Processes { get; } = [];

    /// <summary>Gets every requested change in order.</summary>
    public List<(ApplicationIdentity Identity, RoutedRenderRole Role, string? EndpointId)> Requests { get; } = [];

    /// <summary>Gets or sets a step before a change. It can throw, or return false to simulate a request that reports success and changes nothing.</summary>
    public Func<ApplicationIdentity, RoutedRenderRole, string?, bool>? OnAssign { get; set; }

    /// <summary>Gets or sets a step before every query, for example a decision that the user makes at this moment.</summary>
    public Action<ApplicationIdentity, RoutedRenderRole>? OnRead { get; set; }

    /// <summary>Gets or sets the error of the enumeration.</summary>
    public Exception? FindException { get; set; }

    /// <summary>Gets the number of processes that are still open.</summary>
    public int OpenHandles => Volatile.Read(ref _openHandles);

    /// <summary>Starts a process of a desktop application.</summary>
    /// <param name="name">The file name without extension, which is also the display name.</param>
    /// <param name="evidence">What is known about the file, or null for a signed one.</param>
    /// <param name="communication">The signs of a conversation.</param>
    /// <returns>The process. It has an inactive session on the speaker.</returns>
    public Process Start(string name, ApplicationEvidence? evidence = null, CommunicationEvidence communication = CommunicationEvidence.None)
    {
        var process = new Process(Identity(name), name, evidence ?? new("stamp-1", "publisher", name), communication) { Sessions = [new(ApplicationRoutingFixture.SpeakerId, IsActive: false)] };
        lock (_lock) Processes.Add(process);
        return process;
    }

    /// <summary>Starts a helper process of an application, which has no audio session and for which Windows does not answer.</summary>
    /// <param name="name">The application.</param>
    /// <returns>The process.</returns>
    public Process StartHelper(string name)
    {
        Process process = Start(name);
        (process.Sessions, process.Answer) = ([], ApplicationPreference.Unconfirmed(ApplicationPreferenceState.NotAnswering));
        return process;
    }

    /// <summary>Ends a process.</summary>
    /// <param name="process">The process.</param>
    public void End(Process process)
    {
        process.HasEnded = true;
        lock (_lock) Processes.Remove(process);
    }

    /// <summary>Stores the same output for both roles, like the volume mixer of Windows.</summary>
    /// <param name="name">The application.</param>
    /// <param name="endpointId">The output, or null for the default one.</param>
    public void Choose(string name, string? endpointId) { foreach (RoutedRenderRole role in Enum.GetValues<RoutedRenderRole>()) Choose(name, role, endpointId); }

    /// <summary>Stores the output of one role.</summary>
    /// <param name="name">The application.</param>
    /// <param name="role">The role.</param>
    /// <param name="endpointId">The output, or null for the default one.</param>
    public void Choose(string name, RoutedRenderRole role, string? endpointId)
    {
        lock (_lock)
        {
            if (endpointId is null) Stored.Remove((Identity(name), role));
            else Stored[(Identity(name), role)] = endpointId;
        }
    }

    /// <summary>Describes the stored outputs of an application for comparisons.</summary>
    /// <param name="name">The application.</param>
    /// <returns>Console and multimedia; null is the default output.</returns>
    public (string? Console, string? Multimedia) OutputsOf(string name)
    {
        lock (_lock) return (Stored.GetValueOrDefault((Identity(name), RoutedRenderRole.Console)), Stored.GetValueOrDefault((Identity(name), RoutedRenderRole.Multimedia)));
    }

    /// <summary>Creates the identity of a test application.</summary>
    /// <param name="name">The file name without extension.</param>
    /// <returns>The identity.</returns>
    public static ApplicationIdentity Identity(string name) => new(ApplicationKind.Desktop, $@"C:\Programs\{name}.exe");

    /// <summary>Gets how often known applications were searched, so a test can wait for the end of a search.</summary>
    public int Searches => Volatile.Read(ref _searches);

    /// <inheritdoc />
    public IReadOnlyList<IAudioApplication> FindApplications() => Open(process => process.Sessions.Count > 0);

    /// <inheritdoc />
    public IReadOnlyList<IAudioApplication> FindProcesses(IReadOnlyCollection<ApplicationIdentity> applications)
    {
        IReadOnlyList<IAudioApplication> found = Open(process => applications.Contains(process.Identity));
        Interlocked.Increment(ref _searches);
        return found;
    }

    /// <summary>Opens processes, or throws the configured error.</summary>
    /// <param name="condition">Selects the processes.</param>
    /// <returns>The open processes.</returns>
    private IReadOnlyList<IAudioApplication> Open(Func<Process, bool> condition)
    {
        if (FindException is not null) throw FindException;
        lock (_lock) return [.. Processes.Where(condition).Select(process => new Handle(this, process))];
    }

    /// <summary>A simulated process.</summary>
    internal sealed record Process(ApplicationIdentity Identity, string Name, ApplicationEvidence Evidence, CommunicationEvidence Communication)
    {
        /// <summary>Gets or sets whether the process has ended.</summary>
        public bool HasEnded { get; set; }

        /// <summary>Gets or sets the audio sessions.</summary>
        public IReadOnlyList<ApplicationSession> Sessions { get; set; } = [];

        /// <summary>Gets or sets an answer that only this process gives, for example that it does not answer. Null for the stored output.</summary>
        public ApplicationPreference? Answer { get; set; }
    }

    /// <summary>An open process. It counts itself, so a test can detect one that was never closed.</summary>
    private sealed class Handle : IAudioApplication
    {
        private readonly ManualApplications _owner;
        private readonly Process _process;
        private bool _isDisposed;

        /// <summary>Opens a process.</summary>
        public Handle(ManualApplications owner, Process process)
        {
            (_owner, _process) = (owner, process);
            Interlocked.Increment(ref _owner._openHandles);
        }

        /// <inheritdoc />
        public ApplicationIdentity Identity => _process.Identity;

        /// <inheritdoc />
        public ApplicationEvidence Evidence => _process.Evidence;

        /// <inheritdoc />
        public string DisplayName => _process.Name;

        /// <inheritdoc />
        public IReadOnlyList<ApplicationSession> Sessions => _process.Sessions;

        /// <inheritdoc />
        public CommunicationEvidence Communication => _process.Communication;

        /// <inheritdoc />
        public ApplicationPreference Read(RoutedRenderRole role)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _owner.OnRead?.Invoke(Identity, role);
            if (_process.HasEnded) return ApplicationPreference.Unconfirmed(ApplicationPreferenceState.ProcessEnded);
            if (_process.Answer is not null) return _process.Answer;
            if (_owner.Answers.TryGetValue((Identity, role), out ApplicationPreference? answer)) return answer;
            lock (_owner._lock) return _owner.Stored.TryGetValue((Identity, role), out string? endpointId) ? ApplicationPreference.ForEndpoint(endpointId) : ApplicationPreference.Default;
        }

        /// <inheritdoc />
        public void Assign(RoutedRenderRole role, string? endpointId)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_process.HasEnded || _process.Answer is { IsConfirmed: false }) throw new InvalidOperationException("The process has ended.");
            lock (_owner._lock) _owner.Requests.Add((Identity, role, endpointId));
            if (_owner.OnAssign?.Invoke(Identity, role, endpointId) == false) return;
            lock (_owner._lock)
            {
                if (endpointId is null) _owner.Stored.Remove((Identity, role));
                else _owner.Stored[(Identity, role)] = endpointId;
            }
        }

        /// <summary>Closes the process once.</summary>
        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            Interlocked.Decrement(ref _owner._openHandles);
        }
    }
}

/// <summary>An <see cref="ApplicationRouting"/> over simulated applications, devices and storage. A second fixture over the same parts is the next start after a crash.</summary>
internal sealed class ApplicationRoutingFixture : IDisposable
{
    public const string VirtualId = "virtual";
    public const string SpeakerId = "speaker";
    public const string HeadsetId = "headset";

    /// <summary>Creates the routing.</summary>
    /// <param name="applications">Applications of an earlier fixture, or null for none.</param>
    /// <param name="stored">The stored recovery text of an earlier fixture, or null.</param>
    public ApplicationRoutingFixture(ManualApplications? applications = null, string? stored = null)
    {
        Applications = applications ?? new();
        Store = new(stored);
        Routing = new(Applications, Endpoints, Store, Log);
    }

    public ManualApplications Applications { get; }
    public ManualDefaultEndpoints Endpoints { get; } = new();
    public MemoryRecoveryStore Store { get; }
    public MemoryDiagnosticLog Log { get; } = new();
    public ApplicationRouting Routing { get; }

    /// <summary>Finds the applications that bypass processing and closes their processes, like the code before the dialog.</summary>
    /// <returns>The result.</returns>
    public ApplicationRouteSurvey Survey()
    {
        IReadOnlyList<IAudioApplication> processes = Applications.FindApplications();
        try { return ApplicationRouteRules.Evaluate(processes, VirtualId); }
        finally { foreach (IAudioApplication process in processes) process.Dispose(); }
    }

    /// <summary>Starts applications that are assigned to an output and redirects them.</summary>
    /// <param name="temporaryId">The temporary output, or null for the default one.</param>
    /// <param name="names">The applications. Each one gets the speaker as its own output.</param>
    /// <returns>The outcomes.</returns>
    public async Task<IReadOnlyList<ApplicationRouteOutcome>> RedirectAsync(string? temporaryId, params string[] names)
    {
        foreach (string name in names)
        {
            Applications.Start(name);
            Applications.Choose(name, SpeakerId);
        }

        return await Routing.RedirectAsync(Survey().Routes, temporaryId, CancellationToken.None);
    }

    /// <summary>Simulates a crash: nothing is restored, and the next start finds the stored state and the same applications.</summary>
    /// <returns>The next start.</returns>
    public ApplicationRoutingFixture Crash() => new(Applications, Store.Content);

    /// <summary>Releases the routing.</summary>
    public void Dispose() => Routing.Dispose();
}
