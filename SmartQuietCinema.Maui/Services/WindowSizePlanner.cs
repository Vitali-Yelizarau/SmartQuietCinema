namespace SmartQuietCinema.Maui.Services;

/// <summary>The current vertical position and size of the window and the space it can use. All values are device-independent pixels.</summary>
/// <param name="Top">Distance of the window from the upper edge of the work area.</param>
/// <param name="Height">Height of the whole window including its frame and its title bar.</param>
/// <param name="AvailableHeight">Height of the work area, which is the monitor without the taskbar.</param>
public readonly record struct WindowArea(double Top, double Height, double AvailableHeight);

/// <summary>The planned vertical limits, size and position of the window in device-independent pixels.</summary>
/// <param name="MinimumHeight">The smallest height the user can select.</param>
/// <param name="MaximumHeight">The largest height the user can select.</param>
/// <param name="Top">Distance from the upper edge of the work area.</param>
/// <param name="Height">Height of the window.</param>
/// <param name="IsChanged">Whether the window has to be moved or resized. Otherwise position and height are the current ones.</param>
public readonly record struct WindowPlan(double MinimumHeight, double MaximumHeight, double Top, double Height, bool IsChanged);

/// <summary>The smallest and the largest size of the window, including its frame and its title bar.</summary>
/// <param name="MinimumWidth">The smallest width.</param>
/// <param name="MinimumHeight">The smallest height.</param>
/// <param name="MaximumWidth">The largest width.</param>
/// <param name="MaximumHeight">The largest height.</param>
public readonly record struct WindowLimits(double MinimumWidth, double MinimumHeight, double MaximumWidth, double MaximumHeight)
{
    /// <summary>Converts the limits from device-independent to physical pixels.</summary>
    /// <param name="scale">The physical pixels per device-independent pixel, for example 1.5 at a display scaling of 150 percent.</param>
    /// <returns>Whole physical pixels. They are rounded up, because one missing pixel would cut off the content at the smallest size.</returns>
    public WindowLimits ToPixels(double scale) => new(Math.Ceiling(MinimumWidth * scale), Math.Ceiling(MinimumHeight * scale), Math.Ceiling(MaximumWidth * scale), Math.Ceiling(MaximumHeight * scale));
}

/// <summary>
/// Decides how high the window has to be for its content. A window that was not resized by the user fits its content exactly. A window that the user
/// made higher keeps this height, grows only while the content needs more, for example for a notification, and returns to it afterwards.
/// </summary>
/// <param name="isDiagnosticMode">Whether the diagnostic controls are visible at the start.</param>
/// <param name="preferredMaximumHeight">The largest height as long as the content does not need more, in device-independent pixels.</param>
/// <remarks>
/// The class knows neither the window nor the monitor, so its rules can be tested without them. It remembers only what it changed itself. Everything
/// else, for example a resized window, is recognized because the window differs from the last plan. Calling it again without a change plans no change,
/// so frequent layout updates cannot start a loop.
/// </remarks>
public sealed class WindowSizePlanner(bool isDiagnosticMode, double preferredMaximumHeight)
{
    /// <summary>
    /// Difference in device-independent pixels that is not an action of the user. Whole physical pixels and the conversion between two monitors with
    /// different scaling change the logical size by up to one or two pixels. A larger value would miss a small manual change, a smaller one would
    /// treat a moved window as resized.
    /// </summary>
    public const double Tolerance = 2;

    /// <summary>The height the user selected, or null while the window fits its content.</summary>
    private double? _userHeight;

    /// <summary>The height after the last plan, or null before the first one.</summary>
    private double? _plannedHeight;

    /// <summary>The position before the window had to move up to stay on the monitor, or null if it did not move.</summary>
    private double? _originalTop;

    /// <summary>The position after the window moved up.</summary>
    private double _movedTop;

    /// <summary>The height the user selected in the normal mode, kept while the diagnostic controls are visible.</summary>
    private double? _normalUserHeight;

    private bool _isDiagnosticMode = isDiagnosticMode;

    /// <summary>Gets the largest height as long as the content does not need more, in device-independent pixels.</summary>
    public double PreferredMaximumHeight { get; private set; } = preferredMaximumHeight;

    /// <summary>
    /// Selects the mode for the next plans. A height that the user selects while the diagnostic controls are visible belongs to them. When they disappear, the
    /// height from before returns, so the normal window does not keep empty space for them.
    /// </summary>
    /// <param name="isDiagnosticMode">Whether the diagnostic controls are visible.</param>
    /// <param name="preferredMaximumHeight">The largest height of this mode in device-independent pixels.</param>
    public void SelectMode(bool isDiagnosticMode, double preferredMaximumHeight)
    {
        PreferredMaximumHeight = preferredMaximumHeight;
        if (_isDiagnosticMode == isDiagnosticMode) return;

        (_normalUserHeight, _userHeight) = isDiagnosticMode ? (_userHeight, _userHeight) : (null, _normalUserHeight);
        _isDiagnosticMode = isDiagnosticMode;
    }

    /// <summary>Plans the window for the current content and the current monitor.</summary>
    /// <param name="area">The current window and its work area.</param>
    /// <param name="requiredHeight">The height the window needs to show its whole content without scrolling, including frame and title bar.</param>
    /// <returns>The plan. It never exceeds the work area. If the content does not fit there, it has to scroll.</returns>
    public WindowPlan Plan(WindowArea area, double requiredHeight)
    {
        double minimum = Math.Min(requiredHeight, area.AvailableHeight);
        double maximum = Math.Max(minimum, Math.Min(PreferredMaximumHeight, area.AvailableHeight));

        // A window at its smallest height follows the content again, because the user cannot express anything smaller.
        if (_plannedHeight is double planned && !IsSame(area.Height, planned)) _userHeight = area.Height > minimum + Tolerance ? area.Height : null;

        double height = Math.Clamp(_userHeight ?? minimum, minimum, maximum);
        // A window that is only a rounding error higher stays as it is. One that is lower would cut off its content.
        if (area.Height >= minimum && IsSame(area.Height, height)) height = area.Height;

        double top = PlanTop(area, height);
        _plannedHeight = height;
        return new WindowPlan(minimum, maximum, top, height, height != area.Height || top != area.Top);
    }

    /// <summary>
    /// Plans the position. A window that grows beyond the lower edge of the work area moves up, and returns when it is small enough again and was not
    /// moved meanwhile. A window that does not grow stays where the user placed it, also when a part of it is outside the monitor.
    /// </summary>
    /// <param name="area">The current window and its work area.</param>
    /// <param name="height">The planned height.</param>
    /// <returns>The distance from the upper edge of the work area.</returns>
    private double PlanTop(WindowArea area, double height)
    {
        if (_originalTop is not null && !IsSame(area.Top, _movedTop)) _originalTop = null;

        double top = _originalTop ?? area.Top;
        double lowestTop = Math.Max(0, area.AvailableHeight - height);
        if (_originalTop is null && height <= area.Height) return area.Top;
        if (top <= lowestTop)
        {
            _originalTop = null;
            return top;
        }

        _originalTop = top;
        return _movedTop = IsSame(area.Top, lowestTop) && area.Top <= lowestTop ? area.Top : lowestTop;
    }

    /// <summary>Compares two positions or heights.</summary>
    /// <param name="first">The first value.</param>
    /// <param name="second">The second value.</param>
    /// <returns>Whether they differ by no more than <see cref="Tolerance"/>.</returns>
    private static bool IsSame(double first, double second) => Math.Abs(first - second) <= Tolerance;
}
