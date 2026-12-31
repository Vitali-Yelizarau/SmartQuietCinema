using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Platform.Windows.Power;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks how notifications and the sleep clock become numbered cycles and when a user counts as present. The real sleep clock and the lock state of the test
/// computer are only read; the computer does not sleep.
/// </summary>
public sealed class SleepCycleTrackerTests
{
    private static readonly TimeSpan Night = TimeSpan.FromHours(8);
    private readonly ManualPowerMonitor _power = new();

    /// <summary>
    /// An announced sleep with any number of notifications must be one cycle, in the usual order and when the sleep is discovered before the notification
    /// arrives. Prevents several questions about one sleep.
    /// </summary>
    /// <param name="isDiscoveredFirst">Whether the sleep clock is read before the resume notification.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnnouncedSleepIsOneCycle(bool isDiscoveredFirst)
    {
        var tracker = new SleepCycleTracker(_power);
        Assert.Equal((0, false), tracker.Current);
        tracker.OnSuspending();
        tracker.OnSuspending();
        Assert.Equal((1, true), tracker.Current);

        _power.SleepSilently(Night);
        if (isDiscoveredFirst) Assert.True(tracker.DetectSleep());
        Assert.Equal(!isDiscoveredFirst, tracker.OnResumed());
        Assert.False(tracker.OnResumed());
        Assert.False(tracker.DetectSleep());
        Assert.Equal((1, false), tracker.Current);
        Assert.Equal(Night, tracker.LastSleep);
    }

    /// <summary>
    /// A sleep without an announcement must be found once, by the clock or at the resume notification. Prevents a missed sleep after a battery failure.
    /// </summary>
    /// <param name="isNotified">Whether a resume notification arrives.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnannouncedSleepIsOneCycle(bool isNotified)
    {
        var tracker = new SleepCycleTracker(_power);
        _power.SleepSilently(Night);
        Assert.Equal((0, false), tracker.Current);
        Assert.True(isNotified ? tracker.OnResumed() : tracker.DetectSleep());
        Assert.False(tracker.DetectSleep());
        Assert.False(tracker.OnResumed());
        Assert.Equal((1, false), tracker.Current);
    }

    /// <summary>
    /// The jitter of the clock must not count as a sleep, also when it repeats, and a resume notification alone is no cycle. Prevents a running route that
    /// ends without a sleep.
    /// </summary>
    [Fact]
    public void JitterAndLateNotificationsAreNoSleep()
    {
        var tracker = new SleepCycleTracker(_power);
        Func<bool> isObsolete = tracker.CreateGuard(tracker.Current.Cycle);
        for (int i = 0; i < 1000; i++)
        {
            _power.SleepSilently(TimeSpan.FromMilliseconds(i % 2 == 0 ? 16 : -16));
            Assert.False(tracker.DetectSleep());
            Assert.False(tracker.OnResumed());
            Assert.False(isObsolete());
        }

        Assert.Equal((0, false), tracker.Current);
    }

    /// <summary>
    /// An assumed resume must end only the cycle it was meant for, and only once. Prevents a late time limit that ends a newer sleep.
    /// </summary>
    [Fact]
    public void AssumedResumeEndsOnlyItsCycle()
    {
        var tracker = new SleepCycleTracker(_power);
        tracker.OnSuspending();
        Assert.False(tracker.AssumeResumed(0));
        Assert.True(tracker.AssumeResumed(1));
        Assert.False(tracker.AssumeResumed(1));
        Assert.Equal(TimeSpan.Zero, tracker.LastSleep);

        tracker.OnSuspending();
        Assert.False(tracker.AssumeResumed(1));
        Assert.Equal((2, true), tracker.Current);
    }

