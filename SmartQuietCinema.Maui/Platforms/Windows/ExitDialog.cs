using Microsoft.UI.Xaml.Controls;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Maui.WinUI.SingleInstance;
using HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment;
using Visibility = Microsoft.UI.Xaml.Visibility;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>Shows an <see cref="ExitPrompt"/> as a dialog inside the main window.</summary>
    internal static class ExitDialog
    {
        /// <summary>
        /// Shows the dialog until the prompt has a decision. When the outputs were returned meanwhile, the same dialog changes its content and buttons
        /// instead of closing. Must be called on the UI thread.
        /// </summary>
        /// <param name="window">The main window. It comes to the foreground, because it can be closed from the taskbar while it is minimized.</param>
        /// <param name="prompt">The content and the decisions.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>A task that completes when the dialog has disappeared.</returns>
        public static async Task ShowAsync(Microsoft.UI.Xaml.Window window, ExitPrompt prompt, LocalizationService localization)
        {
            TextBlock message = AppDialog.CreateText(), details = AppDialog.CreateText(), question = AppDialog.CreateText();
            var outputs = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            var problem = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
            ContentDialog dialog = AppDialog.Create(window, message, details, outputs, problem, question);

            IReadOnlyList<AudioOutputDevice>? shownOutputs = null;
            bool isUpdating = false, isClosing = false, isSelecting = true;
            void Update()
            {
                isUpdating = true;
                ShowTexts(isPending: prompt.State == ExitPromptState.Pending);
                if (!ReferenceEquals(shownOutputs, prompt.Outputs))
                {
                    shownOutputs = prompt.Outputs;
                    // An open list restores the index of its selected item when it closes, which ends the application if the items changed meanwhile.
                    outputs.IsDropDownOpen = false;
                    outputs.Items.Clear();
                    foreach (AudioOutputDevice output in shownOutputs) outputs.Items.Add(new ComboBoxItem { Content = output.Name, Tag = output });
                }

                outputs.SelectedItem = outputs.Items.FirstOrDefault(item => Equals(((ComboBoxItem)item).Tag, prompt.SelectedOutput));
                outputs.IsEnabled = prompt.CanDecide && outputs.Items.Count > 0;
                (problem.Message, problem.IsOpen) = (prompt.Problem, prompt.Problem.Length > 0);
                (dialog.IsPrimaryButtonEnabled, dialog.IsSecondaryButtonEnabled) = (isSelecting ? prompt.CanApply : prompt.CanDecide, prompt.CanDecide);
                isUpdating = false;
                if (prompt.Completion.IsCompleted && !isClosing) dialog.Hide();
            }

            // Shows either the device selection with its three decisions, or the question whether to close after nothing is left to restore.
            void ShowTexts(bool isPending)
            {
                (dialog.Title, message.Text, details.Text) = (prompt.Title, prompt.Message, prompt.Details);
                (outputs.Header, outputs.PlaceholderText) = (localization[nameof(AppResources.ExitSelectDevice)], localization[nameof(AppResources.SelectAudioDevice)]);
                question.Text = localization[nameof(AppResources.ExitQuestion)];
                dialog.PrimaryButtonText = localization[isPending ? nameof(AppResources.ExitApply) : nameof(AppResources.ExitClose)];
                dialog.SecondaryButtonText = isPending ? localization[nameof(AppResources.ExitWithoutRestoring)] : string.Empty; // Without a caption the button disappears.
                dialog.CloseButtonText = localization[isPending ? nameof(AppResources.OutputLossCancel) : nameof(AppResources.ExitStay)];
                if (isPending == isSelecting) return;

                isSelecting = isPending;
                outputs.IsDropDownOpen = false;
                outputs.Visibility = isPending ? Visibility.Visible : Visibility.Collapsed;
                question.Visibility = isPending ? Visibility.Collapsed : Visibility.Visible;
                // The focused control can have disappeared. A key pressed for it must not close the application, so the focus goes to the last button, which
                // keeps the application open.
                AppDialog.FocusLastButton(dialog);
            }

            outputs.SelectionChanged += (_, _) =>
            {
                if (!isUpdating) prompt.SelectedOutput = (outputs.SelectedItem as ComboBoxItem)?.Tag as AudioOutputDevice;
            };
            // The buttons only pass the decision on. The dialog disappears when the prompt accepts it, so a failed change of the output keeps it open.
            dialog.PrimaryButtonClick += (sender, args) =>
            {
                args.Cancel = true;
                if (prompt.State == ExitPromptState.Pending) _ = prompt.ApplyAsync();
                else prompt.Exit();
            };
            dialog.SecondaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                prompt.Exit();
            };
            // The button that keeps the application open and the Escape key arrive here. They close the dialog themselves: hiding it from within this
            // event can leave it open. The prompt refuses the decision while it switches the output, and the dialog stays then.
            dialog.Closing += (_, args) =>
            {
                if (prompt.Completion.IsCompleted) return;
                isClosing = true;
                prompt.Cancel();
                isClosing = false;
                args.Cancel = !prompt.Completion.IsCompleted;
            };

            System.ComponentModel.PropertyChangedEventHandler onChanged = (_, _) => Update();
            prompt.PropertyChanged += onChanged;
            try
            {
                Update();
                NativeWindowActivator.BringToFront(window);
                await AppDialog.ShowAsync(dialog, window);
            }
            finally
            {
                prompt.PropertyChanged -= onChanged;
            }
        }
    }
}
