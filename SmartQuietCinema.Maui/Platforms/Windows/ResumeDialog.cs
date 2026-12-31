using Microsoft.UI.Xaml.Controls;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Maui.WinUI.SingleInstance;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>Shows a <see cref="ResumePrompt"/> as a dialog inside the main window.</summary>
    internal static class ResumeDialog
    {
        /// <summary>
        /// Shows the dialog until the question is answered or withdrawn. The window is not activated and does not take the focus from another program; only its
        /// taskbar button is highlighted. Must be called on the UI thread.
        /// </summary>
        /// <param name="window">The main window. It can be minimized; the dialog is visible when the user opens it.</param>
        /// <param name="prompt">The content and the decisions.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>A task that completes when the dialog has disappeared.</returns>
        public static async Task ShowAsync(Microsoft.UI.Xaml.Window window, ResumePrompt prompt, LocalizationService localization)
        {
            TextBlock message = AppDialog.CreateText(), device = AppDialog.CreateText(), question = AppDialog.CreateText();
            var problem = new InfoBar { IsClosable = false };
            ContentDialog dialog = AppDialog.Create(window, message, device, problem, question);

            bool isClosing = false;
            void Update()
            {
                (dialog.Title, message.Text, device.Text, question.Text) = (prompt.Title, prompt.Message, prompt.Device, prompt.Question);
                (problem.Title, problem.Message) = prompt.Problem;
                // A titled problem describes the sound of Windows, which the application still repairs. The others are failed attempts.
                problem.Severity = problem.Title.Length > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
                problem.IsOpen = problem.Message.Length > 0;
                (dialog.PrimaryButtonText, dialog.CloseButtonText) = (localization[nameof(AppResources.ResumeConfirm)], localization[nameof(AppResources.ResumeDecline)]);
                dialog.IsPrimaryButtonEnabled = prompt.CanResume;
                if (prompt.Completion.IsCompleted && !isClosing) dialog.Hide();
            }

            // The dialog disappears when processing runs, so a failed start keeps it open.
            dialog.PrimaryButtonClick += (sender, args) =>
            {
                args.Cancel = true;
                _ = prompt.ResumeAsync();
            };
            // The other button and the Escape key arrive here. They close the dialog themselves: hiding it from within this event can leave it open. The prompt
            // refuses the decision while processing is being started, and the dialog stays then.
            dialog.Closing += (_, args) =>
            {
                if (prompt.Completion.IsCompleted) return;
                isClosing = true;
                prompt.Decline();
                isClosing = false;
                args.Cancel = !prompt.Completion.IsCompleted;
            };
            // A key that was meant for something else must not start processing.
            dialog.Opened += (_, _) => AppDialog.FocusLastButton(dialog);

            System.ComponentModel.PropertyChangedEventHandler onChanged = (_, _) => Update();
            prompt.PropertyChanged += onChanged;
            try
            {
                Update();
                if (prompt.Completion.IsCompleted) return; // Withdrawn before it was visible.
                NativeWindowActivator.RequestAttention(window);
                await AppDialog.ShowAsync(dialog, window);
            }
            finally
            {
                prompt.PropertyChanged -= onChanged;
            }
        }
    }
}
