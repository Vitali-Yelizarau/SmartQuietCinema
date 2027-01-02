using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Maui.ViewModels;
using SmartQuietCinema.Maui.WinUI.SingleInstance;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the notification about VB-CABLE, its buttons and the dialog before an installation with the real view model and simulated operations.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
[Collection(nameof(PageScenario))]
public sealed class VbCableInterfaceTests
{
    private static readonly VbCableInventory Missing = new() { Devices = [], Endpoints = [], Packages = [], AreAudioServicesRunning = true, IsSystemRestartPending = false };

    /// <summary>Gets an installation whose device is disabled, so it has no endpoints.</summary>
    private static VbCableInventory Disabled => SimulatedCable.Healthy with { Devices = [SimulatedCable.Healthy.Devices[0] with { ProblemCode = 22 }], Endpoints = [] };

    /// <summary>A disabled device must be enabled with one click, and the message must end with the readiness for processing.</summary>
    [Fact]
    public void DisabledDeviceHasOneButton() => Run(Disabled, async page =>
    {
        MainPageViewModel model = page.Model;
        Assert.Equal((page.Text(nameof(AppResources.VbCableDeviceDisabledTitle)), page.Text(nameof(AppResources.VbCableEnableDevice)), true, true), (model.NoticeTitle, model.NoticeActionCaption, model.CanCloseNotice, model.CanCheckVbCable));
        page.Helper.Report = new(new(VbCableHelperOutcome.Completed));
        page.Helper.OnRun = () => Repair(page);
        model.NoticeActionCommand.Execute(null);
        await page.UntilAsync(() => model.NoticeTitle == page.Text(nameof(AppResources.VbCableReadyTitle)));
        Assert.Equal(VbCableHelperCommand.Enable, Assert.Single(page.Helper.Requests).Command);
        Assert.Equal((false, ProcessingNoticeTone.Action), (model.HasNoticeAction, model.NoticeTone));
        model.DismissNoticeCommand.Execute(null);
        Assert.False(model.IsNoticeVisible);
        Assert.True(model.CanToggleProcessing);
    });

    /// <summary>A declined permission must be explained as harmless and offer the same action again, without an automatic repetition.</summary>
    [Fact]
    public void DeclinedPermissionCanBeRepeated() => Run(Disabled, async page =>
    {
        page.Model.NoticeActionCommand.Execute(null);
        await page.UntilAsync(() => page.Model.NoticeTitle == page.Text(nameof(AppResources.VbCableUnchangedTitle)));
        await page.Model.LoadOutputDevicesAsync();
        Assert.Equal((page.Text(nameof(AppResources.VbCableDeclined)), page.Text(nameof(AppResources.VbCableEnableDevice))), (page.Model.NoticeDetails, page.Model.NoticeActionCaption));
        Assert.Single(page.Helper.Requests);
    });

    /// <summary>The installation must start only after the dialog, with the package that the user saw, and a canceled dialog must change nothing.</summary>
    [Fact]
    public void InstallationNeedsTheDialog() => Run(Missing, async page =>
    {
        List<VbCableInstallPrompt> prompts = [];
        page.VbCable.Start(async prompt =>
        {
            prompts.Add(prompt);
            await prompt.SearchAsync();
            if (prompts.Count == 1) prompt.Cancel();
            await prompt.Completion;
        });
        Assert.Equal(page.Text(nameof(AppResources.VbCableInstall)), page.Model.NoticeActionCaption);
        await page.VbCable.RunAsync(VbCableNoticeAction.Install);
        Assert.Equal((page.Text(nameof(AppResources.VbCableOpenPage)), page.Text(nameof(AppResources.VbCableInstallDownload))), (prompts[0].Caption, prompts[0].Instruction));
        Assert.Empty(page.Helper.Requests);

        page.Packages.Package = new(@"C:\package.zip", "license");
        page.Helper.Report = new(new(VbCableHelperOutcome.SetupEnded));
        page.Helper.OnRun = () => Repair(page);
        Task installation = page.VbCable.RunAsync(VbCableNoticeAction.Install);
        await page.UntilAsync(() => prompts.Count == 2 && prompts[1].Package is not null);
        Assert.Empty(page.Helper.Requests);
        Assert.Equal(page.Text(nameof(AppResources.VbCableInstall)), prompts[1].Caption);
        prompts[1].Accept();
        await installation;
        Assert.Equal(new(VbCableHelperCommand.Install, @"C:\package.zip"), Assert.Single(page.Helper.Requests));
        await page.Model.LoadOutputDevicesAsync();
        await page.UntilAsync(() => page.Model.NoticeActionCaption == page.Text(nameof(AppResources.VbCableRestartWindows)));
        Assert.Equal(0, page.Tools.Restarts); // Never without a click.
        await page.VbCable.RunAsync(VbCableNoticeAction.RestartWindows);
        Assert.Equal(1, page.Tools.Restarts);
    });

