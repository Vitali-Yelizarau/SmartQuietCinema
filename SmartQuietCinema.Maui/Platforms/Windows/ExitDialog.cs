using Microsoft.Maui.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Maui.WinUI.SingleInstance;
using HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment;
using Setter = Microsoft.UI.Xaml.Setter;
using SolidColorBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;
using Style = Microsoft.UI.Xaml.Style;
using VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment;
using Visibility = Microsoft.UI.Xaml.Visibility;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>
    /// Shows an <see cref="ExitPrompt"/> as a dialog inside the main window. The WinUI dialog keeps the keyboard focus, follows the display scaling
    /// and scrolls its content in a small window.
    /// </summary>
    internal static class ExitDialog
    {
        /// <summary>
        /// Maximum width in device-independent pixels. The default of 548 leaves too little room for three buttons with long translations. The
        /// smallest window is 760 wide.
        /// </summary>
        private const double MaximumWidth = 700;

        /// <summary>Vertical distance between the parts of the content in device-independent pixels.</summary>
        private const double ContentSpacing = 12;

        /// <summary>Button caption that continues on the next line. By default a long caption is cut off.</summary>
        private const string WrappingCaption = """
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <TextBlock Text="{Binding}" TextWrapping="Wrap" TextAlignment="Center" />
            </DataTemplate>
            """;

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
            TextBlock CreateText() => new TextBlock { TextWrapping = TextWrapping.Wrap };
            TextBlock message = CreateText(), details = CreateText(), question = CreateText();
            var outputs = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            var problem = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
            var content = new StackPanel { Spacing = ContentSpacing, Children = { message, details, outputs, problem, question } };

            var caption = (Microsoft.UI.Xaml.DataTemplate)XamlReader.Load(WrappingCaption);
            var dialog = new ContentDialog
            {
                XamlRoot = window.Content.XamlRoot,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"],
                RequestedTheme = ((FrameworkElement)window.Content).ActualTheme,
                Content = content,
                PrimaryButtonStyle = CreateButtonStyle("AccentButtonStyle", caption),
                SecondaryButtonStyle = CreateButtonStyle("DefaultButtonStyle", caption),
                CloseButtonStyle = CreateButtonStyle("DefaultButtonStyle", caption),
            };
            dialog.Resources["ContentDialogMaxWidth"] = MaximumWidth;
            dialog.Resources.ThemeDictionaries["Light"] = CreateAccentColors("Primary", "White");
            dialog.Resources.ThemeDictionaries["Dark"] = CreateAccentColors("PrimaryDark", "PrimaryDarkText");

            IReadOnlyList<AudioOutputDevice>? shownOutputs = null;
            bool isUpdating = false, isClosing = false, isSelecting = true;
            void Update()
            {
                isUpdating = true;
                ShowTexts(isPending: prompt.State == ExitPromptState.Pending);
                if (!ReferenceEquals(shownOutputs, prompt.Outputs))
                {
                    shownOutputs = prompt.Outputs;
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
                (FocusManager.FindLastFocusableElement(dialog) as Control)?.Focus(FocusState.Programmatic);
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
            // The dialog is not part of the page, so it does not inherit a theme that changes while it is open.
            var page = (FrameworkElement)window.Content;
            Windows.Foundation.TypedEventHandler<FrameworkElement, object> onThemeChanged = (_, _) => dialog.RequestedTheme = page.ActualTheme;
            prompt.PropertyChanged += onChanged;
            page.ActualThemeChanged += onThemeChanged;
            try
            {
                Update();
                NativeWindowActivator.BringToFront(window);
                await dialog.ShowAsync();
            }
            finally
            {
                prompt.PropertyChanged -= onChanged;
                page.ActualThemeChanged -= onThemeChanged;
            }
        }

        /// <summary>
        /// Gives the confirming button the colors of the primary buttons of the application instead of the accent color of Windows. The keys are the
        /// theme resources of the WinUI accent button. A high contrast theme keeps its own colors.
        /// </summary>
        /// <param name="background">The key of the background color in the resources of the application.</param>
        /// <param name="foreground">The key of the text color.</param>
        /// <returns>The resources of one theme.</returns>
        private static Microsoft.UI.Xaml.ResourceDictionary CreateAccentColors(string background, string foreground)
        {
            const double PointerOverOpacity = 0.9, PressedOpacity = 0.8; // The same reaction as the accent button of WinUI.
            SolidColorBrush Create(string key, double opacity) => new SolidColorBrush(((Microsoft.Maui.Graphics.Color)Microsoft.Maui.Controls.Application.Current!.Resources[key]).ToWindowsColor()) { Opacity = opacity };
            var colors = new Microsoft.UI.Xaml.ResourceDictionary();
            foreach ((string state, double opacity) in new[] { (string.Empty, 1), ("PointerOver", PointerOverOpacity), ("Pressed", PressedOpacity) })
            {
                colors[$"AccentButtonBackground{state}"] = Create(background, opacity);
                colors[$"AccentButtonBorderBrush{state}"] = Create(background, opacity);
                colors[$"AccentButtonForeground{state}"] = Create(foreground, 1);
            }

            return colors;
        }

        /// <summary>Extends a style of the current theme with the wrapping caption.</summary>
        /// <param name="baseStyle">The resource key of the button style.</param>
        /// <param name="caption">The template of the caption.</param>
        /// <returns>The style.</returns>
        private static Style CreateButtonStyle(string baseStyle, Microsoft.UI.Xaml.DataTemplate caption)
        {
            var style = new Style(typeof(Microsoft.UI.Xaml.Controls.Button)) { BasedOn = (Style)Microsoft.UI.Xaml.Application.Current.Resources[baseStyle] };
            style.Setters.Add(new Setter(ContentControl.ContentTemplateProperty, caption));
            style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch));
            return style;
        }
    }
}
