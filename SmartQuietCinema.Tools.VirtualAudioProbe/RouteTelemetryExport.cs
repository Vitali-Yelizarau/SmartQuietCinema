using System.Globalization;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tools.VirtualAudioProbe;

/// <summary>Writes exported route telemetry, its schema, and the underflow timeline summary into a route evidence directory.</summary>
/// <remarks>Runs only after the route streams have stopped; it formats and writes files and must never run on an audio thread.</remarks>
internal static class RouteTelemetryExport
{
    internal const string RecordsFileName = "route-telemetry.csv";
    internal const string SchemaFileName = "route-telemetry-schema.txt";
    internal const string SummaryFileName = "route-telemetry-summary.txt";
    private const double MicrosecondsPerSecond = 1_000_000.0;
    private const double MillisecondsPerSecond = 1000.0;

    /// <summary>Writes the three telemetry files as new files and prints the completeness line.</summary>
    /// <param name="snapshot">Telemetry exported after the streams stopped.</param>
    /// <param name="directory">Existing evidence directory.</param>
    /// <param name="steadyStartTicks">Stopwatch ticks at the start of the acceptance window.</param>
    /// <param name="steadyEndTicks">Stopwatch ticks at the end of the acceptance window.</param>
    /// <param name="log">Destination of the status lines, or null for the console.</param>
    /// <exception cref="IOException">
    /// Thrown when any file already exists or cannot be written. Every file is created exclusively, so pre-existing evidence is never
    /// overwritten; files created by this attempt are removed, and the message names the failing file and what was removed.
    /// </exception>
    internal static void Write(AudioRouteTelemetrySnapshot snapshot, string directory, long steadyStartTicks, long steadyEndTicks, TextWriter? log = null)
    {
        log ??= Console.Out;
        AudioRouteTelemetryReport report = AudioRouteTelemetryAnalysis.Analyze(snapshot);
        string window = FormattableString.Invariant($"Steady acceptance window ticks: {steadyStartTicks}-{steadyEndTicks} (relative {(steadyStartTicks - snapshot.OriginTicks) * MillisecondsPerSecond / snapshot.Frequency:F3}-{(steadyEndTicks - snapshot.OriginTicks) * MillisecondsPerSecond / snapshot.Frequency:F3} ms; zero when the window was not reached)");
        var created = new List<string>();
        string current = RecordsFileName;
        try
        {
            WriteNew(directory, RecordsFileName, created, csv =>
            {
                csv.WriteLine("ticks,relative_us,sequence,event,frames,value,occupancy_before,occupancy_after,flags,position,qpc_100ns");
                foreach (var r in snapshot.Records)
                {
                    double relative = (r.Ticks - snapshot.OriginTicks) * MicrosecondsPerSecond / snapshot.Frequency;
                    csv.WriteLine(FormattableString.Invariant($"{r.Ticks},{relative:F1},{r.Sequence},{r.Event},{r.Frames},{r.Value},{r.OccupancyBefore},{r.OccupancyAfter},{r.Flags},{r.Position},{r.Qpc}"));
                }
            });
            current = SchemaFileName;
            WriteNew(directory, SchemaFileName, created, writer => writer.Write(Schema(snapshot, steadyStartTicks, steadyEndTicks)));
            current = SummaryFileName;
            WriteNew(directory, SummaryFileName, created, writer => writer.Write(window + Environment.NewLine + AudioRouteTelemetryAnalysis.Format(report)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Telemetry export is incomplete: writing {current} failed ({exception.Message}). {RemoveCreated(created)} Pre-existing files were not modified.", exception);
        }
        log.WriteLine(FormatStatusLine(report));
        if (!snapshot.IsComplete) log.WriteLine("WARNING: route telemetry is truncated, partially published or recording failed; see the summary.");
    }

    /// <summary>Creates one file exclusively, records it as created by this attempt, and writes its content.</summary>
    /// <param name="directory">Evidence directory.</param>
    /// <param name="name">File name.</param>
    /// <param name="created">Paths created by this attempt; the path is added as soon as the exclusive creation succeeded.</param>
    /// <param name="write">Writes the content.</param>
    private static void WriteNew(string directory, string name, List<string> created, Action<StreamWriter> write)
    {
        string path = Path.Combine(directory, name);
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        created.Add(path);
        using var writer = new StreamWriter(stream);
        write(writer);
    }

    /// <summary>Deletes only the files this export attempt created and describes the outcome.</summary>
    /// <param name="created">Paths created by this attempt.</param>
    /// <returns>A sentence naming removed files and files that could not be removed.</returns>
    private static string RemoveCreated(List<string> created)
    {
        var removed = new List<string>();
        var kept = new List<string>();
        foreach (string path in created)
        {
            try
            {
                File.Delete(path);
                removed.Add(Path.GetFileName(path));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                kept.Add(Path.GetFileName(path));
            }
        }
        string text = removed.Count == 0 ? "No file was created by this attempt." : $"Removed files created by this attempt: {string.Join(", ", removed)}.";
        return kept.Count == 0 ? text : $"{text} Could not remove partial files: {string.Join(", ", kept)}.";
    }

    /// <summary>Formats the single console line that <c>Invoke-VMwareRouteValidation.ps1</c> parses into its telemetry status.</summary>
    /// <param name="report">The analysis report of the exported snapshot.</param>
    /// <returns>The status line.</returns>
    internal static string FormatStatusLine(AudioRouteTelemetryReport report)
    {
        var s = report.Snapshot;
        return string.Create(CultureInfo.InvariantCulture, $"RouteTelemetry: records={s.Records.Count}, capacity={s.Capacity}, dropped={s.DroppedRecords}, complete={s.IsComplete}, underflows={report.Underflows.Count}, unpublished={s.UnpublishedRecords}, complete_timelines={report.Underflows.Count(u => u.IsComplete)}, failed={s.FailedRecords}");
    }

    /// <summary>Describes the CSV columns, units, timebase, and per-event field meanings.</summary>
    private static string Schema(AudioRouteTelemetrySnapshot snapshot, long steadyStartTicks, long steadyEndTicks) => string.Create(CultureInfo.InvariantCulture, $"""
        SmartQuietCinema route telemetry, schema 1
        Timebase: ticks = Stopwatch.GetTimestamp() (QueryPerformanceCounter on Windows), frequency {snapshot.Frequency} Hz, shared by all threads.
        origin_ticks = {snapshot.OriginTicks} (recorder creation); relative_us = (ticks - origin_ticks) / frequency in microseconds.
        Steady acceptance window ticks: {steadyStartTicks}-{steadyEndTicks}.
        Completeness: capacity {snapshot.Capacity} records, dropped {snapshot.DroppedRecords}, unpublished {snapshot.UnpublishedRecords}, failed {snapshot.FailedRecords}; dropped > 0 means events after the buffer filled are missing (statistics then cover only the retained prefix), unpublished > 0 means a writer was still running at export, failed > 0 means recording itself failed.
        Ordering: rows are sorted by ticks, then sequence. Equal ticks from different threads carry no causal order; sequence is not chronological across threads, but within one thread it is program order (the analysis groups render-thread events into callbacks by sequence).
        Columns: ticks, relative_us, sequence (reservation order), event, frames, value, occupancy_before, occupancy_after (FIFO frames, -1 = not recorded), flags, position, qpc_100ns (-1 = not recorded).
        Events:
          SessionState: value = AudioRouteState (0 Created, 1 Starting, 2 Running, 3 Stopping, 4 Stopped, 5 Faulted, 6 Disposed).
          CaptureEnter: platform capture callback entry; frames = packet frames; flags = AudioCaptureFlags (1 Discontinuity, 2 Silent, 4 TimestampError); position = WASAPI device position in frames; qpc_100ns = original WASAPI packet QPC (QueryPerformanceCounter converted to 100 ns by WASAPI).
            Packet QPC-to-callback delay = ticks converted exactly to 100 ns minus qpc_100ns. It covers engine timestamp to user-mode callback entry (signaling, scheduling, earlier packets in the same wake) and is not driver scheduling latency. Values with TimestampError, a missing QPC, a negative delay, or a delay above 10 s are reported as invalid, never clamped.
          CaptureExit: platform capture callback return; frames = packet frames.
          ProcessStart / ProcessEnd: one DSP slice on the capture thread; frames = slice frames.
          FifoWrite: frames = offered, value = accepted, occupancy before and after.
          Overflow: frames = dropped processed frames.
          RenderConfiguration: frames = player latency in ms after Init; value 1 = IAudioClient3 low-latency path active (derived metrics then unavailable).
          RenderBufferCapacity: frames = endpoint buffer capacity; flags 1 = derived from the first (full-buffer) render request of NAudio 3.3.0 WasapiPlayer, flags 2 = derivation unavailable.
          RenderEnter: platform render callback entry; frames = requested (= writable) frames; flags 1 = derived: value = padding (capacity - requested), position = capacity; flags 2 = derivation unavailable: value = -1 (a request exceeded the first request or low latency was active); flags 4 = initial fill before the client started: value = -1, no observed padding.
          RenderExit: platform render callback return; frames = delivered frames (always the full request).
          FifoRead: frames = requested, value = delivered from the FIFO, occupancy before and after.
          PrimingSilence: frames = silence frames while priming; occupancy_before = occupancy at the check.
          Primed: priming completed; occupancy_before = occupancy at the check.
          Underflow: frames = underflow silence frames; occupancy_before = occupancy before the read.
        Not recorded: capture-side WASAPI padding (backlog), playback CurrentPadding read directly, and the HDA verifier or stimulus streams.
        """);
}
