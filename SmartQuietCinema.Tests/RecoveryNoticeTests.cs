using System.Globalization;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using static SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks the notification about an incomplete recovery with the real page model and coordinator: the button that opens the applications, and when the notification and the button at
/// the bottom of the window disappear.
/// </summary>
[Collection(nameof(PageScenario))]
public sealed class RecoveryNoticeTests
{
    private const string Player = "player", Browser = "browser";
    private static readonly TimeSpan Timeout = AudioProcessingFixture.Timeout;
    private static readonly PreviousSession Interrupted = new(PreviousSessionEnd.ProcessEnded, DateTimeOffset.UnixEpoch);

    /// <summary>Gets the culture codes of all supported languages.</summary>
    public static TheoryData<string> Cultures => LogMessagesTests.Cultures;

    /// <summary>
    /// Several quick clicks must open one dialog. Closing it changes nothing, and the button at the bottom opens it again. Prevents two dialogs, which WinUI does not allow, and a closed
    /// dialog that counts as a decision.
    /// </summary>
    [Fact]
    public void QuickClicksOpenOneDialog() => Run([Player], async (page, parts) =>
    {
        int dialogs = 0;
        ApplicationRecoveryPrompt? open = null;
        page.Applications.Start(_ => Task.CompletedTask, prompt => { dialogs++; open = prompt; return prompt.Completion; });
        Assert.Equal((true, true), (page.Model.HasNoticeAction, page.Model.IsNoticeDismissible));

        for (int i = 0; i < 3; i++) page.Model.NoticeActionCommand.Execute(null);
        page.Model.ShowRecoveryCommand.Execute(null);
        Assert.Equal(1, dialogs);
        open!.Close();
        await Task.Yield();

        string stored = parts.Store.Content!;
        AssertWaiting(page);
        await page.UntilAsync(() => { page.Model.ShowRecoveryCommand.Execute(null); return dialogs == 2; });
        open.Close();
        Assert.Equal(stored, parts.Store.Content);
        Assert.Empty(parts.Applications.Requests);
    });

    /// <summary>Closing the notification must keep the waiting application and its button at the bottom. Prevents a recovery that is lost by closing a message.</summary>
    [Fact]
    public void ClosedNoticeKeepsTheRecovery() => Run([Player], async (page, parts) =>
    {
        int dialogs = 0;
        page.Applications.Start(_ => Task.CompletedTask, prompt => { dialogs++; prompt.Close(); return Task.CompletedTask; });
        page.Model.DismissNoticeCommand.Execute(null);
        await page.UntilAsync(() => !page.Model.IsNoticeVisible);

        Assert.True(page.Model.IsRecoveryVisible);
        Assert.NotNull(parts.Store.Content);
        page.Model.ShowRecoveryCommand.Execute(null);
        Assert.Equal(1, dialogs);
        Assert.False(page.Model.IsNoticeVisible);
    });

    /// <summary>A complete restoration from the dialog must remove the notification and the button, and be recorded once.</summary>
    [Fact]
    public void RestorationRemovesTheNotice() => Run([Player], async (page, parts) =>
    {
        page.Applications.Start(_ => Task.CompletedTask, prompt => prompt.RestoreAsync(Assert.Single(prompt.Pending)));
        page.Model.NoticeActionCommand.Execute(null);
        await page.UntilAsync(() => !page.Model.IsNoticeVisible && !page.Model.IsRecoveryVisible);

        Assert.Equal((OutputId, OutputId), parts.Applications.OutputsOf(Player));
        Assert.Single(page.Audio.Log.Find(LogEvents.RecoveryFinished));
        Assert.Null(parts.Store.Content);
    });

    /// <summary>
    /// After the restoration of one of two applications, the notification must stay with the remaining number and its button. Giving up the other one removes both, without a success.
    /// </summary>
    [Fact]
    public void PartialRestorationKeepsTheNotice() => Run([Player, Browser], async (page, parts) =>
    {
        page.Applications.Start(_ => Task.CompletedTask, prompt => prompt.RestoreAsync(prompt.Pending.Single(pending => pending.DisplayName == Player)));
        page.Model.NoticeActionCommand.Execute(null);
        await page.UntilAsync(() => page.Model.RecoveryCaption.EndsWith('1'));
        AssertWaiting(page);
        Assert.Contains(page.Model.RecoveryCaption, page.Model.NoticeDetails);

        page.Applications.Start(_ => Task.CompletedTask, prompt => { prompt.AskToForget(Assert.Single(prompt.Pending)); return prompt.ForgetAsync(); });
        await page.UntilAsync(() => { page.Model.NoticeActionCommand.Execute(null); return !page.Model.IsNoticeVisible && !page.Model.IsRecoveryVisible; });
        Assert.Empty(page.Audio.Log.Find(LogEvents.RecoveryFinished));
        Assert.Single(page.Audio.Log.Find(LogEvents.RecoveryEnded));
        Assert.Equal((null, null), parts.Applications.OutputsOf(Browser));
    });

