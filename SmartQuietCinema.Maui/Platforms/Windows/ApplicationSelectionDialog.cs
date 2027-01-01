using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;
using Button = Microsoft.UI.Xaml.Controls.Button;
using CheckBox = Microsoft.UI.Xaml.Controls.CheckBox;
using ScrollBarVisibility = Microsoft.UI.Xaml.Controls.ScrollBarVisibility;
using TextAlignment = Microsoft.UI.Xaml.TextAlignment;
using Thickness = Microsoft.UI.Xaml.Thickness;
using Visibility = Microsoft.UI.Xaml.Visibility;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>Shows an <see cref="ApplicationSelectionPrompt"/> as a dialog inside the main window.</summary>
    internal static class ApplicationSelectionDialog
    {
        /// <summary>Greatest height of the list in device-independent pixels. A longer list scrolls by itself, so the explanations stay visible.</summary>
        private const double MaximumListHeight = 260;

        /// <summary>Distance by which the applications are indented below their output: the width of a checkbox mark with its space.</summary>
        private const double Indentation = 28;

        /// <summary>Distances between neighboring elements in device-independent pixels.</summary>
        private const double ButtonSpacing = 8, SmallTextSize = 12;

        /// <summary>Space between the list and its scroll bar.</summary>
        private const double ScrollBarSpace = 16;

        /// <summary>Shows the dialog until the user decides or the question is withdrawn. Must be called on the UI thread.</summary>
        /// <param name="window">The main window.</param>
        /// <param name="prompt">The content and the decisions.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>A task that completes when the dialog has disappeared.</returns>
        public static async Task ShowAsync(Microsoft.UI.Xaml.Window window, ApplicationSelectionPrompt prompt, LocalizationService localization)
        {
            TextBlock output = AppDialog.CreateText(), description = AppDialog.CreateText(), unavailable = AppDialog.CreateText(), explanation = AppDialog.CreateText();
            output.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            explanation.FontSize = SmallTextSize;
            InfoBar changed = CreateHint(InfoBarSeverity.Informational), otherDevice = CreateHint(InfoBarSeverity.Warning), warning = CreateHint(InfoBarSeverity.Warning);
            Button accept = new(), dismiss = new();
            warning.Content = CreateButtons(accept, dismiss);
            accept.Click += (_, _) => prompt.AcceptWarning();
            dismiss.Click += (_, _) => prompt.DismissWarning();
            (UIElement list, Action updateList) = CreateList(prompt);
            ContentDialog dialog = AppDialog.Create(window, output, changed, otherDevice, description, list, warning, unavailable, explanation);

            bool isClosing = false, isWarned = false;
            void Update()
            {
                (dialog.Title, output.Text) = (prompt.Title, prompt.Output);
                // An open warning replaces everything else, so it and its buttons are completely visible on a small display too.
                bool isWarning = prompt.Warning is not null;
                ShowText(description, isWarning ? string.Empty : prompt.Description);
                ShowText(unavailable, isWarning ? string.Empty : prompt.UnavailableHint);
                ShowText(explanation, isWarning ? string.Empty : prompt.Explanation);
                ShowHint(changed, isWarning ? string.Empty : prompt.ChangeHint);
                ShowHint(otherDevice, isWarning ? string.Empty : prompt.OtherDeviceHint);
                list.Visibility = GetVisibility(!isWarning && prompt.Survey.HasApplications);
                warning.Title = localization[nameof(AppResources.ApplicationsWarningTitle)];
                ShowHint(warning, prompt.Warning ?? string.Empty);
                (accept.Content, dismiss.Content) = (localization[nameof(AppResources.ApplicationsWarningConfirm)], localization[nameof(AppResources.ApplicationsWarningCancel)]);
                updateList();
                (dialog.PrimaryButtonText, dialog.CloseButtonText) = (prompt.ConfirmCaption, localization[nameof(AppResources.OutputLossCancel)]);
                dialog.IsPrimaryButtonEnabled = prompt.CanConfirm;
                if (prompt.Completion.IsCompleted && !isClosing) dialog.Hide();
                if (isWarning == isWarned) return;

                isWarned = !isWarned;
                if (isWarned)
                {
                    // The safe button gets the focus after the layout has made it usable.
                    warning.UpdateLayout();
                    dismiss.Focus(FocusState.Programmatic);
                }
            }

            dialog.PrimaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                prompt.Confirm();
            };
            // Cancel and the Escape key arrive here. They close the dialog themselves: hiding it from within this event can leave it open.
            dialog.Closing += (_, _) =>
            {
                if (prompt.Completion.IsCompleted) return;
                isClosing = true;
                prompt.Cancel();
                isClosing = false;
            };
            // A key that was meant for something else must not confirm the choice.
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

        /// <summary>Creates a colored hint that the user cannot close.</summary>
        /// <param name="severity">The color and the symbol.</param>
        /// <returns>The hidden hint.</returns>
        internal static InfoBar CreateHint(InfoBarSeverity severity) => new() { Severity = severity, IsClosable = false };

        /// <summary>Places two buttons side by side. They wrap long captions.</summary>
        /// <param name="first">The left button.</param>
        /// <param name="second">The right button.</param>
        /// <returns>The row.</returns>
        internal static UIElement CreateButtons(Button first, Button second)
        {
            var row = new StackPanel { Orientation = Microsoft.UI.Xaml.Controls.Orientation.Horizontal, Spacing = ButtonSpacing, Margin = new Thickness(0, 0, 0, ButtonSpacing * 2) };
            row.Children.Add(first);
            row.Children.Add(second);
            return row;
        }

        /// <summary>Shows a hint, or hides it when there is nothing to say.</summary>
        /// <param name="hint">The hint.</param>
        /// <param name="text">The text.</param>
        internal static void ShowHint(InfoBar hint, string text) => (hint.Message, hint.IsOpen, hint.Visibility) = (text, text.Length > 0, GetVisibility(text.Length > 0));

        /// <summary>Shows a paragraph, or removes it from the layout when it is empty.</summary>
        /// <param name="block">The paragraph.</param>
        /// <param name="text">The text.</param>
        private static void ShowText(TextBlock block, string text) => (block.Text, block.Visibility) = (text, GetVisibility(text.Length > 0));

        /// <summary>Converts a condition to the visibility of a control. An invisible control takes no space, also not between its neighbors.</summary>
        /// <param name="isVisible">The condition.</param>
        /// <returns>The visibility.</returns>
        internal static Visibility GetVisibility(bool isVisible) => isVisible ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Creates the list of outputs and their applications with its own scroll area.</summary>
        /// <param name="prompt">The content.</param>
        /// <returns>The list, and the action that shows the present state.</returns>
        private static (UIElement List, Action Update) CreateList(ApplicationSelectionPrompt prompt)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, ScrollBarSpace, 0) };
            List<Action> updates = [];
            foreach (ApplicationRouteGroup group in prompt.Selection.Groups)
            {
                // The third state only describes a partial selection. A click never selects it, so the control may not switch to it by itself.
                CheckBox header = AddCheckBox(panel, indentation: 0, () => prompt.Toggle(group));
                updates.Add(() => Describe(header, prompt.GetGroupName(group), string.Empty, prompt.Selection.GetState(group)));
                foreach (ApplicationRoute route in group.Routes)
                {
                    CheckBox item = AddCheckBox(panel, Indentation, () => prompt.Toggle(route));
                    updates.Add(() => Describe(item, route.DisplayName, prompt.GetDetails(route), prompt.Selection.IsSelected(route)));
                }
            }

            var list = new ScrollViewer { Content = panel, MaxHeight = MaximumListHeight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            return (list, () => updates.ForEach(update => update()));
        }

        /// <summary>Adds a checkbox whose state follows the prompt after every click.</summary>
        /// <param name="panel">The list.</param>
        /// <param name="indentation">The distance from the left edge.</param>
        /// <param name="onClick">Passes the click on.</param>
        /// <returns>The checkbox.</returns>
        private static CheckBox AddCheckBox(StackPanel panel, double indentation, Action onClick)
        {
            var box = new CheckBox { Margin = new Thickness(indentation, 0, 0, 0), HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch };
            box.Click += (_, _) => onClick();
            panel.Children.Add(box);
            return box;
        }

        /// <summary>Shows a name, an optional second line and the state. Screen readers get the same content as one name.</summary>
        /// <param name="box">The checkbox.</param>
        /// <param name="name">The name.</param>
        /// <param name="details">The second line, or an empty text.</param>
        /// <param name="state">The state; null for a partial selection.</param>
        private static void Describe(CheckBox box, string name, string details, bool? state)
        {
            var content = new StackPanel();
            TextBlock title = AppDialog.CreateText();
            (title.Text, title.TextAlignment) = (name, TextAlignment.Left);
            content.Children.Add(title);
            if (details.Length > 0)
            {
                TextBlock line = AppDialog.CreateText();
                (line.Text, line.FontSize, line.Opacity) = (details, SmallTextSize, SecondaryOpacity);
                content.Children.Add(line);
            }

            (box.Content, box.IsChecked) = (content, state);
            AutomationProperties.SetName(box, details.Length > 0 ? $"{name}, {details}" : name);
        }

        /// <summary>Opacity of a less important line. The contrast to both backgrounds stays above the minimum for small text.</summary>
        private const double SecondaryOpacity = 0.8;
    }
}
