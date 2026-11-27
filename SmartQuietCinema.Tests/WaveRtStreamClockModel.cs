namespace SmartQuietCinema.Tests;

/// <summary>
/// Independent user-mode model of the simulated WaveRT render clock in the staged SysVAD stream
/// (<c>obj/SysVAD/audio/sysvad/EndpointsCommon/minwavertstream.cpp</c>, pinned revision d49bb7d7).
/// It reproduces the integer arithmetic of <c>TimerNotifyRT</c>, <c>UpdatePosition</c>, <c>GetPacketCount</c>,
/// and the packet acceptance check in <c>SetWritePacket</c> so that callback schedules can be replayed deterministically
/// without a kernel-mode driver.
/// </summary>
/// <remarks>
/// Only the render path with event notifications and without EOS, sideband, or keyword detection is modeled.
/// All times are in 100-nanosecond units (hns), matching <c>KSCONVERT_PERFORMANCE_TIME</c>. The C++ casts and 32-bit
/// unsigned products are preserved with unchecked arithmetic so overflow and truncation behave like the driver.
/// <see cref="CountCrossedBoundaries"/> selects the v7 behavior for positive elapsed times and valid buffer geometry.
/// The model does not execute the production C++ or model stream lifecycle, synchronization, or hardware timing.
/// </remarks>
internal sealed class WaveRtStreamClockModel
{
    /// <summary>100-ns units per millisecond, as <c>HNSTIME_PER_MILLISECOND</c> in the driver.</summary>
    public const ulong HnsPerMillisecond = 10000;

    /// <summary>Milliseconds per second used by the byte displacement calculation in <c>UpdatePosition</c>.</summary>
    private const uint MillisecondsPerSecond = 1000;

    private readonly uint _bytesPerSecond;
    private readonly uint _notificationIntervalMs;
    private ulong _dmaTimeStamp;
    private ulong _elapsedTimeCarryForward;
    private uint _byteDisplacementCarryForward;
    private ulong _lastDpcTimeStamp;

    /// <summary>Creates a stream clock in the running state with the driver's buffer and notification geometry.</summary>
    /// <param name="bytesPerSecond">The format's <c>nAvgBytesPerSec</c>, stored by the driver as <c>m_ulDmaMovementRate</c>.</param>
    /// <param name="bufferBytes">The WaveRT buffer size requested by the audio engine.</param>
    /// <param name="notificationsPerBuffer">The engine's notification count, also the number of packets per buffer.</param>
    /// <param name="runTime">The QPC time of the RUN transition in hns.</param>
    /// <param name="countCrossedBoundaries">False reproduces upstream SysVAD; true models the v7 boundary count.</param>
    public WaveRtStreamClockModel(uint bytesPerSecond, uint bufferBytes, uint notificationsPerBuffer, ulong runTime, bool countCrossedBoundaries)
    {
        _bytesPerSecond = bytesPerSecond;
        PacketBytes = bufferBytes / notificationsPerBuffer;
        // Same integer expressions as AllocateBufferWithNotification.
        _notificationIntervalMs = (uint)((ulong)bufferBytes * MillisecondsPerSecond / bytesPerSecond / notificationsPerBuffer);
        _dmaTimeStamp = _lastDpcTimeStamp = runTime;
        CountCrossedBoundaries = countCrossedBoundaries;
    }

    /// <summary>Gets whether v7 boundary counting is active.</summary>
    public bool CountCrossedBoundaries { get; }

    /// <summary>Gets the bytes per notification packet.</summary>
    public uint PacketBytes { get; }

    /// <summary>Gets the 64-bit completed packet counter, <c>m_llPacketCounter</c>.</summary>
    public long PacketCounter { get; private set; }

    /// <summary>Gets the time-based linear byte position, <c>m_ullLinearPosition</c>.</summary>
    public ulong LinearPosition { get; private set; }

    /// <summary>Gets the time carried toward the next notification, <c>m_hnsDPCTimeCarryForward</c>.</summary>
    public ulong DpcTimeCarryForward { get; private set; }

    /// <summary>Gets the number of buffer completion events signaled so far.</summary>
    public int NotificationEvents { get; private set; }

