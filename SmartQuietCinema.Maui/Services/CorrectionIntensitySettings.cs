using System.Globalization;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Maui.Services;

/// <summary>
/// Applies the correction intensity selected with the slider to the audio processing at once and stores it when the slider rests.
/// </summary>
/// <remarks>
/// A drag raises many changes per second and MAUI rewrites its whole preference file for every stored value, so only a value that has not
/// changed for <see cref="SaveDelay"/> is stored. The caller checks this regularly with <see cref="SaveIfSettled"/> and stores a pending
/// value with <see cref="Save"/> before the application exits. All members must be called from the UI thread.
/// </remarks>
public sealed class CorrectionIntensitySettings
{
    /// <summary>Time without a change after which the selected value is stored.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);

    private readonly CorrectionIntensity _intensity;
    private readonly ICorrectionIntensityStore _store;
    private readonly TimeProvider _time;
    private readonly IDiagnosticLog? _log;

    /// <summary>Time stamp of the last change that is not stored yet, or null.</summary>
    private long? _pendingSince;

    /// <summary>
    /// Applies the stored intensity, or the default one if none is stored or the stored text is not a whole number within the range.
    /// </summary>
    /// <param name="intensity">The intensity shared with the audio processing.</param>
    /// <param name="store">The store of the selected intensity.</param>
    /// <param name="time">The clock used for the save delay.</param>
    /// <param name="log">Receives a selected value once when it is stored, and never the movements of the slider. Null records nothing.</param>
    public CorrectionIntensitySettings(CorrectionIntensity intensity, ICorrectionIntensityStore store, TimeProvider time, IDiagnosticLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(intensity);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);

        _intensity = intensity;
        _store = store;
        _time = time;
        _log = log;
        _intensity.Percent = Parse(ReadPreference());
    }

    /// <summary>Gets the selected intensity in percent.</summary>
    public int Percent => _intensity.Percent;

    /// <summary>
    /// Applies a slider position, rounded to whole percent, to the audio processing.
    /// </summary>
    /// <param name="value">The slider position in percent.</param>
    /// <returns>Whether the intensity changed. Movements within one percent change nothing.</returns>
    public bool Select(double value)
    {
        if (!double.IsFinite(value)) return false;

        int percent = (int)Math.Round(Math.Clamp(value, CorrectionIntensity.MinimumPercent, CorrectionIntensity.MaximumPercent));
        if (percent == _intensity.Percent) return false;

        _intensity.Percent = percent;
        _pendingSince = _time.GetTimestamp();
        return true;
    }

    /// <summary>Stores the selected intensity if it has not changed for <see cref="SaveDelay"/>.</summary>
    public void SaveIfSettled()
    {
        if (_pendingSince is long since && _time.GetElapsedTime(since) >= SaveDelay) Save();
    }

    /// <summary>
    /// Stores a pending selection immediately. If this fails, the selection still applies until the application closes.
    /// </summary>
    public void Save()
    {
        if (_pendingSince is null) return;

        _pendingSince = null;
        _log?.Write(LogEvents.IntensityChanged, _intensity.Percent);
        try
        {
            _store.Write(_intensity.Percent.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log?.Write(LogEvents.SettingFailed, exception, LogOperation.CorrectionIntensity);
        }
    }

    /// <summary>Reads the stored text. A store that cannot be read counts as empty, so it cannot prevent the application from starting.</summary>
    /// <returns>The stored text, or null.</returns>
    private string? ReadPreference()
    {
        try
        {
            return _store.Read();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log?.Write(LogEvents.SettingFailed, exception, LogOperation.CorrectionIntensity);
            return null;
        }
    }

    /// <summary>Converts the stored text to an intensity.</summary>
    /// <param name="text">The stored text, or null.</param>
    /// <returns>The stored intensity, or the default for a missing, damaged or out-of-range value.</returns>
    private static int Parse(string? text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int percent) && percent is >= CorrectionIntensity.MinimumPercent and <= CorrectionIntensity.MaximumPercent
        ? percent
        : CorrectionIntensity.DefaultPercent;
}
