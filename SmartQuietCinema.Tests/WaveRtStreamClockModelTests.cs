namespace SmartQuietCinema.Tests;

/// <summary>
/// Replays deterministic timer callback schedules through the user-mode port of the SysVAD WaveRT render clock.
/// The tests document when upstream packet accounting stays consistent with the time-based linear position,
/// when it drifts, and how the candidate boundary counting correction behaves on the same schedules.
/// </summary>
public sealed class WaveRtStreamClockModelTests
{
    /// <summary>Stereo PCM16 at 48 kHz: 4 bytes per frame.</summary>
    private const uint BytesPerSecond = 48000 * 4;

    /// <summary>A 20 ms engine buffer with two notifications gives 10 ms, 480-frame packets, as observed in the VMware traces.</summary>
    private const uint BufferBytes = BytesPerSecond / 50;

    private const uint NotificationsPerBuffer = 2;
    private const uint FramesPerPacket = 480;
    private const ulong RunTime = 1_000_000_000;

    /// <summary>Requested EX_TIMER_HIGH_RESOLUTION period: 1 ms.</summary>
    private const ulong RequestedPeriod = WaveRtStreamClockModel.HnsPerMillisecond;

    /// <summary>Default Windows clock tick: 15.625 ms, the interval reported by NtQueryTimerResolution in the guest.</summary>
    private const ulong DefaultClockTick = 156250;

    private const ulong OneSecond = 10_000_000;

    /// <summary>
    /// Callbacks at the requested 1 ms period for one second must produce exactly 100 packets and 100 notifications
    /// with the counter matching the linear position. This pins the upstream behavior that is correct when the timer is honored.
    /// </summary>
    [Fact]
    public void UpstreamStaysAlignedWhenTimerFiresEveryMillisecond()
    {
        var clock = Replay(false, Periodic(RequestedPeriod, OneSecond));

        Assert.Equal(100, clock.PacketCounter);
        Assert.Equal(100, clock.NotificationEvents);
        Assert.Equal((ulong)BytesPerSecond, clock.LinearPosition);
        Assert.True(clock.DpcTimeCarryForward < RequestedPeriod);
    }

    /// <summary>
    /// When callbacks arrive only on the default 15.625 ms clock tick, upstream completes one packet per callback:
    /// 64 packets per second while the linear position advances a full second. The DPC carry grows past one interval and keeps growing.
    /// This is the drift hypothesized to break WaveRT packet accounting in the VMware guest when WPR is not running.
    /// </summary>
    [Fact]
    public void UpstreamPacketCounterLagsPositionWhenTimerFiresOnDefaultClockTick()
    {
        var clock = Replay(false, Periodic(DefaultClockTick, OneSecond));

        Assert.Equal(64, clock.PacketCounter);
        Assert.Equal((ulong)BytesPerSecond, clock.LinearPosition);
        Assert.Equal(36, PacketLag(clock));
        // 64 callbacks x 5.625 ms of unaccounted time each.
        Assert.Equal(64 * (DefaultClockTick - 10 * WaveRtStreamClockModel.HnsPerMillisecond), clock.DpcTimeCarryForward);
    }

    /// <summary>
    /// A single 15.625 ms stall within otherwise 1 ms callbacks must not leave a lasting lag in upstream: the carry lets the
    /// following 1 ms callbacks complete the missed boundary. This distinguishes an isolated DPC delay from a sustained coarse timer.
    /// </summary>
    [Fact]
    public void UpstreamRecoversFromIsolatedStallWhenMillisecondCallbacksResume()
    {
        var times = new List<ulong>();
        var now = RunTime;
        for (var i = 0; i < 200; i++)
        {
            now += i == 50 ? DefaultClockTick : RequestedPeriod;
            times.Add(now);
        }

        var clock = Replay(false, times);

        Assert.InRange(PacketLag(clock), 0, 1);
    }

    /// <summary>
    /// The candidate counts every crossed notification boundary, so the counter stays within one packet of the linear
    /// position for the requested period, the default clock tick, and an irregular schedule. Prevents a fix that only works for one cadence.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CandidateKeepsCounterWithinOnePacketOfPosition(int schedule)
    {
        var clock = Replay(true, Schedule(schedule));

        Assert.InRange(PacketLag(clock), 0, 1);
        Assert.True(clock.DpcTimeCarryForward < 10 * WaveRtStreamClockModel.HnsPerMillisecond);
    }

    /// <summary>
    /// On a 1 ms schedule the candidate must reproduce upstream exactly, so the correction cannot change behavior where the timer is honored.
    /// </summary>
    [Fact]
    public void CandidateMatchesUpstreamOnMillisecondSchedule()
    {
        var times = Periodic(RequestedPeriod, OneSecond);
        var upstream = new WaveRtStreamClockModel(BytesPerSecond, BufferBytes, NotificationsPerBuffer, RunTime, false);
        var candidate = new WaveRtStreamClockModel(BytesPerSecond, BufferBytes, NotificationsPerBuffer, RunTime, true);
        foreach (var time in times)
        {
            Assert.Equal(upstream.TimerCallback(time), candidate.TimerCallback(time));
            Assert.Equal(upstream.PacketCounter, candidate.PacketCounter);
            Assert.Equal(upstream.LinearPosition, candidate.LinearPosition);
        }
    }

