using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using static SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks what the user is told at the start after an interrupted session, over the real controller and the real page model. The interruption is simulated by a second fixture over the
/// outputs and the recovery state of the first one.
/// </summary>
[Collection(nameof(PageScenario))]
public sealed class SessionRecoveryTests
{
    private static readonly TimeSpan Timeout = AudioProcessingFixture.Timeout;
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);
    private static readonly PreviousSession Interrupted = new(PreviousSessionEnd.ProcessEnded, DateTimeOffset.UnixEpoch);

    /// <summary>
    /// A process that disappeared during processing: the start must restore the outputs, say so once, and leave processing off. The notification must end when the user closes it.
    /// </summary>
    [Fact]
    public void RestoredOutputsAreReported() => Run(Interrupted, isOutputMissing: false, async page =>
    {
        Assert.Equal(Originals, page.Audio.Defaults.Current);
        Assert.Equal(ProcessingNoticeKind.SessionRecovered, page.Model.NoticeKind);
        Assert.Equal((page.Text(nameof(AppResources.SessionRecoveryTitle)), page.Text(nameof(AppResources.SessionRecovered))), (page.Model.NoticeTitle, page.Model.NoticeDetails));
        Assert.Equal(AudioProcessingState.Off, page.Audio.Controller.Status.State);
        Assert.Empty(page.Audio.Routes);
        Assert.Equal("Startup recovery is complete. Windows roles with their original output device: 2, of which switched by the application: 2. Applications switched back to their own output device: 0.", Assert.Single(page.Audio.Log.Find(LogEvents.RecoveryCompleted)).Message);

        await page.Model.LoadOutputDevicesAsync();
        Assert.Equal(ProcessingNoticeKind.SessionRecovered, page.Model.NoticeKind);
        page.Model.DismissNoticeCommand.Execute(null);
        Assert.Equal(ProcessingNoticeKind.None, page.Model.NoticeKind);
        Assert.Single(page.Audio.Log.Find(LogEvents.RecoveryCompleted));
    });

    /// <summary>
    /// The same outputs after a normal end, which left them waiting, must be restored without a word about an interruption. Prevents a false alarm.
    /// </summary>
    [Fact]
    public void NormalEndIsNotReported() => Run(new(PreviousSessionEnd.Completed), isOutputMissing: false, page =>
    {
        Assert.Equal(Originals, page.Audio.Defaults.Current);
        Assert.Equal(ProcessingNoticeKind.None, page.Model.NoticeKind);
        return Task.CompletedTask;
    });

    /// <summary>An interruption without changed outputs needs no attention. The log records it, but the window stays as usual.</summary>
    [Fact]
    public void InterruptionWithoutChangesIsNotReported() => new UserInterfaceThread().Run(async () =>
    {
        var page = new PageScenario(isDiagnosticMode: false, previous: Interrupted);
        await page.Model.LoadOutputDevicesAsync();
        Assert.Equal(ProcessingNoticeKind.None, page.Model.NoticeKind);
        Assert.Single(page.Audio.Log.Find(LogEvents.NothingToRecover));
    });

    /// <summary>
    /// The original output is still missing: no success may be reported, the explanation must name the missing device, and nothing may be assigned to another one. When the device returns,
    /// the restoration must follow by itself and the notification must disappear without becoming a success message.
    /// </summary>
    [Fact]
    public void MissingOutputIsReportedAsIncomplete() => Run(Interrupted, isOutputMissing: true, async page =>
    {
        Assert.NotEqual(Originals, page.Audio.Defaults.Current);
        Assert.Equal(ProcessingNoticeKind.SessionRecoveryIncomplete, page.Model.NoticeKind);
        Assert.StartsWith(page.Text(nameof(AppResources.SessionRecoveryIncomplete)), page.Model.NoticeDetails);
        Assert.Contains(Output.Name, page.Model.NoticeDetails);
        Assert.Contains(page.Text(nameof(AppResources.RestorePending)), page.Model.NoticeDetails);
        Assert.Empty(page.Audio.Log.Find(LogEvents.RecoveryCompleted));
        Assert.Single(page.Audio.Log.Find(LogEvents.RecoveryIncomplete));

        page.Audio.Connect(Output);
        await page.Audio.AdvanceUntilAsync(() => page.Audio.Defaults.Current == Originals);
        await page.UntilAsync(() => page.Model.NoticeKind == ProcessingNoticeKind.None);
        Assert.Empty(page.Audio.Log.Find(LogEvents.RecoveryCompleted));
    });

    /// <summary>After closing the notification, the usual one about the missing device must still be visible, because its situation continues.</summary>
    [Fact]
    public void DismissedNoticeLeavesTheUsualOne() => Run(Interrupted, isOutputMissing: true, page =>
    {
        page.Model.DismissNoticeCommand.Execute(null);
        Assert.Equal(ProcessingNoticeKind.RestorePending, page.Model.NoticeKind);
        return Task.CompletedTask;
    });

    /// <summary>
    /// Outputs that the user changed after the interruption must stay, and that is not a restoration. Prevents a marker that works as a permission, and a message about something that did
    /// not happen.
    /// </summary>
    [Fact]
    public void ChoiceOfTheUserIsKept()
    {
        DefaultRenderEndpoints chosen = new("second", "second", OutputId);
        Run(Interrupted, isOutputMissing: false, page =>
        {
            Assert.Equal(chosen, page.Audio.Defaults.Current);
            Assert.Equal(ProcessingNoticeKind.None, page.Model.NoticeKind);
            Assert.Single(page.Audio.Log.Find(LogEvents.NothingToRecover));
            return Task.CompletedTask;
        }, chosen);
    }

    /// <summary>
    /// The user changed one role after the interruption, and only the other one was restored. The notification must not claim that the original settings were restored, and it must ask the
    /// user to check the output. Prevents the false success message of earlier packages.
    /// </summary>
    [Fact]
    public void PartialRestorationIsNoSuccess() => Run(Interrupted, isOutputMissing: false, page =>
    {
        Assert.Equal(new DefaultRenderEndpoints(OutputId, "second", OutputId), page.Audio.Defaults.Current);
        Assert.Equal((ProcessingNoticeKind.SessionRecoveryPartial, true, false), (page.Model.NoticeKind, page.Model.IsNoticeDismissible, page.Model.HasNoticeAction));
        Assert.Equal((page.Text(nameof(AppResources.ExitChangedTitle)), page.Text(nameof(AppResources.ExitChangedDetails))), (page.Model.NoticeTitle, page.Model.NoticeDetails));
        Assert.Equal([1, 1, 0], Assert.Single(page.Audio.Log.Find(LogEvents.RecoveryEnded)).Arguments);
        Assert.Empty(page.Audio.Log.Find(LogEvents.RecoveryCompleted));
        page.Model.DismissNoticeCommand.Execute(null);
        Assert.False(page.Model.IsNoticeVisible);
        return Task.CompletedTask;
    }, new(VirtualId, "second", OutputId));

    /// <summary>A damaged recovery state must never be reported as a success, and the explanation must say what the user can do.</summary>
    [Fact]
    public void DamagedStateIsReported() => new UserInterfaceThread().Run(async () =>
    {
        var page = new PageScenario(isDiagnosticMode: false, previous: Interrupted, audio: new AudioProcessingFixture(store: new("damaged")));
        await page.Model.LoadOutputDevicesAsync();
        Assert.Equal(ProcessingNoticeKind.SessionRecoveryIncomplete, page.Model.NoticeKind);
        Assert.Contains(page.Text(nameof(AppResources.ProcessingRecoveryInvalid)), page.Model.NoticeDetails);
        Assert.Single(page.Audio.Log.Find(LogEvents.RecoveryFailed));
        Assert.Equal("damaged", page.Audio.Store.Quarantined);
    });

    /// <summary>The start of processing ends the notification for good, because a new session has begun and replaces the old one.</summary>
    [Fact]
    public void ProcessingEndsTheNotice()
    {
        var recovery = new SessionRecovery(Interrupted);
        recovery.Report(new(RestoredOutputs: 1, SwitchedOutputs: 1, RestoredApplications: 0, PendingOutputs: 0, PendingApplications: 0));
        recovery.Update(new(AudioProcessingState.Off), ApplicationProcessingStatus.Empty);
        Assert.Equal(SessionRecoveryNotice.Restored, recovery.Notice);
        recovery.Update(new(AudioProcessingState.Running), ApplicationProcessingStatus.Empty);
        recovery.Update(new(AudioProcessingState.Off), ApplicationProcessingStatus.Empty);
        Assert.Equal(SessionRecoveryNotice.None, recovery.Notice);
    }

    /// <summary>Everything that is left must prevent a success message, whatever was restored besides it.</summary>
    /// <param name="outputs">The waiting outputs.</param>
    /// <param name="applications">The waiting applications.</param>
    /// <param name="failure">The failure, or null.</param>
    /// <param name="hasLostApplications">Whether information about applications is damaged.</param>
    [Theory]
    [InlineData(1, 0, null, false)]
    [InlineData(0, 1, null, false)]
    [InlineData(0, 0, AudioProcessingFailure.RecoveryStateInvalid, false)]
    [InlineData(0, 0, null, true)]
    public void PartialRecoveryIsNoSuccess(int outputs, int applications, AudioProcessingFailure? failure, bool hasLostApplications)
    {
        var log = new MemoryDiagnosticLog();
        var recovery = new SessionRecovery(Interrupted);
        var report = new RecoveryReport(RestoredOutputs: 2, SwitchedOutputs: 2, RestoredApplications: 1, outputs, applications, failure, hasLostApplications);
        report.WriteTo(log, default);
        recovery.Report(report);
        Assert.Equal(SessionRecoveryNotice.Incomplete, recovery.Notice);
        Assert.Equal(LogEvents.RecoveryIncomplete, Assert.Single(log.Entries).Event);
    }

    /// <summary>
    /// An application that waits for a decision of the user after the interruption: its entry must stay, nothing may be changed, and the notification must mention it. Prevents a recovery
    /// that decides instead of the user.
    /// </summary>
    [Fact]
    public async Task WaitingApplicationIsMentioned()
    {
        const string Player = "player";
        var parts = new ManualApplicationParts();
        parts.Applications.Choose(Player, OutputId);
        parts.Applications.Start(Player);
        var crashed = new AudioProcessingFixture(applications: parts);
        ApplicationSurvey survey = (await crashed.Controller.Applications!.SurveyAsync(OutputId).WaitAsync(Timeout))!;
        ApplicationRouteSelection selection = survey.CreateSelection();
        foreach (ApplicationRoute route in selection.Groups.SelectMany(group => group.Routes).ToArray()) selection.Select(route, true);
        Assert.True(await crashed.Controller.StartAsync(OutputId, selection.Confirm()).WaitAsync(Timeout));
        string stored = parts.Store.Content!;
        var next = new ManualApplicationParts { Store = new MemoryRecoveryStore(stored) };
        next.Applications.Start(Player);

        new UserInterfaceThread().Run(async () =>
        {
            var page = new PageScenario(isDiagnosticMode: false, previous: Interrupted, audio: new AudioProcessingFixture(crashed.Defaults, new(crashed.Store.Content), next) { Endpoints = crashed.Endpoints });
            await page.Model.LoadOutputDevicesAsync();
            Assert.Equal(Originals, page.Audio.Defaults.Current);
            Assert.Equal(ProcessingNoticeKind.SessionRecoveryIncomplete, page.Model.NoticeKind);
            Assert.Contains(ApplicationMessages.GetRecoveryCaption(page.Audio.Controller.Applications!.Status.Pending, page.Localization), page.Model.NoticeDetails);
            Assert.NotNull(next.Store.Content);
            Assert.Empty(next.Applications.Requests);
        });
    }

    /// <summary>Leaves outputs switched like a process that disappeared, and loads the page of the next start.</summary>
    /// <param name="previous">What the next start knows about the end.</param>
    /// <param name="isOutputMissing">Whether the original output is disconnected meanwhile.</param>
    /// <param name="scenario">The checks.</param>
    /// <param name="chosen">Outputs that the user selects between the two processes, or null.</param>
    private static void Run(PreviousSession previous, bool isOutputMissing, Func<PageScenario, Task> scenario, DefaultRenderEndpoints? chosen = null) => new UserInterfaceThread().Run(async () =>
    {
        var crashed = new AudioProcessingFixture();
        Assert.True(await crashed.Controller.StartAsync(OutputId).WaitAsync(Timeout));
        Assert.NotEqual(Originals, crashed.Defaults.Current);
        if (isOutputMissing) crashed.Defaults.Disconnected.Add(OutputId);
        if (chosen is not null) crashed.Defaults.Current = chosen;
        var next = new AudioProcessingFixture(crashed.Defaults, new(crashed.Store.Content)) { Endpoints = isOutputMissing ? Snapshot(1, PageScenario.Second) : Snapshot(1, Output, PageScenario.Second) };
        var page = new PageScenario(isDiagnosticMode: false, previous: previous, audio: next);
        await page.Model.LoadOutputDevicesAsync();
        await scenario(page);
    });
}
