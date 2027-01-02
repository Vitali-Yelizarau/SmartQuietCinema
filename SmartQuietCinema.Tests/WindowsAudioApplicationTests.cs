using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Platform.Windows.Applications;
using State = SmartQuietCinema.Core.Models.ApplicationPreferenceState;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises the Windows adapter with simulated sessions, processes and answers of the undocumented interface. The real interface is never called, so no stored
/// output of the computer can be read or changed.
/// </summary>
public sealed class WindowsAudioApplicationTests
{
    private const uint PlayerId = 100, OwnId = 7;
    private const string SpeakerId = "{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}", CableId = "{0.0.0.00000000}.{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}";
    private const string RecordingId = "{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}";
    private const string StoredSpeaker = @"\\?\SWD#MMDEVAPI#" + SpeakerId + "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private static readonly ApplicationIdentity Player = new(ApplicationKind.Packaged, "Publisher.Player_id!Player");
    private readonly SimulatedWindows _windows = new();

    /// <summary>
    /// The declaration must keep both used methods at the verified position. Prevents that an edit of the unused entries calls the neighbor that deletes the
    /// assignments of all applications.
    /// </summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public void MethodTableHasTheVerifiedLayout() => Assert.True(AudioPolicyConfigClient.HasVerifiedLayout());

    /// <summary>The stored form is converted without a loss, so the original value can be written again exactly. Prevents a changed original.</summary>
    [Fact]
    public void StoredFormSurvivesTheConversion()
    {
        Assert.Equal(SpeakerId, StoredEndpointId.TryParse(StoredSpeaker));
        Assert.Equal(StoredSpeaker, StoredEndpointId.Create(SpeakerId));
    }

    /// <summary>A recording device, an incomplete text and a foreign form are no outputs. Prevents that an unknown value is interpreted or a recording device is assigned.</summary>
    /// <param name="id">The ID inside an otherwise correct text.</param>
    [Theory]
    [InlineData(RecordingId)]
    [InlineData("")]
    [InlineData("speaker")]
    [InlineData("{0.0.0.00000000}.{11111111}")]
    public void UnknownFormsAreRefused(string id)
    {
        Assert.Null(StoredEndpointId.TryParse(StoredSpeaker.Replace(SpeakerId, id)));
        Assert.Null(StoredEndpointId.TryParse(id));
        Assert.Throws<ArgumentException>(() => StoredEndpointId.Create(id));
    }

    /// <summary>
    /// Every answer of Windows gets its own meaning, and only an exact success with an empty text is the default output. The refusal 0x80070057 means a silent
    /// process while it runs and an ended one afterwards. Prevents that a failure leads to an overwritten setting.
    /// </summary>
    /// <param name="result">The HRESULT.</param>
    /// <param name="value">The stored text.</param>
    /// <param name="hasExited">Whether the process has ended.</param>
    /// <param name="expected">The expected meaning.</param>
    [Theory]
    [InlineData(0, "", false, State.Default)]
    [InlineData(0, StoredSpeaker, false, State.Explicit)]
    [InlineData(0, "something else", false, State.Unknown)]
    [InlineData(1, "", false, State.Unknown)]
    [InlineData(WindowsAudioApplication.NotAnsweringResult, "", false, State.NotAnswering)]
    [InlineData(WindowsAudioApplication.NotAnsweringResult, "", true, State.ProcessEnded)]
    [InlineData(WindowsAudioApplication.AccessDeniedResult, "", false, State.AccessDenied)]
    [InlineData(unchecked((int)0x80004005), "", false, State.Unknown)]
    public void AnswersAreNotConfused(int result, string value, bool hasExited, State expected)
    {
        _windows.Start(PlayerId, Player).HasExited = hasExited;
        _windows.Answers[PlayerId] = new(result, value);

        using IAudioApplication application = Assert.Single(_windows.Source.FindProcesses([Player]));

        Assert.Equal(expected, application.Read(RoutedRenderRole.Console).State);
        Assert.Equal(expected == State.Explicit ? SpeakerId : null, application.Read(RoutedRenderRole.Console).EndpointId);
    }

