namespace SmartQuietCinema.Maui.Services;

/// <summary>
/// Keeps the correction intensity that the user selected explicitly. The default value never reaches the store by itself.
/// </summary>
public interface ICorrectionIntensityStore
{
    /// <summary>
    /// Reads the stored intensity without checking it.
    /// </summary>
    /// <returns>The stored text, which may be invalid, or null if the user has not selected an intensity.</returns>
    string? Read();

    /// <summary>
    /// Replaces the stored intensity.
    /// </summary>
    /// <param name="percent">The selected intensity as an invariant integer.</param>
    void Write(string percent);
}