    /// <summary>A driver package without a device can be a deliberate removal. It must be mentioned only after the user has tried to start processing.</summary>
    [Fact]
    public void RemovedCableIsOnlyOfferedOnRequest() => Run(Missing with { Packages = SimulatedCable.Healthy.Packages }, async page =>
    {
        Assert.Equal(VbCableState.PackageWithoutDevice, page.VbCable.Status.Diagnosis!.State);
        Assert.False(page.Model.IsNoticeVisible);
        page.Model.IsProcessingEnabled = true;
        await page.UntilAsync(() => page.Model.NoticeActionCaption == page.Text(nameof(AppResources.VbCableInstall)));
        Assert.Empty(page.Helper.Requests);
    });

    /// <summary>A closed message must stay closed while nothing changes, and return with another state.</summary>
    [Fact]
    public void ClosedProblemReturnsWithAnotherState() => Run(Missing, async page =>
    {
        page.Model.DismissNoticeCommand.Execute(null);
        await page.Model.LoadOutputDevicesAsync();
        Assert.False(page.Model.IsNoticeVisible);
        page.Cable.Inventory = Disabled;
        await page.Model.LoadOutputDevicesAsync();
        await page.UntilAsync(() => page.Model.NoticeTitle == page.Text(nameof(AppResources.VbCableDeviceDisabledTitle)) && page.Model.IsNoticeVisible);
    });

    /// <summary>A setup that runs already must disable the processing switch and explain it with a message that cannot be closed.</summary>
    [Fact]
    public void RunningSetupDisablesProcessing() => PageScenario.Run(async page =>
    {
        page.Helper.IsRunning = true;
        await page.Model.LoadOutputDevicesAsync();
        await page.UntilAsync(() => page.Model.NoticeTitle == page.Text(nameof(AppResources.VbCableStillRunningTitle)));
        Assert.Equal((false, false, page.Text(nameof(AppResources.VbCableCheckAgain))), (page.Model.CanToggleProcessing, page.Model.CanCloseNotice, page.Model.NoticeActionCaption));
        page.Helper.IsRunning = false;
        page.Model.NoticeActionCommand.Execute(null);
        await page.UntilAsync(() => page.Model.CanToggleProcessing && !page.Model.IsNoticeVisible);
    });

    /// <summary>A working VB-CABLE with disabled optional endpoints must never cause a message.</summary>
    [Fact]
    public void OptionalEndpointsAreNotMentioned() => PageScenario.Run(async page =>
    {
        page.Cable.Inventory = SimulatedCable.Healthy with { Endpoints = [SimulatedCable.Healthy.Endpoints[0], .. SimulatedCable.Healthy.Endpoints.Skip(1).Select(endpoint => endpoint with { State = VbCableEndpointState.Disabled })] };
        await page.VbCable.RunAsync(VbCableNoticeAction.CheckAgain);
        await page.Model.LoadOutputDevicesAsync();
        Assert.Equal((VbCableState.Usable, false), (page.VbCable.Status.Diagnosis!.State, page.Model.IsNoticeVisible));
    });

