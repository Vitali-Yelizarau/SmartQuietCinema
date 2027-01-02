using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks when the end of an interrupted recovery is recorded that concerns single applications. A crash is simulated by a second fixture over the stored state of the first one, so
/// the applications wait for a decision of the user.
/// </summary>
public sealed class RecoveryCompletionTests
{
    private const string Player = "player", Browser = "browser";
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);

    /// <summary>A start without an interruption must not record any end of a recovery, also when the recovery is tried several times.</summary>
    [Fact]
    public async Task OrdinaryStartHasNoEnd()
    {
        var fixture = new Fixture(applications: new ManualApplicationParts());
        for (int i = 0; i < 3; i++) await fixture.Controller.RecoverAsync().WaitAsync(Timeout);
        await fixture.Controller.Applications!.RetryRestorationsAsync().WaitAsync(Timeout);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(LogEvents.NothingToRecover, Assert.Single(fixture.Log.Entries).Event);
    }

    /// <summary>
    /// Two applications wait. The first restoration must not be called the end, the second one must be recorded as the complete end, and later attempts must not repeat it. Prevents an
    /// end that only describes a part.
    /// </summary>
    [Fact]
    public async Task LastApplicationCompletesTheRecovery()
    {
        (Fixture next, ManualApplicationParts parts) = await CrashAsync(Player, Browser);
        Assert.Equal([0, 2], Assert.Single(next.Log.Find(LogEvents.RecoveryIncomplete)).Arguments);

        await next.Controller.Applications!.RestoreReviewedAsync(Identity(Player)).WaitAsync(Timeout);
        AssertEnds(next, finished: 0, ended: 0);
        Assert.NotNull(parts.Store.Content);
        await next.Controller.Applications.RestoreReviewedAsync(Identity(Browser)).WaitAsync(Timeout);
        AssertEnds(next, finished: 1, ended: 0);

        for (int i = 0; i < 3; i++) await next.Controller.Applications.RetryRestorationsAsync().WaitAsync(Timeout);
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        await next.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertEnds(next, finished: 1, ended: 0);
        Assert.Null(parts.Store.Content);
        Assert.Equal((OutputId, OutputId), parts.Applications.OutputsOf(Browser));
    }

    /// <summary>
    /// The user gives up one or all applications. The end must be recorded once with the number of restored and given-up assignments, and never as a success. The two roles of Windows
    /// belong to the restored ones.
    /// </summary>
    /// <param name="isPlayerRestored">Whether one of the two applications is restored.</param>
    /// <param name="restored">The expected number of restored assignments.</param>
    /// <param name="abandoned">The expected number of given-up assignments.</param>
    [Theory]
    [InlineData(false, 2, 4)]
    [InlineData(true, 4, 2)]
    public async Task RefusalIsNoSuccess(bool isPlayerRestored, int restored, int abandoned)
    {
        (Fixture next, ManualApplicationParts parts) = await CrashAsync(Player, Browser);
        int requests = parts.Applications.Requests.Count;
        ApplicationProcessing applications = next.Controller.Applications!;
        await (isPlayerRestored ? applications.RestoreReviewedAsync(Identity(Player)) : applications.AbandonAsync(Identity(Player))).WaitAsync(Timeout);
        AssertEnds(next, finished: 0, ended: 0);
        await applications.AbandonAsync(Identity(Browser)).WaitAsync(Timeout);

        AssertEnds(next, finished: 0, ended: 1);
        Assert.Equal([restored, 0, abandoned], next.Log.Find(LogEvents.RecoveryEnded)[0].Arguments);
        Assert.Equal(isPlayerRestored ? requests + 2 : requests, parts.Applications.Requests.Count);
        await next.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertEnds(next, finished: 0, ended: 1);
    }

    /// <summary>A failed attempt must keep the entry without an end, and a later successful one must complete the recovery.</summary>
    [Fact]
    public async Task FailureFollowedByASuccessCompletes()
    {
        (Fixture next, ManualApplicationParts parts) = await CrashAsync(Player);
        parts.Applications.OnAssign = (_, _, _) => throw new InvalidOperationException();
        await next.Controller.Applications!.RestoreReviewedAsync(Identity(Player)).WaitAsync(Timeout);
        AssertEnds(next, finished: 0, ended: 0);
        Assert.NotNull(parts.Store.Content);

        parts.Applications.OnAssign = null;
        await next.Controller.Applications.RestoreReviewedAsync(Identity(Player)).WaitAsync(Timeout);
        AssertEnds(next, finished: 1, ended: 0);
        await next.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// The user selects an output in Windows before the recovery continues. The original one counts as restored although nothing is requested, and any other one is kept. Prevents a
    /// success message about an output that is not the original one, and an unnecessary request.
    /// </summary>
    /// <param name="outputId">The selected output.</param>
    /// <param name="isOriginal">Whether it is the original one.</param>
    /// <param name="isRetry">Whether another attempt notices the choice, or the order of the user to restore the application. Both must do the same, because the dialog offers only the
    /// order while every application needs a decision.</param>
    [Theory]
    [InlineData(OutputId, true, true)]
    [InlineData("headset", false, true)]
    [InlineData(OutputId, true, false)]
    [InlineData("headset", false, false)]
    public async Task ManualChoiceIsDistinguished(string outputId, bool isOriginal, bool isRetry)
    {
        (Fixture next, ManualApplicationParts parts) = await CrashAsync(Player);
        int requests = parts.Applications.Requests.Count;
        parts.Applications.Choose(Player, outputId);
        ApplicationProcessing applications = next.Controller.Applications!;
        await (isRetry ? applications.RetryRestorationsAsync() : applications.RestoreReviewedAsync(Identity(Player))).WaitAsync(Timeout);

        AssertEnds(next, isOriginal ? 1 : 0, isOriginal ? 0 : 1);
        Assert.Equal(2, next.Log.Find(isOriginal ? LogEvents.ApplicationAlreadyOriginal : LogEvents.ApplicationOutputKept).Count);
        if (!isOriginal) Assert.Equal([2, 2, 0], next.Log.Find(LogEvents.RecoveryEnded)[0].Arguments);
        Assert.Equal(requests, parts.Applications.Requests.Count);
        Assert.Equal((outputId, outputId), parts.Applications.OutputsOf(Player));
        await next.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// The restoration of an application is ordered twice while another one still waits, for example because the first order has just been finished by a background attempt. The second
    /// order finds no entry, but this run knows how it ended. Prevents a complete recovery that is recorded as an incomplete one.
    /// </summary>
    [Fact]
    public async Task RepeatedOrderIsNoLoss()
    {
        (Fixture next, _) = await CrashAsync(Player, Browser);
        ApplicationProcessing applications = next.Controller.Applications!;
        for (int i = 0; i < 2; i++) await applications.RestoreReviewedAsync(Identity(Player)).WaitAsync(Timeout);
        AssertEnds(next, finished: 0, ended: 0);
        await applications.RestoreReviewedAsync(Identity(Browser)).WaitAsync(Timeout);
        AssertEnds(next, finished: 1, ended: 0);
        await next.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// The stored entry disappears although this run still waits for the application. Nobody knows whether its output was restored, so the end must not be called complete. Prevents the
    /// exception for repeated orders from hiding a real loss.
    /// </summary>
    [Fact]
    public async Task MissingEntryIsALoss()
    {
        (Fixture next, ManualApplicationParts parts) = await CrashAsync(Player);
        using (IRoutingRecoveryLease lease = parts.Store.TryAcquire()!) lease.Clear();
        await next.Controller.Applications!.RestoreReviewedAsync(Identity(Player)).WaitAsync(Timeout);
        AssertEnds(next, finished: 0, ended: 1);
        await next.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>Several attempts at the same time must lead to one end. Prevents two entries after quick clicks.</summary>
    [Fact]
    public async Task SimultaneousAttemptsEndOnce()
    {
        (Fixture next, _) = await CrashAsync(Player, Browser);
        ApplicationProcessing applications = next.Controller.Applications!;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => i % 2 == 0 ? applications.RestoreReviewedAsync(Identity(i % 4 == 0 ? Player : Browser)) : applications.RetryRestorationsAsync()))).WaitAsync(Timeout);
        AssertEnds(next, finished: 1, ended: 0);
        await next.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// An application waits for its decision while processing is used again. Starting and ending processing must not be mistaken for the end of the earlier recovery.
    /// </summary>
    [Fact]
    public async Task ProcessingInBetweenIsNoEnd()
    {
        (Fixture next, _) = await CrashAsync(Player);
        Assert.True(await next.Controller.StartAsync(OutputId, await ConfirmAsync(next)).WaitAsync(Timeout));
        await next.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Originals, next.Defaults.Current);
        AssertEnds(next, finished: 0, ended: 0);

        await next.Controller.Applications!.RestoreReviewedAsync(Identity(Player)).WaitAsync(Timeout);
        AssertEnds(next, finished: 1, ended: 0);
        await next.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>Gets the identity of a simulated application.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The identity.</returns>
    private static ApplicationIdentity Identity(string name) => ManualApplications.Identity(name);

    /// <summary>Checks how many ends were recorded.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="finished">The expected number of complete ends.</param>
    /// <param name="ended">The expected number of other ends.</param>
    private static void AssertEnds(Fixture fixture, int finished, int ended) => Assert.Equal((finished, ended), (fixture.Log.Find(LogEvents.RecoveryFinished).Count, fixture.Log.Find(LogEvents.RecoveryEnded).Count));

    /// <summary>Selects all applications like the user.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <returns>The consent.</returns>
    private static async Task<ConfirmedApplicationSelection> ConfirmAsync(Fixture fixture)
    {
        ApplicationRouteSelection selection = (await fixture.Controller.Applications!.SurveyAsync(OutputId).WaitAsync(Timeout))!.CreateSelection();
        foreach (ApplicationRoute route in selection.Groups.SelectMany(group => group.Routes).ToArray()) selection.Select(route, true);
        return selection.Confirm();
    }

    /// <summary>Lets a process disappear while it redirects applications, and recovers at the next start.</summary>
    /// <param name="names">The applications, which keep running.</param>
    /// <returns>The next start. Windows is restored, and every application waits for a decision.</returns>
    private static async Task<(Fixture Next, ManualApplicationParts Parts)> CrashAsync(params string[] names)
    {
        var parts = new ManualApplicationParts();
        foreach (string name in names)
        {
            parts.Applications.Choose(name, OutputId);
            parts.Applications.Start(name);
        }

        var crashed = new Fixture(applications: parts);
        Assert.True(await crashed.Controller.StartAsync(OutputId, await ConfirmAsync(crashed)).WaitAsync(Timeout));
        var nextParts = new ManualApplicationParts { Store = new MemoryRecoveryStore(parts.Store.Content) };
        foreach (string name in names) nextParts.Applications.Start(name);
        var next = new Fixture(crashed.Defaults, new MemoryRecoveryStore(crashed.Store.Content), nextParts);
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Originals, next.Defaults.Current);
        Assert.Equal(names.Length, next.Controller.Applications!.Status.Pending.Count);
        return (next, nextParts);
    }
}
