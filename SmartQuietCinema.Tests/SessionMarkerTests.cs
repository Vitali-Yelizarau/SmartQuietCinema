using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Platform.Windows.Diagnostics;

namespace SmartQuietCinema.Tests;

/// <summary>Checks how a start recognizes the end of the previous run. Every run is simulated with its own marker object in a temporary folder.</summary>
public sealed class SessionMarkerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"SmartQuietCinema.Tests.{Guid.NewGuid():N}", "Session");
    private readonly LogClock _clock = new();
    private TimeSpan _uptime = TimeSpan.FromHours(5);

    private string MarkerPath => Path.Combine(_folder, "session.json");

    /// <summary>The first start and a start after a normal end must not report anything. Prevents a false notification at every start.</summary>
    [Fact]
    public void NormalEndLeavesNothing()
    {
        for (int run = 0; run < 2; run++)
        {
            SessionMarker marker = Create();
            Assert.False(Begin(marker).IsIncomplete);
            Assert.True(File.Exists(MarkerPath));
            marker.MarkClosing();
            marker.Complete();
            Assert.Empty(Directory.GetFiles(_folder));
        }
    }

    /// <summary>A run that ended without removing its marker must be recognized with its start, and the phase must tell what it was doing.</summary>
    /// <param name="phase">What the previous run marked last.</param>
    /// <param name="expected">The expected conclusion.</param>
    [Theory]
    [InlineData("", PreviousSessionEnd.ProcessEnded)]
    [InlineData("closing", PreviousSessionEnd.ShutdownInterrupted)]
    [InlineData("fatal", PreviousSessionEnd.FatalError)]
    public void InterruptedRunIsRecognized(string phase, PreviousSessionEnd expected)
    {
        DateTimeOffset start = _clock.Now;
        SessionMarker marker = Create();
        Begin(marker);
        if (phase == "closing") marker.MarkClosing();
        if (phase == "fatal") marker.MarkFatal();
        Pass(TimeSpan.FromMinutes(10));

        Assert.Equal(new(expected, start), Begin(Create()));
    }

    /// <summary>
    /// When Windows started after the interrupted run, the computer was switched off or restarted. A fatal error stays the better explanation. Prevents that a power failure
    /// looks like an error of the application.
    /// </summary>
    [Fact]
    public void RestartOfWindowsIsRecognized()
    {
        Begin(Create());
        Pass(TimeSpan.FromHours(1));
        _uptime = TimeSpan.FromMinutes(5);
        SessionMarker second = Create();
        Assert.Equal(PreviousSessionEnd.SystemRestarted, Begin(second).End);

        second.MarkFatal();
        Pass(TimeSpan.FromHours(1));
        _uptime = TimeSpan.FromMinutes(5);
        Assert.Equal(PreviousSessionEnd.FatalError, Begin(Create()).End);
    }

    /// <summary>A small correction of the clock must not look like a restart.</summary>
    [Fact]
    public void CorrectedClockIsNoRestart()
    {
        _uptime = TimeSpan.FromSeconds(10);
        Begin(Create());
        Pass(TimeSpan.FromSeconds(1));
        _clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(PreviousSessionEnd.ProcessEnded, Begin(Create()).End);
    }

    /// <summary>A damaged marker proves that a run was interrupted, but nothing about the reason, and must be replaced. Prevents both an error at the start and a guess.</summary>
    /// <param name="content">The content of the file.</param>
    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"Phase\":\"Run")]
    [InlineData("{\"Phase\":\"Other\",\"StartedAt\":\"2027-01-02T10:00:00.0000000+00:00\"}")]
    [InlineData("{\"Phase\":\"Running\",\"StartedAt\":\"yesterday\"}")]
    public void DamagedMarkerIsIncomplete(string content)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(MarkerPath, content);
        SessionMarker marker = Create();
        Assert.Equal(new(PreviousSessionEnd.Unknown), Begin(marker));
        marker.Complete();
        Assert.False(Begin(Create()).IsIncomplete);
    }

    /// <summary>A folder that cannot be used must be reported and must not prevent the start. Nothing is concluded from it.</summary>
    [Fact]
    public void UnusableFolderIsReported()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder)!);
        File.WriteAllText(_folder, string.Empty);
        Assert.Equal(PreviousSessionEnd.Completed, Create().Begin(out Exception? error).End);
        Assert.NotNull(error);
        File.Delete(_folder);
    }

    /// <summary>Creates the marker of a new process.</summary>
    /// <returns>The marker.</returns>
    private SessionMarker Create() => new(() => _folder, _clock, () => _uptime);

    /// <summary>Begins a run without an error.</summary>
    /// <param name="marker">The marker.</param>
    /// <returns>What is known about the previous run.</returns>
    private static PreviousSession Begin(SessionMarker marker)
    {
        PreviousSession previous = marker.Begin(out Exception? error);
        Assert.Null(error);
        return previous;
    }

    /// <summary>Lets time pass while Windows runs.</summary>
    /// <param name="time">The time.</param>
    private void Pass(TimeSpan time) => (_clock.Now, _uptime) = (_clock.Now + time, _uptime + time);

    /// <summary>Removes the temporary folder.</summary>
    public void Dispose()
    {
        if (Path.GetDirectoryName(_folder) is string root && Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