    /// <summary>
    /// Every possible result must have a title, an explanation and a caption for its button, and every failure without a repetition must offer something else than the same
    /// failing button. Prevents an empty notification.
    /// </summary>
    /// <param name="operation">The operation.</param>
    [Theory]
    [InlineData(VbCableOperation.Install)]
    [InlineData(VbCableOperation.EnableDevice)]
    [InlineData(VbCableOperation.EnableEndpoints)]
    public void EveryOutcomeIsExplained(VbCableOperation operation)
    {
        foreach (VbCableActionOutcome outcome in Enum.GetValues<VbCableActionOutcome>())
        {
            VbCableNotice notice = VbCableMessages.Select(new(VbCablePhase.Idle, null, operation, outcome), isDeviceMissing: true, isRequested: false)!;
            Assert.All([notice.Title, .. notice.Details], key => Assert.NotNull(AppResources.ResourceManager.GetString(key)));
            Assert.Equal(outcome is VbCableActionOutcome.Succeeded or VbCableActionOutcome.NotNeeded, notice.Action == VbCableNoticeAction.None);
            if (outcome is VbCableActionOutcome.Unprotected or VbCableActionOutcome.HelperMissing) Assert.Contains(notice.Action, new[] { VbCableNoticeAction.OpenManufacturerPage, VbCableNoticeAction.OpenDeviceManager, VbCableNoticeAction.OpenSoundSettings });
            VbCableNotice moved = VbCableMessages.Select(new(VbCablePhase.Idle, null, operation, outcome) { MovedRoles = [AudioDefaultRole.PlaybackConsole] }, isDeviceMissing: false, isRequested: false)!;
            Assert.Equal((VbCableNoticeAction.RestoreAudio, notice.Title, 2), (moved.Action, moved.Title, moved.Details.Length));
        }
    }

    /// <summary>A running operation must have no button at all, so it cannot be started twice or hidden.</summary>
    /// <param name="phase">The phase.</param>
    [Theory]
    [InlineData(VbCablePhase.Checking)]
    [InlineData(VbCablePhase.WaitingForPermission)]
    [InlineData(VbCablePhase.Working)]
    [InlineData(VbCablePhase.Verifying)]
    public void ProgressHasNoButtons(VbCablePhase phase)
    {
        VbCableNotice notice = VbCableMessages.Select(new(phase, null, VbCableOperation.Install, VbCableActionOutcome.Failed), isDeviceMissing: true, isRequested: true)!;
        Assert.Equal((VbCableNoticeAction.None, false, false), (notice.Action, notice.CanClose, notice.CanCheck));
    }

    /// <summary>The installer must be able to ask for the end with the name that its script contains, and every request must arrive once.</summary>
    [Fact]
    public async Task InstallerCanAskToClose()
    {
        string name = $"SmartQuietCinema.Tests.{Guid.NewGuid():N}";
        using var request = new CloseRequest(name);
        int calls = 0;
        request.Start(() => Interlocked.Increment(ref calls));
        using (EventWaitHandle installer = EventWaitHandle.OpenExisting($@"Local\{name}.Close")) installer.Set();
        for (int i = 0; i < 200 && Volatile.Read(ref calls) == 0; i++) await Task.Delay(10);
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    /// <summary>Runs a scenario without a usable virtual device and waits for its diagnosis.</summary>
    /// <param name="inventory">The simulated installation.</param>
    /// <param name="scenario">The scenario.</param>
    private static void Run(VbCableInventory inventory, Func<PageScenario, Task> scenario) => PageScenario.Run(async page =>
    {
        page.Cable.Inventory = inventory with { Architecture = System.Runtime.InteropServices.Architecture.X64 };
        page.Audio.Endpoints = AudioProcessingFixture.Snapshot(0, AudioProcessingFixture.Output);
        await page.Model.LoadOutputDevicesAsync();
        await page.UntilAsync(() => page.VbCable.Status.Diagnosis is not null);
        await Task.Yield();
        await scenario(page);
    });

    /// <summary>Lets a working VB-CABLE appear in both simulations.</summary>
    /// <param name="page">The page.</param>
    private static void Repair(PageScenario page) => (page.Cable.Inventory, page.Audio.Endpoints) = (SimulatedCable.Healthy, AudioProcessingFixture.Snapshot(1, AudioProcessingFixture.Output));
}
