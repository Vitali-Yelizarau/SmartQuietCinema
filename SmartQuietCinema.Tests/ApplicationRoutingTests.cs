using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.ApplicationRoutingFixture;
using Fixture = SmartQuietCinema.Tests.ApplicationRoutingFixture;
using Obstacle = SmartQuietCinema.Core.Routing.ApplicationRestorationObstacle;
using Outcome = SmartQuietCinema.Core.Routing.ApplicationRouteOutcome;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises the temporary outputs of applications and their restoration with simulated applications. The rules apply to both temporary outputs under
/// investigation: null is the default output of the system, and the virtual endpoint is an explicit assignment.
/// </summary>
public sealed class ApplicationRoutingTests
{
    private const string Player = "player", Browser = "browser";
    private static readonly (string?, string?) Original = (SpeakerId, SpeakerId);

    /// <summary>A normal stop returns both roles, removes the stored paths, closes every process and ends the ownership. Prevents a permanently changed application.</summary>
    /// <param name="temporaryId">The temporary output.</param>
    [Theory]
    [InlineData(null)]
    [InlineData(VirtualId)]
    public async Task StopRestoresTheOriginalOutputs(string? temporaryId)
    {
        using var fixture = new Fixture();
        Assert.Equal([Outcome.Redirected, Outcome.Redirected], await fixture.RedirectAsync(temporaryId, Player, Browser));
        Assert.Equal((temporaryId, temporaryId), fixture.Applications.OutputsOf(Player));
        Assert.True(fixture.Store.IsOwned);

        await fixture.Routing.RestoreAsync();

        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        Assert.Equal(Original, fixture.Applications.OutputsOf(Browser));
        Assert.Empty(fixture.Routing.Pending);
        AssertReleased(fixture);
    }

    /// <summary>An empty selection touches neither an application nor the storage. Prevents that ordinary processing depends on this function.</summary>
    [Fact]
    public async Task EmptySelectionChangesNothing()
    {
        using var fixture = new Fixture { Store = { AcquireException = new IOException() } };

        Assert.Empty(await fixture.Routing.RedirectAsync([], null, CancellationToken.None));
        await fixture.Routing.RestoreAsync();

        Assert.Empty(fixture.Log.Entries);
        Assert.Empty(fixture.Applications.Requests);
    }

    /// <summary>The recovery text must contain the complete original before the first change. Prevents a lost setting after a crash at the worst moment.</summary>
    [Fact]
    public async Task StateIsStoredBeforeTheFirstChange()
    {
        using var fixture = new Fixture();
        string? storedAtFirstChange = null;
        fixture.Applications.OnAssign = (_, _, _) => { storedAtFirstChange ??= fixture.Store.Content ?? "nothing"; return true; };
        await fixture.RedirectAsync(null, Player);

        ApplicationRecoveryEntry entry = Assert.Single(ApplicationRoutingState.Parse(storedAtFirstChange!).Entries);

        Assert.Equal(new ApplicationRoleRecovery(SpeakerId, null), entry.Console);
        Assert.Equal(new ApplicationRoleRecovery(SpeakerId, null), entry.Multimedia);
    }

    /// <summary>Without stored recovery information nothing is changed: the storage fails, or another instance owns it. Prevents a change that nobody could undo.</summary>
    /// <param name="isOwnedElsewhere">Whether another instance owns the state.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnrecoverableApplicationIsNotChanged(bool isOwnedElsewhere)
    {
        using var fixture = new Fixture();
        using IDisposable? other = isOwnedElsewhere ? fixture.Store.TryAcquire() : null;
        if (!isOwnedElsewhere) fixture.Store.WriteException = new IOException("disk full");

        Assert.Equal([Outcome.NotRecoverable], await fixture.RedirectAsync(null, Player));
        await fixture.Routing.RestoreAsync();

        Assert.Empty(fixture.Applications.Requests);
        Assert.Equal(0, fixture.Applications.OpenHandles);
    }

    /// <summary>Between the dialog and the change the user can choose another output, close or replace the application, or the query can fail. All of these are left alone.</summary>
    [Fact]
    public async Task ApplicationThatChangedAfterTheDialogIsLeftAlone()
    {
        using var fixture = new Fixture();
        foreach (string name in new[] { "changed", "default", "unreadable", "closed", "replaced", "fine" }) { fixture.Applications.Start(name); fixture.Applications.Choose(name, SpeakerId); }
        IReadOnlyList<ApplicationRoute> routes = fixture.Survey().Routes;
        fixture.Applications.Choose("changed", HeadsetId);
        fixture.Applications.Choose("default", null);
        fixture.Applications.Answers[(ManualApplications.Identity("unreadable"), RoutedRenderRole.Multimedia)] = ApplicationPreference.Unconfirmed(ApplicationPreferenceState.AccessDenied);
        fixture.Applications.End(fixture.Applications.Processes.Single(process => process.Name == "closed"));
        fixture.Applications.End(fixture.Applications.Processes.Single(process => process.Name == "replaced"));
        fixture.Applications.Start("replaced", new("stamp-2", "another publisher", "replaced"));

        IReadOnlyList<Outcome> outcomes = await fixture.Routing.RedirectAsync(routes, null, CancellationToken.None);

        Assert.Equal([Outcome.PreferenceChanged, Outcome.PreferenceChanged, Outcome.Unreadable, Outcome.NotRunning, Outcome.IdentityChanged, Outcome.Redirected], outcomes);
        Assert.All(fixture.Applications.Requests, request => Assert.Equal(ManualApplications.Identity("fine"), request.Identity));
        Assert.Single(ApplicationRoutingState.Parse(fixture.Store.Content!).Entries);
    }

