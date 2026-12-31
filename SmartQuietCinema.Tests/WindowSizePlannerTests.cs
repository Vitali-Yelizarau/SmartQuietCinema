using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Tests
{
    /// <summary>Tests the rules for the height and the position of the main window. All values are device-independent pixels.</summary>
    public class WindowSizePlannerTests
    {
        private const double PreferredMaximum = 650;
        private const double WorkArea = 900;
        private const double Content = 411;
        private const double ContentWithNotice = 586;
        private const double ContentWithDiagnostics = 560;
        private const double DiagnosticMaximum = 750;

        private WindowSizePlanner _planner = new(isDiagnosticMode: false, PreferredMaximum);

        /// <summary>The simulated window. Every plan is applied to it, as the application does.</summary>
        private WindowArea _window = new(Top: 100, Height: 420, AvailableHeight: WorkArea);

        /// <summary>Shows the window for the first time. It must become exactly as high as its content. Prevents empty space and a scrolling start page.</summary>
        /// <param name="initialHeight">The height before the first layout.</param>
        [Theory]
        [InlineData(420)]
        [InlineData(300)]
        [InlineData(650)]
        public void FirstLayoutFitsTheContent(double initialHeight)
        {
            _window = _window with { Height = initialHeight };

            WindowPlan plan = Update(Content);

            Assert.True(plan.IsChanged);
            Assert.Equal((Content, Content, PreferredMaximum), (plan.Height, plan.MinimumHeight, plan.MaximumHeight));
            Assert.Equal(100, plan.Top);
        }

        /// <summary>
        /// Repeats the update with the same content, as a countdown or a moving slider does. Nothing may change. Prevents flickering and an endless loop of
        /// layouts.
        /// </summary>
        [Fact]
        public void UnchangedContentPlansNoChange()
        {
            Update(Content);

            for (int layout = 0; layout < 100; layout++) Assert.False(Update(Content).IsChanged);
        }

        /// <summary>
        /// Changes the language to longer and shorter texts. A window that was not resized must follow in both directions. Prevents a height that belongs to
        /// the previous language.
        /// </summary>
        [Fact]
        public void AutomaticHeightFollowsTheContentInBothDirections()
        {
            Update(Content);

            Assert.Equal(Content + 40, Update(Content + 40).Height);
            Assert.Equal(Content - 20, Update(Content - 20).Height);
        }

        /// <summary>Shows and removes a notification. The window must grow for it and return. Prevents reserved space after the notification.</summary>
        [Fact]
        public void NoticeGrowsTheWindowTemporarily()
        {
            Update(Content);

            Assert.Equal(ContentWithNotice, Update(ContentWithNotice).Height);
            Assert.Equal(Content, Update(Content).Height);
        }

        /// <summary>Shows a notification in a window that the user made higher. Afterwards the selected height must be back.</summary>
        [Fact]
        public void HeightOfTheUserReturnsAfterANotice()
        {
            Update(Content);
            Resize(500);
            Assert.False(Update(Content).IsChanged);

            Assert.Equal(ContentWithNotice, Update(ContentWithNotice).Height);
            Assert.Equal(500, Update(Content).Height);
        }

        /// <summary>Shows a notification in a window that is already high enough. Nothing may change. Prevents unnecessary movements.</summary>
        [Fact]
        public void HighWindowDoesNotGrowForANotice()
        {
            Update(Content);
            Resize(620);
            Update(Content);

            Assert.False(Update(ContentWithNotice).IsChanged);
            Assert.False(Update(Content).IsChanged);
        }

        /// <summary>The user resizes the window while a notification is visible. This height must stay afterwards. Prevents that manual resizing is undone.</summary>
        [Fact]
        public void ResizingDuringANoticeIsKept()
        {
            Update(Content);
            Update(ContentWithNotice);
            Resize(630);

            Assert.False(Update(ContentWithNotice).IsChanged);
            Assert.False(Update(Content).IsChanged);
            Assert.Equal(630, _window.Height);
        }

        /// <summary>The user makes the window as small as possible again. From then on it must fit its content, also when the content becomes smaller.</summary>
        [Fact]
        public void SmallestHeightIsAutomaticAgain()
        {
            Update(Content);
            Resize(600);
            Update(Content);
            Resize(Content);
            Update(Content);

            Assert.Equal(Content - 20, Update(Content - 20).Height);
        }

        /// <summary>
        /// Moves the window between monitors with different scaling many times. The rounding to whole pixels must be neither a manual change nor add up.
        /// Prevents a window that slowly grows or keeps a wrong height.
        /// </summary>
        [Fact]
        public void RoundingOfTheScalingIsNotAManualChange()
        {
            Update(Content);
            for (int change = 0; change < 50; change++)
            {
                double scale = change % 2 == 0 ? 1 : 1.5;
                _window = _window with { Height = Math.Ceiling(_window.Height * scale) / scale };
                Update(Content);
                Assert.InRange(_window.Height, Content, Content + WindowSizePlanner.Tolerance);
            }

            Assert.Equal(ContentWithNotice, Update(ContentWithNotice).Height);
            Assert.Equal(Content, Update(Content).Height);
        }

        /// <summary>The window is a fraction of a pixel too low after a change of the scaling. It must be corrected, although the difference is small.</summary>
        [Fact]
        public void ContentIsNeverCutOffByRounding()
        {
            Update(Content);
            _window = _window with { Height = Content - 0.5 };

            Assert.Equal(Content, Update(Content).Height);
        }

        /// <summary>A notification appears while the window is at the lower edge. The window must move up, and back afterwards.</summary>
        [Fact]
        public void GrowingWindowStaysInTheWorkArea()
        {
            _window = _window with { Top = WorkArea - Content };
            Update(Content);

            WindowPlan plan = Update(ContentWithNotice);
            Assert.Equal((WorkArea - ContentWithNotice, ContentWithNotice), (plan.Top, plan.Height));
            Assert.False(Update(ContentWithNotice).IsChanged);

            plan = Update(Content);
            Assert.Equal((WorkArea - Content, Content), (plan.Top, plan.Height));
        }

        /// <summary>The user moves the window while a notification is visible. It must stay there. Prevents that a window jumps back to an old position.</summary>
        [Fact]
        public void PositionOfTheUserIsKept()
        {
            _window = _window with { Top = WorkArea - Content };
            Update(Content);
            Update(ContentWithNotice);
            _window = _window with { Top = 50 };

            Assert.False(Update(ContentWithNotice).IsChanged);
            Assert.Equal(50, Update(Content).Top);
        }

        /// <summary>The user places a part of the window outside the monitor. Without a new height it must stay there. Prevents a fight for the position.</summary>
        [Fact]
        public void PartlyHiddenWindowIsNotMoved()
        {
            Update(Content);
            _window = _window with { Top = WorkArea - 100 };

            Assert.False(Update(Content).IsChanged);
        }

        /// <summary>
        /// The content does not fit on the monitor, for example with very large text. The window must fill the work area and not exceed it. The page scrolls then.
        /// </summary>
        [Fact]
        public void WorkAreaLimitsTheWindow()
        {
            WindowPlan plan = Update(WorkArea + 200);

            Assert.Equal((0, WorkArea, WorkArea, WorkArea), (plan.Top, plan.Height, plan.MinimumHeight, plan.MaximumHeight));
        }

        /// <summary>The window moves to a smaller monitor and back. It must shrink to the work area and fit its content again afterwards.</summary>
        [Fact]
        public void SmallMonitorIsTemporary()
        {
            Update(Content);
            _window = _window with { AvailableHeight = 300 };
            Assert.Equal((300, 300), (Update(Content).Height, Update(Content).MinimumHeight));

            _window = _window with { AvailableHeight = WorkArea };
            Assert.Equal(Content, Update(Content).Height);
        }

        /// <summary>The content needs more than the usual largest height. The limit must follow. Prevents a largest height below the smallest one.</summary>
        [Fact]
        public void LargestHeightIsNeverBelowTheContent()
        {
            WindowPlan plan = Update(PreferredMaximum + 100);

            Assert.Equal((PreferredMaximum + 100, PreferredMaximum + 100), (plan.MinimumHeight, plan.MaximumHeight));
        }

        /// <summary>The diagnostic controls appear in a running application. The window must grow and allow a larger height.</summary>
        [Fact]
        public void DiagnosticModeRaisesTheLargestHeight()
        {
            Update(Content);

            WindowPlan plan = Switch(isDiagnosticMode: true);

            Assert.Equal((ContentWithDiagnostics, ContentWithDiagnostics, DiagnosticMaximum), (plan.Height, plan.MinimumHeight, plan.MaximumHeight));
        }

        /// <summary>
        /// Changes the mode 50 times, with the rounding of both scalings. The window must return to exactly the same compact size. Prevents a window that grows or shrinks step
        /// by step.
        /// </summary>
        [Fact]
        public void RepeatedModeChangesDoNotDrift()
        {
            Update(Content);
            for (int change = 0; change < 50; change++)
            {
                double scale = change % 2 == 0 ? 1 : 1.5;
                Assert.InRange(Switch(isDiagnosticMode: true).Height, ContentWithDiagnostics, ContentWithDiagnostics + WindowSizePlanner.Tolerance);
                _window = _window with { Height = Math.Ceiling(_window.Height * scale) / scale };
                WindowPlan plan = Switch(isDiagnosticMode: false);
                Assert.InRange(plan.Height, Content, Content + WindowSizePlanner.Tolerance);
                Assert.Equal((Content, PreferredMaximum, 100), (plan.MinimumHeight, plan.MaximumHeight, plan.Top));
            }
        }

        /// <summary>The user selected a height before. It must return when the diagnostic controls disappear.</summary>
        [Fact]
        public void HeightOfTheUserReturnsAfterTheDiagnosticMode()
        {
            Update(Content);
            Resize(480);
            Update(Content);

            Assert.Equal(ContentWithDiagnostics, Switch(isDiagnosticMode: true).Height);
            Assert.Equal(480, Switch(isDiagnosticMode: false).Height);
        }

        /// <summary>The window is already high enough. Showing and hiding the controls must not change it.</summary>
        [Fact]
        public void HighWindowKeepsItsHeightInBothModes()
        {
            Update(Content);
            Resize(620);
            Update(Content);

            Assert.False(Switch(isDiagnosticMode: true).IsChanged);
            Assert.False(Switch(isDiagnosticMode: false).IsChanged);
        }

        /// <summary>
        /// The user makes the window higher while the diagnostic controls are visible. The normal window must be compact again. Prevents empty space for controls
        /// that are gone and a height above the limit of the normal mode.
        /// </summary>
        [Fact]
        public void HeightSelectedForTheDiagnosticModeEndsWithIt()
        {
            Update(Content);
            Switch(isDiagnosticMode: true);
            Resize(740);
            Assert.False(_planner.Plan(_window, ContentWithDiagnostics).IsChanged);

            Assert.Equal(Content, Switch(isDiagnosticMode: false).Height);
        }

        /// <summary>The application starts in the diagnostic mode. Hiding the controls must give the compact window.</summary>
        [Fact]
        public void DiagnosticStartCanBecomeCompact()
        {
            _planner = new WindowSizePlanner(isDiagnosticMode: true, DiagnosticMaximum);
            Assert.Equal(ContentWithDiagnostics, Update(ContentWithDiagnostics).Height);

            Assert.Equal(Content, Switch(isDiagnosticMode: false).Height);
        }

        /// <summary>The mode changes while a notification is visible. Afterwards the window must be compact, as without the change.</summary>
        [Fact]
        public void ModeChangesDuringANotice()
        {
            Update(Content);
            Update(ContentWithNotice);
            _planner.SelectMode(isDiagnosticMode: true, DiagnosticMaximum);
            Update(ContentWithNotice + 130);
            _planner.SelectMode(isDiagnosticMode: false, PreferredMaximum);

            Assert.Equal(ContentWithNotice, Update(ContentWithNotice).Height);
            Assert.Equal(Content, Update(Content).Height);
        }

        /// <summary>The window is at the lower edge of the monitor. It must move up for the controls, and return to its place without them.</summary>
        [Fact]
        public void ModeChangeAtTheLowerEdgeIsReversible()
        {
            _window = _window with { Top = WorkArea - Content };
            Update(Content);

            Assert.Equal(WorkArea - ContentWithDiagnostics, Switch(isDiagnosticMode: true).Top);
            Assert.Equal(WorkArea - Content, Switch(isDiagnosticMode: false).Top);
        }

        /// <summary>
        /// Converts the limits for two scalings. The same logical limits must give different physical ones. Prevents limits of the previous monitor, which
        /// made the window larger than its content.
        /// </summary>
        /// <param name="scale">The display scaling.</param>
        /// <param name="width">The expected smallest width in physical pixels.</param>
        /// <param name="height">The expected smallest height in physical pixels, rounded up.</param>
        [Theory]
        [InlineData(1.0, 760, 411)]
        [InlineData(1.25, 950, 514)]
        [InlineData(1.5, 1140, 617)]
        [InlineData(2.0, 1520, 822)]
        public void LimitsFollowTheScaling(double scale, double width, double height)
        {
            WindowLimits pixels = new WindowLimits(760, Content, 1200, PreferredMaximum).ToPixels(scale);

            Assert.Equal((width, height), (pixels.MinimumWidth, pixels.MinimumHeight));
            Assert.Equal((1200 * scale, Math.Ceiling(PreferredMaximum * scale)), (pixels.MaximumWidth, pixels.MaximumHeight));
        }

        /// <summary>Plans the window for a content and applies the plan.</summary>
        /// <param name="requiredHeight">The height the content needs.</param>
        /// <returns>The plan.</returns>
        private WindowPlan Update(double requiredHeight)
        {
            WindowPlan plan = _planner.Plan(_window, requiredHeight);
            _window = _window with { Top = plan.Top, Height = plan.Height };
            return plan;
        }

        /// <summary>Changes the mode with its limit and its content, as the application does.</summary>
        /// <param name="isDiagnosticMode">Whether the diagnostic controls are visible.</param>
        /// <returns>The plan.</returns>
        private WindowPlan Switch(bool isDiagnosticMode)
        {
            _planner.SelectMode(isDiagnosticMode, isDiagnosticMode ? DiagnosticMaximum : PreferredMaximum);
            return Update(isDiagnosticMode ? ContentWithDiagnostics : Content);
        }

        /// <summary>Simulates that the user drags an edge of the window.</summary>
        /// <param name="height">The new height.</param>
        private void Resize(double height) => _window = _window with { Height = height };
    }
}
