using System.Collections.Concurrent;
using System.Globalization;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Maui.ViewModels;

namespace SmartQuietCinema.Tests;

/// <summary>
/// The view model of the main page with its real services and simulated audio. Test classes that use it belong to the collection with its name, because they share
/// the replacement of the thread of the user interface.
/// </summary>
internal sealed class PageScenario : IAudioCaptureSessionFactory, ICorrectionIntensityStore, ILanguagePreferenceStore
{
    /// <summary>The second available output.</summary>
    public static readonly AudioOutputDevice Second = new("second", "Headphones", IsRouteTarget: true);

    /// <summary>Creates the objects as the application does.</summary>
    /// <param name="isDiagnosticMode">The mode of the start.</param>
    /// <param name="applications">Simulated applications, or null for a system that does not support their routing.</param>
    /// <param name="previous">How the previous session ended, or null for a normal end.</param>
    /// <param name="audio">Simulated devices and outputs that an earlier session left behind, or null for new ones.</param>
    public PageScenario(bool isDiagnosticMode, ManualApplicationParts? applications = null, PreviousSession? previous = null, AudioProcessingFixture? audio = null)
    {
        Audio = audio ?? new(applications: applications) { Endpoints = AudioProcessingFixture.Snapshot(1, AudioProcessingFixture.Output, Second) };
        Localization = new LocalizationService(CultureInfo.GetCultureInfo("en"), this);
        Intensity = new CorrectionIntensitySettings(new CorrectionIntensity(), this, TimeProvider.System, Audio.Log);
        Mode = new DiagnosticMode(isDiagnosticMode, Audio.Log);
        Resume = new ResumeCoordinator(Audio.Controller, new AlwaysPresentUser(), Audio, Audio.Monitor, Localization, Audio.Time, Audio.Log);
        Applications = new ApplicationCoordinator(Audio.Controller, Resume, Localization, Audio.Log);
        Manager = new VbCableManager(Cable, new VbCableLog(new VbCableDiagnostics(Cable, TimeProvider.System), Audio.Log), new VbCableDeviceActivation(new RefusingEnabler(Cable), Cable, TimeProvider.System, VbCableOperation.EnableEndpoints), Helper, new(new VbCableRoleProtectionTests.Roles(), TimeProvider.System), new VbCableManagerTests.RoleStore(), Audio.Controller, () => TimeSpan.FromHours(1), TimeProvider.System, Audio.Log);
        VbCable = new VbCableCoordinator(Manager, Packages, Tools, Applications, uri => { Opened.Add(uri); return Task.CompletedTask; }, Localization, TimeProvider.System, Audio.Log);
        Model = new MainPageViewModel(Audio, Audio.Monitor, this, Audio.Controller, Intensity, Localization, Mode, Applications, new SessionRecovery(previous ?? new(PreviousSessionEnd.Completed)), VbCable, Audio.Log);
        Mode.Connect(Model.EndCaptureAsync, () => false);
    }

    public AudioProcessingFixture Audio { get; }

    /// <summary>Gets the simulated inspection of VB-CABLE. No test reads the devices of this computer.</summary>
    public SimulatedCable Cable { get; } = new();

    /// <summary>Gets the management of VB-CABLE. Its helper only answers.</summary>
    public VbCableManager Manager { get; }

    public VbCableCoordinator VbCable { get; }
    public AnsweringHelper Helper { get; } = new();
    public ManualTools Tools { get; } = new();
    public ManualPackages Packages { get; } = new();
    public List<Uri> Opened { get; } = [];

    public LocalizationService Localization { get; }
    public CorrectionIntensitySettings Intensity { get; }
    public DiagnosticMode Mode { get; }
    public MainPageViewModel Model { get; }
    public ResumeCoordinator Resume { get; }
    public ApplicationCoordinator Applications { get; }
    public List<CaptureSession> Sessions { get; } = [];

    /// <summary>Runs a scenario with a loaded page on the simulated thread of the user interface.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="isDiagnosticMode">The mode of the start.</param>
    /// <param name="applications">Simulated applications, or null.</param>
    public static void Run(Func<PageScenario, Task> scenario, bool isDiagnosticMode = false, ManualApplicationParts? applications = null) => new UserInterfaceThread().Run(async () =>
    {
        var page = new PageScenario(isDiagnosticMode, applications);
        await page.Model.LoadOutputDevicesAsync();
        await scenario(page);
    });

    /// <summary>Gets a text of the application.</summary>
    /// <param name="key">The resource key.</param>
    /// <returns>The text in the current language.</returns>
    public string Text(string key) => Localization[key];

    /// <summary>Creates the content of the dialog about waiting applications without a window.</summary>
    /// <returns>The content. The caller disposes it.</returns>
    public ApplicationRecoveryPrompt CreateRecoveryPrompt() => new(Audio.Controller, Audio.Controller.Applications!, Localization);