    /// <summary>A stored output whose device is missing stays an own output, but is marked as not available. Prevents that it is offered or overwritten.</summary>
    [Fact]
    public void MissingDeviceIsRecognized()
    {
        _windows.Start(PlayerId, Player);
        _windows.Stored[(PlayerId, 0)] = StoredSpeaker;
        _windows.Endpoints.Disconnected.Add(SpeakerId);

        using IAudioApplication application = Assert.Single(_windows.Source.FindProcesses([Player]));

        Assert.Equal(ApplicationPreference.ForEndpoint(SpeakerId, isActive: false), application.Read(RoutedRenderRole.Console));
    }

    /// <summary>Without the known interface every output is unsupported and an assignment fails, while the search still works. Prevents a broken application after a Windows update.</summary>
    [Fact]
    public void MissingInterfaceMakesTheFunctionUnavailable()
    {
        _windows.Start(PlayerId, Player, isPlaying: true);
        _windows.IsSupported = false;
        IReadOnlyList<IAudioApplication> found = _windows.Source.FindApplications();

        ApplicationRouteSurvey survey = ApplicationRouteRules.Evaluate(found, CableId);

        Assert.Equal(State.Unsupported, found[0].Read(RoutedRenderRole.Multimedia).State);
        Assert.Throws<PlatformNotSupportedException>(() => found[0].Assign(RoutedRenderRole.Console, null));
        Assert.Empty(survey.Routes);
        Assert.Single(survey.Unreadable);
        Assert.False(survey.IsRetryUseful);
        Assert.Equal(CommunicationEvidence.Unknown, found[0].Communication & CommunicationEvidence.Unknown);
    }

    /// <summary>
    /// An assignment reaches Windows for the right process and role in the stored form, and a refusal becomes an error. An ended process and a recording device
    /// are refused before the call. Prevents a request for a reused process ID and a silent failure.
    /// </summary>
    [Fact]
    public void AssignmentsAreExactAndChecked()
    {
        SimulatedProcess process = _windows.Start(PlayerId, Player);
        using IAudioApplication application = Assert.Single(_windows.Source.FindProcesses([Player]));

        application.Assign(RoutedRenderRole.Multimedia, SpeakerId);
        application.Assign(RoutedRenderRole.Console, null);
        Assert.Equal([(PlayerId, RoutedRenderRole.Multimedia, StoredSpeaker), (PlayerId, RoutedRenderRole.Console, null)], _windows.Writes);

        Assert.Throws<ArgumentException>(() => application.Assign(RoutedRenderRole.Console, RecordingId));
        _windows.WriteResult = WindowsAudioApplication.AccessDeniedResult;
        Assert.Throws<UnauthorizedAccessException>(() => application.Assign(RoutedRenderRole.Console, null));
        process.HasExited = true;
        int writes = _windows.Writes.Count;
        Assert.Throws<InvalidOperationException>(() => application.Assign(RoutedRenderRole.Console, null));
        Assert.Equal(writes, _windows.Writes.Count);
    }

    /// <summary>
    /// The complete path over the simulated Windows: seven processes share the identity, only one answers, the application is redirected to the default output and
    /// restored with its original text. Prevents that rules and adapter fit separately but not together.
    /// </summary>
    [Fact]
    public async Task ApplicationWithHelpersIsRedirectedAndRestored()
    {
        for (uint id = PlayerId + 1; id <= PlayerId + 6; id++) { _windows.Start(id, Player); _windows.Answers[id] = new(WindowsAudioApplication.NotAnsweringResult, string.Empty); }
        _windows.Start(PlayerId, Player, isPlaying: true);
        _windows.Stored[(PlayerId, 0)] = _windows.Stored[(PlayerId, 1)] = StoredSpeaker;
        using var routing = new ApplicationRouting(_windows.Source, _windows.Endpoints, new MemoryRecoveryStore(), new MemoryDiagnosticLog());
        IReadOnlyList<IAudioApplication> found = _windows.Source.FindApplications();
        ApplicationRoute route = Assert.Single(ApplicationRouteRules.Evaluate(found, CableId).Routes);
        foreach (IAudioApplication application in found) application.Dispose();

        Assert.Equal([ApplicationRouteOutcome.Redirected], await routing.RedirectAsync([route], null, CancellationToken.None));
        Assert.Empty(_windows.Stored);
        await routing.RestoreAsync();

        Assert.Equal(StoredSpeaker, _windows.Stored[(PlayerId, 0)]);
        Assert.Equal(StoredSpeaker, _windows.Stored[(PlayerId, 1)]);
        Assert.All(_windows.Writes, write => Assert.Equal(PlayerId, write.ProcessId));
        Assert.Equal(0, _windows.OpenProcesses);
    }

