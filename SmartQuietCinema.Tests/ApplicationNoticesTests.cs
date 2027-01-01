using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.ApplicationRoutingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>Exercises when the notification about new applications and the hint about the virtual default output appear.</summary>
public sealed class ApplicationNoticesTests
{
    private static readonly ApplicationRoute First = Route("first"), Second = Route("second"), Offered = Route("offered");
    private static readonly AudioProcessingStatus Off = new(AudioProcessingState.Off), Running = new(AudioProcessingState.Running);

    /// <summary>New applications share one notification, and the same situation changes nothing. Prevents several windows and a window that is rebuilt constantly.</summary>
    [Fact]
    public void NewApplicationsShareOneNotification()
    {
        ApplicationNotices notices = Begin();

        Assert.True(notices.Update([First], isFullscreen: false));
        Assert.False(notices.Update([First], isFullscreen: false));
        Assert.True(notices.Update([First, Second], isFullscreen: false));
        Assert.Equal([First, Second], notices.Current);
    }

    /// <summary>Applications from the dialog and closed notifications are not repeated in the same session, but in the next one. Prevents nagging and a remembered exclusion.</summary>
    [Fact]
    public void DecidedApplicationsAreNotNamedAgainInTheSession()
    {
        ApplicationNotices notices = Begin();
        Assert.False(notices.Update([Offered], isFullscreen: false));
        notices.Update([First], isFullscreen: false);
        notices.Acknowledge();

        Assert.Empty(notices.Current);
        Assert.False(notices.Update([First], isFullscreen: false));
        Assert.True(notices.Update([First, Second], isFullscreen: false));
        Assert.Equal([Second], notices.Current);

        notices.Begin([]);
        notices.Update([First], isFullscreen: false);
        Assert.Equal([First], notices.Current);
    }

    /// <summary>
    /// During fullscreen nothing is shown and nothing counts as seen. Afterwards only the applications appear that are still relevant. Prevents a window over a
    /// film, a lost notification and an obsolete one.
    /// </summary>
    [Fact]
    public void FullscreenDefersTheNotification()
    {
        ApplicationNotices notices = Begin();
        Assert.False(notices.Update([First, Second], isFullscreen: true));
        notices.Acknowledge();

        Assert.True(notices.Update([Second], isFullscreen: false));
        Assert.Equal([Second], notices.Current);
        Assert.True(notices.Update([Second], isFullscreen: true));
        Assert.Empty(notices.Current);
    }

    /// <summary>
    /// The redirection moves an application to the virtual endpoint, where Windows creates a new session and keeps the old one. A restart with another process adds a
    /// further one. None of this is a new application, also when the user takes back the output. Prevents a notification that SmartQuietCinema causes itself.
    /// </summary>
    [Fact]
    public async Task OwnRedirectionCausesNoNotification()
    {
        using var fixture = new ApplicationRoutingFixture();
        fixture.Applications.Start("player");
        fixture.Applications.Choose("player", SpeakerId);
        IReadOnlyList<ApplicationRoute> offered = fixture.Survey().Routes;
        var notices = new ApplicationNotices();
        notices.Begin(offered);

        await fixture.Routing.RedirectAsync(offered, null, CancellationToken.None);
        fixture.Applications.Processes[0].Sessions = [new(SpeakerId, IsActive: false), new(VirtualId, IsActive: true)];
        Assert.False(notices.Update(fixture.Survey().Routes, isFullscreen: false));

        fixture.Applications.End(fixture.Applications.Processes[0]);
        fixture.Applications.Start("player");
        Assert.False(notices.Update(fixture.Survey().Routes, isFullscreen: false));

        fixture.Applications.Choose("player", HeadsetId);
        Assert.Single(fixture.Survey().Routes);
        Assert.False(notices.Update(fixture.Survey().Routes, isFullscreen: false));
        Assert.Empty(notices.Current);
    }

    /// <summary>A notification disappears when its application ends or when processing ends, and nothing appears while processing is off.</summary>
    [Fact]
    public void ObsoleteNotificationIsWithdrawn()
    {
        ApplicationNotices notices = Begin();
        notices.Update([First], isFullscreen: false);
        Assert.True(notices.Update([], isFullscreen: false));
        notices.Update([First], isFullscreen: false);
        notices.End();

        Assert.Empty(notices.Current);
        Assert.False(notices.Update([First], isFullscreen: false));
    }

    /// <summary>
    /// The hint appears once, also for somebody who uses the virtual device on purpose and starts processing several times, and again only after another
    /// output was the default. Prevents repeated warnings.
    /// </summary>
    [Fact]
    public void VirtualOutputIsPointedOutOnce()
    {
        var reminder = new VirtualOutputReminder();
        Assert.True(reminder.Update(Off, isVirtualDefault: true));
        Assert.False(reminder.Update(Off, isVirtualDefault: true));
        Assert.False(reminder.Update(Running, isVirtualDefault: true));
        Assert.False(reminder.Update(Running, isVirtualDefault: false));
        Assert.False(reminder.Update(Off, isVirtualDefault: true));
        Assert.False(reminder.Update(Off, isVirtualDefault: false));
        Assert.True(reminder.Update(Off, isVirtualDefault: true));
    }

    /// <summary>In every state other than Off the virtual output is expected or just changing. Prevents a hint during the start, the end, a lost output and a sleep.</summary>
    [Fact]
    public void VirtualOutputIsExpectedWhileProcessingIsNotOff()
    {
        var reminder = new VirtualOutputReminder();
        foreach (AudioProcessingState state in Enum.GetValues<AudioProcessingState>().Where(state => state != AudioProcessingState.Off)) Assert.False(reminder.Update(new(state), isVirtualDefault: true), state.ToString());
        Assert.True(reminder.Update(Off, isVirtualDefault: true));
    }

    /// <summary>A waiting restoration and a failure already have a message about the silence, and no second one follows when they end. Prevents duplicate messages.</summary>
    [Fact]
    public void ExistingMessageReplacesTheHint()
    {
        foreach (AudioProcessingStatus explained in new[] { Off with { Restoration = new(["Speakers"]) }, Off with { Failure = AudioProcessingFailure.VirtualStillDefault } })
        {
            var reminder = new VirtualOutputReminder();
            Assert.False(reminder.Update(explained, isVirtualDefault: true));
            Assert.False(reminder.Update(Off, isVirtualDefault: true));
        }
    }

    /// <summary>Starts a session whose dialog listed one application.</summary>
    private static ApplicationNotices Begin()
    {
        var notices = new ApplicationNotices();
        notices.Begin([Offered]);
        return notices;
    }

    /// <summary>Creates an application that bypasses processing.</summary>
    private static ApplicationRoute Route(string name) => new(ManualApplications.Identity(name), new("stamp-1"), name, SpeakerId, SpeakerId);
}
