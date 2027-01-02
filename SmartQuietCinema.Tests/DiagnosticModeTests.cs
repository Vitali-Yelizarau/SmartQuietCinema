using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Tests
{
    /// <summary>Tests the rules for changing the diagnostic mode, which are the same for the command line, a later start and the keyboard.</summary>
    public class DiagnosticModeTests
    {
        private const ShortcutModifiers ControlShift = ShortcutModifiers.Control | ShortcutModifiers.Shift;

        /// <summary>Requests the current mode again. Nothing may be stopped or announced. Prevents that a repeated argument reverses the mode.</summary>
        /// <param name="isEnabled">The current mode.</param>
        /// <param name="command">The request for the same mode, or for none.</param>
        [Theory]
        [InlineData(true, DiagnosticModeCommand.Show)]
        [InlineData(false, DiagnosticModeCommand.Hide)]
        [InlineData(true, DiagnosticModeCommand.Keep)]
        [InlineData(false, DiagnosticModeCommand.Keep)]
        public async Task RepeatedRequestChangesNothing(bool isEnabled, DiagnosticModeCommand command)
        {
            var scenario = new Scenario(isEnabled);

            for (int request = 0; request < 3; request++) await scenario.Mode.RequestAsync(command);

            Assert.Equal(isEnabled, scenario.Mode.IsEnabled);
            Assert.Equal((0, 0), (scenario.Changes, scenario.Stops));
        }

        /// <summary>
        /// Shows and hides the controls of a running application. Every change must be announced once, and only hiding may ask for the end of a capture. Prevents a
        /// capture that is stopped or started by showing the controls.
        /// </summary>
        [Fact]
        public async Task ExplicitRequestsWorkInBothDirections()
        {
            var scenario = new Scenario(isEnabled: false);

            await scenario.Mode.RequestAsync(DiagnosticModeCommand.Show);
            Assert.True(scenario.Mode.IsEnabled);
            Assert.Equal((1, 0), (scenario.Changes, scenario.Stops));

            await scenario.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            Assert.False(scenario.Mode.IsEnabled);
            Assert.Equal((2, 1), (scenario.Changes, scenario.Stops));
        }

        /// <summary>Hides the controls while a capture ends slowly. They must stay visible until it has ended. Prevents an invisible capture.</summary>
        [Fact]
        public async Task ControlsStayUntilTheCaptureHasEnded()
        {
            var scenario = new Scenario(isEnabled: true) { Ending = new TaskCompletionSource<bool>() };

            Task request = scenario.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            Assert.True(scenario.Mode.IsEnabled);
            Assert.False(request.IsCompleted);

            scenario.Ending.SetResult(true);
            await request;
            Assert.False(scenario.Mode.IsEnabled);
        }

        /// <summary>
        /// The capture cannot be stopped. The controls with the error must stay, and the next request must try again instead of being ignored. Prevents a mode that
        /// is stuck between both states.
        /// </summary>
        [Fact]
        public async Task ControlsStayAfterAFailedStop()
        {
            var scenario = new Scenario(isEnabled: true) { IsStopSuccessful = false };

            await scenario.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            Assert.True(scenario.Mode.IsEnabled);
            Assert.Equal((0, 1), (scenario.Changes, scenario.Stops));

            scenario.IsStopSuccessful = true;
            await scenario.Mode.RequestAsync(DiagnosticModeCommand.Toggle);
            Assert.False(scenario.Mode.IsEnabled);
            Assert.Equal(2, scenario.Stops);
        }

        /// <summary>
        /// Sends further requests while a capture ends. The capture must be stopped only once, and the last request must decide. Prevents overlapping changes and a
        /// result that depends on the timing.
        /// </summary>
        /// <param name="further">The further requests.</param>
        /// <param name="isEnabled">The expected mode at the end.</param>
        [Theory]
        [InlineData(new[] { DiagnosticModeCommand.Hide, DiagnosticModeCommand.Hide }, false)]
        [InlineData(new[] { DiagnosticModeCommand.Show }, true)]
        [InlineData(new[] { DiagnosticModeCommand.Show, DiagnosticModeCommand.Hide }, false)]
        [InlineData(new[] { DiagnosticModeCommand.Toggle }, true)]
        [InlineData(new[] { DiagnosticModeCommand.Toggle, DiagnosticModeCommand.Toggle }, false)]
        public async Task LastRequestDuringAStopDecides(DiagnosticModeCommand[] further, bool isEnabled)
        {
            var scenario = new Scenario(isEnabled: true) { Ending = new TaskCompletionSource<bool>() };

            Task request = scenario.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            foreach (DiagnosticModeCommand command in further) await scenario.Mode.RequestAsync(command);
            scenario.Ending.SetResult(true);
            await request;

            Assert.Equal(isEnabled, scenario.Mode.IsEnabled);
            Assert.Equal((isEnabled ? 0 : 1, 1), (scenario.Changes, scenario.Stops));
        }

        /// <summary>Changes the mode many times in a row. Every request must have its effect, and none may be announced twice.</summary>
        [Fact]
        public async Task RapidRequestsStayConsistent()
        {
            var scenario = new Scenario(isEnabled: false);

            for (int request = 1; request <= 101; request++)
            {
                await scenario.Mode.RequestAsync(DiagnosticModeCommand.Toggle);
                Assert.Equal(request % 2 == 1, scenario.Mode.IsEnabled);
            }

            Assert.Equal((101, 50), (scenario.Changes, scenario.Stops));
        }

        /// <summary>
        /// A handler of the notification requests the opposite mode at once. The nested request must be done after the current one. Prevents an endless
        /// recursion and a lost request.
        /// </summary>
        [Fact]
        public async Task RequestFromANotificationIsDoneAfterwards()
        {
            var scenario = new Scenario(isEnabled: false);
            scenario.Mode.PropertyChanged += (_, _) =>
            {
                if (scenario.Mode.IsEnabled) _ = scenario.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            };

            await scenario.Mode.RequestAsync(DiagnosticModeCommand.Show);

            Assert.False(scenario.Mode.IsEnabled);
            Assert.Equal(2, scenario.Changes);
        }

        /// <summary>
        /// A dialog waits for a decision. An explicit request must wait for its end, and the last one counts. Prevents a page that changes behind a dialog, and a
        /// request that disappears without an effect.
        /// </summary>
        [Fact]
        public async Task ExplicitRequestWaitsForTheDialog()
        {
            var scenario = new Scenario(isEnabled: true) { IsBlocked = true };

            await scenario.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            Assert.True(scenario.Mode.IsEnabled);
            Assert.Equal(0, scenario.Stops);

            scenario.IsBlocked = false;
            await scenario.Mode.ContinueAsync();
            Assert.False(scenario.Mode.IsEnabled);
        }

        /// <summary>The shortcut is pressed while a dialog waits for a decision. It must be ignored, also after the dialog.</summary>
        [Fact]
        public async Task ShortcutIsIgnoredDuringADialog()
        {
            var scenario = new Scenario(isEnabled: false) { IsBlocked = true };

            await scenario.Mode.RequestAsync(DiagnosticModeCommand.Toggle);
            scenario.IsBlocked = false;
            await scenario.Mode.ContinueAsync();

            Assert.False(scenario.Mode.IsEnabled);
            Assert.Equal(0, scenario.Changes);
        }

        /// <summary>A dialog opens while a capture ends. The controls must wait for the end of the dialog as well.</summary>
        [Fact]
        public async Task DialogDuringAStopPostponesTheChange()
        {
            var scenario = new Scenario(isEnabled: true) { Ending = new TaskCompletionSource<bool>() };

            Task request = scenario.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            scenario.IsBlocked = true;
            scenario.Ending.SetResult(true);
            await request;
            Assert.True(scenario.Mode.IsEnabled);

            scenario.IsBlocked = false;
            await scenario.Mode.ContinueAsync();
            Assert.False(scenario.Mode.IsEnabled);
        }

        /// <summary>
        /// Ends the application in the diagnostic mode and starts it again without arguments. The new process must be normal. The state object receives only the
        /// log besides the mode of the start and has no access to a store, so only the arguments of the start can decide.
        /// </summary>
        [Fact]
        public async Task ModeEndsWithTheProcess()
        {
            var first = new Scenario(StartupOptions.Parse([]).IsDiagnosticMode);
            await first.Mode.RequestAsync(DiagnosticModeCommand.Show);

            var second = new Scenario(StartupOptions.Parse([]).IsDiagnosticMode);

            Assert.True(first.Mode.IsEnabled);
            Assert.False(second.Mode.IsEnabled);
            Assert.All(typeof(DiagnosticMode).GetConstructors(), constructor => Assert.Equal([typeof(bool), typeof(IDiagnosticLog)], constructor.GetParameters().Select(parameter => parameter.ParameterType)));
        }

        /// <summary>Presses the shortcut twice, with a release between. Every press must change the mode once and must not reach the focused control.</summary>
        [Fact]
        public void EveryPressOfTheShortcutChangesTheModeOnce()
        {
            var scenario = new Scenario(isEnabled: false);
            var shortcut = new DiagnosticShortcut(scenario.Mode);

            Assert.True(shortcut.OnKeyDown(DiagnosticShortcut.LetterKey, ControlShift, isRepeated: false));
            Assert.True(scenario.Mode.IsEnabled);
            Assert.True(shortcut.OnKeyDown(DiagnosticShortcut.LetterKey, ControlShift, isRepeated: false));
            Assert.False(scenario.Mode.IsEnabled);
        }

        /// <summary>Holds the shortcut, so Windows repeats the key. Only the first message may change the mode. Prevents a flickering window.</summary>
        [Fact]
        public void HeldShortcutChangesTheModeOnlyOnce()
        {
            var scenario = new Scenario(isEnabled: false);
            var shortcut = new DiagnosticShortcut(scenario.Mode);

            shortcut.OnKeyDown(DiagnosticShortcut.LetterKey, ControlShift, isRepeated: false);
            for (int repetition = 0; repetition < 50; repetition++) Assert.True(shortcut.OnKeyDown(DiagnosticShortcut.LetterKey, ControlShift, isRepeated: true));

            Assert.True(scenario.Mode.IsEnabled);
            Assert.Equal(1, scenario.Changes);
        }

        /// <summary>Presses similar keys. They must do nothing and must reach the focused control. Prevents a conflict with AltGr, Escape and the keyboard navigation.</summary>
        /// <param name="key">The virtual key code.</param>
        /// <param name="modifiers">The modifier keys.</param>
        [Theory]
        [InlineData(DiagnosticShortcut.LetterKey, ShortcutModifiers.None)]
        [InlineData(DiagnosticShortcut.LetterKey, ShortcutModifiers.Control)]
        [InlineData(DiagnosticShortcut.LetterKey, ShortcutModifiers.Shift)]
        [InlineData(DiagnosticShortcut.LetterKey, ControlShift | ShortcutModifiers.Alt)]
        [InlineData(DiagnosticShortcut.LetterKey, ControlShift | ShortcutModifiers.Windows)]
        [InlineData(0x1B, ShortcutModifiers.None)]
        [InlineData(0x1B, ControlShift)]
        [InlineData(0x09, ShortcutModifiers.Shift)]
        [InlineData(0x46, ControlShift)]
        public void OtherKeysAreNotTouched(int key, ShortcutModifiers modifiers)
        {
            var scenario = new Scenario(isEnabled: false);

            Assert.False(new DiagnosticShortcut(scenario.Mode).OnKeyDown(key, modifiers, isRepeated: false));

            Assert.Equal(0, scenario.Changes);
        }

        /// <summary>A mode with a simulated capture and a simulated dialog. It counts what the mode does.</summary>
        private sealed class Scenario
        {
            /// <summary>Creates the connected mode.</summary>
            /// <param name="isEnabled">The mode of the start.</param>
            public Scenario(bool isEnabled)
            {
                Mode = new DiagnosticMode(isEnabled);
                Mode.Connect(StopAsync, () => IsBlocked);
                Mode.PropertyChanged += (_, _) => Changes++;
            }

            public DiagnosticMode Mode { get; }
            public bool IsBlocked { get; set; }
            public bool IsStopSuccessful { get; set; } = true;
            public TaskCompletionSource<bool>? Ending { get; init; }
            public int Changes { get; private set; }
            public int Stops { get; private set; }

            /// <summary>Simulates the end of a capture.</summary>
            /// <returns>The configured result, at once or when the test completes it.</returns>
            private Task<bool> StopAsync()
            {
                Stops++;
                return Ending?.Task ?? Task.FromResult(IsStopSuccessful);
            }
        }
    }
}
