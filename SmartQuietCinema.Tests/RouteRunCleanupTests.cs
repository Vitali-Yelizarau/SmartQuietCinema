using System.Runtime.CompilerServices;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Tools.VirtualAudioProbe;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Regression tests for route-run cleanup (P2-04) and exclusive telemetry export (P2-08): cleanup and export failures must never
/// replace the original route failure, every cleanup step must run, and telemetry export must never overwrite existing evidence.
/// </summary>
public sealed class RouteRunCleanupTests
{
    /// <summary>
    /// A primary route failure followed by failing stop, stimulus stop, disposal and telemetry export: every step still runs, each
    /// cleanup failure is reported separately, and the original exception is rethrown with its original stack trace.
    /// </summary>
    [Fact]
    public async Task PrimaryFailureSurvivesFailingCleanup()
    {
        var log = new StringWriter();
        var cleanup = new RouteCleanup(log);
        var steps = new List<string>();
        try
        {
            ThrowRouteFailure();
        }
        catch (Exception exception)
        {
            cleanup.Fail(exception);
        }
        await cleanup.RunAsync("route stop", () => { steps.Add("stop"); return Task.FromException(new IOException("stop failed")); });
        cleanup.Run("stimulus stop", () => { steps.Add("player"); throw new InvalidOperationException("player stop failed"); });
        await cleanup.RunAsync("route session disposal", async () => { steps.Add("dispose"); await Task.Yield(); throw new ObjectDisposedException("session"); });
        cleanup.Run("telemetry export", () => { steps.Add("export"); throw new UnauthorizedAccessException("export denied"); });

        var thrown = Assert.Throws<TimeoutException>(cleanup.ThrowIfFailed);
        Assert.Equal("route failed", thrown.Message);
        Assert.Contains(nameof(ThrowRouteFailure), thrown.StackTrace);
        Assert.Equal(["stop", "player", "dispose", "export"], steps);
        Assert.Equal(4, cleanup.Secondary.Count);
        string text = log.ToString();
        foreach (string step in new[] { "route stop", "stimulus stop", "route session disposal", "telemetry export" }) Assert.Contains($"RouteCleanup: {step} failed", text);
        Assert.Contains("Route failure, with 4 secondary failure(s) reported above", text);
        Assert.Contains($"{nameof(TimeoutException)}: route failed", text);
        Assert.Contains(nameof(ThrowRouteFailure), text);
    }

    /// <summary>
    /// An auxiliary worker failure (stimulus or HDA loopback) is reported separately and does not replace the primary failure; a second
    /// route failure is reported as secondary instead of overwriting the first.
    /// </summary>
    [Fact]
    public void AuxiliaryFailureIsReportedWithoutReplacingThePrimary()
    {
        var log = new StringWriter();
        var cleanup = new RouteCleanup(log);
        var primary = new InvalidOperationException("Route or an auxiliary stream stopped during startup.", new IOException("loopback lost"));
        cleanup.Fail(primary);
        cleanup.Fail(new InvalidOperationException("later"));
        cleanup.ReportAuxiliary("HDA loopback", primary.InnerException!);
        cleanup.ReportAuxiliary("stimulus", new IOException("stimulus lost"));
        Assert.Same(primary, Assert.Throws<InvalidOperationException>(cleanup.ThrowIfFailed));
        Assert.Contains("Auxiliary stream failure (HDA loopback", log.ToString());
        Assert.Contains("Auxiliary stream failure (stimulus", log.ToString());
        Assert.Contains("System.IO.IOException: loopback lost", log.ToString());
        Assert.Contains("RouteCleanup: route failed", log.ToString());
        Assert.IsType<IOException>(primary.InnerException);
    }

    /// <summary>Without a primary failure, a single cleanup failure is rethrown as is and several are aggregated, so none is lost.</summary>
    [Fact]
    public async Task CleanupFailuresWithoutPrimaryAreRethrown()
    {
        var single = new RouteCleanup(TextWriter.Null);
        await single.RunAsync("route stop", () => Task.FromException(new IOException("stop failed")));
        Assert.Equal("stop failed", Assert.Throws<IOException>(single.ThrowIfFailed).Message);

        var several = new RouteCleanup(TextWriter.Null);
        several.Run("a", () => throw new IOException("a"));
        several.Run("b", () => throw new IOException("b"));
        Assert.Equal(2, Assert.Throws<AggregateException>(several.ThrowIfFailed).InnerExceptions.Count);

        var clean = new RouteCleanup(TextWriter.Null);
        clean.Run("ok", () => { });
        clean.ThrowIfFailed();
    }

    /// <summary>
    /// Each telemetry file is created exclusively: when the CSV, the schema, or the summary already exists, the pre-existing file is
    /// preserved byte for byte, the files created by this attempt are removed, and the failure names the colliding file.
    /// </summary>
    [Theory]
    [InlineData(RouteTelemetryExport.RecordsFileName, 0)]
    [InlineData(RouteTelemetryExport.SchemaFileName, 1)]
    [InlineData(RouteTelemetryExport.SummaryFileName, 2)]
    public void TelemetryExportNeverOverwritesEvidence(string existing, int createdBeforeCollision)
    {
        string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sqc-export-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string path = Path.Combine(directory, existing);
            File.WriteAllText(path, "pre-existing evidence");
            var log = new StringWriter();
            var failure = Assert.Throws<IOException>(() => RouteTelemetryExport.Write(Snapshot(), directory, 1, 2, log));
            Assert.Equal("pre-existing evidence", File.ReadAllText(path));
            Assert.Equal([existing], Directory.GetFiles(directory).Select(Path.GetFileName));
            Assert.Contains($"writing {existing} failed", failure.Message);
            Assert.Contains(createdBeforeCollision == 0 ? "No file was created" : "Removed files created by this attempt", failure.Message);
            Assert.DoesNotContain("RouteTelemetry: records=", log.ToString());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>A successful export creates exactly the three files and prints the status line including failed records.</summary>
    [Fact]
    public void TelemetryExportCreatesThreeFiles()
    {
        string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sqc-export-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var log = new StringWriter();
            RouteTelemetryExport.Write(Snapshot() with { FailedRecords = 1 }, directory, 1, 2, log);
            Assert.Equal(3, Directory.GetFiles(directory).Length);
            Assert.Contains("complete=False", log.ToString());
            Assert.Contains("failed=1", log.ToString());
            Assert.Contains("WARNING", log.ToString());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Throws the primary failure from a named frame so the test can check that its stack trace is preserved.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowRouteFailure() => throw new TimeoutException("route failed");

    /// <summary>Builds a small complete snapshot.</summary>
    private static AudioRouteTelemetrySnapshot Snapshot() => new([new(1, 0, -1, -1, AudioRouteTelemetryEvent.SessionState, 0, 1, -1, -1, 0)], 4, 0, AudioRouteTelemetry.TestFrequency, 0);
}
