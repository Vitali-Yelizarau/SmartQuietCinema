using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>Shows a <see cref="VbCableInstallPrompt"/> as a dialog inside the main window.</summary>
    internal static class VbCableInstallDialog
    {
        /// <summary>Largest height of the license text in device-independent pixels. The rest scrolls, so the buttons stay visible.</summary>
        private const double LicenseHeight = 160;

        /// <summary>Shows the dialog until the user has decided. Must be called on the UI thread.</summary>
        /// <param name="window">The main window.</param>
        /// <param name="prompt">The content and the decision.</param>
        /// <param name="coordinator">Opens the pages of the manufacturer.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>A task that completes when the dialog has disappeared.</returns>
        public static async Task ShowAsync(Microsoft.UI.Xaml.Window window, VbCableInstallPrompt prompt, VbCableCoordinator coordinator, LocalizationService localization)
        {
            TextBlock introduction = AppDialog.CreateText(), instruction = AppDialog.CreateText(), license = AppDialog.CreateText();
            license.IsTextSelectionEnabled = true;
            var conditions = new HyperlinkButton { Content = localization[nameof(AppResources.VbCableConditions)], Padding = new Microsoft.UI.Xaml.Thickness(0) };
            var licenseArea = new Expander { Header = localization[nameof(AppResources.VbCableLicense)], HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch, Content = new ScrollViewer { MaxHeight = LicenseHeight, Content = license } };
            ContentDialog dialog = AppDialog.Create(window, introduction, conditions, licenseArea, instruction);
            (dialog.Title, dialog.CloseButtonText) = (localization[nameof(AppResources.VbCableInstall)], localization[nameof(AppResources.OutputLossCancel)]);
            conditions.Click += (_, _) => _ = coordinator.OpenConditionsAsync();

            bool isClosing = false;
            void Update()
            {
                (introduction.Text, instruction.Text, dialog.PrimaryButtonText) = (prompt.Introduction, prompt.Instruction, prompt.Caption);
                dialog.SecondaryButtonText = prompt.Package is null ? localization[nameof(AppResources.VbCableCheckAgain)] : string.Empty;
                license.Text = prompt.Package?.License ?? string.Empty;
                licenseArea.Visibility = prompt.Package is null ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
                if (prompt.Completion.IsCompleted && !isClosing) dialog.Hide();
            }

            dialog.PrimaryButtonClick += (sender, args) =>
            {
                args.Cancel = true; // The prompt decides when the dialog disappears.
                if (prompt.Package is null) _ = coordinator.OpenPageAsync();
                else prompt.Accept();
            };
            dialog.SecondaryButtonClick += (sender, args) =>
            {
                args.Cancel = true;
                _ = prompt.SearchAsync();
            };
            dialog.Closing += (_, _) =>
            {
                isClosing = true;
                prompt.Cancel();
                isClosing = false;
            };
            dialog.Opened += (_, _) =>
            {
                AppDialog.FocusLastButton(dialog);
                _ = prompt.SearchAsync();
            };

            // The user returns from the browser with the downloaded file, so nobody has to press a button for it.
            Windows.Foundation.TypedEventHandler<object, WindowActivatedEventArgs> onActivated = (sender, args) =>
            {
                if (args.WindowActivationState != WindowActivationState.Deactivated) _ = prompt.SearchAsync();
            };
            System.ComponentModel.PropertyChangedEventHandler onChanged = (_, _) => Update();
            window.Activated += onActivated;
            prompt.PropertyChanged += onChanged;
            try
            {
                Update();
                if (!prompt.Completion.IsCompleted) await AppDialog.ShowAsync(dialog, window);
            }
            finally
            {
                prompt.PropertyChanged -= onChanged;
                window.Activated -= onActivated;
            }
        }
    }
}
