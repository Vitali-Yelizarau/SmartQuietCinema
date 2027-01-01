using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using static SmartQuietCinema.Tests.SleepLifecycleTests;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises the dialogs about single applications and the requests behind them: when they appear, what they show, and what each answer does. The windows are
/// replaced by the code of the tests, and all code of the UI thread runs on one thread.
/// </summary>
public sealed class ApplicationSelectionPromptTests
{
    private const string Player = "player", Browser = "browser", Chat = "chat", HeadsetId = "headset";
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly AudioOutputDevice Headset = new(HeadsetId, "Headset", IsRouteTarget: true);
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);
    private static readonly (string?, string?) Own = (OutputId, OutputId), OnHeadset = (HeadsetId, HeadsetId), Default = (null, null);

    /// <summary>All supported languages.</summary>
    public static TheoryData<string> Cultures => [.. LanguageCatalog.AvailableLanguages.Select(language => language.CultureCode)];

    /// <summary>Without an application with its own output, processing starts at once as in earlier versions. Prevents a needless dialog.</summary>
    [Fact]
    public void SimpleActivationNeedsNoDialog() => SerialContext.Run(async () =>
    {
        var window = new Window();
        window.Parts.Applications.Start(Player); // Uses the default output.
        Assert.Equal(ApplicationConsent.Given, await window.Coordinator.StartAsync(OutputId).WaitAsync(Timeout));
        Assert.Equal((AudioProcessingState.Running, 0), (window.Audio.Controller.Status.State, window.Selections));
        await window.EndAsync();
    });

    /// <summary>The dialog lists the applications by output with real names, and its first button starts processing with the selected ones.</summary>
    [Fact]
    public void ConfirmationStartsProcessingWithTheSelection() => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId), (Browser, OutputId), (Chat, HeadsetId));
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        ApplicationSelectionPrompt prompt = await window.SelectionAsync();
        Assert.Equal("Select applications for audio processing", prompt.Title);
        Assert.Equal($"Processing output: {Output.Name}", prompt.Output);
        Assert.Equal((string.Empty, string.Empty, string.Empty, null), (prompt.ChangeHint, prompt.OtherDeviceHint, prompt.UnavailableHint, prompt.Warning));
        Assert.Equal([(Output.Name, "browser player", true), (Headset.Name, "chat", false)], prompt.Selection.Groups.Select(group => (prompt.GetGroupName(group), string.Join(" ", group.Routes.Select(route => route.DisplayName)), prompt.Selection.GetState(group) == true)));
        Assert.Equal(AudioProcessingState.Off, window.Audio.Controller.Status.State);
        Assert.Empty(window.Parts.Applications.Requests);

        prompt.Toggle(window.Route(prompt, Browser));
        Assert.Null(prompt.Selection.GetState(prompt.Selection.Groups[0]));
        prompt.Confirm();
        Assert.Equal(ApplicationConsent.Given, await request.WaitAsync(Timeout));
        Assert.Equal(AudioProcessingState.Running, window.Audio.Controller.Status.State);
        Assert.Equal((Default, Own, OnHeadset), (window.OutputsOf(Player), window.OutputsOf(Browser), window.OutputsOf(Chat)));
        await window.EndAsync();
    });

    /// <summary>The second button, the Escape key and a dialog that disappears in another way must all leave everything as it was.</summary>
    /// <param name="isDismissed">Whether the dialog disappears without a decision.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationChangesNothing(bool isDismissed) => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId)) { ClosesWithoutDecision = isDismissed };
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        ApplicationSelectionPrompt prompt = await window.SelectionAsync();
        if (!isDismissed) prompt.Cancel();
        Assert.Equal(ApplicationConsent.Refused, await request.WaitAsync(Timeout));
        Assert.Equal(AudioProcessingState.Off, window.Audio.Controller.Status.State);
        Assert.Empty(window.Audio.Routes);
        Assert.Empty(window.Audio.Defaults.Requests);
        Assert.Empty(window.Parts.Applications.Requests);
        prompt.Confirm(); // A late click.
        Assert.Null(prompt.Result);

        request = window.Coordinator.StartAsync(OutputId);
        prompt = isDismissed ? prompt : await window.SelectionAsync();
        if (!isDismissed) prompt.Cancel();
        await request.WaitAsync(Timeout);
        Assert.Equal(2, window.Selections); // A refusal is no answer for the next time.
        await window.EndAsync();
    });

    /// <summary>
    /// A click on the output with a partial selection completes it, and the next one clears it. An empty selection can be confirmed. Prevents a state that the
    /// checkbox of a group cannot leave.
    /// </summary>
    [Fact]
    public void GroupHasThreeStatesAndMayBeEmpty() => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId), (Browser, OutputId));
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        ApplicationSelectionPrompt prompt = await window.SelectionAsync();
        ApplicationRouteGroup group = Assert.Single(prompt.Selection.Groups);
        prompt.Toggle(window.Route(prompt, Player));
        Assert.Null(prompt.Selection.GetState(group));
        prompt.Toggle(group);
        Assert.True(prompt.Selection.GetState(group));
        prompt.Toggle(group);
        Assert.False(prompt.Selection.GetState(group));
        prompt.Confirm();
        await request.WaitAsync(Timeout);
        Assert.Equal(AudioProcessingState.Running, window.Audio.Controller.Status.State);
        Assert.Empty(window.Parts.Applications.Requests);
        await window.EndAsync();
    });

    /// <summary>
    /// The user selects an application on the headset. The warning must name both devices and the consequence of closing the application, block the confirmation, and
    /// select nothing unless its button is used.
    /// </summary>
    [Fact]
    public void PrivateApplicationNeedsTheWarning() => SerialContext.Run(async () =>
    {
        var window = new Window((Chat, HeadsetId));
        window.Parts.Applications.Processes.Clear();
        window.Parts.Applications.Start(Chat, communication: CommunicationEvidence.Recording);
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        ApplicationSelectionPrompt prompt = await window.SelectionAsync();
        ApplicationRoute route = window.Route(prompt, Chat);
        Assert.Equal("may be used for calls or voice chat", prompt.GetDetails(route));

        prompt.Toggle(route);
        Assert.False(prompt.Selection.IsSelected(route));
        Assert.Contains($"{Chat}: currently {Headset.Name}, during processing {Output.Name}.", prompt.Warning);
        Assert.Contains("calls or voice chat", prompt.Warning);
        Assert.Contains($"only after it is started again. Until then, it uses: {Output.Name}.", prompt.Warning);
        Assert.False(prompt.CanConfirm);
        prompt.Confirm();
        Assert.Null(prompt.Result);

        prompt.DismissWarning();
        Assert.Equal((null, false, true), (prompt.Warning, prompt.Selection.IsSelected(route), prompt.CanConfirm));
        prompt.Toggle(Assert.Single(prompt.Selection.Groups));
        Assert.NotNull(prompt.Warning);
        prompt.AcceptWarning();
        Assert.Equal((null, true), (prompt.Warning, prompt.Selection.IsSelected(route)));
        prompt.Toggle(route); // A deselection needs no warning.
        Assert.Equal((null, false), (prompt.Warning, prompt.Selection.IsSelected(route)));
        prompt.Cancel();
        await request.WaitAsync(Timeout);
        await window.EndAsync();
    });

    /// <summary>
    /// The application gets another output while the dialog is open. Instead of starting, the dialog must return with the present state and say why, and only the second
    /// confirmation counts.
    /// </summary>
    [Fact]
    public void ChangedSituationIsAskedAgain() => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId));
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        ApplicationSelectionPrompt prompt = await window.SelectionAsync();
        window.Parts.Applications.Choose(Player, HeadsetId);
        prompt.Confirm();
        ApplicationSelectionPrompt second = await window.SelectionAsync();
        Assert.Equal(window.English[nameof(AppResources.ApplicationsChanged)], second.ChangeHint);
        Assert.Equal(Headset.Name, second.GetGroupName(Assert.Single(second.Selection.Groups)));
        Assert.False(second.Selection.IsSelected(window.Route(second, Player)));
        Assert.Empty(window.Parts.Applications.Requests);
        second.Confirm();
        Assert.Equal(ApplicationConsent.Given, await request.WaitAsync(Timeout));
        Assert.Equal((OnHeadset, AudioProcessingState.Running), (window.OutputsOf(Player), window.Audio.Controller.Status.State));
        await window.EndAsync();
    });

    /// <summary>Applications that do not answer are named but cannot be selected. Prevents a silent omission and a change of an unknown output.</summary>
    [Fact]
    public void UnreadableApplicationIsNamed() => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId), (Browser, OutputId));
        window.Parts.Applications.Processes.Single(process => process.Name == Browser).Answer = ApplicationPreference.Unconfirmed(ApplicationPreferenceState.NotAnswering);
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        while (window.Selections == 0)
        {
            window.Audio.Time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1);
        }

        ApplicationSelectionPrompt prompt = await window.SelectionAsync();
        Assert.EndsWith($": {Browser}", prompt.UnavailableHint);
        Assert.Equal([Player], prompt.Selection.Groups.SelectMany(group => group.Routes).Select(route => route.DisplayName));
        prompt.Cancel();
        await request.WaitAsync(Timeout);
        await window.EndAsync();
    });

    /// <summary>
    /// The application is asked to close while the dialog is open. The dialog must disappear without a decision and no new one may open before the application stays.
    /// Prevents two dialogs at once, which Windows refuses.
    /// </summary>
    [Fact]
    public void ClosingWithdrawsTheDialog() => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId));
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        await window.SelectionAsync();
        await window.Coordinator.BlockAsync().WaitAsync(Timeout);
        Assert.Equal(0, window.Open);
        Assert.Equal(ApplicationConsent.Withdrawn, await request.WaitAsync(Timeout));
        Assert.Equal(ApplicationConsent.Withdrawn, await window.Coordinator.StartAsync(OutputId).WaitAsync(Timeout));
        Assert.Equal((1, AudioProcessingState.Off), (window.Selections, window.Audio.Controller.Status.State));

        window.Coordinator.Unblock();
        request = window.Coordinator.StartAsync(OutputId);
        (await window.SelectionAsync()).Confirm();
        Assert.Equal(ApplicationConsent.Given, await request.WaitAsync(Timeout));
        await window.EndAsync();
    });

    /// <summary>The devices cannot be read. The user must still get the message of the activation. Prevents a switch that silently returns to off.</summary>
    [Fact]
    public void UnreadableDevicesAreReportedByTheActivation() => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId));
        window.Audio.DiscoveryException = new InvalidOperationException("simulated");
        Assert.Equal(ApplicationConsent.Given, await window.Coordinator.StartAsync(OutputId).WaitAsync(Timeout));
        Assert.NotNull(window.Audio.Controller.Status.Failure);
        Assert.Equal(0, window.Selections);
        window.Audio.DiscoveryException = null;
        await window.EndAsync();
    });

    /// <summary>
    /// The review during processing applies the difference, and its cancellation changes nothing. The dialog disappears by itself when processing stops, because its
    /// question is not current anymore.
    /// </summary>
    [Fact]
    public void ReviewAppliesOrWithdraws() => SerialContext.Run(async () =>
    {
        var window = new Window();
        await window.Coordinator.StartAsync(OutputId).WaitAsync(Timeout);
        window.Add(Player, OutputId);
        Task<ApplicationConsent> request = window.Coordinator.ReviewAsync(OutputId);
        ApplicationSelectionPrompt prompt = await window.SelectionAsync();
        Assert.Equal("Apply", prompt.ConfirmCaption);
        prompt.Cancel();
        Assert.Equal(ApplicationConsent.Refused, await request.WaitAsync(Timeout));
        Assert.Equal(Own, window.OutputsOf(Player));

        request = window.Coordinator.ReviewAsync(OutputId);
        (await window.SelectionAsync()).Confirm();
        Assert.Equal(ApplicationConsent.Given, await request.WaitAsync(Timeout));
        Assert.Equal(Default, window.OutputsOf(Player));

        request = window.Coordinator.ReviewAsync(OutputId);
        await window.SelectionAsync();
        await window.Audio.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(ApplicationConsent.Withdrawn, await request.WaitAsync(Timeout));
        Assert.Equal(Own, window.OutputsOf(Player));
        await window.EndAsync();
    });

    /// <summary>
    /// The user chooses another device after the loss of the output. Only then are the applications asked about, with the matching button, and a cancellation keeps
    /// processing suspended without any change.
    /// </summary>
    [Fact]
    public void AnotherOutputAfterALossIsConfirmed() => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId));
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        (await window.SelectionAsync()).Confirm();
        await request.WaitAsync(Timeout);
        window.Audio.Disconnect();
        await window.Audio.WaitForStateAsync(AudioProcessingState.Reconnecting);

        request = window.Coordinator.ContinueAsync(HeadsetId);
        ApplicationSelectionPrompt prompt = await window.SelectionAsync();
        Assert.Equal(window.English[nameof(AppResources.OutputLossContinue)], prompt.ConfirmCaption);
        Assert.Contains(Headset.Name, prompt.OtherDeviceHint);
        prompt.Cancel();
        Assert.Equal(ApplicationConsent.Refused, await request.WaitAsync(Timeout));
        Assert.Equal(AudioProcessingState.Suspended, window.Audio.Controller.Status.State);
        Assert.Single(window.Audio.Routes);
        window.Audio.Connect(Output);
        await window.EndAsync();
    });

    /// <summary>
    /// After a sleep the consent fits again, so the first dialog is enough. When the output of the application changed, the second dialog follows instead of a start, and
    /// its cancellation keeps processing off without another question. At most one dialog may be open.
    /// </summary>
    /// <param name="isChanged">Whether the application got another output during the sleep.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SleepAsksAboutApplicationsOnlyAfterAChange(bool isChanged) => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId));
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        (await window.SelectionAsync()).Confirm();
        await request.WaitAsync(Timeout);
        await SleepUntilAskedAsync(window.Audio);
        if (isChanged) window.Parts.Applications.Choose(Player, HeadsetId);
        await window.UntilAsync(() => window.Resumption is not null);
        await window.Resumption!.ResumeAsync().WaitAsync(Timeout);
        if (isChanged)
        {
            (await window.SelectionAsync()).Cancel();
            await window.Audio.WaitForStateAsync(AudioProcessingState.Off);
            await PassTwoMinutesAsync(window.Audio);
        }

        Assert.Equal(isChanged ? AudioProcessingState.Off : AudioProcessingState.Running, window.Audio.Controller.Status.State);
        Assert.Equal((isChanged ? 2 : 1, 1, 1), (window.Selections, window.Resumptions, window.MaximumOpen));
        Assert.Equal(isChanged ? OnHeadset : Default, window.OutputsOf(Player));
        await window.EndAsync();
    });

    /// <summary>
    /// The list of waiting applications names the original device and the reason. Removing an entry needs a confirmation and changes no output. The dialog ends when
    /// nothing is left.
    /// </summary>
    [Fact]
    public void WaitingApplicationCanBeReviewedAndRemoved() => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId), (Browser, OutputId));
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        (await window.SelectionAsync()).Confirm();
        await request.WaitAsync(Timeout);
        foreach (ManualApplications.Process process in window.Parts.Applications.Processes.ToArray()) window.Parts.Applications.End(process);
        await window.Audio.Controller.StopAsync().WaitAsync(Timeout);

        Task dialog = window.Coordinator.ShowRecoveryAsync();
        ApplicationRecoveryPrompt prompt = window.Recovery!;
        Assert.Equal(2, prompt.Pending.Count);
        PendingApplicationRestoration player = prompt.Pending.Single(pending => pending.DisplayName == Player);
        Assert.Equal($"Original output device: {Output.Name}{Environment.NewLine}{window.English[nameof(AppResources.RecoveryNotRunning)]}", prompt.GetDetails(player));
        prompt.AskToForget(player);
        Assert.Contains(Player, prompt.ForgetQuestion);
        Assert.False(prompt.CanAct);
        prompt.Keep();
        Assert.Equal((null, 2), (prompt.ForgetQuestion, prompt.Pending.Count));

        int requests = window.Parts.Applications.Requests.Count;
        prompt.AskToForget(player);
        await prompt.ForgetAsync().WaitAsync(Timeout);
        Assert.Equal([Browser], prompt.Pending.Select(pending => pending.DisplayName));
        Assert.Equal(requests, window.Parts.Applications.Requests.Count);

        window.Add(Browser, null);
        await prompt.RetryAsync().WaitAsync(Timeout);
        await dialog.WaitAsync(Timeout);
        Assert.Equal((Default, Own), (window.OutputsOf(Player), window.OutputsOf(Browser)));
        await window.EndAsync();
    });

    /// <summary>Closing the list keeps every entry. Prevents a lost original output by a dismissed window.</summary>
    [Fact]
    public void ClosedListKeepsEveryEntry() => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId));
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(OutputId);
        (await window.SelectionAsync()).Confirm();
        await request.WaitAsync(Timeout);
        window.Parts.Applications.End(window.Parts.Applications.Processes[0]);
        await window.Audio.Controller.StopAsync().WaitAsync(Timeout);
        Task dialog = window.Coordinator.ShowRecoveryAsync();
        window.Recovery!.Close();
        await dialog.WaitAsync(Timeout);
        Assert.Single(window.Audio.Controller.Applications!.Status.Pending);
        Assert.NotNull(window.Parts.Store.Content);
        window.Add(Player, null);
        await window.Audio.Controller.Applications.RetryRestorationsAsync().WaitAsync(Timeout);
        await window.EndAsync();
    });

    /// <summary>Every text of both dialogs and every notification must be complete in every language, without an unfilled placeholder, and follow a change of the language.</summary>
    /// <param name="culture">The language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void TextsAreCompleteInEveryLanguage(string culture) => SerialContext.Run(async () =>
    {
        var window = new Window((Player, OutputId), (Chat, HeadsetId));
        Task<ApplicationConsent> request = window.Coordinator.StartAsync(HeadsetId);
        ApplicationSelectionPrompt prompt = await window.SelectionAsync();
        int changes = 0;
        prompt.PropertyChanged += (_, _) => changes++;
        window.English.SetLanguage(culture);
        Assert.Equal(culture == "en" ? 0 : 1, Math.Min(changes, 1));
        prompt.Toggle(window.Route(prompt, Player));
        List<string> texts = [prompt.Title, prompt.Output, prompt.Description, prompt.OtherDeviceHint, prompt.Explanation, prompt.Warning!, prompt.ConfirmCaption];
        prompt.Cancel();
        await request.WaitAsync(Timeout);

        ApplicationRoute route = window.Route(prompt, Player);
        var status = new ApplicationProcessingStatus([route], [Player], [], HasLostRecovery: true);
        foreach (ProcessingNoticeKind kind in Enum.GetValues<ProcessingNoticeKind>().Where(ProcessingNotice.IsDismissible))
            texts.AddRange([ApplicationMessages.GetNoticeTitle(kind, window.English), ApplicationMessages.GetNoticeDetails(kind, status, window.English)]);
        foreach (ApplicationRestorationObstacle obstacle in Enum.GetValues<ApplicationRestorationObstacle>())
        {
            var pending = new PendingApplicationRestoration(route.Identity, Player, obstacle, default, [OutputId], [Output.Name]);
            texts.AddRange([ApplicationMessages.GetReason(pending, window.English), ApplicationMessages.GetOriginal(pending, window.English), ApplicationMessages.GetRecoveryCaption([pending], window.English)]);
        }

        Assert.All(texts, text => Assert.False(string.IsNullOrWhiteSpace(text) || text.Contains('{') || text.Contains('}'), text));
        Assert.Equal(Enum.GetValues<ApplicationRestorationObstacle>().Length, Enum.GetValues<ApplicationRestorationObstacle>().Select(obstacle => ApplicationMessages.GetReason(new(route.Identity, Player, obstacle, default, [], []), window.English)).Distinct().Count());
        await window.EndAsync();
    });

    /// <summary>The coordinators of the application with windows that a test operates.</summary>
    private sealed class Window
    {
        private TaskCompletionSource<ApplicationSelectionPrompt> _shown = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Connects everything as the application does.</summary>
        /// <param name="applications">The running applications with their outputs.</param>
        public Window(params (string Name, string OutputId)[] applications)
        {
            Audio = new Fixture(applications: Parts) { Endpoints = Snapshot(1, Output, Headset) };
            Audio.Defaults.Names[HeadsetId] = Headset.Name;
            foreach ((string name, string outputId) in applications) Add(name, outputId);
            var resume = new ResumeCoordinator(Audio.Controller, new AlwaysPresentUser(), Audio, Audio.Monitor, English, Audio.Time, Audio.Log);
            Coordinator = new ApplicationCoordinator(Audio.Controller, resume, English, Audio.Log);
            resume.Start(prompt => ShowAsync(() => { Resumptions++; Resumption = prompt; }, prompt.Completion), Coordinator.ContinueAfterSleepAsync);
            Coordinator.Start(prompt => ShowAsync(() => { Selections++; _shown.TrySetResult(prompt); }, ClosesWithoutDecision ? Task.CompletedTask : prompt.Completion), prompt => ShowAsync(() => Recovery = prompt, prompt.Completion));
        }

        public ManualApplicationParts Parts { get; } = new();
        public Fixture Audio { get; }
        public ApplicationCoordinator Coordinator { get; }

        /// <summary>Gets the language, which is English at first.</summary>
        public LocalizationService English { get; } = ProcessingMessagesTests.CreateLocalization("en");

        /// <summary>Gets whether the selection disappears without a button.</summary>
        public bool ClosesWithoutDecision { get; init; }

        /// <summary>Gets the last question after a sleep.</summary>
        public ResumePrompt? Resumption { get; private set; }

        /// <summary>Gets the last list of waiting applications.</summary>
        public ApplicationRecoveryPrompt? Recovery { get; private set; }

        /// <summary>Gets how many selections were shown.</summary>
        public int Selections { get; private set; }

        /// <summary>Gets how many questions after a sleep were shown.</summary>
        public int Resumptions { get; private set; }

        /// <summary>Gets how many dialogs are open now.</summary>
        public int Open { get; private set; }

        /// <summary>Gets the highest number of dialogs that were open at the same time.</summary>
        public int MaximumOpen { get; private set; }

        /// <summary>Starts an application.</summary>
        /// <param name="name">The name.</param>
        /// <param name="outputId">Its output, or null to keep the stored one.</param>
        public void Add(string name, string? outputId)
        {
            if (outputId is not null) Parts.Applications.Choose(name, outputId);
            Parts.Applications.Start(name);
        }

        /// <summary>Gets the stored outputs of an application.</summary>
        /// <param name="name">The name.</param>
        /// <returns>Console and multimedia.</returns>
        public (string?, string?) OutputsOf(string name) => Parts.Applications.OutputsOf(name);

        /// <summary>Finds an application in the dialog.</summary>
        /// <param name="prompt">The dialog.</param>
        /// <param name="name">The name.</param>
        /// <returns>The application.</returns>
        public ApplicationRoute Route(ApplicationSelectionPrompt prompt, string name) => prompt.Selection.Groups.SelectMany(group => group.Routes).Single(route => route.DisplayName == name);

        /// <summary>Waits for the next selection.</summary>
        /// <returns>The prompt.</returns>
        public async Task<ApplicationSelectionPrompt> SelectionAsync()
        {
            ApplicationSelectionPrompt prompt = await _shown.Task.WaitAsync(Timeout);
            _shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return prompt;
        }

        /// <summary>Waits for a result of the UI thread.</summary>
        /// <param name="condition">The expected state.</param>
        public async Task UntilAsync(Func<bool> condition)
        {
            for (long started = Environment.TickCount64; !condition(); await Task.Delay(1)) Assert.True(Environment.TickCount64 - started < Timeout.TotalMilliseconds, "The condition was not reached.");
        }

        /// <summary>Closes the application and checks that all outputs are in order.</summary>
        public async Task EndAsync()
        {
            await Audio.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
            Assert.Equal(Originals, Audio.Defaults.Current);
            Assert.Null(Parts.Store.Content);
            Assert.True(MaximumOpen <= 1);
        }

        /// <summary>Counts an open dialog until it ends.</summary>
        /// <param name="onShown">Records the dialog.</param>
        /// <param name="completion">Completes when the dialog should disappear.</param>
        private async Task ShowAsync(Action onShown, Task completion)
        {
            MaximumOpen = Math.Max(MaximumOpen, ++Open);
            onShown();
            await completion;
            await Task.Delay(1); // A real dialog needs a moment to disappear.
            Open--;
        }
    }
}