    /// <summary>Waits for a result of background work.</summary>
    /// <param name="condition">The expected state.</param>
    public async Task UntilAsync(Func<bool> condition)
    {
        DateTime end = DateTime.UtcNow + AudioProcessingFixture.Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < end, "The expected state was not reached.");
            await Task.Delay(5);
        }
    }

    /// <inheritdoc />
    public IAudioCaptureSession Create()
    {
        var session = new CaptureSession();
        Sessions.Add(session);
        return session;
    }

    /// <summary>Nothing is stored, as at the first start.</summary>
    /// <returns>Always null.</returns>
    public string? Read() => null;

    /// <summary>Ignores the value.</summary>
    /// <param name="value">The language or the intensity.</param>
    public void Write(string value) { }
}

/// <summary>Windows refuses everything without administrator rights.</summary>
/// <param name="inspector">The simulated inspection.</param>
internal sealed class RefusingEnabler(IVbCableInspector inspector) : IVbCableDeviceEnabler
{
    private const int AccessDenied = 5;

    /// <inheritdoc />
    public VbCableEnableReport Enable(Func<VbCableDiagnosis, bool> mayStart, CancellationToken cancellationToken)
    {
        VbCableDiagnosis diagnosis = VbCableEvaluator.Evaluate(inspector.Inspect(cancellationToken));
        return mayStart(diagnosis) ? new(diagnosis, VbCableTarget.Confirmed) { WasCalled = true, NativeError = AccessDenied } : new(diagnosis, VbCableTarget.Changed);
    }
}

/// <summary>A helper that starts nothing and can change the simulated inspection.</summary>
internal sealed class AnsweringHelper : IVbCableHelper
{
    public VbCableHelperReport Report { get; set; } = new(null, StartError: 1223);
    public VbCableHelperProblem? Problem { get; set; }
    public Action? OnRun { get; set; }
    public bool IsRunning { get; set; }
    public List<VbCableHelperRequest> Requests { get; } = [];

    /// <inheritdoc />
    public VbCableHelperProblem? FindProblem() => Problem;

    /// <inheritdoc />
    public bool IsOperationRunning() => IsRunning;

    /// <inheritdoc />
    public Task<VbCableHelperReport> RunAsync(VbCableHelperRequest request, Action onStarted)
    {
        Requests.Add(request);
        OnRun?.Invoke();
        return Task.FromResult(Report);
    }
}

/// <summary>Records what would be opened or restarted. No test restarts this computer.</summary>
internal sealed class ManualTools : IWindowsTools
{
    public int Restarts { get; private set; }
    public int DeviceManagers { get; private set; }

    /// <inheritdoc />
    public void Restart() => Restarts++;

    /// <inheritdoc />
    public void OpenDeviceManager() => DeviceManagers++;
}

/// <summary>A download folder with or without the package.</summary>
internal sealed class ManualPackages : IVbCablePackageSource
{
    public VbCablePackageFile? Package { get; set; }

    /// <inheritdoc />
    public VbCablePackageFile? Find(CancellationToken cancellationToken) => Package;
}

/// <summary>A simulated capture, whose release a test can delay or let fail.</summary>
internal sealed class CaptureSession : IAudioCaptureSession
{
    /// <summary>The number of bytes after the release, when the last buffers have arrived.</summary>
    public const long FinalBytes = 4800;

    public TaskCompletionSource? Release { get; set; }
    public Exception? Error { get; set; }
    public int Disposals { get; private set; }

    /// <inheritdoc />
    public long CapturedBytes => Disposals == 0 ? 100 : FinalBytes;

    /// <inheritdoc />
    public int? SampleRate => 48000;

    /// <inheritdoc />
    public int? Channels => 2;

    /// <inheritdoc />
    public void Start(string deviceId) { }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Disposals++;
        if (Release is not null) await Release.Task;
        if (Error is not null) throw Error;
    }
}

/// <summary>One thread that runs all continuations in order, as the dispatcher of the application does.</summary>
internal sealed class UserInterfaceThread : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

    /// <inheritdoc />
    public override void Post(SendOrPostCallback callback, object? state)
    {
        // Refreshes of the device list can still finish after the end of a test, as after the end of the application.
        try { _queue.Add((callback, state)); }
        catch (InvalidOperationException) { }
    }

    /// <summary>Runs an asynchronous action to its end and rethrows its error.</summary>
    /// <param name="action">The action.</param>
    public void Run(Func<Task> action)
    {
        SynchronizationContext? previous = Current;
        SetSynchronizationContext(MainThread.Context = this);
        try
        {
            Task task = action();
            task.ContinueWith(_ => _queue.CompleteAdding(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            foreach ((SendOrPostCallback callback, object? state) in _queue.GetConsumingEnumerable()) callback(state);
            task.GetAwaiter().GetResult();
        }
        finally
        {
            MainThread.Context = null;
            SetSynchronizationContext(previous);
        }
    }
}

/// <summary>A user who can always answer.</summary>
internal sealed class AlwaysPresentUser : IUserPresence
{
    /// <inheritdoc />
    public bool CanInteract => true;

    /// <inheritdoc />
    public event Action? Changed { add { } remove { } }
}