    /// <summary>
    /// Replays one <c>TimerNotifyRT</c> callback at the given time.
    /// Upstream advances the packet counter by at most one per callback and subtracts one interval from the carry,
    /// while <c>UpdatePosition</c> advances the linear position by the full elapsed time.
    /// </summary>
    /// <param name="now">The callback QPC time in hns.</param>
    /// <returns>True when the callback signaled a buffer completion event.</returns>
    public bool TimerCallback(ulong now)
    {
        var intervalHns = _notificationIntervalMs * HnsPerMillisecond;
        var elapsedHns = unchecked(now - _lastDpcTimeStamp + DpcTimeCarryForward);
        long completedPackets;
        if (CountCrossedBoundaries)
        {
            // Candidate: every notification boundary crossed since the last completion advances the counter.
            completedPackets = (long)(elapsedHns / intervalHns);
            if (completedPackets == 0) return false;
            DpcTimeCarryForward = elapsedHns - (ulong)completedPackets * intervalHns;
        }
        else
        {
            // Upstream: (ULONG)(...)/10000 truncates to 32 bits before dividing.
            var elapsedMs = unchecked((uint)elapsedHns) / (uint)HnsPerMillisecond;
            if (elapsedMs < _notificationIntervalMs) return false;
            DpcTimeCarryForward = unchecked(elapsedHns - intervalHns);
            completedPackets = 1;
        }

        _lastDpcTimeStamp = now;
        UpdatePosition(now);
        PacketCounter += completedPackets;
        NotificationEvents++;
        return true;
    }

    /// <summary>Replays <c>GetPacketCount</c> in the RUN state: it refreshes the linear position and returns the low 32 bits of the counter.</summary>
    /// <param name="now">The call's QPC time in hns.</param>
    /// <returns>The value the driver reports to the audio engine.</returns>
    public uint GetPacketCount(ulong now)
    {
        UpdatePosition(now);
        return unchecked((uint)PacketCounter);
    }

    /// <summary>Replays the packet number check of <c>SetWritePacket</c> in the RUN state, without EOS.</summary>
    /// <param name="packetNumber">The packet number supplied by the audio engine.</param>
    /// <returns>The status the driver would return for that packet number.</returns>
    public WritePacketStatus SetWritePacket(uint packetNumber)
    {
        var expectedPacket = unchecked((uint)PacketCounter + 1);
        // Modulo arithmetic, as in the driver: LONG delta = ULONG - ULONG.
        var delta = unchecked((int)(packetNumber - expectedPacket));
        return delta < 0 ? WritePacketStatus.DataLate : delta > 0 ? WritePacketStatus.DataOverrun : WritePacketStatus.Success;
    }

    /// <summary>Port of <c>UpdatePosition</c> for a render stream: whole elapsed milliseconds become bytes, with both remainders carried.</summary>
    /// <param name="now">The QPC time in hns.</param>
    private void UpdatePosition(ulong now)
    {
        var elapsed = unchecked(now - _dmaTimeStamp + _elapsedTimeCarryForward);
        var elapsedMs = unchecked((uint)elapsed) / (uint)HnsPerMillisecond;
        _elapsedTimeCarryForward = elapsed % HnsPerMillisecond;
        // ULONG * ULONG in the driver; the product wraps at 32 bits.
        var scaled = unchecked(_bytesPerSecond * elapsedMs + _byteDisplacementCarryForward);
        var byteDisplacement = scaled / MillisecondsPerSecond;
        _byteDisplacementCarryForward = scaled % MillisecondsPerSecond;
        LinearPosition += byteDisplacement;
        _dmaTimeStamp = now;
    }
}

/// <summary>Statuses returned by the modeled <c>SetWritePacket</c> packet number check.</summary>
internal enum WritePacketStatus
{
    /// <summary>The packet number matched the next expected packet.</summary>
    Success,

    /// <summary><c>STATUS_DATA_LATE_ERROR</c>: the engine wrote a packet the driver considers already past.</summary>
    DataLate,

    /// <summary><c>STATUS_DATA_OVERRUN</c>: the engine wrote ahead of the packet the driver expects.</summary>
    DataOverrun
}
