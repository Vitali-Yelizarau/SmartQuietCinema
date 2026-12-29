namespace SmartQuietCinema.Maui.Services;

/// <summary>
/// Keeps the selected correction intensity in the application preferences of MAUI.
/// </summary>
/// <remarks>
/// The value is stored as text because MAUI throws for some damaged integers instead of returning the default.
/// </remarks>
public sealed class CorrectionIntensityStore : ICorrectionIntensityStore
{
    /// <summary>
    /// Preference key. Renaming it discards the intensity selected by existing users.
    /// </summary>
    private const string IntensityKey = "CorrectionIntensityPercent";

    /// <inheritdoc />
    public string? Read() => Preferences.Default.Get<string?>(IntensityKey, null);

    /// <inheritdoc />
    public void Write(string percent) => Preferences.Default.Set(IntensityKey, percent);
}
