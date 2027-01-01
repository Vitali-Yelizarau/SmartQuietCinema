using Microsoft.Maui.ApplicationModel;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using static SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Tests what the main page shows about single applications and about the virtual device of Windows, with the real view model, the real controller and simulated
/// audio.
/// </summary>
[Collection(nameof(PageScenario))]
public sealed class MainPageApplicationTests
{
    private const string Player = "player", Browser = "browser";

    /// <summary>
    /// The user cancels the selection. The switch must return to off without a message, and processing must not have started. Prevents a switch that shows the
    /// opposite of the real state.
    /// </summary>
    [Fact]
    public void CanceledSelectionReturnsTheSwitch()
    {
        ManualApplicationParts parts = Create(Player);
        PageScenario.Run(async page =>
        {
            page.Applications.Start(prompt => { prompt.Cancel(); return Task.CompletedTask; }, _ => Task.CompletedTask);
            page.Model.IsProcessingEnabled = true;
            Assert.False(page.Model.CanToggleProcessing); // The switch waits for the answer.
            await page.UntilAsync(() => page.Model.CanToggleProcessing);
            Assert.False(page.Model.IsProcessingEnabled);
            Assert.Equal((AudioProcessingState.Off, false), (page.Audio.Controller.Status.State, page.Model.IsNoticeVisible));
            Assert.Empty(page.Audio.Routes);
            await page.Audio.Controller.DisposeAsync();
        }, applications: parts);
    }

    /// <summary>
    /// A new application during processing leads to one notification with a review. Closing it keeps the application as it is, and the notification does not return.
    /// </summary>
    /// <param name="isReviewed">Whether the user reviews it and cancels, instead of closing the notification.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewApplicationIsAnnounced(bool isReviewed)
    {
        ManualApplicationParts parts = Create();
        PageScenario.Run(async page =>
        {
            int dialogs = 0;
            page.Applications.Start(prompt => { dialogs++; prompt.Cancel(); return Task.CompletedTask; }, _ => Task.CompletedTask);
            page.Model.IsProcessingEnabled = true;
            await page.UntilAsync(() => page.Model.CanToggleProcessing && page.Audio.Controller.Status.State == AudioProcessingState.Running);
            await page.Audio.AdvanceUntilAsync(() => parts.Observers == 1);
            Add(parts, Browser);
            parts.RaiseSession();
            await page.Audio.AdvanceUntilAsync(() => page.Model.IsNoticeVisible);
            Assert.Equal(page.Text(nameof(AppResources.ApplicationsFoundTitle)), page.Model.NoticeTitle);
            Assert.EndsWith(Browser, page.Model.NoticeDetails);
            Assert.Equal((true, true, "Review"), (page.Model.IsNoticeDismissible, page.Model.HasNoticeAction, page.Model.NoticeActionCaption));

            (isReviewed ? page.Model.NoticeActionCommand : page.Model.DismissNoticeCommand).Execute(null);
            await page.UntilAsync(() => !page.Model.IsNoticeVisible);
            Assert.Equal(isReviewed ? 1 : 0, dialogs);
            Assert.Empty(parts.Applications.Requests);
            await page.Audio.Controller.DisposeAsync();
        }, applications: parts);
    }

    /// <summary>
    /// A selected application could not be moved. The page must name it although processing runs, and the message can be closed. Prevents a silent difference to the
    /// selection.
    /// </summary>
    [Fact]
    public void RefusedApplicationIsNamed()
    {
        ManualApplicationParts parts = Create(Player);
        parts.Applications.OnAssign = (_, _, _) => throw new UnauthorizedAccessException();
        PageScenario.Run(async page =>
        {
            page.Applications.Start(prompt => { prompt.Confirm(); return Task.CompletedTask; }, _ => Task.CompletedTask);
            page.Model.IsProcessingEnabled = true;
            await page.UntilAsync(() => page.Model.IsNoticeVisible);
            Assert.Equal(AudioProcessingState.Running, page.Audio.Controller.Status.State);
            Assert.Equal((page.Text(nameof(AppResources.ApplicationsFailedTitle)), false), (page.Model.NoticeTitle, page.Model.HasNoticeAction));
            Assert.Contains(Player, page.Model.NoticeDetails);
            page.Model.DismissNoticeCommand.Execute(null);
            await page.UntilAsync(() => !page.Model.IsNoticeVisible);
            await page.Audio.Controller.DisposeAsync();
        }, applications: parts);
    }

