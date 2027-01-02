using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using static SmartQuietCinema.Tests.OutputReconnectionTests;
using static SmartQuietCinema.Tests.SleepLifecycleTests;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises the routing of single applications together with the life cycle of processing. Applications, devices, power notifications and the time are simulated,
/// so nothing on the computer that runs the tests is read or changed.
/// </summary>
public sealed class ApplicationProcessingTests
{
    private const string Player = "player", Browser = "browser", Chat = "chat", HeadsetId = "headset";
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly AudioOutputDevice Headset = new(HeadsetId, "Headset", IsRouteTarget: true);
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);
    private static readonly DefaultRenderEndpoints Switched = new(VirtualId, VirtualId, OutputId);
    private static readonly AudioProcessingStatus Off = new(AudioProcessingState.Off);
    private static readonly AudioProcessingStatus Running = new(AudioProcessingState.Running);
    private static readonly (string?, string?) Own = (OutputId, OutputId), OnHeadset = (HeadsetId, HeadsetId), Default = (null, null);

    /// <summary>
    /// The normal case. The application must move only after Windows uses the virtual device, and move back before Windows leaves it, so it is never heard twice or on
    /// a wrong device. The communications role stays untouched, and nothing may be left behind.
    /// </summary>
    [Fact]
    public async Task SelectedApplicationIsProcessedAndReturnsFirst()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        List<DefaultRenderEndpoints> defaults = [];
        parts.Applications.OnAssign = (_, _, _) => { defaults.Add(fixture.Defaults.Current); return true; };

        await StartAsync(fixture);
        Assert.Equal(Default, parts.Applications.OutputsOf(Player));
        Assert.Equal(Switched, fixture.Defaults.Current);
        Assert.Empty(fixture.Controller.Applications!.Status.Failed);

        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.Equal(4, defaults.Count);
        Assert.All(defaults, current => Assert.Equal(Switched, current));
        await EndAsync(fixture, parts);
    }

    /// <summary>Without a selection, and for applications outside of it, no output may be requested. Prevents a silent override.</summary>
    /// <param name="isAsked">Whether the user confirmed an empty selection instead of not being asked.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnselectedApplicationsAreNeverTouched(bool isAsked)
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        ConfirmedApplicationSelection? selection = isAsked ? await ConfirmAsync(fixture, OutputId, _ => false) : null;
        Assert.True(await fixture.Controller.StartAsync(OutputId, selection).WaitAsync(Timeout));
        Assert.Equal(Running, fixture.Controller.Status);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);

        Assert.Empty(parts.Applications.Requests);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// The user changes the output in the volume mixer, or the program is replaced, while the dialog is open. The confirmation must not be used for the new situation,
    /// and nothing may have been changed when the user is asked again.
    /// </summary>
    /// <param name="isReplaced">Whether the program is replaced instead of its output.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangeDuringTheDialogRequiresANewConfirmation(bool isReplaced)
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        ConfirmedApplicationSelection selection = await ConfirmAsync(fixture);
        if (isReplaced)
        {
            parts.Applications.End(parts.Applications.Processes[0]);
            parts.Applications.Start(Player, new("stamp-2", "another publisher", Player));
        }
        else parts.Applications.Choose(Player, HeadsetId);

        Assert.False(await fixture.Controller.StartAsync(OutputId, selection).WaitAsync(Timeout));
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Empty(fixture.Routes);
        Assert.Empty(fixture.Defaults.Requests);
        Assert.Empty(parts.Applications.Requests);
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// The user changes the output after the last check, while the default outputs are being switched. The activation must be undone completely without an error
    /// message, and the decision of the user must stay. Prevents processing with another selection than the confirmed one.
    /// </summary>
    [Fact]
    public async Task ChangeDuringTheActivationUndoesIt()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player, Browser);
        ConfirmedApplicationSelection selection = await ConfirmAsync(fixture);
        fixture.Defaults.OnSet = (role, _) =>
        {
            if (role == RoutedRenderRole.Multimedia) parts.Applications.Choose(Player, HeadsetId);
            return true;
        };

        Assert.False(await fixture.Controller.StartAsync(OutputId, selection).WaitAsync(Timeout));
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.Equal(OnHeadset, parts.Applications.OutputsOf(Player));
        Assert.Equal(Own, parts.Applications.OutputsOf(Browser));
        AssertAllReleased(fixture);
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// Windows refuses the change of one application, also in the second role only. The application keeps its complete own output, the other one is processed, and the
    /// user learns the name. Prevents a silent success and an application with two different outputs.
    /// </summary>
    /// <param name="refused">The refused role.</param>
    [Theory]
    [InlineData(RoutedRenderRole.Console)]
    [InlineData(RoutedRenderRole.Multimedia)]
    public async Task RefusedChangeIsReportedAndLeavesNothingBehind(RoutedRenderRole refused)
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player, Browser);
        parts.Applications.OnAssign = (identity, role, endpointId) => identity == ManualApplications.Identity(Player) && role == refused && endpointId is null ? throw new UnauthorizedAccessException() : true;
        await StartAsync(fixture);

        Assert.Equal([Player], fixture.Controller.Applications!.Status.Failed);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        Assert.Equal(Default, parts.Applications.OutputsOf(Browser));

        await fixture.Controller.Applications.AcknowledgeFailedAsync().WaitAsync(Timeout);
        Assert.Empty(fixture.Controller.Applications.Status.Failed);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Own, parts.Applications.OutputsOf(Browser));
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// The return of an output fails once at the end of processing. The entry must survive, be visible, and succeed with the next attempt of the user. Prevents a lost
    /// original output after a partial failure.
    /// </summary>
    [Fact]
    public async Task FailedReturnStaysVisibleAndCanBeRepeated()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        parts.Applications.OnAssign = (_, role, _) => role == RoutedRenderRole.Multimedia ? throw new UnauthorizedAccessException() : true;
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(ApplicationRestorationObstacle.Failed, Assert.Single(fixture.Controller.Applications!.Status.Pending).Obstacle);
        Assert.NotNull(parts.Store.Content);

        parts.Applications.OnAssign = null;
        await fixture.Controller.Applications.RetryRestorationsAsync().WaitAsync(Timeout);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        Assert.Empty(fixture.Controller.Applications.Status.Pending);
        await EndAsync(fixture, parts);
    }

    /// <summary>Playback cannot start. No application may have been moved before that is known. Prevents silence and a needless change.</summary>
    [Fact]
    public async Task FailedStartTouchesNoApplication()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        fixture.PlaybackStartException = new InvalidOperationException("simulated");
        Assert.True(await fixture.Controller.StartAsync(OutputId, await ConfirmAsync(fixture)).WaitAsync(Timeout));
        Assert.NotNull(fixture.Controller.Status.Failure);
        Assert.Empty(parts.Applications.Requests);
        Assert.Equal(Originals, fixture.Defaults.Current);
        await EndAsync(fixture, parts);
    }

    /// <summary>The user selects an output in the volume mixer during processing. It must survive the end of processing. Prevents a fight against the user.</summary>
    [Fact]
    public async Task DecisionOfTheUserDuringProcessingWins()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        parts.Applications.Choose(Player, HeadsetId);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(OnHeadset, parts.Applications.OutputsOf(Player));
        Assert.Empty(fixture.Controller.Applications!.Status.Pending);
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// The application is closed during processing and started again later with another process. It must wait visibly and get its output back after its next sound.
    /// Nothing may be polled meanwhile, and the watch must end afterwards.
    /// </summary>
    [Fact]
    public async Task ClosedApplicationIsRestoredWhenItRunsAgain()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        await fixture.AdvanceUntilAsync(() => parts.Observers == 1);
        int registrations = parts.Registrations;
        parts.Applications.End(parts.Applications.Processes[0]);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        int searches = parts.Applications.Searches;
        PendingApplicationRestoration pending = Assert.Single(fixture.Controller.Applications!.Status.Pending);
        Assert.Equal((ApplicationRestorationObstacle.NotRunning, false), (pending.Obstacle, pending.IsReviewRequired));
        Assert.Equal([Output.Name], pending.OriginalOutputNames);
        Assert.Equal(Default, parts.Applications.OutputsOf(Player));
        // The registration of the processing phase can end later than the new one begins, so their number alone does not tell which one exists.
        await fixture.AdvanceUntilAsync(() => parts.Registrations > registrations && parts.Observers == 1);
        await fixture.AdvanceUntilAsync(() => parts.Applications.Searches > searches);

        parts.Applications.Start(Player);
        searches = parts.Applications.Searches;
        await PassTwoMinutesAsync(fixture);
        Assert.Equal((searches, 1), (parts.Applications.Searches, fixture.Controller.Applications.Status.Pending.Count));
        parts.RaiseSession();
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Applications.Status.Pending.Count == 0);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        await fixture.AdvanceUntilAsync(() => parts.Observers == 0);
        Assert.Equal(Originals, fixture.Defaults.Current);
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// The application plays again after the last attempt and directly before the new registration, so nothing reports it. It must still get its output back. Prevents a silent
    /// wait for an event that has already passed.
    /// </summary>
    [Fact]
    public async Task ApplicationThatReturnsBeforeTheRegistrationIsRestored()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        await fixture.AdvanceUntilAsync(() => parts.Observers == 1);
        parts.Applications.End(parts.Applications.Processes[0]);
        parts.OnWatch = () =>
        {
            parts.OnWatch = null;
            parts.Applications.Start(Player);
            parts.RaiseSession();
        };
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Applications!.Status.Pending.Count == 0);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// Several sounds are reported together with the look after the registration, and again after the restoration. Each role must be assigned once, the recovery information must not
    /// count as lost, and the end must be recorded once.
    /// </summary>
    [Fact]
    public async Task SimultaneousSignalsRestoreTheApplicationOnce()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        await fixture.AdvanceUntilAsync(() => parts.Observers == 1);
        int registrations = parts.Registrations;
        parts.Applications.End(parts.Applications.Processes[0]);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        int requests = parts.Applications.Requests.Count;
        await fixture.AdvanceUntilAsync(() => parts.Registrations > registrations && parts.Observers == 1);

        parts.Applications.Start(Player);
        for (int i = 0; i < 3; i++) parts.RaiseSession();
        ApplicationProcessing applications = fixture.Controller.Applications!;
        await fixture.AdvanceUntilAsync(() => applications.Status.Pending.Count == 0);
        parts.RaiseSession();
        await PassTwoMinutesAsync(fixture);

        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        Assert.Equal([RoutedRenderRole.Console, RoutedRenderRole.Multimedia], parts.Applications.Requests.Skip(requests).Select(request => request.Role).Order());
        Assert.False(applications.Status.HasLostRecovery);
        Assert.Single(fixture.Log.Find(LogEvents.RecoveryFinished));
        Assert.Empty(fixture.Log.Find(LogEvents.RecoveryEnded));
        await EndAsync(fixture, parts);
    }

    /// <summary>The application ends while it registers for new sounds. The canceled watch must not restore anything afterwards, and the stored information must remain.</summary>
    [Fact]
    public async Task WatchCanceledDuringItsRegistrationRestoresNothing()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        await fixture.AdvanceUntilAsync(() => parts.Observers == 1);
        int registrations = parts.Registrations;
        parts.Applications.End(parts.Applications.Processes[0]);
        parts.OnWatch = () =>
        {
            parts.OnWatch = null;
            parts.Applications.Start(Player);
            fixture.Controller.Applications!.Dispose();
        };
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        int requests = parts.Applications.Requests.Count;
        await fixture.AdvanceUntilAsync(() => parts.Registrations > registrations && parts.Observers == 0);
        await PassTwoMinutesAsync(fixture);

        Assert.Equal((requests, Default), (parts.Applications.Requests.Count, parts.Applications.OutputsOf(Player)));
        Assert.NotNull(parts.Store.Content);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>A failed registration must be recorded without a look, and the application must keep waiting until a changed device leads to the next registration.</summary>
    [Fact]
    public async Task FailedRegistrationCausesNoLook()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        await fixture.AdvanceUntilAsync(() => parts.Observers == 1);
        parts.Applications.End(parts.Applications.Processes[0]);
        parts.OnWatch = () =>
        {
            parts.OnWatch = null;
            throw new InvalidOperationException("test");
        };
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        int searches = parts.Applications.Searches;
        await fixture.AdvanceUntilAsync(() => fixture.Log.Find(LogEvents.ApplicationsNotObserved).Count > 0);
        parts.Applications.Start(Player);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal((searches, 1), (parts.Applications.Searches, fixture.Controller.Applications!.Status.Pending.Count));

        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Applications.Status.Pending.Count == 0);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// A crash while the application is redirected. The next start cannot know whether the user chose the default output meanwhile, so nothing may change before the
    /// user decides, however often the restoration is retried.
    /// </summary>
    /// <param name="isRestored">Whether the user wants the original output back instead of giving it up.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NextStartAfterACrashWaitsForTheUser(bool isRestored)
    {
        Fixture crashed = Create(out ManualApplicationParts parts, Player);
        await StartAsync(crashed);
        int requests = parts.Applications.Requests.Count;

        ManualApplicationParts nextParts = Inherit(parts);
        var next = new Fixture(crashed.Defaults, new MemoryRecoveryStore(crashed.Store.Content), nextParts);
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Originals, next.Defaults.Current);
        ApplicationProcessing applications = next.Controller.Applications!;
        await applications.RetryRestorationsAsync().WaitAsync(Timeout);
        int searches = nextParts.Applications.Searches;
        await next.AdvanceUntilAsync(() => nextParts.Applications.Searches > searches); // The look after the registration decides nothing either.
        PendingApplicationRestoration pending = Assert.Single(applications.Status.Pending);
        Assert.Equal((ApplicationRestorationObstacle.OwnershipUncertain, true), (pending.Obstacle, pending.CanRestoreAfterReview));
        Assert.Equal(requests, nextParts.Applications.Requests.Count);

        await (isRestored ? applications.RestoreReviewedAsync(pending.Application) : applications.AbandonAsync(pending.Application)).WaitAsync(Timeout);
        Assert.Empty(applications.Status.Pending);
        Assert.Equal(isRestored ? Own : Default, nextParts.Applications.OutputsOf(Player));
        if (!isRestored) Assert.Equal(requests, nextParts.Applications.Requests.Count);
        await EndAsync(next, nextParts);
    }

    /// <summary>A damaged file must be reported once and never lead to a guessed output. Prevents a silent loss and a repeated message.</summary>
    [Fact]
    public async Task DamagedRecoveryInformationIsReported()
    {
        var parts = new ManualApplicationParts { Store = new MemoryRecoveryStore("damaged") };
        parts.Applications.Start(Player);
        var fixture = new Fixture(applications: parts);
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.True(fixture.Controller.Applications!.Status.HasLostRecovery);
        Assert.Equal("damaged", parts.Store.Quarantined);

        await fixture.Controller.Applications.AcknowledgeLostRecoveryAsync().WaitAsync(Timeout);
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.False(fixture.Controller.Applications.Status.HasLostRecovery);
        Assert.Empty(parts.Applications.Requests);
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// Before the question after a sleep, the application is heard on its own output again. The same consent then works without another question, because nothing
    /// changed. Prevents repeated dialogs and an application that stays redirected without processing.
    /// </summary>
    [Fact]
    public async Task ConsentIsUsedAgainAfterASleep()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        await SleepUntilAskedAsync(fixture);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));

        Assert.True(await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout));
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(Default, parts.Applications.OutputsOf(Player));
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// The user assigns another output while the question after a sleep is open. Processing must not continue with the old consent, the question must stay open, and a
    /// new confirmation without the application must leave its new output alone. A new application is never added silently.
    /// </summary>
    [Fact]
    public async Task ChangeDuringTheSleepRequiresANewConfirmation()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        await SleepUntilAskedAsync(fixture);
        parts.Applications.Choose(Player, HeadsetId);
        Add(parts, Browser, OutputId);
        int requests = parts.Applications.Requests.Count;

        Assert.False(await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout));
        Assert.Equal((AudioProcessingState.AwaitingConfirmation, 1), (fixture.Controller.Status.State, fixture.Controller.Status.SleepCycle));
        Assert.Equal(Originals, fixture.Defaults.Current);

        Assert.True(await fixture.Controller.ConfirmResumeAsync(1, await ConfirmAsync(fixture, OutputId, _ => false)).WaitAsync(Timeout));
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(requests, parts.Applications.Requests.Count);
        Assert.Equal((OnHeadset, Own), (parts.Applications.OutputsOf(Player), parts.Applications.OutputsOf(Browser)));
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// The computer falls asleep while an application is being redirected. The activation must be undone including the application, and the question after the sleep
    /// must be able to use the consent.
    /// </summary>
    [Fact]
    public async Task SleepDuringTheRedirectionUndoesIt()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        ConfirmedApplicationSelection selection = await ConfirmAsync(fixture);
        parts.Applications.OnAssign = (_, role, endpointId) =>
        {
            if (role != RoutedRenderRole.Multimedia || endpointId is not null) return true;
            fixture.Power.Raise(SystemPowerEvent.Suspending);
            fixture.Power.SleepSilently(TimeSpan.FromHours(8));
            return true;
        };
        await fixture.Controller.StartAsync(OutputId, selection).WaitAsync(Timeout);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        Assert.Equal(Originals, fixture.Defaults.Current);

        parts.Applications.OnAssign = null;
        fixture.Power.Raise(SystemPowerEvent.Resumed);
        fixture.Power.Raise(SystemPowerEvent.ResumedByUser);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.AwaitingConfirmation);
        Assert.True(await fixture.Controller.ConfirmResumeAsync(fixture.Controller.Status.SleepCycle).WaitAsync(Timeout));
        Assert.Equal(Default, parts.Applications.OutputsOf(Player));
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// The output is lost and the same device returns. The application stays on the silent virtual device meanwhile and is processed again without a question and
    /// without another change.
    /// </summary>
    [Fact]
    public async Task ReconnectedOutputKeepsTheSelection()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        int requests = parts.Applications.Requests.Count;
        fixture.Disconnect();
        await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
        Assert.Equal(Default, parts.Applications.OutputsOf(Player));
        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.Running);

        Assert.Equal(requests, parts.Applications.Requests.Count);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// The user continues on another device after the loss. The consent covers only the first device, so processing must ask, and an application that is not selected
    /// anymore must have its own output back before anything plays on the new device. Prevents private sound on another device.
    /// </summary>
    [Fact]
    public async Task AnotherOutputNeedsItsOwnConsent()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player, Browser);
        await StartAsync(fixture);
        fixture.Disconnect();
        await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
        Assert.False(await fixture.Controller.ResumeAsync(HeadsetId).WaitAsync(Timeout));
        Assert.Equal(AudioProcessingState.Suspended, fixture.Controller.Status.State);
        Assert.Single(fixture.Routes);

        ApplicationSurvey survey = await SurveyAsync(fixture, HeadsetId);
        Assert.All(survey.Applications.Routes, route => Assert.False(survey.CreateSelection().IsSelected(route)));
        ConfirmedApplicationSelection selection = await ConfirmAsync(fixture, HeadsetId, route => route.DisplayName == Browser);
        (string?, string?) atPlayback = default;
        fixture.OnPlaybackStart = () => atPlayback = parts.Applications.OutputsOf(Player);
        fixture.Defaults.Disconnected.Remove(OutputId); // Only the restoration needs it. The list of devices still hides it.
        Assert.True(await fixture.Controller.ResumeAsync(HeadsetId, selection).WaitAsync(Timeout));

        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(HeadsetId, fixture.Routes[^1].PlaybackId);
        Assert.Equal(Own, atPlayback);
        Assert.Equal(Default, parts.Applications.OutputsOf(Browser));
        await EndAsync(fixture, parts);
        Assert.Equal(Own, parts.Applications.OutputsOf(Browser));
    }

    /// <summary>
    /// Processing ends while the original device is missing. The application must wait for it and get it back when it returns, without starting processing. Windows plays
    /// on the headset here, so the user has selected the application in spite of the warning.
    /// </summary>
    [Fact]
    public async Task ApplicationWaitsForItsMissingDevice()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        fixture.Defaults.Current = new(HeadsetId, HeadsetId, HeadsetId);
        Assert.True(await fixture.Controller.StartAsync(OutputId, await ConfirmAsync(fixture, OutputId, _ => true)).WaitAsync(Timeout));
        fixture.Disconnect();
        await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(ApplicationRestorationObstacle.OutputUnavailable, Assert.Single(fixture.Controller.Applications!.Status.Pending).Obstacle);

        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Applications.Status.Pending.Count == 0);
        Assert.Equal(Own, parts.Applications.OutputsOf(Player));
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Single(fixture.Routes);
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// A new application with its own output begins to play during processing. It must be named once and stay untouched, also after another event, and the redirected
    /// application must never appear as new.
    /// </summary>
    [Fact]
    public async Task NewApplicationIsNamedOnceAndStaysUntouched()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        await fixture.AdvanceUntilAsync(() => parts.Observers == 1);
        Add(parts, Browser, OutputId);
        parts.RaiseSession();
        ApplicationProcessing applications = fixture.Controller.Applications!;
        await fixture.AdvanceUntilAsync(() => applications.Status.New.Count > 0);
        Assert.Equal([Browser], applications.Status.New.Select(route => route.DisplayName));
        Assert.Equal(Own, parts.Applications.OutputsOf(Browser));

        await applications.AcknowledgeNewAsync().WaitAsync(Timeout);
        int changes = 0;
        applications.Changed += () => changes++;
        for (int i = 0; i < 3; i++)
        {
            parts.RaiseSession();
            await PassTwoMinutesAsync(fixture);
        }

        Assert.Equal(0, changes);
        Assert.Empty(applications.Status.New);
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// During fullscreen nothing is announced. Afterwards the applications are read again, so one that ended meanwhile is not named. Prevents an interruption of a film
    /// and an obsolete message.
    /// </summary>
    [Fact]
    public async Task FullscreenDelaysTheAnnouncement()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        await fixture.AdvanceUntilAsync(() => parts.Observers == 1);
        parts.IsFullscreen = true;
        Add(parts, Browser, OutputId);
        ManualApplications.Process chat = Add(parts, Chat, OutputId);
        parts.RaiseSession();
        await PassTwoMinutesAsync(fixture);
        ApplicationProcessing applications = fixture.Controller.Applications!;
        Assert.Empty(applications.Status.New);

        parts.Applications.End(chat);
        parts.IsFullscreen = false;
        await fixture.AdvanceUntilAsync(() => applications.Status.New.Count > 0);
        Assert.Equal([Browser], applications.Status.New.Select(route => route.DisplayName));
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// The user reviews the applications during processing. Exactly the difference may be applied, without an interruption of the sound, and a changed application must
    /// lead to another question while processing continues.
    /// </summary>
    [Fact]
    public async Task ReviewAppliesOnlyTheDifference()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        await StartAsync(fixture);
        Add(parts, Browser, OutputId);
        ConfirmedApplicationSelection selection = await ConfirmAsync(fixture, OutputId, route => route.DisplayName == Browser);
        Assert.True(await fixture.Controller.ApplySelectionAsync(selection).WaitAsync(Timeout));
        Assert.Equal((Own, Default), (parts.Applications.OutputsOf(Player), parts.Applications.OutputsOf(Browser)));
        Assert.False(Assert.Single(fixture.Routes).IsReleased);

        selection = await ConfirmAsync(fixture, OutputId, _ => true);
        parts.Applications.Choose(Player, HeadsetId);
        Assert.False(await fixture.Controller.ApplySelectionAsync(selection).WaitAsync(Timeout));
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal((OnHeadset, Default), (parts.Applications.OutputsOf(Player), parts.Applications.OutputsOf(Browser)));
        await EndAsync(fixture, parts);
        Assert.Equal(Own, parts.Applications.OutputsOf(Browser));
    }

    /// <summary>The applications cannot be read, for example because Windows changed its interface. Processing must work as before, without a question and an error.</summary>
    [Fact]
    public async Task UnsupportedSystemStillProcesses()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        parts.Applications.FindException = new NotSupportedException("simulated");
        ApplicationSurvey survey = await SurveyAsync(fixture);
        Assert.Equal((false, false), (survey.HasApplications, survey.IsQuestionRequired));
        Assert.True(await fixture.Controller.StartAsync(OutputId, survey.CreateSelection().Confirm()).WaitAsync(Timeout));
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(ApplicationProcessingStatus.Empty, fixture.Controller.Applications!.Status);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        parts.Applications.FindException = null;
        Assert.Empty(parts.Applications.Requests);
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// Processing plays on another device than Windows, so every application with the default output would be heard there. The user must be asked also without a single
    /// assignment, but only once per run and only for this pair of devices.
    /// </summary>
    [Fact]
    public async Task MoveOfTheDefaultOutputIsExplainedOnce()
    {
        Fixture fixture = Create(out ManualApplicationParts parts);
        Assert.False((await SurveyAsync(fixture)).IsQuestionRequired);
        ApplicationSurvey other = await SurveyAsync(fixture, HeadsetId);
        Assert.Equal((true, true), (other.IsOtherDevice, other.IsQuestionRequired));

        fixture.Controller.Applications!.Remember(other.CreateSelection().Confirm());
        Assert.False((await SurveyAsync(fixture, HeadsetId)).IsQuestionRequired);
        fixture.Defaults.Current = new(OutputId, HeadsetId, OutputId);
        Assert.True((await SurveyAsync(fixture, HeadsetId)).IsQuestionRequired);
        await EndAsync(fixture, parts);
    }

    /// <summary>
    /// A confirmed deselection is remembered in this run, and an application on another device is never preselected. Prevents repeated work and private sound on another
    /// device.
    /// </summary>
    [Fact]
    public async Task DeselectionIsRememberedAndOtherDevicesAreNotPreselected()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player, Browser);
        Add(parts, Chat, HeadsetId);
        ApplicationRouteSelection first = (await SurveyAsync(fixture)).CreateSelection();
        Assert.Equal([Browser, Player], Selected(first));
        first.Select(first.Groups.SelectMany(group => group.Routes).Single(route => route.DisplayName == Browser), false);
        fixture.Controller.Applications!.Remember(first.Confirm());
        Assert.Equal([Player], Selected((await SurveyAsync(fixture)).CreateSelection()));
        await EndAsync(fixture, parts);

        static string[] Selected(ApplicationRouteSelection selection) => [.. selection.Groups.SelectMany(group => group.Routes).Where(selection.IsSelected).Select(route => route.DisplayName).Order()];
    }

    /// <summary>Applications that use the virtual device on purpose must neither be listed nor changed. Prevents interference with other uses of VB-CABLE.</summary>
    [Fact]
    public async Task IntentionalUseOfTheVirtualDeviceIsRespected()
    {
        Fixture fixture = Create(out ManualApplicationParts parts);
        Add(parts, Player, VirtualId);
        Assert.False((await SurveyAsync(fixture)).HasApplications);
        await fixture.Controller.StartAsync(OutputId, await ConfirmAsync(fixture)).WaitAsync(Timeout);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal((VirtualId, VirtualId), parts.Applications.OutputsOf(Player));
        Assert.Empty(parts.Applications.Requests);
        await EndAsync(fixture, parts);
    }

    /// <summary>An application does not answer at first, like one that is just starting. The survey must wait for it a limited time and then name it as unavailable.</summary>
    /// <param name="isAnswering">Whether it answers during the wait.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SurveyWaitsForAStartingApplication(bool isAnswering)
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player);
        parts.Applications.Processes[0].Answer = ApplicationPreference.Unconfirmed(ApplicationPreferenceState.NotAnswering);
        int timers = fixture.Time.CreatedTimers;
        Task<ApplicationSurvey?> pending = fixture.Controller.Applications!.SurveyAsync(OutputId);
        await fixture.Time.WaitForNewTimerAsync(timers);
        if (isAnswering) parts.Applications.Processes[0].Answer = null;
        await fixture.AdvanceUntilAsync(() => pending.IsCompleted);

        ApplicationSurvey survey = (await pending)!;
        Assert.Equal(isAnswering ? [Player] : [], survey.Applications.Routes.Select(route => route.DisplayName));
        Assert.Equal(isAnswering ? [] : [Player], survey.Applications.Unreadable.Select(application => application.DisplayName));
        await EndAsync(fixture, parts);
    }

    /// <summary>The application is closed while processing is active. Every output must return before the process ends, and no observation may remain.</summary>
    [Fact]
    public async Task ShutdownRestoresEverything()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player, Browser);
        await StartAsync(fixture);
        await fixture.AdvanceUntilAsync(() => parts.Observers == 1);
        await EndAsync(fixture, parts);
        Assert.Equal((Own, Own), (parts.Applications.OutputsOf(Player), parts.Applications.OutputsOf(Browser)));
        Assert.Equal(Originals, fixture.Defaults.Current);
        await fixture.AdvanceUntilAsync(() => parts.Observers == 0);
    }

    /// <summary>
    /// The log may name an application only after the user selected it, because its routing cannot be analyzed otherwise. Every other one that is found or only
    /// counted must stay unknown, and no path may appear. Prevents a log that reveals which programs somebody uses.
    /// </summary>
    [Fact]
    public async Task LogNamesOnlySelectedApplications()
    {
        Fixture fixture = Create(out ManualApplicationParts parts, Player, Browser);
        parts.Applications.OnAssign = (identity, _, _) => identity == ManualApplications.Identity(Player) ? throw new UnauthorizedAccessException() : true;
        Assert.True(await fixture.Controller.StartAsync(OutputId, await ConfirmAsync(fixture, OutputId, route => route.DisplayName == Player)).WaitAsync(Timeout));
        await fixture.AdvanceUntilAsync(() => parts.Observers == 1);
        Add(parts, Chat, OutputId);
        parts.RaiseSession();
        await fixture.AdvanceUntilAsync(() => fixture.Log.Find(LogEvents.ApplicationsFound).Count > 0);
        await EndAsync(fixture, parts);
        Assert.Contains(fixture.Log.Find(LogEvents.ApplicationRedirectFailed), entry => entry.Message.Contains(Player));
        Assert.DoesNotContain(fixture.Log.Entries, entry => entry.Message.Contains(Browser, StringComparison.OrdinalIgnoreCase) || entry.Message.Contains(Chat, StringComparison.OrdinalIgnoreCase) || entry.Message.Contains(@"C:\", StringComparison.Ordinal));
    }

    /// <summary>Creates a controller with two devices and applications that are assigned to the normal one.</summary>
    /// <param name="parts">Receives the simulated applications.</param>
    /// <param name="names">The applications.</param>
    /// <returns>The fixture. Processing is off.</returns>
    private static Fixture Create(out ManualApplicationParts parts, params string[] names)
    {
        parts = new ManualApplicationParts();
        foreach (string name in names) Add(parts, name, OutputId);
        var fixture = new Fixture(applications: parts) { Endpoints = Snapshot(1, Output, Headset) };
        fixture.Defaults.Names[HeadsetId] = Headset.Name;
        return fixture;
    }

    /// <summary>Starts an application with its own output.</summary>
    /// <param name="parts">The simulated applications.</param>
    /// <param name="name">The name.</param>
    /// <param name="outputId">The output.</param>
    /// <returns>The process.</returns>
    private static ManualApplications.Process Add(ManualApplicationParts parts, string name, string outputId)
    {
        parts.Applications.Choose(name, outputId);
        return parts.Applications.Start(name);
    }

    /// <summary>Simulates the next start after a crash: the same applications with the same stored outputs, but nothing that was only in memory.</summary>
    /// <param name="crashed">The parts of the crashed run.</param>
    /// <returns>The new parts.</returns>
    private static ManualApplicationParts Inherit(ManualApplicationParts crashed)
    {
        var next = new ManualApplicationParts { Store = new MemoryRecoveryStore(crashed.Store.Content) };
        foreach (ManualApplications.Process process in crashed.Applications.Processes) next.Applications.Start(process.Name, process.Evidence);
        foreach (var (key, endpointId) in crashed.Applications.Stored) next.Applications.Stored[key] = endpointId;
        next.Applications.Requests.AddRange(crashed.Applications.Requests);
        return next;
    }

    /// <summary>Looks at the applications as the user interface does before a request.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="outputId">The output of processing.</param>
    /// <returns>The survey.</returns>
    private static async Task<ApplicationSurvey> SurveyAsync(Fixture fixture, string outputId = OutputId) => (await fixture.Controller.Applications!.SurveyAsync(outputId).WaitAsync(Timeout))!;

    /// <summary>Answers the dialog.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="outputId">The output of processing.</param>
    /// <param name="select">Selects the applications, or null for the preselection.</param>
    /// <returns>The consent.</returns>
    private static async Task<ConfirmedApplicationSelection> ConfirmAsync(Fixture fixture, string outputId = OutputId, Func<ApplicationRoute, bool>? select = null)
    {
        ApplicationRouteSelection selection = (await SurveyAsync(fixture, outputId)).CreateSelection();
        if (select is not null) foreach (ApplicationRoute route in selection.Groups.SelectMany(group => group.Routes).ToArray()) selection.Select(route, select(route));
        return selection.Confirm();
    }

    /// <summary>Activates processing with the preselected applications.</summary>
    /// <param name="fixture">The fixture.</param>
    private static async Task StartAsync(Fixture fixture)
    {
        Assert.True(await fixture.Controller.StartAsync(OutputId, await ConfirmAsync(fixture)).WaitAsync(Timeout));
        Assert.Equal(Running, fixture.Controller.Status);
    }

    /// <summary>Closes the application and checks that no process stays open and no entry and no ownership remains.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="parts">The simulated applications.</param>
    private static async Task EndAsync(Fixture fixture, ManualApplicationParts parts)
    {
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        for (long started = Environment.TickCount64; parts.Applications.OpenHandles > 0; await Task.Delay(1)) Assert.True(Environment.TickCount64 - started < Timeout.TotalMilliseconds, "A process was not closed.");
        Assert.Null(parts.Store.Content);
        Assert.False(parts.Store.IsOwned);
    }
}
