using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>
/// A capture stream driven synchronously by the test: <see cref="Push"/> delivers a packet on the calling thread.
/// It enforces the single-start contract and records start, stop, and disposal for lifecycle assertions.
/// </summary>
internal sealed class ManualCapture(AudioStreamFormat? format = null) : IAudioRouteCapture
{
    private AudioCaptureCallback? _onSamples;
    private Action<Exception>? _onFailure;

    public AudioStreamFormat Format { get; } = format ?? AudioStreamFormat.RouteFormat;
    public Exception? StartException { get; init; }
    public Action? OnStart { get; init; }
    public bool Started { get; private set; }
    public int StopCalls { get; private set; }
    public bool Disposed { get; private set; }

    /// <summary>Records the callbacks or throws the configured start failure.</summary>
    public void Start(AudioCaptureCallback onSamples, Action<Exception> onFailure)
    {
        if (Started) throw new InvalidOperationException("Started twice.");
        OnStart?.Invoke();
        if (StartException is not null) throw StartException;
        (_onSamples, _onFailure, Started) = (onSamples, onFailure, true);
    }

    /// <summary>Delivers one packet unless the stream was stopped, as a real stream would after stop.</summary>
    public void Push(float[] samples, AudioCaptureFlags flags = AudioCaptureFlags.None)
    {
        if (Started && StopCalls == 0) _onSamples!(samples, flags);
    }

    /// <summary>Reports a stream failure such as device removal.</summary>
    public void Fail(Exception exception) => _onFailure!(exception);

    /// <summary>Counts stop requests.</summary>
    public Task StopAsync()
    {
        StopCalls++;
        return Task.CompletedTask;
    }

    /// <summary>Optional disposal step that a test can block to hold the session's lifecycle operation open.</summary>
    public Func<Task>? DisposeHook { get; init; }

    /// <summary>Records disposal after the optional hook completes.</summary>
    public async ValueTask DisposeAsync()
    {
        if (DisposeHook is not null) await DisposeHook();
        Disposed = true;
    }
}

/// <summary>A playback stream driven synchronously by the test: <see cref="Pull"/> requests one buffer on the calling thread.</summary>
internal sealed class ManualPlayback(AudioStreamFormat? format = null) : IAudioRoutePlayback
{
    private AudioRenderCallback? _fill;
    private Action<Exception>? _onFailure;

    public AudioStreamFormat Format { get; } = format ?? AudioStreamFormat.RouteFormat;
    public Exception? StartException { get; init; }
    public Exception? FailureDuringStart { get; init; }
    public Action? OnStart { get; init; }
    public bool Started { get; private set; }
    public int StopCalls { get; private set; }
    public bool Disposed { get; private set; }

    /// <summary>Records the callbacks, optionally simulating either a start exception or a synchronous endpoint failure notification.</summary>
    public void Start(AudioRenderCallback fill, Action<Exception> onFailure)
    {
        if (Started) throw new InvalidOperationException("Started twice.");
        OnStart?.Invoke();
        if (StartException is not null) throw StartException;
        (_fill, _onFailure, Started) = (fill, onFailure, true);
        if (FailureDuringStart is not null) onFailure(FailureDuringStart);
    }

    /// <summary>Requests one stereo buffer, pre-filled with a sentinel so unwritten samples would be detected.</summary>
    public float[] Pull(int frames)
    {
        float[] buffer = Enumerable.Repeat(float.NaN, frames * AudioStreamFormat.RouteFormat.Channels).ToArray();
        if (Started && StopCalls == 0) _fill!(buffer);
        return buffer;
    }

    /// <summary>Reports a stream failure such as device removal.</summary>
    public void Fail(Exception exception) => _onFailure!(exception);

    /// <summary>Counts stop requests.</summary>
    public Task StopAsync()
    {
        StopCalls++;
        return Task.CompletedTask;
    }

    /// <summary>Records disposal.</summary>
    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// A deterministic stand-in DSP: doubles every sample and counts processed frames, so transport tests can predict
/// exact output values and detect a pipeline that bypasses processing.
/// </summary>
internal sealed class DoublingProcessor : IAudioProcessor
{
    public long Frames { get; private set; }
    public Action? DuringProcess { get; set; }

    /// <summary>Doubles samples in place.</summary>
    public void Process(Span<float> samples, int channels, int sampleRate)
    {
        DuringProcess?.Invoke();
        for (int i = 0; i < samples.Length; i++) samples[i] *= 2;
        Frames += samples.Length / channels;
    }
}
