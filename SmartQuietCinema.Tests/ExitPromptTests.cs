using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using static SmartQuietCinema.Tests.OutputReconnectionTests;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises closing the application while the default outputs cannot be restored: the decision whether a dialog is needed, the dialog itself without
/// its window, and changes of the devices while it is open. Devices, default outputs, notifications and time are simulated.
/// </summary>
public sealed class ExitPromptTests
{
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly AudioOutputDevice Other = new("other", "Monitor", IsRouteTarget: true);
    private static readonly AudioOutputDevice Unverified = new("unverified", "Remote audio");
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);
    private static readonly DefaultRenderEndpoints Switched = new(VirtualId, VirtualId, OutputId);
    private static readonly AudioProcessingStatus Off = new(AudioProcessingState.Off);
    private static readonly AudioProcessingStatus Running = new(AudioProcessingState.Running);
    private static readonly LocalizationService English = ProcessingMessagesTests.CreateLocalization("en");

    /// <summary>
    /// When every output can be restored, closing must not ask anything: the outputs are returned at once and the route ends afterwards. Prevents a
    /// dialog in the normal case.
    /// </summary>
    /// <param name="isActive">Whether processing is active.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NormalExitDoesNotAsk(bool isActive) => SerialContext.Run(async () =>
    {
        Fixture fixture = isActive ? await StartAsync() : new Fixture();
        var exit = new Exit(fixture);
        Assert.True(await exit.Coordinator.RequestExitAsync(_ => throw new InvalidOperationException("No dialog is expected.")).WaitAsync(Timeout));
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
        Assert.All(fixture.Routes, route => Assert.False(route.IsReleased));

        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        AssertAllReleased(fixture);
        Assert.DoesNotContain(fixture.Log.Entries, entry => entry.Error is not null);
    });

    /// <summary>
    /// Canceling must change nothing: no default output, no recovery state and not the countdown, so processing continues when the device returns in
    /// time. While the dialog was open nothing may start. Prevents a canceled exit that turns processing off.
    /// </summary>
    [Fact]
    public void CancelContinuesTheReconnection() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        TimeSpan remaining = fixture.Controller.ReconnectionTimeRemaining;
        int requests = fixture.Defaults.Requests.Count;
        string? stored = fixture.Store.Content;
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        Assert.Equal(AudioProcessingState.Reconnecting, fixture.Controller.Status.State);

        prompt.Cancel();
        Assert.False(await closing.WaitAsync(Timeout));
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Reconnecting, Output: Output), fixture.Controller.Status);
        Assert.Equal(remaining, fixture.Controller.ReconnectionTimeRemaining);
        Assert.Equal((requests, stored), (fixture.Defaults.Requests.Count, fixture.Store.Content));
        Assert.True(fixture.Store.IsOwned);

        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status == Running);
        Assert.Equal(Switched, fixture.Defaults.Current);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertAllReleased(fixture);
    });

    /// <summary>
    /// Canceling after processing was turned off must keep the wait for the device, and processing can be used again. Prevents a canceled exit that ends
    /// the deferred restoration.
    /// </summary>
    [Fact]
    public void CancelContinuesTheDeferredRestoration() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        (await exit.DialogAsync()).Cancel();
        Assert.False(await closing.WaitAsync(Timeout));
        AssertWaitsForOutput(fixture);

        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Originals, fixture.Defaults.Current);
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    });

    /// <summary>
    /// A device that returns while the dialog is open must get the outputs back, but the application must stay open until the user decides. The same dialog
    /// reports the success, processing is off, and closing afterwards writes no output again. Package v9 closed by itself at this moment, which looked like
    /// a crash. Prevents an application that disappears because of a device, and processing that starts during an exit.
    /// </summary>
    /// <param name="isOff">Whether processing was turned off before the exit.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReturningDeviceAsksInsteadOfClosing(bool isOff) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        if (isOff) await fixture.Controller.StopAsync().WaitAsync(Timeout);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        Assert.Equal(English[nameof(AppResources.ExitTitle)], prompt.Title);
        prompt.PropertyChanged += (_, _) => Assert.True(prompt.State != ExitPromptState.Restored || fixture.Defaults.Current == Originals); // Never announced early.

        await ReturnOutputAsync(fixture, prompt);
        Assert.Equal(English[nameof(AppResources.ExitRestoredTitle)], prompt.Title);
        Assert.Contains(Output.Name, prompt.Message);
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.Equal(Off, fixture.Controller.Status);
        AssertNothingPending(fixture);
        AssertAllReleased(fixture);
        int requests = fixture.Defaults.Requests.Count;

        await PassTwoMinutesAsync(fixture);
        Assert.False(closing.IsCompleted);
        Assert.True(prompt.CanDecide);
        Assert.False(prompt.CanApply);

        prompt.Exit();
        Assert.True(await closing.WaitAsync(Timeout));
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal((Originals, requests), (fixture.Defaults.Current, fixture.Defaults.Requests.Count));
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Single(fixture.Routes);
        Assert.Equal(1, exit.Dialogs);
    });

    /// <summary>
    /// A user who stays after the restoration must get a normal, open application: nothing closes it later, processing stays off until it is turned on, the
    /// language is unchanged, and the next exit needs no dialog. The Escape key and a dialog that something else closes arrive as the same decision.
    /// Prevents an old request that ends the application, and an application that cannot process sound or cannot be closed anymore.
    /// </summary>
    /// <param name="isDialogDismissed">Whether the dialog disappears without a button.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StayingAfterTheRestorationKeepsTheApplicationUsable(bool isDialogDismissed) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        LocalizationService localization = ProcessingMessagesTests.CreateLocalization("be");
        var exit = new Exit(fixture, localization);
        Task<bool> closing = exit.Request(isDialogDismissed);
        ExitPrompt prompt = await exit.DialogAsync();
        await ReturnOutputAsync(fixture, prompt);
        if (isDialogDismissed) exit.Dismiss();
        else prompt.Cancel();

        Assert.False(await closing.WaitAsync(Timeout));
        prompt.Exit(); // A late click must not count anymore.
        await PassTwoMinutesAsync(fixture);
        Assert.False(prompt.Completion.Result);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Single(fixture.Routes);
        Assert.Equal("be", localization.Culture.Name);

        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(Switched, fixture.Defaults.Current);
        Assert.True(await exit.Coordinator.RequestExitAsync(_ => throw new InvalidOperationException("No dialog is expected.")).WaitAsync(Timeout));
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
        AssertAllReleased(fixture);
    });

    /// <summary>
    /// An output that the user selects in Windows while the dialog is open must be kept and must not be reported as a restoration. The application stays open,
    /// because Windows can also change its outputs itself when a device appears. Prevents overwriting that choice, a false success, and an application that
    /// disappears without a click.
    /// </summary>
    /// <param name="isOneRole">Whether only one role was changed and the other one returns to its original device.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OutputSelectedInWindowsIsNotReportedAsRestored(bool isOneRole) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        int requests = fixture.Defaults.Requests.Count;

        fixture.Defaults.Current = Switched with { ConsoleId = Other.Id, MultimediaId = isOneRole ? VirtualId : Other.Id };
        fixture.Monitor.Raise();
        if (isOneRole) fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Changed);
        DefaultRenderEndpoints expected = new(Other.Id, isOneRole ? OutputId : Other.Id, OutputId);
        Assert.Equal(expected, fixture.Defaults.Current);
        Assert.Equal(isOneRole ? 1 : 0, fixture.Defaults.Requests.Count - requests);
        Assert.Equal(English[nameof(AppResources.ExitChangedTitle)], prompt.Title);
        Assert.False(closing.IsCompleted);
        Assert.Equal(Off, fixture.Controller.Status);

        prompt.Exit();
        Assert.True(await closing.WaitAsync(Timeout));
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(expected, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    });

    /// <summary>
    /// After the restoration the roles belong to the user again. If the device disappears once more, or the user selects another output, the dialog must
    /// withdraw its success message, and nothing may be written or stored, neither then nor when the application closes. If the device returns and Windows
    /// uses it again, the success is true again. Prevents a stale message, and an application that takes outputs back it does not own anymore.
    /// </summary>
    /// <param name="isDeviceLost">Whether the device disappears; otherwise the user selects another output.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChangeAfterTheRestorationIsShownButNotUndone(bool isDeviceLost) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await ReturnOutputAsync(fixture, prompt);
        int requests = fixture.Defaults.Requests.Count;

        DefaultRenderEndpoints changed = Originals with { ConsoleId = isDeviceLost ? VirtualId : Other.Id, MultimediaId = isDeviceLost ? VirtualId : Other.Id };
        if (isDeviceLost) fixture.RemoveFromList(Output);
        fixture.Defaults.Current = changed; // Windows itself falls back to the virtual device on the computer of the project owner.
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Changed);
        Assert.False(closing.IsCompleted);

        fixture.Defaults.Current = Originals;
        if (isDeviceLost) fixture.Connect(Output);
        else fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Restored);

        if (isDeviceLost) fixture.RemoveFromList(Output);
        fixture.Defaults.Current = changed;
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Changed);
        prompt.Exit();
        Assert.True(await closing.WaitAsync(Timeout));
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal((changed, requests), (fixture.Defaults.Current, fixture.Defaults.Requests.Count));
        AssertNothingPending(fixture);
        Assert.Equal(1, exit.Dialogs);
    });

    /// <summary>
    /// A restoration that Windows rejects, or that has returned only one of two devices, must not be reported as a success. The dialog keeps its first form
    /// and changes only when both roles are back. Prevents a success message while Windows is still silent.
    /// </summary>
    /// <param name="isRejected">Whether Windows rejects the returned device at first; otherwise the second original device is still missing.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IncompleteRestorationIsNotReportedAsRestored(bool isRejected) => SerialContext.Run(async () =>
    {
        const string HeadsetId = "headset";
        DefaultRenderEndpoints originals = new(isRejected ? OutputId : HeadsetId, OutputId, OutputId);
        var fixture = new Fixture(new() { Current = originals });
        fixture.Defaults.Names[HeadsetId] = "Headset";
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Defaults.Disconnected.Add(HeadsetId);
        await LoseOutputAsync(fixture);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        PendingRestoration before = fixture.Controller.Status.Restoration!;

        if (isRejected) fixture.Defaults.OnSet = (role, _) => role == RoutedRenderRole.Console ? true : throw new COMException("Rejected.");
        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is PendingRestoration now && now.IsFailed == isRejected && !ReferenceEquals(now, before) && now.OutputNames is [string name] && name == (isRejected ? Output.Name : "Headset"));
        await Task.Yield(); // Lets the prompt handle the status.
        await fixture.AdvanceUntilAsync(() => prompt.Message.Contains(isRejected ? Output.Name : "Headset"));
        Assert.Equal(ExitPromptState.Pending, prompt.State);
        Assert.Equal(English[isRejected ? nameof(AppResources.RestoreErrorTitle) : nameof(AppResources.ExitTitle)], prompt.Title);
        Assert.False(closing.IsCompleted);
        Assert.NotNull(fixture.Store.Content);

        fixture.Defaults.OnSet = null;
        fixture.Defaults.Disconnected.Remove(HeadsetId);
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Restored);
        Assert.Equal(originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
        prompt.Cancel();
        Assert.False(await closing.WaitAsync(Timeout));
    });

    /// <summary>
    /// If Windows cannot be asked whether the outputs are in use, the success must not be claimed, and the dialog must still accept a decision. Prevents a
    /// message without a confirmation, and a dialog that waits forever.
    /// </summary>
    [Fact]
    public void UnreadableOutputsAreNotReportedAsRestored() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await ReturnOutputAsync(fixture, prompt);

        fixture.Defaults.OnIsActive = () => throw new COMException("No answer.");
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Changed);
        Assert.Contains(fixture.Log.Entries, entry => entry.Error is COMException);
        prompt.Cancel();
        Assert.False(await closing.WaitAsync(Timeout));
    });

    /// <summary>
    /// Repeated notifications and close requests after the restoration must change nothing: one dialog, one restoration, and no new content. Prevents a
    /// flickering dialog, a second dialog, and requests that build up and close the application later.
    /// </summary>
    [Fact]
    public void RepeatedSignalsAfterTheRestorationChangeNothing() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await ReturnOutputAsync(fixture, prompt);
        (int requests, int changes) = (fixture.Defaults.Requests.Count, 0);
        prompt.PropertyChanged += (_, _) => changes++;

        for (int index = 0; index < 20; index++)
        {
            fixture.Monitor.Raise();
            fixture.Time.Advance(EndpointWatch.RetryInterval);
            await Task.Delay(1);
            Assert.False(await exit.Request().WaitAsync(Timeout));
        }

        Assert.Equal((requests, 0, 1), (fixture.Defaults.Requests.Count, changes, exit.Dialogs));
        prompt.Cancel();
        Assert.False(await closing.WaitAsync(Timeout));
    });

    /// <summary>
    /// A click that arrives after the outputs were returned, but before the dialog could show it, must keep its meaning: cancel stays, exit closes, and
    /// neither restores a second time nor starts processing. Prevents a different result depending on milliseconds.
    /// </summary>
    /// <param name="isExit">Whether the user decided to exit without restoring.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecisionAtTheMomentOfTheRestorationKeepsItsMeaning(bool isExit) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        ReturnOutputUnnoticed(fixture);
        Assert.Equal(ExitPromptState.Pending, prompt.State);
        int requests = fixture.Defaults.Requests.Count;
        if (isExit) prompt.Exit();
        else prompt.Cancel();

        Assert.Equal(isExit, await closing.WaitAsync(Timeout));
        Assert.Equal(Off, fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal((Originals, requests), (fixture.Defaults.Current, fixture.Defaults.Requests.Count));
        Assert.Single(fixture.Routes);
        AssertNothingPending(fixture);
    });

    /// <summary>
    /// A device that the user confirms just after the original one was restored must not be used, and the application must ask again instead of closing with
    /// another output than the confirmed one. Prevents sound that moves away from the restored device, and a silent change of the user's decision.
    /// </summary>
    [Fact]
    public void ConfirmationAfterTheRestorationAsksAgain() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count > 0);
        prompt.SelectedOutput = Other;
        ReturnOutputUnnoticed(fixture);
        int requests = fixture.Defaults.Requests.Count;

        await prompt.ApplyAsync().WaitAsync(Timeout);
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Restored);
        Assert.Empty(prompt.Problem);
        Assert.Null(prompt.SelectedOutput);
        Assert.False(closing.IsCompleted);
        Assert.Equal((Originals, requests), (fixture.Defaults.Current, fixture.Defaults.Requests.Count));
        prompt.Exit();
        Assert.True(await closing.WaitAsync(Timeout));
    });

    /// <summary>
    /// A device that returns before the dialog is visible must also lead to the question, not to an exit. Prevents an application that closes or not
    /// depending on how fast the dialog appears.
    /// </summary>
    [Fact]
    public void ReturnBeforeTheDialogAppearsStillAsks() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        PendingRestoration restoration = (await fixture.Controller.RequestExitAsync().WaitAsync(Timeout))!;
        ReturnOutputUnnoticed(fixture);
        using var prompt = new ExitPrompt(restoration, fixture.Controller, fixture, fixture.Monitor, English, fixture.Time, fixture.Log);
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Restored);
        Assert.False(prompt.Completion.IsCompleted);
    });

    /// <summary>
    /// Processing that still runs, because only the original output of Windows was missing, must end when that output gets its roles back: it would receive
    /// no sound anymore, and the dialog says that processing is off. Prevents a wrong statement and a running route without a purpose.
    /// </summary>
    [Fact]
    public void RunningProcessingEndsWithTheRestoration() => SerialContext.Run(async () =>
    {
        const string HeadsetId = "headset";
        var fixture = new Fixture(new() { Current = new(HeadsetId, HeadsetId, HeadsetId) });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Defaults.Disconnected.Add(HeadsetId);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        Assert.Equal(AudioProcessingState.Running, fixture.Controller.Status.State);

        fixture.Defaults.Disconnected.Remove(HeadsetId);
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Restored);
        Assert.Equal(Off, fixture.Controller.Status);
        AssertAllReleased(fixture);
        Assert.Equal(new(HeadsetId, HeadsetId, HeadsetId), fixture.Defaults.Current);
        prompt.Cancel();
        Assert.False(await closing.WaitAsync(Timeout));
    });

    /// <summary>
    /// The visible dialog must follow the selected language in every state. Prevents a dialog that mixes two languages.
    /// </summary>
    [Fact]
    public void OpenDialogFollowsTheLanguage() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        LocalizationService localization = ProcessingMessagesTests.CreateLocalization("en");
        var exit = new Exit(fixture, localization);
        _ = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await ReturnOutputAsync(fixture, prompt);
        List<string> titles = [];
        prompt.PropertyChanged += (_, _) => titles.Add(prompt.Title);
        localization.SetLanguage("be");
        Assert.Equal("Зыходная прылада вываду зноў даступная", titles[^1]);
        Assert.StartsWith("Ранейшыя", prompt.Details);
        prompt.Cancel();
    });

    /// <summary>
    /// A confirmed device must receive exactly the roles that still wait, and must replace the original output for good: a later start must not return to
    /// the first device. Nothing may be selected in advance, and only verified physical devices may be offered. Prevents sound on a device nobody chose, and
    /// a surprising change after the next start.
    /// </summary>
    /// <param name="isConsoleChanged">Whether the user has already changed one role in Windows, which is not touched then.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfirmedDeviceReplacesTheOriginal(bool isConsoleChanged) => SerialContext.Run(async () =>
    {
        const string UserChoice = "user choice";
        Fixture fixture = await StartAsync(Output, Other, Unverified);
        await LoseOutputAsync(fixture);
        if (isConsoleChanged) fixture.Defaults.Current = Switched with { ConsoleId = UserChoice };
        int requests = fixture.Defaults.Requests.Count;
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count > 0);
        Assert.Equal([Other], prompt.Outputs);
        Assert.Null(prompt.SelectedOutput);
        Assert.False(prompt.CanApply);
        await prompt.ApplyAsync().WaitAsync(Timeout);
        Assert.False(closing.IsCompleted);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);

        prompt.SelectedOutput = Other;
        Assert.True(prompt.CanApply);
        await prompt.ApplyAsync().WaitAsync(Timeout);
        Assert.True(await closing.WaitAsync(Timeout));
        DefaultRenderEndpoints expected = new(isConsoleChanged ? UserChoice : Other.Id, Other.Id, OutputId);
        Assert.Equal(expected, fixture.Defaults.Current);
        Assert.Equal(isConsoleChanged ? 1 : 2, fixture.Defaults.Requests.Count - requests);
        AssertNothingPending(fixture);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);

        var next = new Fixture(fixture.Defaults, new(fixture.Store.Content));
        next.Connect(Output);
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(expected, next.Defaults.Current);
        Assert.Equal(Off, next.Controller.Status);
    });

    /// <summary>
    /// A change that Windows rejects or ignores must keep the dialog open with an explanation, keep the recovery state, and allow another attempt.
    /// Prevents closing the application without sound after the user has chosen a device.
    /// </summary>
    /// <param name="throws">Whether Windows reports the error or silently does nothing.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectedDeviceKeepsTheDialogOpen(bool throws) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count > 0);
        fixture.Defaults.OnSet = (_, _) => throws ? throw new COMException("Rejected.") : false;
        prompt.SelectedOutput = Other;
        await prompt.ApplyAsync().WaitAsync(Timeout);

        Assert.False(prompt.Completion.IsCompleted);
        Assert.Equal(English[nameof(AppResources.ExitApplyError)], prompt.Problem);
        Assert.Equal(Switched, fixture.Defaults.Current);
        AssertStillPending(fixture);
        Assert.True(prompt.CanApply);

        fixture.Defaults.OnSet = null;
        await prompt.ApplyAsync().WaitAsync(Timeout);
        Assert.True(await closing.WaitAsync(Timeout));
        Assert.Equal(Originals with { ConsoleId = Other.Id, MultimediaId = Other.Id }, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    });

    /// <summary>
    /// A selected device that disappears must be reported and deselected, also when its disappearance is noticed only during the confirmation. No other
    /// device may take its place, and nothing may be changed. When it returns, the message disappears, but the user has to select again. Prevents sound
    /// on a device that was not confirmed, and a message about a missing device that is listed.
    /// </summary>
    /// <param name="isNotified">Whether Windows reports the disappearance before the user confirms.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SelectedDeviceThatDisappearsIsNotReplaced(bool isNotified) => SerialContext.Run(async () =>
    {
        var third = new AudioOutputDevice("third", "Headset", IsRouteTarget: true);
        Fixture fixture = await StartAsync(Output, Other, third);
        await LoseOutputAsync(fixture);
        int requests = fixture.Defaults.Requests.Count;
        var exit = new Exit(fixture);
        _ = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count == 2);
        prompt.SelectedOutput = Other;
        fixture.RemoveFromList(Other);
        if (isNotified) fixture.Monitor.Raise();
        else await prompt.ApplyAsync().WaitAsync(Timeout);
        await fixture.AdvanceUntilAsync(() => prompt.SelectedOutput is null);

        Assert.Equal([third], prompt.Outputs);
        Assert.Equal(English[nameof(AppResources.ExitDeviceUnavailable)], prompt.Problem);
        Assert.False(prompt.CanApply);
        Assert.False(prompt.Completion.IsCompleted);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);

        fixture.Connect(Other);
        await fixture.AdvanceUntilAsync(() => prompt.Problem.Length == 0);
        Assert.Equal([third, Other], prompt.Outputs);
        Assert.Null(prompt.SelectedOutput);
        prompt.Cancel();
    });

    /// <summary>
    /// The list must follow the devices while the dialog is open and keep the selection, and an empty list must be explained. Prevents a dialog that has
    /// to be reopened after a speaker was connected.
    /// </summary>
    [Fact]
    public void ListFollowsTheDevices() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        _ = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await fixture.AdvanceUntilAsync(() => prompt.Problem.Length > 0);
        Assert.Equal(English[nameof(AppResources.ExitNoDevices)], prompt.Problem);
        Assert.Empty(prompt.Outputs);

        fixture.Connect(Other);
        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count == 1);
        Assert.Empty(prompt.Problem);
        Assert.Null(prompt.SelectedOutput);
        prompt.SelectedOutput = Other;
        fixture.Connect(new("third", "Headset", IsRouteTarget: true));
        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count == 2);
        Assert.Equal(Other, prompt.SelectedOutput);

        fixture.Endpoints = Snapshot(1);
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count == 0);
        Assert.Equal(English[nameof(AppResources.ExitNoDevices)], prompt.Problem);
        Assert.False(prompt.CanApply);
        Assert.True(prompt.CanDecide);
        prompt.Cancel();
    });

    /// <summary>
    /// Exiting without restoring must close the application, select no other device, and leave the recovery state for the next start, which restores the
    /// outputs. Prevents losing the original output, and an unexpected device.
    /// </summary>
    [Fact]
    public void ExitWithoutRestoringIsRecoveredByTheNextStart() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        (await exit.DialogAsync()).Exit();
        Assert.True(await closing.WaitAsync(Timeout));
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertStillPending(fixture);
        AssertAllReleased(fixture);
        Assert.False(fixture.Monitor.IsObserved);

        var next = new Fixture(fixture.Defaults, new(fixture.Store.Content));
        next.Connect(Output);
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Originals, next.Defaults.Current);
        Assert.Equal(Off, next.Controller.Status);
        AssertNothingPending(next);
    });

    /// <summary>
    /// Further close requests while the dialog is open must be ignored, and after a cancellation the next request must ask again. Prevents two dialogs, two
    /// shutdowns, and an application that cannot be closed anymore.
    /// </summary>
    [Fact]
    public void RepeatedRequestsShowOneDialog() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        Assert.False(await exit.Request().WaitAsync(Timeout));
        ExitPrompt first = await exit.DialogAsync();
        Assert.False(await exit.Request().WaitAsync(Timeout));
        first.Cancel();
        first.Exit(); // A second click after the decision.
        Assert.False(await closing.WaitAsync(Timeout));
        Assert.Equal(1, exit.Dialogs);

        closing = exit.Request();
        ExitPrompt second = await exit.DialogAsync();
        Assert.NotSame(first, second);
        second.Exit();
        second.Cancel();
        Assert.True(await closing.WaitAsync(Timeout));
        Assert.False(await exit.Request().WaitAsync(Timeout)); // The shutdown is already running.
        Assert.Equal(2, exit.Dialogs);
    });

    /// <summary>
    /// The countdown must go on behind the dialog and end as usual, without a new route. Prevents a countdown that begins again after a cancellation, and
    /// a device that is opened during an exit.
    /// </summary>
    [Fact]
    public void CountdownEndsBehindTheDialog() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.Suspended);
        Assert.False(prompt.Completion.IsCompleted);
        await fixture.Controller.ResumeAsync(Other.Id).WaitAsync(Timeout);
        await fixture.Controller.StartAsync(Other.Id).WaitAsync(Timeout);
        Assert.Single(fixture.Routes);

        prompt.Cancel();
        Assert.False(await closing.WaitAsync(Timeout));
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Suspended, Output: Output), fixture.Controller.Status);
        await fixture.Controller.ResumeAsync(Other.Id).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    });

    /// <summary>
    /// A lost output that returns while the dialog is still needed, because the original default output is another missing device, must not continue
    /// processing, not even at the end of the countdown. After a cancellation the user can continue on it. Prevents processed sound during an exit.
    /// </summary>
    [Fact]
    public void ReturningOutputDoesNotResumeBehindTheDialog() => SerialContext.Run(async () =>
    {
        const string HeadsetId = "headset";
        var fixture = new Fixture(new() { Current = new(HeadsetId, HeadsetId, HeadsetId) });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Defaults.Disconnected.Add(HeadsetId);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();

        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State != AudioProcessingState.Reconnecting);
        Assert.Equal(AudioProcessingState.Suspended, fixture.Controller.Status.State);
        Assert.Single(fixture.Routes);
        Assert.False(prompt.Completion.IsCompleted);

        prompt.Cancel();
        Assert.False(await closing.WaitAsync(Timeout));
        await fixture.Controller.ResumeAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertAllReleased(fixture);
    });

    /// <summary>
    /// If the user cancels at the moment when the outputs have just been returned, processing must end, because it would receive no sound anymore. Prevents
    /// a switch that says "on" while nothing is processed.
    /// </summary>
    [Fact]
    public async Task CancelAfterTheRestorationTurnsProcessingOff()
    {
        Fixture fixture = await StartAsync();
        Assert.Null(await fixture.Controller.RequestExitAsync().WaitAsync(Timeout));
        Assert.Equal(Originals, fixture.Defaults.Current);
        await fixture.Controller.CancelExitAsync().WaitAsync(Timeout);

        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertAllReleased(fixture);
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// An available original output that Windows does not accept must also lead to the dialog, with its own explanation, and processing must not continue
    /// with half of its outputs. Prevents a silent computer after closing.
    /// </summary>
    [Fact]
    public void RejectedOriginalLeadsToTheDialog() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        fixture.Defaults.OnSet = (_, id) => id != OutputId ? true : throw new COMException("Rejected.");
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        Assert.Equal(English[nameof(AppResources.RestoreErrorTitle)], prompt.Title);
        Assert.Contains(Output.Name, prompt.Message);
        Assert.Equal(AudioProcessingState.Off, fixture.Controller.Status.State);
        AssertAllReleased(fixture);

        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count > 0);
        prompt.SelectedOutput = Other;
        await prompt.ApplyAsync().WaitAsync(Timeout);
        Assert.True(await closing.WaitAsync(Timeout));
        Assert.Equal(Originals with { ConsoleId = Other.Id, MultimediaId = Other.Id }, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    });

    /// <summary>
    /// A user who confirms a device at the same moment as the original device returns must end with one consistent output: either the confirmed one and the
    /// exit, or the original one and the question. Prevents roles that are split between both devices, and an exit that waits forever.
    /// </summary>
    [Fact]
    public void ConfirmationAndReturnAtTheSameTimeHaveOneResult() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count > 0);
        prompt.SelectedOutput = Other;
        fixture.Connect(Output);
        Task applying = prompt.ApplyAsync();
        fixture.Time.Advance(EndpointWatch.RetryInterval);
        prompt.Cancel(); // Not accepted while Windows is being switched.
        await applying.WaitAsync(Timeout);
        await fixture.AdvanceUntilAsync(() => closing.IsCompleted || prompt.State == ExitPromptState.Restored);
        Assert.Equal(closing.IsCompleted ? Other.Id : OutputId, fixture.Defaults.Current.ConsoleId);
        prompt.Exit();
        Assert.True(await closing.WaitAsync(Timeout));

        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(fixture.Defaults.Current.ConsoleId, fixture.Defaults.Current.MultimediaId);
        Assert.NotEqual(VirtualId, fixture.Defaults.Current.ConsoleId);
        Assert.Equal(OutputId, fixture.Defaults.Current.CommunicationsId);
        Assert.Single(fixture.Routes);
        AssertNothingPending(fixture);
    });

    /// <summary>
    /// A device that does not respond must not keep the application open: before the dialog the exit goes on after a time limit, and in the dialog the
    /// decision becomes possible again. Prevents a window that cannot be closed.
    /// </summary>
    [Fact]
    public void UnresponsiveDeviceDoesNotBlockTheExit() => SerialContext.Run(async () =>
    {
        using var release = new ManualResetEventSlim();
        Fixture blocked = await StartAsync();
        blocked.Defaults.OnIsActive = () => release.Wait(Timeout);
        Task<bool> closing = new Exit(blocked).Request();
        await blocked.AdvanceUntilAsync(() => closing.IsCompleted);
        Assert.True(await closing);
        Assert.Contains(blocked.Log.Entries, entry => entry.Error is TimeoutException);

        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count > 0);
        fixture.Defaults.OnSet = (_, _) => release.Wait(Timeout);
        prompt.SelectedOutput = Other;
        Task applying = prompt.ApplyAsync();
        Assert.False(prompt.CanDecide);
        await fixture.AdvanceUntilAsync(() => applying.IsCompleted);
        Assert.Equal(English[nameof(AppResources.ExitApplyError)], prompt.Problem);
        prompt.Exit();
        Assert.True(await closing.WaitAsync(Timeout));
        release.Set();
    });

    /// <summary>
    /// A switch to the selected device that Windows finishes only after the time limit must be kept, but it is neither the restoration of the original device
    /// nor a decision anymore: the dialog has already reported a failure. It must ask again. Prevents a false success message about the original device, and
    /// an application that closes long after the click.
    /// </summary>
    [Fact]
    public void LateSwitchIsNeitherARestorationNorAnExit() => SerialContext.Run(async () =>
    {
        using var release = new ManualResetEventSlim();
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        var exit = new Exit(fixture);
        Task<bool> closing = exit.Request();
        ExitPrompt prompt = await exit.DialogAsync();
        await fixture.AdvanceUntilAsync(() => prompt.Outputs.Count > 0);
        fixture.Defaults.OnSet = (_, _) => release.Wait(Timeout);
        prompt.SelectedOutput = Other;
        Task applying = prompt.ApplyAsync();
        await fixture.AdvanceUntilAsync(() => applying.IsCompleted);

        release.Set();
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Changed);
        Assert.Equal(Originals with { ConsoleId = Other.Id, MultimediaId = Other.Id }, fixture.Defaults.Current);
        AssertNothingPending(fixture);
        Assert.False(closing.IsCompleted);
        prompt.Cancel();
        Assert.False(await closing.WaitAsync(Timeout));
    });

    /// <summary>
    /// If the dialog cannot be shown, the exit must go on, and if it disappears without a decision, the application must stay open. Prevents a window that
    /// can never be closed, and an exit nobody confirmed.
    /// </summary>
    /// <param name="isShown">Whether the dialog appears and is closed by something else.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DialogWithoutADecisionHasADefinedResult(bool isShown) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        Task Show(ExitPrompt prompt) => isShown ? Task.CompletedTask : throw new COMException("Only one dialog can be open.");
        Assert.Equal(!isShown, await new Exit(fixture).Coordinator.RequestExitAsync(Show).WaitAsync(Timeout));
        Assert.Equal(Switched, fixture.Defaults.Current);
        Assert.NotNull(fixture.Store.Content);
    });

    /// <summary>Connects the lost output and waits until the dialog reports the verified restoration.</summary>
    /// <param name="fixture">The simulated devices and the controller.</param>
    /// <param name="prompt">The open dialog.</param>
    private static async Task ReturnOutputAsync(Fixture fixture, ExitPrompt prompt)
    {
        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => prompt.State == ExitPromptState.Restored);
    }

    /// <summary>
    /// Lets much more time pass than any waiting period of the application has, in steps that wake every retry, so a leftover operation would show itself.
    /// </summary>
    /// <param name="fixture">The simulated devices and the controller.</param>
    private static async Task PassTwoMinutesAsync(Fixture fixture)
    {
        const int Seconds = 120;
        for (int second = 0; second < Seconds; second++)
        {
            fixture.Time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1);
        }
    }

    /// <summary>
    /// Connects the lost output and blocks the simulated UI thread until the controller has restored the roles, so the dialog cannot know it yet. The next
    /// statement of the test then runs exactly between the restoration and its display.
    /// </summary>
    /// <param name="fixture">The simulated devices and the controller.</param>
    private static void ReturnOutputUnnoticed(Fixture fixture)
    {
        fixture.Connect(Output);
        Assert.True(SpinWait.SpinUntil(() =>
        {
            fixture.Time.Advance(TimeSpan.FromMilliseconds(100));
            Thread.Sleep(1);
            return fixture.Controller.Status.Restoration is null && fixture.Defaults.Current == Originals && !fixture.Store.IsOwned;
        }, Timeout));
    }

    /// <summary>The coordinator under test with a dialog that only records its prompt.</summary>
    /// <param name="fixture">The simulated devices and the controller.</param>
    /// <param name="localization">The selected language, or null for English.</param>
    private sealed class Exit(Fixture fixture, LocalizationService? localization = null)
    {
        private readonly TaskCompletionSource _dismissed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<ExitPrompt> _shown = new();

        /// <summary>Gets the coordinator.</summary>
        public ExitCoordinator Coordinator { get; } = new(fixture.Controller, fixture, fixture.Monitor, localization ?? English, fixture.Time, fixture.Log);

        /// <summary>Gets how many dialogs were shown.</summary>
        public int Dialogs { get; private set; }

        /// <summary>Closes the window like the user.</summary>
        /// <param name="isDismissible">Whether the dialog waits for <see cref="Dismiss"/> instead of a decision.</param>
        /// <returns>Whether the application may close.</returns>
        public Task<bool> Request(bool isDismissible = false) => Coordinator.RequestExitAsync(prompt => ShowAsync(prompt, isDismissible));

        /// <summary>Makes the dialog disappear without a button.</summary>
        public void Dismiss() => _dismissed.SetResult();

        /// <summary>Waits for the next dialog.</summary>
        /// <returns>The prompt of the dialog.</returns>
        public async Task<ExitPrompt> DialogAsync()
        {
            ExitPrompt prompt = await _shown.Task.WaitAsync(Timeout);
            _shown = new();
            return prompt;
        }

        /// <summary>Records the prompt and stays open until it has a decision.</summary>
        /// <param name="prompt">The shown prompt.</param>
        /// <param name="isDismissible">Whether it waits for <see cref="Dismiss"/> instead.</param>
        private async Task ShowAsync(ExitPrompt prompt, bool isDismissible)
        {
            Dialogs++;
            _shown.TrySetResult(prompt);
            await (isDismissible ? _dismissed.Task : prompt.Completion);
        }
    }
}
