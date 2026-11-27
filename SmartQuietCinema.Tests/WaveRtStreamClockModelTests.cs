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
    /// on these short schedules, before rollover. The test checks the model only and leaves the source of the captured jumps open.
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

    /// <summary>Checks exact packet counts against the absolute position at a fractional callback, a multi-boundary delay, and the next packet edge.</summary>
    [Fact]
    public void V7CountsFractionalAndMultipleBoundariesOnAnExactGrid()
    {
        const ulong TwentyFiveMilliseconds = 250_000;
        const ulong ThirtyMilliseconds = 300_000;
        var clock = Replay(true, [RunTime + DefaultClockTick]);
        Assert.Equal(1, clock.PacketCounter);
        Assert.Equal(56_250UL, clock.DpcTimeCarryForward);

        Assert.True(clock.TimerCallback(RunTime + DefaultClockTick + TwentyFiveMilliseconds));
        Assert.Equal(4, clock.PacketCounter);
        Assert.Equal(6_250UL, clock.DpcTimeCarryForward);
        Assert.Equal(2, clock.NotificationEvents);
        Assert.Equal(7_680UL, clock.LinearPosition);

        Assert.True(clock.TimerCallback(RunTime + DefaultClockTick + TwentyFiveMilliseconds + ThirtyMilliseconds));
        Assert.Equal(7, clock.PacketCounter);
        Assert.Equal(13_440UL, clock.LinearPosition);
    }

    /// <summary>Characterizes the audited fractional-packet defect using actual buffer geometry as the independent completed-packet oracle.</summary>
    [Fact]
    public void V7MillisecondGridCanReportPacketsBeforeTheirBytesTransfer()
    {
        // This valid two-packet buffer holds 1,024 stereo PCM16 frames, so each packet holds 512 frames.
        const uint FractionalBufferBytes = 4096;
        const ulong ThirtyMilliseconds = 300_000;
        var clock = new WaveRtStreamClockModel(BytesPerSecond, FractionalBufferBytes, NotificationsPerBuffer, RunTime, true);

        clock.TimerCallback(RunTime + ThirtyMilliseconds);

        // After 30 ms, 1,440 frames have elapsed and only two complete 512-frame packets fit.
        Assert.Equal(5_760UL, clock.LinearPosition);
        Assert.Equal(2UL, clock.LinearPosition / (FractionalBufferBytes / NotificationsPerBuffer));
        Assert.Equal(3u, clock.GetPacketCount(RunTime + ThirtyMilliseconds));
        Assert.Equal(WritePacketStatus.DataLate, clock.SetWritePacket(3));
    }

    /// <summary>Characterizes the inherited 32-bit byte-product overflow after a long delayed position update, while the v7 packet count still advances.</summary>
    [Fact]
    public void V7LongSingleUpdateCanAdvancePacketCountPastOverflowedPosition()
    {
        const ulong StallSeconds = 25;
        var clock = Replay(true, [RunTime + StallSeconds * OneSecond]);

        Assert.Equal(2_500, clock.PacketCounter);
        Assert.Equal(1, clock.NotificationEvents);
        Assert.Equal(505_032UL, clock.LinearPosition);
        Assert.NotEqual(StallSeconds * BytesPerSecond, clock.LinearPosition);
    }

    /// <summary>Exercises the completed-packet projection and write status across the unsigned 32-bit boundary, independently of DMA position.</summary>
    [Fact]
    public void V7ReportedCountWrapsAndPreservesAdjacentWriteStatus()
    {
        // Use a synthetic large clock step only to reach the counter boundary. It does not validate the simulated DMA position.
        const ulong PacketDuration = 100_000;
        ulong beforeWrap = RunTime + uint.MaxValue * PacketDuration;
        var clock = Replay(true, [beforeWrap]);
        Assert.Equal(uint.MaxValue, clock.GetPacketCount(beforeWrap));
        Assert.Equal(WritePacketStatus.Success, clock.SetWritePacket(0));

        ulong afterWrap = beforeWrap + PacketDuration;
        clock.TimerCallback(afterWrap);
        Assert.Equal((long)uint.MaxValue + 1, clock.PacketCounter);
        Assert.Equal(0u, clock.GetPacketCount(afterWrap));
        Assert.Equal(WritePacketStatus.DataLate, clock.SetWritePacket(0));
        Assert.Equal(WritePacketStatus.Success, clock.SetWritePacket(1));
        Assert.Equal(WritePacketStatus.DataOverrun, clock.SetWritePacket(2));
    }

    /// <summary>Checks that fractional time accumulates across a long irregular run and that whole buffer cycles do not reset linear position.</summary>
    [Fact]
    public void V7ModelMaintainsAnExactGridOverAnHourOfIrregularUpdates()
    {
        const int SecondsPerHour = 60 * 60;
        const ulong Offset = 656_251;
        var clock = new WaveRtStreamClockModel(BytesPerSecond, BufferBytes, NotificationsPerBuffer, RunTime, true);
        for (ulong second = 0; second < SecondsPerHour; second++)
        {
            ulong start = RunTime + second * OneSecond;
            clock.TimerCallback(start + Offset);
            clock.TimerCallback(start + OneSecond);
        }

        Assert.Equal(SecondsPerHour * 100, clock.PacketCounter);
        Assert.Equal(SecondsPerHour * (ulong)BytesPerSecond, clock.LinearPosition);
        Assert.Equal(0UL, clock.LinearPosition % BufferBytes);
        Assert.Equal(0UL, clock.DpcTimeCarryForward);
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