    /// <summary>The button for waiting applications must appear only while something waits and processing is off, and disappear after the restoration.</summary>
    [Fact]
    public void WaitingApplicationsHaveAButton()
    {
        ManualApplicationParts parts = Create(Player);
        PageScenario.Run(async page =>
        {
            int dialogs = 0;
            page.Applications.Start(prompt => { prompt.Confirm(); return Task.CompletedTask; }, prompt => { dialogs++; prompt.Close(); return Task.CompletedTask; });
            page.Model.IsProcessingEnabled = true;
            await page.UntilAsync(() => page.Model.CanToggleProcessing && page.Audio.Controller.Status.State == AudioProcessingState.Running);
            Assert.False(page.Model.IsRecoveryVisible);
            parts.Applications.End(parts.Applications.Processes[0]);
            page.Model.IsProcessingEnabled = false;
            await page.UntilAsync(() => page.Model.IsRecoveryVisible);
            Assert.EndsWith("1", page.Model.RecoveryCaption);
            Assert.False(page.Model.IsNoticeVisible);
            page.Model.ShowRecoveryCommand.Execute(null);
            Assert.Equal(1, dialogs);

            parts.Applications.Start(Player);
            await page.Audio.Controller.Applications!.RetryRestorationsAsync();
            await page.UntilAsync(() => !page.Model.IsRecoveryVisible);
            Assert.Equal((OutputId, OutputId), parts.Applications.OutputsOf(Player));
            await page.Audio.Controller.DisposeAsync();
        }, applications: parts);
    }

    /// <summary>
    /// Windows plays on the virtual device while processing is off. One neutral hint appears and can open the sound settings, but the application changes no output.
    /// A closed hint returns only after another output was selected meanwhile. Prevents nagging and any interference with other uses of VB-CABLE.
    /// </summary>
    [Fact]
    public void VirtualDefaultOutputIsOnlyMentioned() => PageScenario.Run(async page =>
    {
        Assert.False(page.Model.IsNoticeVisible);
        await SelectAsync(VirtualId);
        Assert.Equal((true, page.Text(nameof(AppResources.VirtualOutputTitle)), true), (page.Model.IsNoticeVisible, page.Model.NoticeTitle, page.Model.IsNoticeDismissible));
        int opened = Launcher.Default.Opened.Count;
        page.Model.NoticeActionCommand.Execute(null);
        Assert.Equal("ms-settings:sound", Assert.Single(Launcher.Default.Opened.Skip(opened)).ToString());

        page.Model.DismissNoticeCommand.Execute(null);
        Assert.False(page.Model.IsNoticeVisible);
        await SelectAsync(VirtualId);
        Assert.False(page.Model.IsNoticeVisible);
        await SelectAsync(OutputId);
        await SelectAsync(VirtualId);
        Assert.True(page.Model.IsNoticeVisible);
        await SelectAsync(OutputId); // The situation has ended by itself.
        Assert.False(page.Model.IsNoticeVisible);
        Assert.Empty(page.Audio.Defaults.Requests);
        await page.Audio.Controller.DisposeAsync();

        async Task SelectAsync(string outputId)
        {
            page.Audio.Endpoints = page.Audio.Endpoints with { DefaultOutputId = outputId };
            await page.Model.LoadOutputDevicesAsync();
        }
    });

    /// <summary>During processing the virtual device is the expected default output, so the hint must not appear then and not directly after it.</summary>
    [Fact]
    public void ProcessingItselfCausesNoHint() => PageScenario.Run(async page =>
    {
        page.Model.IsProcessingEnabled = true;
        await page.UntilAsync(() => page.Model.CanToggleProcessing && page.Audio.Controller.Status.State == AudioProcessingState.Running);
        page.Audio.Endpoints = page.Audio.Endpoints with { DefaultOutputId = VirtualId };
        await page.Model.LoadOutputDevicesAsync();
        Assert.False(page.Model.IsNoticeVisible);
        page.Audio.Endpoints = page.Audio.Endpoints with { DefaultOutputId = OutputId };
        page.Model.IsProcessingEnabled = false;
        await page.UntilAsync(() => page.Model.CanToggleProcessing && page.Audio.Controller.Status.State == AudioProcessingState.Off);
        await page.Model.LoadOutputDevicesAsync();
        Assert.False(page.Model.IsNoticeVisible);
        await page.Audio.Controller.DisposeAsync();
    });

    /// <summary>Creates applications that are assigned to the output of processing.</summary>
    /// <param name="names">The applications.</param>
    /// <returns>The simulated parts.</returns>
    private static ManualApplicationParts Create(params string[] names)
    {
        var parts = new ManualApplicationParts();
        foreach (string name in names) Add(parts, name);
        return parts;
    }

    /// <summary>Starts an application with its own output.</summary>
    /// <param name="parts">The simulated parts.</param>
    /// <param name="name">The name.</param>
    private static void Add(ManualApplicationParts parts, string name)
    {
        parts.Applications.Choose(name, OutputId);
        parts.Applications.Start(name);
    }
}
