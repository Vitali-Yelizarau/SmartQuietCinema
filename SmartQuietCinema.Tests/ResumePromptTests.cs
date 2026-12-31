using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using static SmartQuietCinema.Tests.OutputReconnectionTests;
using static SmartQuietCinema.Tests.SleepLifecycleTests;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises the question after a sleep: when it appears, what it shows, its answers, and changes while it is open. The dialog itself, devices, power
/// notifications, the user and the time are simulated, and all code of the UI thread runs on one thread.
/// </summary>
public sealed class ResumePromptTests
{
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly AudioOutputDevice Other = new("other", "Monitor", IsRouteTarget: true);
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);
    private static readonly DefaultRenderEndpoints Switched = new(VirtualId, VirtualId, OutputId);
    private static readonly AudioProcessingStatus Off = new(AudioProcessingState.Off);
    private static readonly AudioProcessingStatus Running = new(AudioProcessingState.Running);
    private static readonly LocalizationService English = ProcessingMessagesTests.CreateLocalization("en");

    /// <summary>
    /// The question must name the actual device, wait without a time limit, and start processing only after the confirmation. Prevents a dialog that
    /// answers or closes itself.
    /// </summary>
    [Fact]
    public void ConfirmationStartsProcessingAndEndsTheQuestion() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        var question = new Question(fixture);
        await SleepUntilAskedAsync(fixture);
        ResumePrompt prompt = await question.DialogAsync();
        Assert.Equal("Computer resumed from sleep", prompt.Title);
        Assert.Equal("Audio processing was enabled before your computer entered sleep mode.", prompt.Message);
        Assert.Equal($"The playback device “{Output.Name}” is available.", prompt.Device);
        Assert.Equal("Would you like to resume audio processing?", prompt.Question);
        Assert.Equal((string.Empty, string.Empty), prompt.Problem);

        await PassTwoMinutesAsync(fixture);
        Assert.False(prompt.Completion.IsCompleted);
        Assert.True(prompt.CanResume);
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.Single(fixture.Routes);

        await prompt.ResumeAsync().WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.True(prompt.Completion.IsCompleted);
        Assert.False(prompt.IsDeclined);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(1, question.Dialogs);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    });

    /// <summary>
    /// The second button, the Escape key and a dialog that disappears in another way must all keep processing off, and the question must not return for the
    /// same sleep, whatever Windows reports afterwards. Prevents a repeated question.
    /// </summary>
    /// <param name="isDismissed">Whether the dialog disappears without a decision.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusalAndDismissalKeepProcessingOff(bool isDismissed) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        var question = new Question(fixture) { IsDismissible = isDismissed };
        await SleepUntilAskedAsync(fixture);
        ResumePrompt prompt = await question.DialogAsync();
        if (isDismissed) question.Dismiss();
        else prompt.Decline();

        await fixture.WaitForStateAsync(AudioProcessingState.Off);
        Assert.True(prompt.IsDeclined);
        fixture.Power.Raise(SystemPowerEvent.ResumedByUser);
        fixture.Monitor.Raise();
        question.User.Set(true);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.Equal(1, question.Dialogs);
        Assert.Single(fixture.Routes);
        AssertNothingPending(fixture);

        await prompt.ResumeAsync().WaitAsync(Timeout); // A late click.
        Assert.Equal(Off, fixture.Controller.Status);
    });

    /// <summary>
    /// While nobody uses the computer or the session is locked, no question may appear. It must follow once as soon as the user is there, whatever the number
    /// of signs. Prevents a dialog on an unattended computer.
    /// </summary>
    [Fact]
    public void QuestionWaitsForTheUser() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        var question = new Question(fixture);
        question.User.Set(false);
        await SleepUntilAskedAsync(fixture);
        question.User.Set(false);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(0, question.Dialogs);
        Assert.Equal(Originals, fixture.Defaults.Current);

        for (int i = 0; i < 3; i++) question.User.Set(true);
        ResumePrompt prompt = await question.DialogAsync();
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(1, question.Dialogs);
        Assert.True(prompt.CanResume);
    });

    /// <summary>
    /// The computer can wake for a timer while the output is still missing, and the user can come much later. The device must be checked again when the
    /// question becomes visible. Prevents a claim about a device that is not available anymore.
    /// </summary>
    [Fact]
    public void DeviceIsCheckedWhenTheQuestionAppears() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        var question = new Question(fixture);
        question.User.Set(false);
        await SleepUntilAskedAsync(fixture);
        fixture.RemoveFromList(Output);
        question.User.Set(true);
        ResumePrompt prompt = await question.DialogAsync();
        await fixture.AdvanceUntilAsync(() => !prompt.CanResume);
        Assert.Equal($"The playback device “{Output.Name}” is currently unavailable. Connect it to resume audio processing.", prompt.Device);
    });

    /// <summary>
    /// When the device disappears, the open question must say so and must not allow the start. Another device with the same name does not count. When the
    /// original device returns, the question must be usable again. Meanwhile no default output is written, whatever Windows or the user selects. Prevents
    /// playback through a stale device and an application that takes the choice of the user back.
    /// </summary>
    [Fact]
    public void OpenQuestionFollowsTheDevice() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync(Output, Other);
        var question = new Question(fixture);
        await SleepUntilAskedAsync(fixture);
        ResumePrompt prompt = await question.DialogAsync();
        int requests = fixture.Defaults.Requests.Count;
        fixture.Defaults.Current = new(Other.Id, Other.Id, Other.Id);
        fixture.RemoveFromList(Output);
        fixture.Connect(Output with { Id = "twin" });
        await fixture.AdvanceUntilAsync(() => !prompt.CanResume);
        Assert.True(prompt.CanDecide);
        Assert.Equal($"The playback device “{Output.Name}” is currently unavailable. Connect it to resume audio processing.", prompt.Device);

        await prompt.ResumeAsync().WaitAsync(Timeout);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(AudioProcessingState.AwaitingConfirmation, fixture.Controller.Status.State);
        Assert.Single(fixture.Routes);

        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => prompt.CanResume);
        Assert.Equal($"The playback device “{Output.Name}” is available.", prompt.Device);
        Assert.Equal(new(Other.Id, Other.Id, Other.Id), fixture.Defaults.Current);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);
        Assert.Equal(1, question.Dialogs);
        prompt.Decline();
        await fixture.WaitForStateAsync(AudioProcessingState.Off);
    });

    /// <summary>
    /// A device list that cannot be read must count as a missing device and be repeated with the next change. Prevents a start based on unknown devices, and
    /// technical details in the dialog.
    /// </summary>
    [Fact]
    public void UnreadableDeviceListBlocksTheStart() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        var question = new Question(fixture);
        await SleepUntilAskedAsync(fixture);
        ResumePrompt prompt = await question.DialogAsync();
        fixture.DiscoveryException = new InvalidOperationException("RPC server unavailable.");
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => !prompt.CanResume);
        Assert.DoesNotContain("RPC", prompt.Device + prompt.Problem.Text);
        fixture.DiscoveryException = null;
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => prompt.CanResume);
    });

    /// <summary>
    /// A further sleep must replace the open dialog by exactly one new dialog, which belongs to the new sleep, also when the UI thread was busy and sees only
    /// the final status. Prevents two dialogs, and an old one that can still start processing.
    /// </summary>
    /// <param name="isInterfaceBusy">Whether the UI thread is blocked until the new question is open.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FurtherSleepReplacesTheDialog(bool isInterfaceBusy) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        var question = new Question(fixture);
        await SleepUntilAskedAsync(fixture);
        ResumePrompt first = await question.DialogAsync();
        if (isInterfaceBusy) Assert.True(Task.Run(() => SleepUntilAskedAsync(fixture)).Wait(Timeout));
        else await SleepUntilAskedAsync(fixture);
        ResumePrompt second = await question.DialogAsync();

        Assert.True(first.Completion.IsCompleted);
        Assert.False(first.IsDeclined);
        Assert.Equal((1, 2), (first.SleepCycle, second.SleepCycle));
        await first.ResumeAsync().WaitAsync(Timeout);
        first.Decline();
        Assert.Equal(AudioProcessingState.AwaitingConfirmation, fixture.Controller.Status.State);
        Assert.Equal((2, 1), (question.Dialogs, question.MaximumOpen));
        await second.ResumeAsync().WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    });

    /// <summary>
    /// Processing that was turned on or off elsewhere answers the question. Prevents a dialog about something that is already decided.
    /// </summary>
    /// <param name="isStarted">Whether processing is turned on; otherwise off.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DecisionElsewhereWithdrawsTheQuestion(bool isStarted) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        var question = new Question(fixture);
        await SleepUntilAskedAsync(fixture);
        ResumePrompt prompt = await question.DialogAsync();
        await (isStarted ? fixture.Controller.StartAsync(OutputId) : fixture.Controller.StopAsync()).WaitAsync(Timeout);
        await prompt.Completion.WaitAsync(Timeout);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(isStarted ? Running : Off, fixture.Controller.Status);
        Assert.Equal(1, question.Dialogs);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    });

    /// <summary>
    /// While processing starts, the dialog must accept no second decision. After a failure it must stay, explain the problem in the language of the user
    /// without technical details, and allow another attempt. Prevents two simultaneous starts and a failure that nobody sees.
    /// </summary>
    [Fact]
    public void FailedStartIsExplainedInTheSameDialog() => SerialContext.Run(async () =>
    {
        using var started = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        Fixture fixture = await StartAsync();
        var question = new Question(fixture);
        await SleepUntilAskedAsync(fixture);
        ResumePrompt prompt = await question.DialogAsync();
        fixture.Endpoints = fixture.Endpoints with { VirtualEndpointError = new AudioRoutingException(AudioProcessingFailure.VirtualEndpointInUse, "Recording applications: recorder.", detail: "recorder") };
        await prompt.ResumeAsync().WaitAsync(Timeout);
        Assert.False(prompt.Completion.IsCompleted);
        Assert.EndsWith("recorder", prompt.Problem.Text);
        Assert.Empty(prompt.Problem.Title);
        Assert.Equal(Originals, fixture.Defaults.Current);

        fixture.Endpoints = Snapshot(1, Output);
        fixture.OnPlaybackStart = () => { started.Release(); Assert.True(release.Wait(Timeout)); };
        Task resume = prompt.ResumeAsync();
        Assert.True(await started.WaitAsync(Timeout));
        Assert.Equal((true, false, false), (prompt.IsStarting, prompt.CanDecide, prompt.CanResume));
        Assert.Equal(English[nameof(AppResources.ProcessingStarting)], prompt.Question);
        Assert.Equal((string.Empty, string.Empty), prompt.Problem);
        prompt.Decline();
        await prompt.ResumeAsync().WaitAsync(Timeout);
        Assert.False(prompt.IsDeclined);
        release.Release();
        await resume.WaitAsync(Timeout);

        Assert.Equal(Running, fixture.Controller.Status);
        Assert.True(prompt.Completion.IsCompleted);
        Assert.Equal(2, fixture.Routes.Count);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    });

    /// <summary>
    /// A device that never answers must not lock the main window: the dialog disappears after a limited time, and the main page shows the state. Prevents a
    /// dialog that can never be closed.
    /// </summary>
    [Fact]
    public void BlockedStartReleasesTheWindow() => SerialContext.Run(async () =>
    {
        using var release = new SemaphoreSlim(0);
        Fixture fixture = await StartAsync();
        var question = new Question(fixture);
        await SleepUntilAskedAsync(fixture);
        ResumePrompt prompt = await question.DialogAsync();
        fixture.OnPlaybackStart = () => Assert.True(release.Wait(Timeout));
        Task resume = prompt.ResumeAsync();
        await fixture.WaitForStateAsync(AudioProcessingState.Starting);
        await fixture.AdvanceUntilAsync(() => prompt.Completion.IsCompleted);
        await resume.WaitAsync(Timeout);
        Assert.False(prompt.IsDeclined);
        Assert.Contains(fixture.Log.Entries, entry => entry.Error is TimeoutException);
        release.Release();
        await fixture.WaitForStateAsync(AudioProcessingState.Running);
        Assert.Equal(1, question.Dialogs);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    });

    /// <summary>
    /// While the application is asked to close, the question must disappear and return only after every request was canceled. Prevents a second dialog, which
    /// WinUI rejects with an exception, and a lost question.
    /// </summary>
    [Fact]
    public void ExitRequestHidesTheQuestion() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        var question = new Question(fixture);
        await SleepUntilAskedAsync(fixture);
        ResumePrompt first = await question.DialogAsync();
        await question.Coordinator.BlockAsync().WaitAsync(Timeout);
        Assert.Equal(0, question.Open);
        Assert.True(first.Completion.IsCompleted);
        Assert.False(first.IsDeclined);
        await question.Coordinator.BlockAsync().WaitAsync(Timeout);
        question.User.Set(true);
        question.Coordinator.Unblock();
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(1, question.Dialogs);

        question.Coordinator.Unblock();
        ResumePrompt second = await question.DialogAsync();
        Assert.Equal(first.SleepCycle, second.SleepCycle);
        Assert.True(second.CanResume);
        Assert.Equal((2, 1), (question.Dialogs, question.MaximumOpen));
    });

    /// <summary>
    /// The dialog before closing that is open when the computer goes to sleep must stay open, show the returned device after the resume, and leave the
    /// decision to the user. No second dialog may appear, and nothing may start or close by itself. Prevents overlapping dialogs and an application that
    /// ends while nobody is watching.
    /// </summary>
    /// <param name="isTimedOut">Whether the waiting period for the lost device was already over.</param>
    /// <param name="isDeviceBack">Whether the device is available after the sleep.</param>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void OpenExitDialogSurvivesTheSleep(bool isTimedOut, bool isDeviceBack) => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        var question = new Question(fixture);
        await LoseOutputAsync(fixture);
        if (isTimedOut) await LetTheWindowEndAsync(fixture);
        var exit = new ExitCoordinator(fixture.Controller, fixture, fixture.Monitor, English, fixture.Time, fixture.Log);
        ExitPrompt? dialog = null;
        await question.Coordinator.BlockAsync().WaitAsync(Timeout);
        Task<bool> closing = exit.RequestExitAsync(prompt => (dialog = prompt).Completion);
        await fixture.AdvanceUntilAsync(() => dialog is not null);

        fixture.Power.Raise(SystemPowerEvent.Suspending);
        fixture.Power.SleepSilently(TimeSpan.FromHours(8));
        fixture.Power.Raise(SystemPowerEvent.Resumed);
        fixture.Power.Raise(SystemPowerEvent.ResumedByUser);
        if (isDeviceBack) fixture.Connect(Output);
        else fixture.Monitor.Raise();
        if (isDeviceBack) await fixture.AdvanceUntilAsync(() => dialog!.State == ExitPromptState.Restored);
        await PassTwoMinutesAsync(fixture);

        Assert.False(closing.IsCompleted);
        Assert.False(dialog!.Completion.IsCompleted);
        Assert.Equal(isDeviceBack ? ExitPromptState.Restored : ExitPromptState.Pending, dialog.State);
        Assert.Equal(isDeviceBack ? Originals : Switched, fixture.Defaults.Current);
        Assert.Equal(0, question.Dialogs);
        Assert.Single(fixture.Routes);

        dialog.Cancel();
        Assert.False(await closing.WaitAsync(Timeout));
        question.Coordinator.Unblock();
        await PassTwoMinutesAsync(fixture);
        Assert.Single(fixture.Routes);
        Assert.Single(fixture.States, AudioProcessingState.Running);
        Assert.True(question.MaximumOpen <= 1);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    });

    /// <summary>
    /// A dialog that cannot be shown must be logged and must not be attempted again and again. Processing stays off and can still be turned on. Prevents an
    /// endless series of errors.
    /// </summary>
    [Fact]
    public void DialogThatCannotBeShownIsNotRepeated() => SerialContext.Run(async () =>
    {
        Fixture fixture = await StartAsync();
        var question = new Question(fixture) { Error = new InvalidOperationException("Only one dialog can be open.") };
        await SleepUntilAskedAsync(fixture);
        await question.DialogAsync();
        question.User.Set(true);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(1, question.Dialogs);
        Assert.Single(fixture.Log.Entries, entry => entry.Error == question.Error);
        Assert.Equal(AudioProcessingState.AwaitingConfirmation, fixture.Controller.Status.State);

        question.Error = null;
        await SleepUntilAskedAsync(fixture);
        Assert.Equal(2, (await question.DialogAsync()).SleepCycle);
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    });

    /// <summary>
    /// The open question must follow a language change, and an original output that is still missing must be named together with its consequence. Prevents
    /// a dialog in two languages and unexplained silence.
    /// </summary>
    [Fact]
    public void OpenQuestionFollowsTheLanguageAndNamesAMissingOriginalOutput() => SerialContext.Run(async () =>
    {
        LocalizationService localization = ProcessingMessagesTests.CreateLocalization("en");
        var fixture = new Fixture { Endpoints = Snapshot(1, Output, Other) };
        fixture.Defaults.Names[Other.Id] = Other.Name;
        fixture.Defaults.Current = Originals with { ConsoleId = Other.Id };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        var question = new Question(fixture, localization);
        fixture.Power.Raise(SystemPowerEvent.Suspending);
        fixture.RemoveFromList(Other);
        fixture.Power.Raise(SystemPowerEvent.ResumedByUser);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.AwaitingConfirmation);
        ResumePrompt prompt = await question.DialogAsync();
        Assert.Contains(Other.Name, prompt.Problem.Title);
        Assert.NotEmpty(prompt.Problem.Text);

        int changes = 0;
        string title = prompt.Title;
        prompt.PropertyChanged += (_, _) => changes++;
        localization.SetLanguage("uk");
        Assert.True(changes > 0);
        Assert.NotEqual(title, prompt.Title);
        Assert.Contains(Output.Name, prompt.Device);

        fixture.Connect(Other);
        await fixture.AdvanceUntilAsync(() => prompt.Problem.Title.Length == 0);
        Assert.False(prompt.Completion.IsCompleted);
        Assert.Equal(Originals with { ConsoleId = Other.Id }, fixture.Defaults.Current);
    });

    /// <summary>The coordinator under test with a dialog that only records its prompt.</summary>
    private sealed class Question
    {
        private readonly TaskCompletionSource _dismissed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<ResumePrompt> _shown = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Creates the coordinator and lets it observe the controller.</summary>
        /// <param name="fixture">The simulated devices and the controller.</param>
        /// <param name="localization">The selected language, or null for English.</param>
        public Question(Fixture fixture, LocalizationService? localization = null)
        {
            Coordinator = new(fixture.Controller, User, fixture, fixture.Monitor, localization ?? English, fixture.Time, fixture.Log);
            Coordinator.Start(ShowAsync);
        }

        /// <summary>Gets the coordinator.</summary>
        public ResumeCoordinator Coordinator { get; }

        /// <summary>Gets the simulated user.</summary>
        public ManualUserPresence User { get; } = new();

        /// <summary>Gets or sets whether the dialog waits for <see cref="Dismiss"/> instead of a decision.</summary>
        public bool IsDismissible { get; init; }

        /// <summary>Gets or sets the error that prevents the dialog, or null.</summary>
        public Exception? Error { get; set; }

        /// <summary>Gets how many dialogs were requested.</summary>
        public int Dialogs { get; private set; }

        /// <summary>Gets how many dialogs are open now.</summary>
        public int Open { get; private set; }

        /// <summary>Gets the highest number of dialogs that were open at the same time.</summary>
        public int MaximumOpen { get; private set; }

        /// <summary>Makes the dialog disappear without a button.</summary>
        public void Dismiss() => _dismissed.SetResult();

        /// <summary>Waits for the next dialog.</summary>
        /// <returns>The prompt of the dialog.</returns>
        public async Task<ResumePrompt> DialogAsync()
        {
            ResumePrompt prompt = await _shown.Task.WaitAsync(Timeout);
            _shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return prompt;
        }

        /// <summary>Records the prompt and stays open until it has a decision.</summary>
        /// <param name="prompt">The shown prompt.</param>
        private async Task ShowAsync(ResumePrompt prompt)
        {
            Dialogs++;
            MaximumOpen = Math.Max(MaximumOpen, ++Open);
            _shown.TrySetResult(prompt);
            try
            {
                if (Error is not null) throw Error;
                await (IsDismissible ? _dismissed.Task : prompt.Completion);
                await Task.Delay(1); // A real dialog needs a moment to disappear.
            }
            finally
            {
                Open--;
            }
        }
    }

    /// <summary>A user who comes and goes when the test decides it.</summary>
    private sealed class ManualUserPresence : IUserPresence
    {
        /// <inheritdoc />
        public bool CanInteract { get; private set; } = true;

        /// <inheritdoc />
        public event Action? Changed;

        /// <summary>Changes the presence and reports it, also when it is the same.</summary>
        /// <param name="canInteract">Whether the user can answer.</param>
        public void Set(bool canInteract)
        {
            CanInteract = canInteract;
            Changed?.Invoke();
        }
    }
}
