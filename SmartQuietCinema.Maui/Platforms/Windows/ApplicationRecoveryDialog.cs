using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;
using Button = Microsoft.UI.Xaml.Controls.Button;
using Thickness = Microsoft.UI.Xaml.Thickness;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>Shows an <see cref="ApplicationRecoveryPrompt"/> as a dialog inside the main window.</summary>
    internal static class ApplicationRecoveryDialog
    {
        /// <summary>Greatest height of the list in device-independent pixels. A longer list scrolls by itself.</summary>
        private const double MaximumListHeight = 300;

        /// <summary>Distances in device-independent pixels: between two applications, between the lines of one, and to the scroll bar.</summary>
        private const double ApplicationSpacing = 16, LineSpacing = 4, ScrollBarSpace = 16;

        /// <summary>Shows the dialog until the user closes it or nothing waits anymore. Must be called on the UI thread.</summary>
        /// <param name="window">The main window.</param>
        /// <param name="prompt">The content and the decisions.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>A task that completes when the dialog has disappeared.</returns>
        public static async Task ShowAsync(Microsoft.UI.Xaml.Window window, ApplicationRecoveryPrompt prompt, LocalizationService localization)
        {
            TextBlock description = AppDialog.CreateText();
            var list = new StackPanel { Spacing = ApplicationSpacing, Margin = new Thickness(0, 0, ScrollBarSpace, 0) };
            var scroll = new ScrollViewer { Content = list, MaxHeight = MaximumListHeight, VerticalScrollBarVisibility = Microsoft.UI.Xaml.Controls.ScrollBarVisibility.Auto };
            InfoBar question = ApplicationSelectionDialog.CreateHint(InfoBarSeverity.Warning);
            Button forget = new(), keep = new();
            question.Content = ApplicationSelectionDialog.CreateButtons(forget, keep);
            forget.Click += (_, _) => { _ = prompt.ForgetAsync(); };
            keep.Click += (_, _) => prompt.Keep();
            ContentDialog dialog = AppDialog.Create(window, description, scroll, question);

            bool isClosing = false, isQuestioned = false;
            void Update()
            {
                (dialog.Title, description.Text) = (localization[nameof(AppResources.RecoveryTitle)], localization[nameof(AppResources.RecoveryDescription)]);
                list.Children.Clear();
                foreach (PendingApplicationRestoration pending in prompt.Pending) list.Children.Add(CreateItem(prompt, pending, localization));
                ApplicationSelectionDialog.ShowHint(question, prompt.ForgetQuestion ?? string.Empty);
                (forget.Content, keep.Content) = (localization[nameof(AppResources.RecoveryForget)], localization[nameof(AppResources.OutputLossCancel)]);
                // Without a caption the button disappears. It does while every application needs a decision, because another attempt could not restore anything then.
                (dialog.PrimaryButtonText, dialog.CloseButtonText) = (prompt.CanRetry ? localization[nameof(AppResources.RecoveryRetry)] : string.Empty, localization[nameof(AppResources.Close)]);
                dialog.IsPrimaryButtonEnabled = prompt.CanAct;
                if (prompt.Completion.IsCompleted && !isClosing) dialog.Hide();
                // An open question replaces the list, so it and its buttons are completely visible on a small display too.
                scroll.Visibility = ApplicationSelectionDialog.GetVisibility(prompt.ForgetQuestion is null);
                if (prompt.ForgetQuestion is not null == isQuestioned) return;

                isQuestioned = !isQuestioned;
                if (!isQuestioned) return;
                question.UpdateLayout();
                keep.Focus(FocusState.Programmatic);
            }

            dialog.PrimaryButtonClick += (sender, args) =>
            {
                args.Cancel = true;
                _ = prompt.RetryAsync();
            };
            // The close button and the Escape key arrive here. They close the dialog themselves: hiding it from within this event can leave it open.
            dialog.Closing += (_, _) =>
            {
                if (prompt.Completion.IsCompleted) return;
                isClosing = true;
                prompt.Close();
                isClosing = false;
            };
            dialog.Opened += (_, _) => AppDialog.FocusLastButton(dialog);

            System.ComponentModel.PropertyChangedEventHandler onChanged = (_, _) => Update();
            prompt.PropertyChanged += onChanged;
            try
            {
                Update();
                if (!prompt.Completion.IsCompleted) await AppDialog.ShowAsync(dialog, window);
            }
            finally
            {
                prompt.PropertyChanged -= onChanged;
            }
        }

        /// <summary>Creates the entry of one application with its decisions.</summary>
        /// <param name="prompt">The content.</param>
        /// <param name="pending">The application.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The entry.</returns>
        private static UIElement CreateItem(ApplicationRecoveryPrompt prompt, PendingApplicationRestoration pending, LocalizationService localization)
        {
            TextBlock name = AppDialog.CreateText(), details = AppDialog.CreateText();
            (name.Text, name.FontWeight, details.Text) = (pending.DisplayName, Microsoft.UI.Text.FontWeights.SemiBold, prompt.GetDetails(pending));
            var item = new StackPanel { Spacing = LineSpacing };
            item.Children.Add(name);
            item.Children.Add(details);
            var buttons = new StackPanel { Orientation = Microsoft.UI.Xaml.Controls.Orientation.Horizontal, Spacing = LineSpacing * 2 };
            if (pending.CanRestoreAfterReview) buttons.Children.Add(CreateButton(nameof(AppResources.RecoveryRestore), () => _ = prompt.RestoreAsync(pending)));
            buttons.Children.Add(CreateButton(nameof(AppResources.RecoveryForget), () => prompt.AskToForget(pending)));
            item.Children.Add(buttons);
            return item;

            // The captions repeat for every application, so screen readers also get its name.
            Button CreateButton(string key, Action action)
            {
                var button = new Button { Content = localization[key], IsEnabled = prompt.CanAct };
                AutomationProperties.SetName(button, $"{localization[key]}: {pending.DisplayName}");
                button.Click += (_, _) => action();
                return button;
            }
        }
    }
}