    /// <summary>
    /// With a coarse timer, a packet number derived from the linear position is rejected by upstream <c>SetWritePacket</c>
    /// as an overrun but accepted by the candidate. This illustrates the mismatch between the two driver clocks; it does not model
    /// how the Windows audio engine actually chooses packet numbers.
    /// </summary>
    [Fact]
    public void PositionDerivedPacketNumberIsRejectedOnlyByUpstreamOnCoarseTimer()
    {
        var upstream = Replay(false, Periodic(DefaultClockTick, OneSecond));
        var candidate = Replay(true, Periodic(DefaultClockTick, OneSecond));

        Assert.Equal(WritePacketStatus.DataOverrun, upstream.SetWritePacket(PositionPacket(upstream) + 1));
        Assert.Equal(WritePacketStatus.Success, candidate.SetWritePacket(PositionPacket(candidate) + 1));
        Assert.Equal(WritePacketStatus.Success, upstream.SetWritePacket(unchecked((uint)upstream.PacketCounter + 1)));
        Assert.Equal(WritePacketStatus.DataLate, upstream.SetWritePacket(unchecked((uint)upstream.PacketCounter)));
    }

    /// <summary>
    /// The upstream counter never decreases while running and <c>GetPacketCount</c> never reports a smaller value than before,
    /// on any tested schedule. The observed (2^32 - 1) x 480-frame jumps therefore cannot be produced directly by this counter
    /// stepping back during RUN; they require a reset (PAUSE/STOP) or a consumer that extrapolated one packet ahead.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void UpstreamReportedPacketCountNeverStepsBackDuringRun(int schedule)
    {
        var clock = new WaveRtStreamClockModel(BytesPerSecond, BufferBytes, NotificationsPerBuffer, RunTime, false);
        var previous = clock.GetPacketCount(RunTime);
        foreach (var time in Schedule(schedule))
        {
            clock.TimerCallback(time);
            var reported = clock.GetPacketCount(time);
            Assert.True(reported >= previous);
            previous = reported;
        }
    }

    /// <summary>
    /// Documents the arithmetic behind the anomalous device position jumps: a 32-bit packet count that steps back by one,
    /// read as an unsigned delta of 480-frame packets, yields exactly the observed neighbor distance and deviation from the expected position.
    /// </summary>
    [Fact]
    public void ObservedLargeJumpsMatchOneStepBackInUnsignedPacketCount()
    {
        const uint previousCount = 1000;
        var unsignedDelta = unchecked(previousCount - 1 - previousCount);

        Assert.Equal(uint.MaxValue, unsignedDelta);
        Assert.Equal(((1UL << 32) - 1) * FramesPerPacket, unsignedDelta * (ulong)FramesPerPacket);
        Assert.Equal(2061584301120UL, (unsignedDelta - 1UL) * FramesPerPacket);
    }

    /// <summary>Builds the schedules shared by the theories: 1 ms, default clock tick, and an irregular deterministic mix.</summary>
    /// <param name="schedule">0 for 1 ms, 1 for 15.625 ms, 2 for an irregular mix.</param>
    /// <returns>Absolute callback times in hns.</returns>
    private static List<ulong> Schedule(int schedule)
    {
        if (schedule == 0) return Periodic(RequestedPeriod, OneSecond);
        if (schedule == 1) return Periodic(DefaultClockTick, OneSecond);
        // Irregular cadence alternating bursts of ~1 ms callbacks with coarse ticks and long stalls.
        ulong[] steps = [10000, 13000, 156250, 19000, 10000, 156250, 156250, 4000, 310000, 10000];
        var times = new List<ulong>();
        var now = RunTime;
        for (var i = 0; now - RunTime < OneSecond; i++) times.Add(now += steps[i % steps.Length]);
        return times;
    }

    /// <summary>Creates evenly spaced callback times after <see cref="RunTime"/> covering the given duration.</summary>
    private static List<ulong> Periodic(ulong period, ulong duration)
    {
        var times = new List<ulong>();
        for (var t = period; t <= duration; t += period) times.Add(RunTime + t);
        return times;
    }

    /// <summary>Runs the schedule through a fresh model.</summary>
    private static WaveRtStreamClockModel Replay(bool candidate, IEnumerable<ulong> times)
    {
        var clock = new WaveRtStreamClockModel(BytesPerSecond, BufferBytes, NotificationsPerBuffer, RunTime, candidate);
        foreach (var time in times) clock.TimerCallback(time);
        return clock;
    }

    /// <summary>Returns the number of whole packets the linear position represents.</summary>
    private static uint PositionPacket(WaveRtStreamClockModel clock) => (uint)(clock.LinearPosition / clock.PacketBytes);

    /// <summary>Returns how many packets the counter trails the linear position.</summary>
    private static long PacketLag(WaveRtStreamClockModel clock) => (long)(clock.LinearPosition / clock.PacketBytes) - clock.PacketCounter;
}