    /// <summary>An incomplete recovery that only concerns Windows must not offer the dialog about applications, because it would be empty.</summary>
    [Fact]
    public void WindowsAloneHasNoAction() => new UserInterfaceThread().Run(async () =>
    {
        var crashed = new AudioProcessingFixture();
        Assert.True(await crashed.Controller.StartAsync(OutputId).WaitAsync(Timeout));
        crashed.Defaults.Disconnected.Add(OutputId);
        var page = new PageScenario(isDiagnosticMode: false, previous: Interrupted, audio: new(crashed.Defaults, new(crashed.Store.Content)) { Endpoints = Snapshot(1, PageScenario.Second) });
        await page.Model.LoadOutputDevicesAsync();
        Assert.Equal(ProcessingNoticeKind.SessionRecoveryIncomplete, page.Model.NoticeKind);
        Assert.Equal((true, false, false), (page.Model.IsNoticeDismissible, page.Model.HasNoticeAction, page.Model.IsRecoveryVisible));
        page.Model.NoticeActionCommand.Execute(null);
        await page.Audio.Controller.DisposeAsync();
    });

    /// <summary>A complete recovery at the start must only offer to close its notification.</summary>
    [Fact]
    public void CompleteRecoveryHasNoAction() => new UserInterfaceThread().Run(async () =>
    {
        var crashed = new AudioProcessingFixture();
        Assert.True(await crashed.Controller.StartAsync(OutputId).WaitAsync(Timeout));
        var page = new PageScenario(isDiagnosticMode: false, previous: Interrupted, audio: new(crashed.Defaults, new(crashed.Store.Content)));
        await page.Model.LoadOutputDevicesAsync();
        Assert.Equal((ProcessingNoticeKind.SessionRecovered, true, false), (page.Model.NoticeKind, page.Model.IsNoticeDismissible, page.Model.HasNoticeAction));
        await page.Audio.Controller.DisposeAsync();
    });