    /// <summary>
    /// Several sessions of one process are one entry with all of its outputs. SmartQuietCinema itself, the process ID zero and processes that cannot be recognized are
    /// left out and closed. Nothing about them is logged, because that would reveal which programs are running. Prevents duplicate entries and a redirection of the own
    /// playback.
    /// </summary>
    [Fact]
    public void SessionsAreGroupedByProcess()
    {
        _windows.Start(PlayerId, Player);
        _windows.Start(OwnId, new(ApplicationKind.Desktop, @"C:\Programs\SmartQuietCinema.exe"), isPlaying: true);
        _windows.Playback.AddRange([new(PlayerId, SpeakerId, IsActive: false), new(PlayerId, CableId, IsActive: true), new(0, SpeakerId, IsActive: true), new(PlayerId + 1, SpeakerId, IsActive: true)]);

        IAudioApplication application = Assert.Single(_windows.Source.FindApplications());

        Assert.Equal([new(SpeakerId, false), new(CableId, true)], application.Sessions);
        Assert.Empty(_windows.Log.Entries);
        application.Dispose();
        Assert.Equal(0, _windows.OpenProcesses);
    }

    /// <summary>
    /// The process ends during the search and another program gets its ID. Its identity comes from the opened program, and because that one has no session, it is
    /// not listed. Prevents that a reused process ID connects a session with a foreign application.
    /// </summary>
    [Fact]
    public void ReusedProcessIdIsNotMistakenForThePlayer()
    {
        _windows.Start(PlayerId, Player, isPlaying: true);
        _windows.BeforeOpen = id =>
        {
            _windows.Playback.Clear();
            _windows.Processes[id] = new(_windows, id, new(ApplicationKind.Desktop, @"C:\Programs\other.exe"));
        };

        Assert.Empty(_windows.Source.FindApplications());
        Assert.Empty(_windows.Source.FindProcesses([Player]));
        Assert.Equal(0, _windows.OpenProcesses);
    }

    /// <summary>
    /// Another process of the application records, or a device for conversations is assigned. Both are signs of a conversation, and unreadable recording sessions are an
    /// unknown sign. Prevents that a call is selected in advance.
    /// </summary>
    [Fact]
    public void SignsOfAConversationAreFound()
    {
        _windows.Start(PlayerId, Player, isPlaying: true);
        _windows.Start(PlayerId + 1, Player);
        Assert.Equal(CommunicationEvidence.None, ReadSigns());

        _windows.Recording.Add(new(PlayerId + 1, RecordingId, IsActive: true));
        Assert.Equal(CommunicationEvidence.Recording, ReadSigns());

        _windows.RecordingException = new COMException();
        _windows.Stored[(PlayerId, 2)] = StoredSpeaker;
        Assert.Equal(CommunicationEvidence.Unknown | CommunicationEvidence.CommunicationsAssignment, ReadSigns());

        CommunicationEvidence ReadSigns()
        {
            using IAudioApplication application = Assert.Single(_windows.Source.FindApplications());
            return application.Communication;
        }
    }

    /// <summary>The sessions cannot be read during a restoration. It does not need them and continues, while a search for applications reports the error. Prevents a blocked restoration.</summary>
    [Fact]
    public void RestorationDoesNotDependOnSessions()
    {
        _windows.Start(PlayerId, Player);
        _windows.PlaybackException = new COMException();

        using IAudioApplication application = Assert.Single(_windows.Source.FindProcesses([Player]));

        Assert.Equal(ApplicationPreference.Default, application.Read(RoutedRenderRole.Console));
        Assert.Throws<COMException>(() => _windows.Source.FindApplications());
    }