    /// <summary>
    /// The guard of a route must react to an announced sleep, to a sleep that nobody has noticed, and to a cycle that began before the route was opened. A
    /// newer route must not be affected. Prevents audio from before the sleep, and an attempt that a newer cycle has made obsolete.
    /// </summary>
    [Fact]
    public void GuardRecognizesEveryLaterSleep()
    {
        var tracker = new SleepCycleTracker(_power);
        Func<bool> announced = tracker.CreateGuard(0);
        Assert.False(announced());
        tracker.OnSuspending();
        Assert.True(announced());
        Assert.True(tracker.CreateGuard(0)());

        tracker.OnResumed();
        Func<bool> unnoticed = tracker.CreateGuard(1);
        Assert.False(unnoticed());
        _power.SleepSilently(Night);
        Assert.True(unnoticed());
        tracker.DetectSleep();
        Assert.True(unnoticed());
        Assert.False(tracker.CreateGuard(2)());
    }

    /// <summary>
    /// The guard runs on the audio threads for every buffer, so it must not allocate memory. Prevents garbage collections that interrupt the sound.
    /// </summary>
    [Fact]
    public void GuardAllocatesNothing()
    {
        Func<bool> guard = new SleepCycleTracker(_power).CreateGuard(0);
        guard();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) guard();
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    /// <summary>
    /// The sleep clock of Windows must stay within its jitter while the computer runs, must not allocate, and the registration must succeed. This only reads
    /// the state of the test computer. It does not show the behavior after a real sleep. Prevents a wrong unit or a drift that would look like a sleep.
    /// </summary>
    [Fact]
    public void WindowsSleepClockStandsStillWhileTheComputerRuns()
    {
        if (!OperatingSystem.IsWindows()) return;
        var log = new MemoryDiagnosticLog();
        using var monitor = new WindowsPowerMonitor(log);
        TimeSpan first = monitor.SleepTime, lowest = first, highest = first;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (long end = Environment.TickCount64 + 300; Environment.TickCount64 < end;)
        {
            TimeSpan current = monitor.SleepTime;
            lowest = current < lowest ? current : lowest;
            highest = current > highest ? current : highest;
        }

        Assert.Equal(allocated, GC.GetAllocatedBytesForCurrentThread());
        Assert.InRange(highest - lowest, TimeSpan.Zero, SleepCycleTracker.MinimumSleep / 5);
        Assert.InRange(first, -SleepCycleTracker.MinimumSleep, TimeSpan.FromMilliseconds(Environment.TickCount64));
        monitor.Dispose();
        monitor.Dispose();
        Assert.Empty(log.Entries);
    }

    /// <summary>
    /// After a sleep nobody may count as present until Windows reports a user, the session is unlocked, or the main window is activated, and every change
    /// must be reported. A resume alone can come from a timer. The lock state of the test computer is only read. Prevents a question on an unattended
    /// computer, and a question that never appears.
    /// </summary>
    /// <param name="sign">The sign of the user.</param>
    [Theory]
    [InlineData("resume")]
    [InlineData("unlock")]
    [InlineData("window")]
    public void UserIsPresentAfterASign(string sign)
    {
        const uint SessionChange = 0x02B1;
        const nint Unlock = 8, Lock = 7;
        if (!OperatingSystem.IsWindows()) return;
        using var presence = new WindowsUserPresence(_power, new MemoryDiagnosticLog());
        bool isSessionOpen = presence.CanInteract;
        int changes = 0;
        presence.Changed += () => changes++;
        _power.Raise(SystemPowerEvent.Suspending);
        _power.Raise(SystemPowerEvent.Resumed);
        presence.OnWindowMessage(SessionChange, Lock);
        presence.OnWindowMessage(SessionChange + 1, Unlock);
        Assert.False(presence.CanInteract);
        Assert.Equal(2, changes);

        if (sign == "resume") _power.Raise(SystemPowerEvent.ResumedByUser);
        else if (sign == "unlock") presence.OnWindowMessage(SessionChange, Unlock);
        else presence.OnWindowActivated();
        Assert.Equal(isSessionOpen, presence.CanInteract);
        Assert.Equal(3, changes);
        presence.OnWindowActivated();
        Assert.Equal(3, changes);
        presence.Dispose();
        Assert.False(_power.IsObserved);
    }
}
