using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.ApplicationRoutingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>Exercises the repeated recovery of an application that has just started, with a clock that the test moves.</summary>
public sealed class DeferredApplicationRecoveryTests : IDisposable
{
    private const string Player = "player";
    private readonly ManualTimeProvider _time = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly ApplicationRoutingFixture _fixture = new();
    private bool _isProcessingOff = true;

    /// <summary>Releases the routing.</summary>
    public void Dispose() => _fixture.Dispose();

    /// <summary>
    /// The restarted application answers after two pauses. Nothing is changed before that, and the lifecycle semaphore is free during every pause. Prevents both
    /// a recovery that gives up at once and one that blocks the processing toggle.
    /// </summary>
    [Fact]
    public async Task ApplicationIsRestoredWhenItBeginsToAnswer()
    {
        ManualApplications.Process restarted = await PrepareRestartedApplicationAsync();
        int requests = _fixture.Applications.Requests.Count;
        Task run = Begin(CancellationToken.None);
        for (int i = 0; i < 2; i++)
        {
            await _time.WaitForNewTimerAsync(i);
            Assert.Equal(1, _lifecycle.CurrentCount);
            Assert.Equal(requests, _fixture.Applications.Requests.Count);
            if (i == 1) restarted.Answer = null;
            _time.Advance(DeferredApplicationRecovery.RetryDelays[i]);
        }

        await run.WaitAsync(AudioProcessingFixture.Timeout);

        Assert.Equal((SpeakerId, SpeakerId), _fixture.Applications.OutputsOf(Player));
        Assert.Empty(_fixture.Routing.Pending);
        Assert.Equal(2, _time.CreatedTimers);
    }

    /// <summary>An application that never answers ends the run after the last pause, and its restoration stays stored. Prevents an endless loop and a lost entry.</summary>
    [Fact]
    public async Task RunIsBounded()
    {
        await PrepareRestartedApplicationAsync();
        Task run = Begin(CancellationToken.None);
        for (int i = 0; i < DeferredApplicationRecovery.RetryDelays.Count; i++)
        {
            await _time.WaitForNewTimerAsync(i);
            _time.Advance(DeferredApplicationRecovery.RetryDelays[i]);
        }

        await run.WaitAsync(AudioProcessingFixture.Timeout);

        Assert.Equal(DeferredApplicationRecovery.RetryDelays.Count, _time.CreatedTimers);
        Assert.Equal(ApplicationRestorationObstacle.NotAnswering, Assert.Single(_fixture.Routing.Pending).Obstacle);
        Assert.NotNull(_fixture.Store.Content);
    }

    /// <summary>A closed application needs no repetition, because only its start can change something. Prevents useless work after every closing.</summary>
    [Fact]
    public async Task ClosedApplicationIsNotPolled()
    {
        _fixture.Applications.End(await PrepareRestartedApplicationAsync());

        await Begin(CancellationToken.None).WaitAsync(AudioProcessingFixture.Timeout);

        Assert.Equal(0, _time.CreatedTimers);
        Assert.Equal(ApplicationRestorationObstacle.NotRunning, Assert.Single(_fixture.Routing.Pending).Obstacle);
    }

    /// <summary>The application closes during a pause. The run ends at once, and the next start finds the restoration. Prevents a delayed or lost shutdown.</summary>
    [Fact]
    public async Task ShutdownEndsAPause()
    {
        await PrepareRestartedApplicationAsync();
        using var shutdown = new CancellationTokenSource();
        Task run = Begin(shutdown.Token);
        await _time.WaitForNewTimerAsync(0);

        shutdown.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(AudioProcessingFixture.Timeout));
        Assert.Equal(1, _lifecycle.CurrentCount);
        Assert.False(_fixture.Store.IsOwned);
        Assert.NotNull(_fixture.Store.Content);
    }

    /// <summary>
    /// The user enables processing during a pause, and the application answers afterwards. It keeps the default output, which is processed now. Prevents that a
    /// late recovery takes an application out of the running processing.
    /// </summary>
    [Fact]
    public async Task NothingIsRestoredDuringProcessing()
    {
        ManualApplications.Process restarted = await PrepareRestartedApplicationAsync();
        Task run = Begin(CancellationToken.None);
        await _time.WaitForNewTimerAsync(0);
        (_isProcessingOff, restarted.Answer) = (false, null);

        _time.Advance(DeferredApplicationRecovery.RetryDelays[0]);
        await run.WaitAsync(AudioProcessingFixture.Timeout);

        Assert.Equal((null, null), _fixture.Applications.OutputsOf(Player));
        Assert.NotNull(_fixture.Store.Content);
    }

    /// <summary>Redirects an application, closes it, ends processing and starts it again in the state in which Windows does not answer yet.</summary>
    /// <returns>The new process.</returns>
    private async Task<ManualApplications.Process> PrepareRestartedApplicationAsync()
    {
        await _fixture.RedirectAsync(null, Player);
        _fixture.Applications.End(_fixture.Applications.Processes[0]);
        await _fixture.Routing.RestoreAsync();
        return _fixture.Applications.StartHelper(Player);
    }

    /// <summary>Begins a run.</summary>
    /// <param name="cancellationToken">Ends it.</param>
    /// <returns>The run.</returns>
    private Task Begin(CancellationToken cancellationToken) => new DeferredApplicationRecovery(_fixture.Routing, _lifecycle, () => _isProcessingOff, _time).RunAsync(cancellationToken);
}