    /// <summary>A simulated Windows: sessions, processes and the stored outputs behind the undocumented interface.</summary>
    private sealed class SimulatedWindows : IWindowsAudioSessions, IWindowsProcesses, IAudioPolicyConfig
    {
        /// <summary>Creates the source over this object.</summary>
        public SimulatedWindows() => Source = new(this, this, this, Endpoints, OwnId, Log);

        public WindowsAudioApplicationSource Source { get; }
        public ManualDefaultEndpoints Endpoints { get; } = new();
        public MemoryDiagnosticLog Log { get; } = new();
        public List<ProcessSession> Playback { get; } = [];
        public List<ProcessSession> Recording { get; } = [];
        public Dictionary<uint, SimulatedProcess> Processes { get; } = [];
        public Dictionary<(uint ProcessId, int Role), string> Stored { get; } = [];
        public Dictionary<uint, AudioPolicyAnswer> Answers { get; } = [];
        public List<(uint ProcessId, RoutedRenderRole Role, string? Value)> Writes { get; } = [];
        public Exception? PlaybackException { get; set; }
        public Exception? RecordingException { get; set; }
        public Action<uint>? BeforeOpen { get; set; }
        public bool IsSupported { get; set; } = true;
        public int WriteResult { get; set; }
        public int OpenProcesses { get; set; }

        /// <summary>Starts a process.</summary>
        /// <param name="id">The process ID.</param>
        /// <param name="identity">The application.</param>
        /// <param name="isPlaying">Whether it has an active session on the speaker.</param>
        /// <returns>The process.</returns>
        public SimulatedProcess Start(uint id, ApplicationIdentity identity, bool isPlaying = false)
        {
            if (isPlaying) Playback.Add(new(id, SpeakerId, IsActive: true));
            return Processes[id] = new(this, id, identity);
        }

        /// <inheritdoc />
        IReadOnlyList<ProcessSession> IWindowsAudioSessions.Read(bool isRecording) => (isRecording ? RecordingException : PlaybackException) is Exception exception ? throw exception : [.. isRecording ? Recording : Playback];

        /// <inheritdoc />
        public IReadOnlyList<uint> FindIds() => [.. Processes.Keys];

        /// <inheritdoc />
        public IWindowsProcess? TryOpen(uint processId)
        {
            BeforeOpen?.Invoke(processId);
            if (!Processes.TryGetValue(processId, out SimulatedProcess? process)) return null;
            OpenProcesses++;
            return process;
        }

        /// <inheritdoc />
        AudioPolicyAnswer IAudioPolicyConfig.Read(uint processId, bool isRecording, int role)
        {
            if (!IsSupported) throw new PlatformNotSupportedException();
            return Answers.TryGetValue(processId, out AudioPolicyAnswer answer) ? answer : new(0, isRecording ? string.Empty : Stored.GetValueOrDefault((processId, role), string.Empty));
        }

        /// <inheritdoc />
        public int Write(uint processId, RoutedRenderRole role, string? storedValue)
        {
            if (!IsSupported) throw new PlatformNotSupportedException();
            Writes.Add((processId, role, storedValue));
            if (WriteResult != 0) return WriteResult;
            if (storedValue is null) Stored.Remove((processId, (int)role));
            else Stored[(processId, (int)role)] = storedValue;
            return 0;
        }
    }

    /// <summary>A simulated process. Every opening must be disposed.</summary>
    private sealed class SimulatedProcess(SimulatedWindows owner, uint id, ApplicationIdentity identity) : IWindowsProcess
    {
        /// <inheritdoc />
        public uint Id => id;

        /// <inheritdoc />
        public ApplicationIdentity Identity => identity;

        /// <inheritdoc />
        public bool HasExited { get; set; }

        /// <inheritdoc />
        public string ReadDisplayName() => "player";

        /// <inheritdoc />
        public ApplicationEvidence ReadEvidence() => new(null);

        /// <inheritdoc />
        public void Dispose() => owner.OpenProcesses--;
    }
}