    /// <summary>
    /// The user chooses another output for the second role after the first one was changed. The choice stays and the first role returns. Prevents an
    /// application that is split between two outputs, and an overwritten decision.
    /// </summary>
    [Fact]
    public async Task ChoiceBetweenTheRolesEndsTheRedirection()
    {
        using var fixture = new Fixture();
        fixture.Applications.OnAssign = (_, role, endpointId) =>
        {
            if (role == RoutedRenderRole.Console && endpointId is null) fixture.Applications.Choose(Player, RoutedRenderRole.Multimedia, HeadsetId);
            return true;
        };

        Assert.Equal([Outcome.PreferenceChanged], await fixture.RedirectAsync(null, Player));

        Assert.Equal((SpeakerId, HeadsetId), fixture.Applications.OutputsOf(Player));
        Assert.Null(fixture.Store.Content);
    }

    /// <summary>
    /// The change of the second role fails, by an exception or silently. The first role returns at once, and other applications are still redirected. Prevents a
    /// half redirected application and a failure that spreads.
    /// </summary>
    /// <param name="isSilent">Whether the system reports success without a change.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialFailureIsRolledBack(bool isSilent)
    {
        using var fixture = new Fixture();
        fixture.Applications.OnAssign = (application, role, endpointId) => application != ManualApplications.Identity(Player) || role != RoutedRenderRole.Multimedia || endpointId is not null || (isSilent ? false : throw new InvalidOperationException());

        Assert.Equal([Outcome.Failed, Outcome.Redirected], await fixture.RedirectAsync(null, Player, Browser));

        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        Assert.Equal((null, null), fixture.Applications.OutputsOf(Browser));
        Assert.Equal(ManualApplications.Identity(Browser), Assert.Single(ApplicationRoutingState.Parse(fixture.Store.Content!).Entries).Application);
    }

