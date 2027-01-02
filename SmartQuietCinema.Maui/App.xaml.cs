using Microsoft.Extensions.DependencyInjection;

namespace SmartQuietCinema.Maui
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            var window = new Window(new AppShell()) { Title = "Smart Quiet Cinema" };


#if WINDOWS
            // WindowSizer replaces the initial height after the first layout. It also sets the limits, because the ones of MAUI do not follow the display scaling.
            window.Width = WinUI.WindowSizer.InitialWidth;
            window.Height = WinUI.Program.Options.IsDiagnosticMode ? WinUI.WindowSizer.InitialDiagnosticHeight : WinUI.WindowSizer.InitialHeight;

            // The content has a natural size, so a full screen would only add empty space. The button and the keyboard of Windows follow this
            // setting; MainWindowProcedure ignores the double click on the title bar.
            window.IsMaximizable = false;

            window.HandlerChanged += OnWindowHandlerChanged;
#endif

            return window;
        }

#if WINDOWS
        /// <summary>
        /// Longest time closing the window waits for the audio devices, so a device that does not respond cannot keep the application open.
        /// </summary>
        private static readonly TimeSpan AudioShutdownTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Longest time the application spends on the audio devices when Windows shuts down or the user signs out. Windows ends an application that
        /// does not answer for about five seconds and tells the user that it prevents the shutdown.
        /// </summary>
        private static readonly TimeSpan SessionEndTimeout = TimeSpan.FromSeconds(3);

        /// <summary>Win32 message WM_QUERYENDSESSION: Windows asks whether the session can end. The default answer is yes.</summary>
        private const uint QueryEndSessionMessage = 0x0011;

        /// <summary>Win32 message WM_ENDSESSION: the session ends now, or it does not end after all when the first parameter is zero.</summary>
        private const uint EndSessionMessage = 0x0016;

        /// <summary>Fits the window to its content. The reference shows that it belongs to the window; its events keep it alive.</summary>
        private WinUI.WindowSizer? _windowSizer;

        private bool _isClosing;
        private bool _isSessionEnding;

        /// <summary>
        /// Subscribes to the native close request, to the layout that determines the window size, to the loss of the output device, to the question after a sleep and to the diagnostic shortcut, and accepts activation requests from
        /// later starts as soon as the native window exists.
        /// </summary>
        /// <param name="sender">The MAUI window.</param>
        /// <param name="e">Event arguments.</param>
        private void OnWindowHandlerChanged(object? sender, EventArgs e)
        {
            if (sender is not Window { Handler.PlatformView: Microsoft.UI.Xaml.Window nativeWindow } window) return;

            nativeWindow.AppWindow.Closing += (sender, args) =>
            {
                args.Cancel = true; // The window closes after the audio devices are released.
                _ = CloseWindowAsync(nativeWindow);
            };

            Services.DiagnosticMode? diagnosticMode = IPlatformApplication.Current?.Services.GetService<Services.DiagnosticMode>();
            if (diagnosticMode is not null)
            {
                WinUI.MainWindowProcedure.Attach(nativeWindow, WinUI.WindowSizer.GetInitialLimits(diagnosticMode));
                _windowSizer = new WinUI.WindowSizer(window, nativeWindow, diagnosticMode);
            }

            // Requests arrive on another thread, which must not touch the window. The closing check runs on the thread of the window, so a request
            // that was scheduled just before the window started to close does not reach it anymore.
            Microsoft.UI.Dispatching.DispatcherQueue dispatcher = nativeWindow.DispatcherQueue;
            Action activate = Services.UserInterfaceCallback.Observe(() =>
            {
                if (_isClosing) return;
                WinUI.Program.CurrentRun.Log.Write(Core.Diagnostics.LogEvents.WindowRequested);
                if (diagnosticMode is not null) _ = diagnosticMode.RequestAsync(WinUI.Program.TakeDiagnosticRequest());
                WinUI.SingleInstance.NativeWindowActivator.BringToFront(nativeWindow);
            });
            WinUI.Program.MainWindow.Attach(() => dispatcher.TryEnqueue(activate.Invoke));

            // The installer asks like a user who closes the window, so the outputs are restored and a necessary question still appears.
            Action close = Services.UserInterfaceCallback.Observe(() =>
            {
                if (_isClosing) return;
                WinUI.SingleInstance.NativeWindowActivator.BringToFront(nativeWindow);
                _ = CloseWindowAsync(nativeWindow);
            });
            WinUI.Program.CloseRequest?.Start(() => dispatcher.TryEnqueue(close.Invoke));

            if (IPlatformApplication.Current?.Services is not IServiceProvider services) return;
            WinUI.Program.CurrentRun.Attach(services.GetRequiredService<Core.Routing.AudioProcessingController>());
            Platform.Windows.Power.WindowsUserPresence presence = services.GetRequiredService<Platform.Windows.Power.WindowsUserPresence>();
            presence.Attach(WinRT.Interop.WindowNative.GetWindowHandle(nativeWindow));
            nativeWindow.Activated += (_, args) =>
            {
                if (args.WindowActivationState != Microsoft.UI.Xaml.WindowActivationState.Deactivated) presence.OnWindowActivated();
            };
            Services.LocalizationService localization = services.GetRequiredService<Services.LocalizationService>();
            Services.ApplicationCoordinator applications = services.GetRequiredService<Services.ApplicationCoordinator>();
            applications.Start(prompt => WinUI.ApplicationSelectionDialog.ShowAsync(nativeWindow, prompt, localization), prompt => WinUI.ApplicationRecoveryDialog.ShowAsync(nativeWindow, prompt, localization));
            Services.VbCableCoordinator vbCable = services.GetRequiredService<Services.VbCableCoordinator>();
            vbCable.Start(prompt => WinUI.VbCableInstallDialog.ShowAsync(nativeWindow, prompt, vbCable, localization));
            services.GetRequiredService<Services.ResumeCoordinator>().Start(prompt => WinUI.ResumeDialog.ShowAsync(nativeWindow, prompt, localization), applications.ContinueAfterSleepAsync);

            // The page shows the notification, but the window can be minimized or covered when the sound stops.
            ViewModels.MainPageViewModel viewModel = services.GetRequiredService<ViewModels.MainPageViewModel>();
            if (diagnosticMode is not null)
            {
                diagnosticMode.Connect(viewModel.EndCaptureAsync, () => _isClosing || WinUI.AppDialog.IsVisible);
                WinUI.AppDialog.Closed += () => _ = diagnosticMode.ContinueAsync();
                WinUI.DiagnosticShortcutInput.Attach(nativeWindow.Content, new Services.DiagnosticShortcut(diagnosticMode));
            }

            bool isAttentionNeeded = false;
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(viewModel.IsAttentionNeeded) || isAttentionNeeded == viewModel.IsAttentionNeeded) return;
                isAttentionNeeded = viewModel.IsAttentionNeeded;
                if (isAttentionNeeded && !_isClosing) WinUI.SingleInstance.NativeWindowActivator.RequestAttention(nativeWindow);
            };
        }

        /// <summary>
        /// Postpones closing until the Windows default outputs are restored and the audio sessions are released, then closes the window. If the
        /// outputs cannot be restored, the user decides in a dialog first and can also keep the application open.
        /// </summary>
        /// <param name="nativeWindow">The window being closed.</param>
        /// <returns>A task that completes when the window is closed or stays open.</returns>
        /// <remarks>
        /// <para>
        /// Page events cannot be awaited during shutdown, so the process could end before they finish. Closing the window from code
        /// does not raise this event again; the flag also covers repeated close requests from the user. If the time limit ends first, the
        /// stored recovery state lets the next application start restore the outputs.
        /// </para>
        /// <para>
        /// Until the decision is final, the application is still operating and a later start activates this window, which then also shows the open
        /// dialog. Only after that does it announce that it closes, and a later start waits for the end of this process. No dialog appears while the
        /// Windows session ends. A question after a sleep disappears first, and appears again when the application stays open. A dialog about applications also
        /// disappears without a change.
        /// </para>
        /// </remarks>
        private async Task CloseWindowAsync(Microsoft.UI.Xaml.Window nativeWindow)
        {
            if (_isClosing) return;

            IServiceProvider? services = IPlatformApplication.Current?.Services;
            bool isAudioReleased = false;
            try
            {
                if (!_isSessionEnding && services?.GetService<Services.ExitCoordinator>() is Services.ExitCoordinator coordinator)
                {
                    Services.LocalizationService localization = services.GetRequiredService<Services.LocalizationService>();
                    Services.ResumeCoordinator resume = services.GetRequiredService<Services.ResumeCoordinator>();
                    Services.ApplicationCoordinator applications = services.GetRequiredService<Services.ApplicationCoordinator>();
                    await applications.BlockAsync();
                    await resume.BlockAsync();
                    if (!await coordinator.RequestExitAsync(prompt => WinUI.ExitDialog.ShowAsync(nativeWindow, prompt, localization)))
                    {
                        applications.Unblock();
                        resume.Unblock();
                        return;
                    }

                    if (_isClosing) return;
                }

                _isClosing = true;
                WinUI.Program.BeginClosing();
                WinUI.Program.CurrentRun.BeginClosing();
                if (services?.GetService<ViewModels.MainPageViewModel>() is ViewModels.MainPageViewModel viewModel) await viewModel.ShutdownAsync().WaitAsync(AudioShutdownTimeout);
                WinUI.Program.ConfirmAudioReleased();
                isAudioReleased = true;
            }
            catch (Exception exception)
            {
                // The application is closing: Windows releases the streams with the process, and an unrestored output stays in the recovery
                // state, so an error must not keep the window open.
                WinUI.Program.CurrentRun.Log.Write(Core.Diagnostics.LogEvents.AudioNotReleased, exception);
            }

            services?.GetService<Platform.Windows.Power.WindowsUserPresence>()?.Dispose();
            services?.GetService<Core.Interfaces.ISystemPowerMonitor>()?.Dispose();
            // The last entry. After this call the process can end at any moment.
            WinUI.Program.CurrentRun.End(isAudioReleased);
            nativeWindow.Close();
        }

        /// <summary>
        /// Passes a changed session lock on, and releases the audio devices when the Windows session ends. Windows then does not close the window but sends
        /// these messages and ends the process after the last one was handled.
        /// </summary>
        /// <param name="message">A message for the native window.</param>
        /// <remarks>
        /// The question is only noted, so the application never delays or prevents the end of the session. The final message is the last chance to
        /// restore the default outputs, so it is handled synchronously, but not longer than <see cref="SessionEndTimeout"/>. Everything that is not done
        /// by then is in the recovery state and follows at the next start, as after a crash.
        /// </remarks>
        internal void OnPlatformMessage(Microsoft.Maui.Platform.WindowsPlatformMessageEventArgs message)
        {
            IPlatformApplication.Current?.Services.GetService<Platform.Windows.Power.WindowsUserPresence>()?.OnWindowMessage(message.MessageId, (nint)message.WParam);
            if (message.MessageId == QueryEndSessionMessage) _isSessionEnding = true;
            if (message.MessageId != EndSessionMessage) return;
            _isSessionEnding = message.WParam != 0;
            if (!_isSessionEnding || IPlatformApplication.Current?.Services.GetService<ViewModels.MainPageViewModel>() is not ViewModels.MainPageViewModel viewModel) return;
            WinUI.Program.CurrentRun.Log.Write(Core.Diagnostics.LogEvents.SessionEnding);
            WinUI.Program.CurrentRun.BeginClosing();
            WinUI.Program.CurrentRun.End(viewModel.EndSession(SessionEndTimeout));
        }
#endif
    }
}