    /// <summary>The caption must exist in every language and follow a change of the language. The approved texts must not change.</summary>
    /// <param name="culture">The language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void CaptionIsLocalized(string culture) => Run([Player], (page, _) =>
    {
        string english = page.Model.NoticeActionCaption;
        page.Model.ChangeLanguageCommand.Execute(culture);
        string caption = page.Model.NoticeActionCaption;
        Assert.Equal(AppResources.ResourceManager.GetResourceSet(culture == "en" ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)!.GetString(nameof(AppResources.SessionRecoveryReview)), caption);
        if (culture != "en") Assert.NotEqual(english, caption);
        if (culture is "en" or "ru" or "be" or "be-Latn") Assert.Equal(culture switch { "en" => "Review applications", "ru" => "Просмотреть приложения", "be" => "Праглядзець праграмы", _ => "Prahliadzieć prahramy" }, caption);
        return Task.CompletedTask;
    });

    /// <summary>Another attempt must only be offered for reasons that can disappear without a decision of the user. Prevents a button that cannot do anything, and a missing one.</summary>
    /// <param name="obstacle">The reason.</param>
    /// <param name="canRetry">Whether another attempt can help.</param>
    [Theory]
    [InlineData(ApplicationRestorationObstacle.NotRunning, true)]
    [InlineData(ApplicationRestorationObstacle.NotAnswering, true)]
    [InlineData(ApplicationRestorationObstacle.OutputUnavailable, true)]
    [InlineData(ApplicationRestorationObstacle.Failed, true)]
    [InlineData(ApplicationRestorationObstacle.IdentityUncertain, false)]
    [InlineData(ApplicationRestorationObstacle.OwnershipUncertain, false)]
    [InlineData(ApplicationRestorationObstacle.IdentityReplaced, false)]
    public void OnlyWaitingReasonsCanBeRetried(ApplicationRestorationObstacle obstacle, bool canRetry)
        => Assert.Equal(canRetry, new PendingApplicationRestoration(null!, Player, obstacle, default, [OutputId], [], null).CanRetry);

    /// <summary>
    /// Every application needs a decision, so the dialog must not offer another attempt. Restoring one must not bring it back, and nothing may be restored without the order. Prevents the
    /// useless button of package v14.1.
    /// </summary>
    [Fact]
    public void DecisionsOfferNoRetry() => Run([Player, Browser], async (page, parts) =>
    {
        using ApplicationRecoveryPrompt prompt = page.CreateRecoveryPrompt();
        Assert.Equal((2, false, true), (prompt.Pending.Count, prompt.CanRetry, prompt.CanAct));
        Assert.Empty(parts.Applications.Requests);
        await prompt.RestoreAsync(prompt.Pending[0]);
        Assert.Equal((1, false, true), (prompt.Pending.Count, prompt.CanRetry, prompt.CanAct));
    });

    /// <summary>
    /// One application needs a decision, and the other one only has to run. The attempt must be offered, disappear when the other application runs and needs a decision too, and return
    /// when it is closed again. Prevents a button that does not follow the situation, and an application that is restored without its decision.
    /// </summary>
    [Fact]
    public void RetryFollowsTheSituation() => Run([Player, Browser], async (page, parts) =>
    {
        using ApplicationRecoveryPrompt prompt = page.CreateRecoveryPrompt();
        Assert.Equal((true, 1), (prompt.CanRetry, prompt.Pending.Count(pending => pending.CanRetry)));
        int changes = 0;
        prompt.PropertyChanged += (_, _) => changes++;

        parts.Applications.Start(Browser);
        await prompt.RetryAsync();
        Assert.Equal((2, false), (prompt.Pending.Count, prompt.CanRetry));
        Assert.True(changes > 0);
        Assert.Empty(parts.Applications.Requests);

        parts.Applications.End(parts.Applications.Processes[^1]);
        await page.Audio.Controller.Applications!.RetryRestorationsAsync();
        await page.UntilAsync(() => prompt.CanRetry);
        Assert.Equal(2, prompt.Pending.Count);
        prompt.AskToForget(prompt.Pending.Single(pending => pending.CanRetry));
        await prompt.ForgetAsync();
        Assert.Equal((1, false), (prompt.Pending.Count, prompt.CanRetry));
    }, closed: [Browser]);

    /// <summary>An application that only has to run must offer another attempt. The button must exist although no decision is possible yet.</summary>
    [Fact]
    public void WaitingApplicationOffersRetry() => Run([Player], (page, _) =>
    {
        using ApplicationRecoveryPrompt prompt = page.CreateRecoveryPrompt();
        PendingApplicationRestoration pending = Assert.Single(prompt.Pending);
        Assert.Equal((ApplicationRestorationObstacle.NotRunning, true, false), (pending.Obstacle, prompt.CanRetry, pending.CanRestoreAfterReview));
        return Task.CompletedTask;
    }, closed: [Player]);

    /// <summary>Checks that the notification and the button at the bottom both offer the waiting applications.</summary>
    /// <param name="page">The page.</param>
    private static void AssertWaiting(PageScenario page) => Assert.Equal((ProcessingNoticeKind.SessionRecoveryIncomplete, true, true), (page.Model.NoticeKind, page.Model.HasNoticeAction, page.Model.IsRecoveryVisible));

    /// <summary>Loads the page of the start after an interruption that left redirected applications behind.</summary>
    /// <param name="names">The applications. They wait for a decision of the user.</param>
    /// <param name="scenario">The checks.</param>
    /// <param name="closed">The applications that do not run at the start, so they only wait.</param>
    private static void Run(string[] names, Func<PageScenario, ManualApplicationParts, Task> scenario, string[]? closed = null) => new UserInterfaceThread().Run(async () =>
    {
        var parts = new ManualApplicationParts();
        foreach (string name in names)
        {
            parts.Applications.Choose(name, OutputId);
            parts.Applications.Start(name);
        }

        var crashed = new AudioProcessingFixture(applications: parts);
        ApplicationRouteSelection selection = (await crashed.Controller.Applications!.SurveyAsync(OutputId).WaitAsync(Timeout))!.CreateSelection();
        foreach (ApplicationRoute route in selection.Groups.SelectMany(group => group.Routes).ToArray()) selection.Select(route, true);
        Assert.True(await crashed.Controller.StartAsync(OutputId, selection.Confirm()).WaitAsync(Timeout));

        var next = new ManualApplicationParts { Store = new MemoryRecoveryStore(parts.Store.Content) };
        foreach (string name in names.Except(closed ?? [])) next.Applications.Start(name);
        var page = new PageScenario(isDiagnosticMode: false, previous: Interrupted, audio: new(crashed.Defaults, new(crashed.Store.Content), next) { Endpoints = crashed.Endpoints });
        await page.Model.LoadOutputDevicesAsync();
        Assert.Equal(names.Length, page.Audio.Controller.Applications!.Status.Pending.Count);
        await scenario(page, next);
        await page.Audio.Controller.DisposeAsync();
    });
}