    /// <summary>A cancellation between two roles stops further changes, and the following restoration returns the changed role. Prevents a leftover of a canceled activation.</summary>
    [Fact]
    public async Task CancellationLeavesNothingAfterTheRestoration()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.Applications.OnAssign = (_, _, _) => { cancellation.Cancel(); return true; };
        foreach (string name in new[] { Player, Browser }) { fixture.Applications.Start(name); fixture.Applications.Choose(name, SpeakerId); }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Routing.RedirectAsync(fixture.Survey().Routes, null, cancellation.Token));
        Assert.Single(fixture.Applications.Requests);
        await fixture.Routing.RestoreAsync();

        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        Assert.Equal(Original, fixture.Applications.OutputsOf(Browser));
        AssertReleased(fixture);
    }

    /// <summary>
    /// The user chooses another output for one role during processing. That role stays, the other one returns, and nothing waits. Prevents that the end of
    /// processing overwrites a newer decision.
    /// </summary>
    /// <param name="temporaryId">The temporary output.</param>
    [Theory]
    [InlineData(null)]
    [InlineData(VirtualId)]
    public async Task LaterChoiceOfTheUserIsKeptForEachRole(string? temporaryId)
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(temporaryId, Player);
        fixture.Applications.Choose(Player, RoutedRenderRole.Multimedia, HeadsetId);

        await fixture.Routing.RestoreAsync();

        Assert.Equal((SpeakerId, HeadsetId), fixture.Applications.OutputsOf(Player));
        AssertReleased(fixture);
    }

    /// <summary>
    /// Documents the difference between both temporary outputs: a later choice of "Default" can only be recognized when the temporary output is the virtual
    /// endpoint. Prevents that the limitation is forgotten when the owner decides.
    /// </summary>
    /// <param name="temporaryId">The temporary output.</param>
    /// <param name="isKept">Whether the choice survives.</param>
    [Theory]
    [InlineData(null, false)]
    [InlineData(VirtualId, true)]
    public async Task LaterChoiceOfDefaultDependsOnTheTemporaryOutput(string? temporaryId, bool isKept)
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(temporaryId, Player);
        fixture.Applications.Choose(Player, null);

        await fixture.Routing.RestoreAsync();

        Assert.Equal(isKept ? (null, null) : Original, fixture.Applications.OutputsOf(Player));
    }

    /// <summary>
    /// A query that fails during the restoration changes nothing and keeps the information, and the next attempt succeeds. Prevents both an overwritten
    /// setting and a forgotten restoration.
    /// </summary>
    /// <param name="state">The unconfirmed answer.</param>
    [Theory]
    [InlineData(ApplicationPreferenceState.Unknown)]
    [InlineData(ApplicationPreferenceState.AccessDenied)]
    [InlineData(ApplicationPreferenceState.Unsupported)]
    public async Task UnreadableOutputIsNeitherChangedNorForgotten(ApplicationPreferenceState state)
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player);
        int requests = fixture.Applications.Requests.Count;
        foreach (RoutedRenderRole role in Enum.GetValues<RoutedRenderRole>()) fixture.Applications.Answers[(ManualApplications.Identity(Player), role)] = ApplicationPreference.Unconfirmed(state);

        await fixture.Routing.RestoreAsync();
        Assert.Equal(requests, fixture.Applications.Requests.Count);
        AssertPending(fixture, Obstacle.Failed);

        fixture.Applications.Answers.Clear();
        await fixture.Routing.RecoverAsync();
        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        AssertReleased(fixture);
    }

    /// <summary>While the original output is missing nothing is assigned, and its return completes the restoration. Prevents an application that is silent on a missing device.</summary>
    [Fact]
    public async Task MissingOriginalOutputIsAwaited()
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player);
        fixture.Endpoints.Disconnected.Add(SpeakerId);

        await fixture.Routing.RestoreAsync();
        Assert.Equal((null, null), fixture.Applications.OutputsOf(Player));
        AssertPending(fixture, Obstacle.OutputUnavailable);

        fixture.Endpoints.Disconnected.Clear();
        await fixture.Routing.RecoverAsync();
        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        AssertReleased(fixture);
    }

    /// <summary>
    /// The application was closed before processing ended. An ended process cannot be addressed, also not through its open handle, so nothing is requested and the
    /// restoration waits for another process. Prevents that closing an application loses its setting. Observed with a real application on January 1, 2027.
    /// </summary>
    [Fact]
    public async Task ClosedApplicationIsRestoredAfterItsRestart()
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player);
        fixture.Applications.End(fixture.Applications.Processes[0]);
        int requests = fixture.Applications.Requests.Count;

        await fixture.Routing.RestoreAsync();
        Assert.Equal(requests, fixture.Applications.Requests.Count);
        AssertPending(fixture, Obstacle.NotRunning);
        Assert.Equal(1, fixture.Applications.OpenHandles); // Only the process that was redirected stays open.

        fixture.Applications.Start(Player);
        await fixture.Routing.RecoverAsync();
        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        AssertReleased(fixture);
    }

    /// <summary>The redirected process ended, but another one of the same application runs. It is enough for the restoration. Prevents a needless wait with browsers.</summary>
    [Fact]
    public async Task AnotherProcessOfTheApplicationIsSufficient()
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player);
        fixture.Applications.End(fixture.Applications.Processes[0]);
        fixture.Applications.Start(Player);

        await fixture.Routing.RestoreAsync();

        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        AssertReleased(fixture);
    }

    /// <summary>
    /// The next start after a crash finds the temporary output. The virtual endpoint can only come from this application, so the original output returns by
    /// itself. The default output can be a newer decision of the user, so it is changed only after a review. A repetition changes nothing more. Prevents both a
    /// permanently changed application and a restoration without proof.
    /// </summary>
    /// <param name="temporaryId">The temporary output.</param>
    [Theory]
    [InlineData(null)]
    [InlineData(VirtualId)]
    public async Task NextStartRestoresAfterACrash(string? temporaryId)
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(temporaryId, Player);
        using Fixture next = crashed.Crash();
        int before = next.Applications.Requests.Count;

        await next.Routing.RecoverAsync();
        if (temporaryId is null)
        {
            AssertPending(next, Obstacle.OwnershipUncertain);
            Assert.Equal(before, next.Applications.Requests.Count);
            await next.Routing.RestoreReviewedAsync(ManualApplications.Identity(Player));
            Assert.Empty(next.Routing.Pending);
        }

        int requests = next.Applications.Requests.Count;
        await next.Routing.RecoverAsync();

        Assert.Equal(Original, next.Applications.OutputsOf(Player));
        Assert.Equal(requests, next.Applications.Requests.Count);
        Assert.Null(next.Store.Content);
        Assert.False(next.Store.IsOwned);
    }

    /// <summary>
    /// The process died after the state was stored but before one or both roles were changed. Roles that still have their original output are resolved without
    /// a change. Prevents a wrong assignment from a state that describes more than what happened.
    /// </summary>
    /// <param name="changedRoles">How many roles were changed.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task InterruptedRedirectionIsRecovered(int changedRoles)
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(null, Player);
        crashed.Applications.Choose(Player, RoutedRenderRole.Multimedia, SpeakerId);
        if (changedRoles == 0) crashed.Applications.Choose(Player, RoutedRenderRole.Console, SpeakerId);
        crashed.Applications.Requests.Clear();
        using Fixture next = crashed.Crash();

        await next.Routing.RecoverAsync();
        Assert.Empty(next.Applications.Requests);
        Assert.Equal(changedRoles, next.Routing.Pending.Count);
        await next.Routing.RestoreReviewedAsync(ManualApplications.Identity(Player));

        Assert.Equal(changedRoles, next.Applications.Requests.Count);
        Assert.Equal(Original, next.Applications.OutputsOf(Player));
        Assert.Null(next.Store.Content);
    }

    /// <summary>
    /// One role can be restored and the other one fails. The stored state then contains only the failed role, so a second recovery does not touch the first
    /// one, which the user may have changed meanwhile. Prevents a repeated recovery that overwrites a decision.
    /// </summary>
    [Fact]
    public async Task InterruptedRestorationContinuesWithTheRemainingRole()
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(null, Player);
        crashed.Applications.OnAssign = (_, role, _) => role == RoutedRenderRole.Console;
        await crashed.Routing.RestoreAsync();
        AssertPending(crashed, Obstacle.Failed);
        ApplicationRecoveryEntry entry = Assert.Single(ApplicationRoutingState.Parse(crashed.Store.Content!).Entries);
        Assert.Null(entry.Console);
        Assert.NotNull(entry.Multimedia);

        crashed.Applications.OnAssign = null;
        crashed.Applications.Choose(Player, RoutedRenderRole.Console, null);
        using Fixture next = crashed.Crash();
        await next.Routing.RestoreReviewedAsync(ManualApplications.Identity(Player));

        Assert.Equal((null, SpeakerId), next.Applications.OutputsOf(Player));
        Assert.Null(next.Store.Content);
    }

    /// <summary>
    /// Another program at the same path does not inherit the output: a foreign publisher makes the entry obsolete, an unsigned change needs a decision, and a
    /// signed update is accepted. Prevents that an old setting is given to a new installation, without breaking normal updates.
    /// </summary>
    /// <param name="publisher">The publisher of the current file, or null.</param>
    /// <param name="obstacle">The expected obstacle, or null when the application is restored.</param>
    [Theory]
    [InlineData("publisher", null)]
    [InlineData("another publisher", Obstacle.IdentityReplaced)]
    [InlineData(null, Obstacle.IdentityUncertain)]
    public async Task ChangedProgramIsRestoredOnlyAfterANormalUpdate(string? publisher, Obstacle? obstacle)
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player);
        fixture.Applications.End(fixture.Applications.Processes[0]);
        fixture.Applications.Start(Player, new("stamp-2", publisher, Player));

        await fixture.Routing.RestoreAsync();

        if (obstacle is null) { Assert.Equal(Original, fixture.Applications.OutputsOf(Player)); return; }
        Assert.Equal((null, null), fixture.Applications.OutputsOf(Player));
        AssertPending(fixture, obstacle.Value);
    }

    /// <summary>
    /// A review replaces the proof that an unsigned program is the same one, but never makes a program of another publisher acceptable. Prevents both an entry that
    /// cannot be used and an output that a foreign program receives.
    /// </summary>
    /// <param name="publisher">The publisher of the current file, or null.</param>
    /// <param name="isRestored">Whether the review may restore the output.</param>
    [Theory]
    [InlineData(null, true)]
    [InlineData("another publisher", false)]
    public async Task ReviewAcceptsAnUnprovenProgramButNotAForeignOne(string? publisher, bool isRestored)
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(null, Player);
        crashed.Applications.End(crashed.Applications.Processes[0]);
        crashed.Applications.Start(Player, new("stamp-2", publisher, Player));
        using Fixture next = crashed.Crash();
        await next.Routing.RecoverAsync();
        PendingApplicationRestoration pending = Assert.Single(next.Routing.Pending);
        Assert.True(pending.IsReviewRequired);
        Assert.Equal(isRestored, pending.CanRestoreAfterReview);

        await next.Routing.RestoreReviewedAsync(pending.Application);

        Assert.Equal(isRestored ? Original : (null, null), next.Applications.OutputsOf(Player));
        Assert.Equal(isRestored ? 0 : 1, next.Routing.Pending.Count);
    }

    /// <summary>
    /// A review orders one restoration and still respects the facts: a newer output of the application is kept, a missing device keeps the entry, and the other
    /// waiting application is not touched. Prevents that a confirmation works like an unconditional write.
    /// </summary>
    [Fact]
    public async Task ReviewStillRespectsNewerDecisionsAndMissingDevices()
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(null, Player, Browser);
        using Fixture next = crashed.Crash();
        next.Endpoints.Disconnected.Add(SpeakerId);
        await next.Routing.RecoverAsync();
        Assert.All(next.Routing.Pending, pending => Assert.Equal(Obstacle.OutputUnavailable, pending.Obstacle));
        int requests = next.Applications.Requests.Count;

        await next.Routing.RestoreReviewedAsync(ManualApplications.Identity(Player));
        Assert.Equal(2, next.Routing.Pending.Count);

        next.Endpoints.Disconnected.Clear();
        next.Applications.Choose(Player, HeadsetId);
        await next.Routing.RestoreReviewedAsync(ManualApplications.Identity(Player));
        Assert.Equal((HeadsetId, HeadsetId), next.Applications.OutputsOf(Player));
        Assert.Equal(ManualApplications.Identity(Browser), Assert.Single(next.Routing.Pending).Application);
        Assert.Equal(requests, next.Applications.Requests.Count);
    }

    /// <summary>
    /// The device was missing at the review. The confirmation stays valid for this run, so the output returns with the device. Prevents that the user has to
    /// confirm the same entry again and again.
    /// </summary>
    [Fact]
    public async Task ConfirmedReviewContinuesWhenTheDeviceReturns()
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(null, Player);
        using Fixture next = crashed.Crash();
        next.Endpoints.Disconnected.Add(SpeakerId);
        await next.Routing.RestoreReviewedAsync(ManualApplications.Identity(Player));
        AssertPending(next, Obstacle.OutputUnavailable);

        next.Endpoints.Disconnected.Clear();
        await next.Routing.RecoverAsync();

        Assert.Equal(Original, next.Applications.OutputsOf(Player));
        Assert.Null(next.Store.Content);
    }

    /// <summary>
    /// Without a restart of this application the ownership is known, so an application that was closed and started again with another process ID gets its output
    /// back without a question. Prevents a needless review in the ordinary case.
    /// </summary>
    [Fact]
    public async Task ApplicationThatReturnsInTheSameRunNeedsNoReview()
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player);
        fixture.Applications.End(fixture.Applications.Processes[0]);
        await fixture.Routing.RestoreAsync();
        AssertPending(fixture, Obstacle.NotRunning);

        fixture.Applications.Start(Player);
        await fixture.Routing.RecoverAsync();

        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        Assert.Null(fixture.Store.Content);
    }

    /// <summary>
    /// The user removes one of two applications from the selection during processing. Only it gets its output back, the other one stays redirected, and the end of
    /// processing restores that one. Prevents that a changed selection ends the ownership or loses an application.
    /// </summary>
    [Fact]
    public async Task OneApplicationCanLeaveDuringProcessing()
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player, Browser);

        await fixture.Routing.RestoreUnselectedAsync([ManualApplications.Identity(Browser)]);

        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        Assert.Equal((null, null), fixture.Applications.OutputsOf(Browser));
        Assert.Equal(ManualApplications.Identity(Browser), Assert.Single(fixture.Routing.Redirected).Identity);
        Assert.True(fixture.Routing.IsOwned);
        await fixture.Routing.RestoreAsync();
        Assert.Equal(Original, fixture.Applications.OutputsOf(Browser));
        Assert.Empty(fixture.Routing.Redirected);
        AssertReleased(fixture);
    }

    /// <summary>
    /// An entry that is ten years old is treated like a new one: it neither expires nor is it restored without a review. Prevents that age decides about a setting
    /// of the user in any direction.
    /// </summary>
    [Fact]
    public async Task OldEntryIsKeptAndStillNeedsAReview()
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(null, Player);
        ApplicationRecoveryEntry entry = Assert.Single(ApplicationRoutingState.Parse(crashed.Store.Content!).Entries);
        string old = ApplicationRoutingState.Empty.With(entry with { RecordedUtc = entry.RecordedUtc.AddYears(-10) }).Serialize();
        using var next = new Fixture(crashed.Applications, old);

        await next.Routing.RecoverAsync();

        AssertPending(next, Obstacle.OwnershipUncertain);
        Assert.Equal(old, next.Store.Content);
    }

    /// <summary>The user gives up one waiting application. Its output and the other waiting application stay as they are. Prevents an entry that can never be removed.</summary>
    [Fact]
    public async Task UserCanAbandonOneRestoration()
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(null, Player, Browser);
        foreach (ManualApplications.Process process in crashed.Applications.Processes.ToArray()) crashed.Applications.End(process);
        using Fixture next = crashed.Crash();
        await next.Routing.RecoverAsync();
        Assert.Equal(2, next.Routing.Pending.Count);

        Assert.True(next.Routing.Abandon(ManualApplications.Identity(Player)));

        Assert.Equal(ManualApplications.Identity(Browser), Assert.Single(next.Routing.Pending).Application);
        Assert.Equal(ManualApplications.Identity(Browser), Assert.Single(ApplicationRoutingState.Parse(next.Store.Content!).Entries).Application);
        Assert.False(next.Store.IsOwned);
        next.Applications.Start(Player);
        await next.Routing.RecoverAsync();
        Assert.Equal((null, null), next.Applications.OutputsOf(Player));
    }

    /// <summary>
    /// An earlier restoration still waits when processing starts again. The older role keeps its original output, and the newly redirected application is added.
    /// Prevents that a new activation forgets an unfinished restoration.
    /// </summary>
    [Fact]
    public async Task NewActivationKeepsUnfinishedRestorations()
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(null, Player);
        crashed.Applications.Choose(Player, RoutedRenderRole.Multimedia, HeadsetId);
        using Fixture next = crashed.Crash();

        Assert.Equal([Outcome.Redirected, Outcome.Redirected], await next.RedirectAsync(null, Browser));
        await next.Routing.RestoreAsync();
        Assert.Equal(ManualApplications.Identity(Player), Assert.Single(next.Routing.Pending).Application);
        await next.Routing.RestoreReviewedAsync(ManualApplications.Identity(Player));

        Assert.Equal((SpeakerId, HeadsetId), next.Applications.OutputsOf(Player));
        Assert.Equal(Original, next.Applications.OutputsOf(Browser));
        Assert.Null(next.Store.Content);
    }

    /// <summary>
    /// Another program was installed at the path of an unfinished restoration, and the user redirects it. Only its own role is restored; the old output of the
    /// former program is dropped. Prevents that a consent for the new program revives a setting of the old one.
    /// </summary>
    [Fact]
    public async Task RedirectionOfAReplacementDropsTheOldEntry()
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(null, Player);
        crashed.Applications.End(crashed.Applications.Processes[0]);
        crashed.Applications.Start(Player, new("stamp-2", "another publisher", Player));
        crashed.Applications.Choose(Player, RoutedRenderRole.Multimedia, HeadsetId);
        using Fixture next = crashed.Crash();

        Assert.Equal([Outcome.Redirected], await next.Routing.RedirectAsync(next.Survey().Routes, null, CancellationToken.None));
        await next.Routing.RestoreAsync();

        Assert.Equal((null, HeadsetId), next.Applications.OutputsOf(Player));
        Assert.Null(next.Store.Content);
    }

    /// <summary>A recovery request during active processing does nothing. Prevents that the return of a device ends the redirection of a running application.</summary>
    [Fact]
    public async Task RecoveryDuringProcessingChangesNothing()
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player);

        await fixture.Routing.RecoverAsync();

        Assert.Equal((null, null), fixture.Applications.OutputsOf(Player));
        Assert.True(fixture.Routing.IsOwned);
    }

    /// <summary>
    /// Two starts at the same time: only the owner of the state recovers. Prevents two recoveries that work against each other.
    /// </summary>
    [Fact]
    public async Task ForeignOwnershipPreventsTheRecovery()
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(null, Player);
        using Fixture next = crashed.Crash();
        using (next.Store.TryAcquire())
        {
            await next.Routing.RestoreReviewedAsync(ManualApplications.Identity(Player));
            Assert.False(next.Routing.Abandon(ManualApplications.Identity(Player)));
            Assert.Equal((null, null), next.Applications.OutputsOf(Player));
        }

        await next.Routing.RestoreReviewedAsync(ManualApplications.Identity(Player));
        Assert.Equal(Original, next.Applications.OutputsOf(Player));
    }

    /// <summary>
    /// Damaged, incomplete, contradictory and foreign versions of the stored text are moved aside without any change, and the function keeps working. Prevents
    /// both a wrong restoration and a permanently blocked function.
    /// </summary>
    /// <param name="before">A part of a valid text.</param>
    /// <param name="after">Its damaged replacement.</param>
    [Theory]
    [InlineData("{", "")]
    [InlineData("\"version\": 1", "\"version\": 2")]
    [InlineData("\"version\": 1", "\"version\": 0")]
    [InlineData("\"kind\": \"Desktop\"", "\"kind\": 7")]
    [InlineData("\"key\": ", "\"key\": \"\", \"unused\": ")]
    [InlineData("\"displayName\": ", "\"unused\": ")]
    [InlineData("\"originalEndpointId\": \"speaker\"", "\"originalEndpointId\": \" \"")]
    [InlineData("\"originalEndpointId\": \"speaker\"", "\"originalEndpointId\": null")]
    [InlineData("\"originalEndpointId\": \"speaker\"", "\"unused\": 0")]
    [InlineData("\"temporaryEndpointId\": \"virtual\"", "\"unused\": 0")]
    [InlineData("\"temporaryEndpointId\": \"virtual\"", "\"temporaryEndpointId\": \"\"")]
    [InlineData("\"temporaryEndpointId\": \"virtual\"", "\"temporaryEndpointId\": \"SPEAKER\"")]
    [InlineData("\"entries\": [", "\"entries\": [ null,")]
    public async Task UnusableStateIsMovedAside(string before, string after)
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(VirtualId, Player);
        Assert.Contains(before, crashed.Store.Content);
        string damaged = crashed.Store.Content!.Replace(before, after);
        crashed.Applications.Requests.Clear();
        using var next = new Fixture(crashed.Applications, damaged);

        await next.Routing.RecoverAsync();

        Assert.Empty(next.Applications.Requests);
        Assert.Equal(damaged, next.Store.Quarantined);
        Assert.True(next.Routing.HasLostRecovery);
        Assert.False(next.Store.IsOwned);
        Assert.DoesNotContain(next.Log.Entries, entry => entry.Message.Contains(Player) || entry.Error is not null);
        Assert.Equal([Outcome.Redirected], await next.RedirectAsync(VirtualId, Browser));
    }

    /// <summary>A text that names an application twice or an entry without a role is contradictory. Prevents that the order of the entries decides about an output.</summary>
    [Fact]
    public void ContradictoryEntriesAreRejected()
    {
        ApplicationRecoveryEntry entry = new(ManualApplications.Identity(Player), Player, new("stamp-1"), DateTimeOffset.UnixEpoch, new(SpeakerId, null), null);
        ApplicationRoutingState Create(params ApplicationRecoveryEntry[] entries) => new(ApplicationRoutingState.CurrentVersion, entries);

        Assert.Equal(entry, Assert.Single(ApplicationRoutingState.Parse(Create(entry).Serialize()).Entries));
        Assert.Throws<InvalidDataException>(() => ApplicationRoutingState.Parse(Create(entry, entry with { Application = new(ApplicationKind.Desktop, entry.Application.Key.ToUpperInvariant()) }).Serialize()));
        Assert.Throws<InvalidDataException>(() => ApplicationRoutingState.Parse(Create(entry with { Console = null }).Serialize()));
    }

    /// <summary>
    /// Neither a failed enumeration nor a throwing query may escape, because processing and its end must not depend on this function. The
    /// messages of such errors can contain private paths, so the log only receives their type and code.
    /// </summary>
    [Fact]
    public async Task ErrorsOfTheSystemDoNotEscape()
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player);
        const string Private = @"C:\Users\Somebody\Private.exe";
        fixture.Applications.FindException = new InvalidOperationException(Private);
        fixture.Applications.OnRead = (_, _) => throw new InvalidOperationException(Private);

        await fixture.Routing.RestoreAsync();

        AssertPending(fixture, Obstacle.Failed);
        Assert.Contains(fixture.Log.Problems, entry => entry.Message.Contains($"{nameof(InvalidOperationException)} 0x80131509"));
        Assert.DoesNotContain(fixture.Log.Entries, entry => entry.Message.Contains(Private) || entry.Error is not null);
    }

    /// <summary>
    /// A restarted application with another process ID: first it does not answer, then it does, still without an audio session. Nothing is changed before the
    /// answer, and the recovery then succeeds. Prevents that the missing answer counts as the default output, and a recovery that needs a playing application.
    /// </summary>
    [Fact]
    public async Task RestartedApplicationIsRestoredWhenItAnswers()
    {
        using var next = new Fixture();
        await next.RedirectAsync(null, Player);
        next.Applications.End(next.Applications.Processes[0]);
        ManualApplications.Process restarted = next.Applications.StartHelper(Player);
        next.Applications.Requests.Clear();

        await next.Routing.RestoreAsync();
        Assert.Empty(next.Applications.Requests);
        AssertPending(next, Obstacle.NotAnswering);

        restarted.Answer = null;
        await next.Routing.RecoverAsync();
        Assert.Empty(restarted.Sessions);
        Assert.Equal(Original, next.Applications.OutputsOf(Player));
        Assert.Null(next.Store.Content);
    }

    /// <summary>
    /// An application with six silent helpers, as observed with a real one: it is redirected and restored through the one process that answers. Prevents that
    /// helpers block the application or are used for a change.
    /// </summary>
    [Fact]
    public async Task HelpersWithoutAnAnswerDoNotBlockTheApplication()
    {
        using var fixture = new Fixture();
        for (int i = 0; i < 6; i++) fixture.Applications.StartHelper(Player);

        Assert.Equal([Outcome.Redirected], await fixture.RedirectAsync(null, Player));
        await fixture.Routing.RestoreAsync();

        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        AssertReleased(fixture);
    }

    /// <summary>
    /// Only one role has its own output. The role with the default output is neither changed nor stored, and both are the same as before afterwards. Prevents
    /// that the roles are treated as one setting.
    /// </summary>
    /// <param name="role">The role with the own output.</param>
    [Theory]
    [InlineData(RoutedRenderRole.Console)]
    [InlineData(RoutedRenderRole.Multimedia)]
    public async Task RolesAreIndependent(RoutedRenderRole role)
    {
        using var fixture = new Fixture();
        fixture.Applications.Start(Player);
        fixture.Applications.Choose(Player, role, SpeakerId);
        (string?, string?) before = fixture.Applications.OutputsOf(Player);

        Assert.Equal([Outcome.Redirected], await fixture.Routing.RedirectAsync(fixture.Survey().Routes, null, CancellationToken.None));
        ApplicationRecoveryEntry entry = Assert.Single(ApplicationRoutingState.Parse(fixture.Store.Content!).Entries);
        Assert.Equal(SpeakerId, entry[role]?.OriginalEndpointId);
        Assert.Null(entry[role == RoutedRenderRole.Console ? RoutedRenderRole.Multimedia : RoutedRenderRole.Console]);
        await fixture.Routing.RestoreAsync();

        Assert.Equal(before, fixture.Applications.OutputsOf(Player));
        Assert.All(fixture.Applications.Requests, request => Assert.Equal(role, request.Role));
    }

    /// <summary>Different own outputs of both roles return to their own role. Prevents that one value is restored for both.</summary>
    [Fact]
    public async Task DifferentOutputsOfTheRolesAreRestored()
    {
        using var fixture = new Fixture();
        fixture.Applications.Start(Player);
        fixture.Applications.Choose(Player, RoutedRenderRole.Console, SpeakerId);
        fixture.Applications.Choose(Player, RoutedRenderRole.Multimedia, HeadsetId);
        await fixture.Routing.RedirectAsync(fixture.Survey().Routes, null, CancellationToken.None);
        fixture.Applications.End(fixture.Applications.Processes[0]);

        await fixture.Routing.RestoreAsync();
        Assert.Equal([SpeakerId, HeadsetId], Assert.Single(fixture.Routing.Pending).OriginalEndpointIds);
        fixture.Applications.Start(Player);
        await fixture.Routing.RecoverAsync();

        Assert.Equal((SpeakerId, HeadsetId), fixture.Applications.OutputsOf(Player));
    }

    /// <summary>
    /// The second role cannot be changed, and the first one cannot be given back either. The failure is reported, the changed role stays stored, and the next
    /// attempt returns it. Prevents a half redirected application that is forgotten.
    /// </summary>
    [Fact]
    public async Task FailedRollbackStaysStored()
    {
        using var fixture = new Fixture();
        fixture.Applications.OnAssign = (_, role, endpointId) => role == RoutedRenderRole.Console && endpointId is null ? true : throw new InvalidOperationException();

        Assert.Equal([Outcome.Failed], await fixture.RedirectAsync(null, Player));
        ApplicationRecoveryEntry entry = Assert.Single(ApplicationRoutingState.Parse(fixture.Store.Content!).Entries);
        Assert.NotNull(entry.Console);
        Assert.Null(entry.Multimedia);

        fixture.Applications.OnAssign = null;
        await fixture.Routing.RestoreAsync();
        Assert.Equal(Original, fixture.Applications.OutputsOf(Player));
        AssertReleased(fixture);
    }

    /// <summary>
    /// During processing the user chooses another output and later "Default" again. Because the first change was seen, the second one is kept too. Without that
    /// look, or when "Default" is chosen while it is stored already, the decision is invisible and the original output returns. Documents the limit of strategy A.
    /// </summary>
    /// <param name="isOtherChosen">Whether another output is chosen in between.</param>
    /// <param name="isSeen">Whether the change is looked for at that moment.</param>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SeenChangeOfTheUserEndsTheOwnership(bool isOtherChosen, bool isSeen)
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player, Browser);
        if (isOtherChosen) fixture.Applications.Choose(Player, HeadsetId);
        bool isReleased = isSeen && fixture.Routing.ReleaseChanged().Contains(ManualApplications.Identity(Player));
        fixture.Applications.Choose(Player, null);

        await fixture.Routing.RestoreAsync();

        Assert.Equal(isOtherChosen && isSeen, isReleased);
        Assert.Equal(isReleased ? (null, null) : Original, fixture.Applications.OutputsOf(Player));
        Assert.Equal(Original, fixture.Applications.OutputsOf(Browser));
        AssertReleased(fixture);
    }

    /// <summary>A look for changes never concludes anything from a missing or failed answer and requests no change. Prevents that a closed application loses its restoration.</summary>
    /// <param name="state">The unconfirmed answer.</param>
    [Theory]
    [InlineData(ApplicationPreferenceState.NotAnswering)]
    [InlineData(ApplicationPreferenceState.Unknown)]
    [InlineData(ApplicationPreferenceState.ProcessEnded)]
    public async Task UnreadableOutputIsNoChangeOfTheUser(ApplicationPreferenceState state)
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player);
        string? stored = fixture.Store.Content;
        int requests = fixture.Applications.Requests.Count;
        fixture.Applications.Processes[0].Answer = ApplicationPreference.Unconfirmed(state);

        Assert.Empty(fixture.Routing.ReleaseChanged());

        Assert.Equal(stored, fixture.Store.Content);
        Assert.Equal(requests, fixture.Applications.Requests.Count);
    }

    /// <summary>
    /// A canceled recovery stops between two applications: the finished one is resolved, the other one stays stored, and the ownership is free. Prevents that the
    /// closing of the window or a new activation loses a restoration or has to wait for all of them.
    /// </summary>
    [Fact]
    public async Task CanceledRecoveryKeepsTheRest()
    {
        using var crashed = new Fixture();
        await crashed.RedirectAsync(VirtualId, Player, Browser);
        using Fixture next = crashed.Crash();
        using var cancellation = new CancellationTokenSource();
        next.Applications.OnAssign = (_, role, _) => { if (role == RoutedRenderRole.Multimedia) cancellation.Cancel(); return true; };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.Routing.RecoverAsync(cancellation.Token));
        Assert.Equal(Original, next.Applications.OutputsOf(Player));
        Assert.Equal((VirtualId, VirtualId), next.Applications.OutputsOf(Browser));
        Assert.Equal(ManualApplications.Identity(Browser), Assert.Single(ApplicationRoutingState.Parse(next.Store.Content!).Entries).Application);
        Assert.False(next.Store.IsOwned);

        await next.Routing.RecoverAsync();
        Assert.Equal(Original, next.Applications.OutputsOf(Browser));
        Assert.Null(next.Store.Content);
    }

    /// <summary>
    /// The complete cycle with a crash touches neither an application that was not selected nor a default output of the system, including the communications
    /// role. Prevents side effects outside the consent of the user.
    /// </summary>
    [Fact]
    public async Task OtherApplicationsAndDefaultOutputsStayUntouched()
    {
        using var fixture = new Fixture();
        fixture.Applications.Start(Browser);
        fixture.Applications.Choose(Browser, RoutedRenderRole.Console, HeadsetId);
        fixture.Endpoints.Current = new(VirtualId, VirtualId, HeadsetId);
        DefaultRenderEndpoints before = fixture.Endpoints.Current;
        fixture.Applications.Start(Player);
        fixture.Applications.Choose(Player, SpeakerId);
        await fixture.Routing.RedirectAsync([.. fixture.Survey().Routes.Where(route => route.DisplayName == Player)], null, CancellationToken.None);
        using Fixture next = fixture.Crash();
        await next.Routing.RecoverAsync();

        Assert.Equal((HeadsetId, null), next.Applications.OutputsOf(Browser));
        Assert.All(next.Applications.Requests, request => Assert.Equal(ManualApplications.Identity(Player), request.Identity));
        Assert.Equal(before, fixture.Endpoints.Current);
        Assert.Empty(fixture.Endpoints.Requests);
        Assert.Empty(next.Endpoints.Requests);
    }

    /// <summary>
    /// A waiting application would be heard on the default output. Only when that is another device than its own one, the user has to be warned. Prevents that
    /// private sound appears on another device without notice.
    /// </summary>
    [Fact]
    public async Task WaitingApplicationTellsWhetherItIsHeardElsewhere()
    {
        using var fixture = new Fixture();
        await fixture.RedirectAsync(null, Player);
        fixture.Applications.End(fixture.Applications.Processes[0]);
        await fixture.Routing.RestoreAsync();

        PendingApplicationRestoration pending = Assert.Single(fixture.Routing.Pending);

        Assert.Equal(Player, pending.DisplayName);
        Assert.Equal([SpeakerId], pending.OriginalEndpointIds);
        Assert.False(pending.IsHeardElsewhere(SpeakerId.ToUpperInvariant()));
        Assert.True(pending.IsHeardElsewhere(HeadsetId));
        Assert.True(pending.IsHeardElsewhere(null));
    }

    /// <summary>Checks that nothing is stored, owned or open anymore.</summary>
    /// <param name="fixture">The routing.</param>
    private static void AssertReleased(Fixture fixture)
    {
        Assert.Null(fixture.Store.Content);
        Assert.False(fixture.Store.IsOwned);
        Assert.False(fixture.Routing.IsOwned);
        Assert.Empty(fixture.Routing.Pending);
        Assert.Equal(0, fixture.Applications.OpenHandles);
    }

    /// <summary>Checks that one application waits, its information is stored and the ownership is free for the next attempt.</summary>
    /// <param name="fixture">The routing.</param>
    /// <param name="obstacle">The expected reason.</param>
    private static void AssertPending(Fixture fixture, Obstacle obstacle)
    {
        Assert.Equal(obstacle, Assert.Single(fixture.Routing.Pending).Obstacle);
        Assert.NotNull(fixture.Store.Content);
        Assert.False(fixture.Store.IsOwned);
    }
}
