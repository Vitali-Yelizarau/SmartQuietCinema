using Microsoft.Maui.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Setter = Microsoft.UI.Xaml.Setter;
using SolidColorBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;
using Style = Microsoft.UI.Xaml.Style;
using VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>
    /// Creates the dialogs inside the main window with the colors, the theme and the wrapping captions of the application. The WinUI dialog keeps the keyboard
    /// focus, follows the display scaling and scrolls its content in a small window. What a dialog says and decides belongs to its own class.
    /// </summary>
    internal static class AppDialog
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

        /// <summary>Creates a dialog without texts. Must be called on the UI thread.</summary>
        /// <param name="window">The main window.</param>
        /// <param name="content">The parts of the content from top to bottom.</param>
        /// <returns>The dialog. Its first button has the accent color of the application.</returns>
        public static ContentDialog Create(Microsoft.UI.Xaml.Window window, params UIElement[] content)
        {
            var panel = new StackPanel { Spacing = ContentSpacing };
            foreach (UIElement part in content) panel.Children.Add(part);
            var caption = (Microsoft.UI.Xaml.DataTemplate)XamlReader.Load(WrappingCaption);
            var dialog = new ContentDialog
            {
                XamlRoot = window.Content.XamlRoot,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"],
                RequestedTheme = ((FrameworkElement)window.Content).ActualTheme,
                Content = panel,
                PrimaryButtonStyle = CreateButtonStyle("AccentButtonStyle", caption),
                SecondaryButtonStyle = CreateButtonStyle("DefaultButtonStyle", caption),
                CloseButtonStyle = CreateButtonStyle("DefaultButtonStyle", caption),
            };
            dialog.Resources["ContentDialogMaxWidth"] = MaximumWidth;
            dialog.Resources.ThemeDictionaries["Light"] = CreateAccentColors("Primary", "White");
            dialog.Resources.ThemeDictionaries["Dark"] = CreateAccentColors("PrimaryDark", "PrimaryDarkText");
            return dialog;
        }

        /// <summary>Creates a paragraph of the content.</summary>
        /// <returns>An empty text that continues on the next line.</returns>
        public static TextBlock CreateText() => new TextBlock { TextWrapping = TextWrapping.Wrap };

        /// <summary>Shows a dialog until it is hidden. It follows a theme that changes meanwhile, because it is not part of the page and does not inherit it.</summary>
        /// <param name="dialog">The dialog.</param>
        /// <param name="window">The main window.</param>
        /// <returns>A task that completes when the dialog has disappeared.</returns>
        public static async Task ShowAsync(ContentDialog dialog, Microsoft.UI.Xaml.Window window)
        {
            var page = (FrameworkElement)window.Content;
            Windows.Foundation.TypedEventHandler<FrameworkElement, object> onThemeChanged = (_, _) => dialog.RequestedTheme = page.ActualTheme;
            page.ActualThemeChanged += onThemeChanged;
            try { await dialog.ShowAsync(); }
            finally { page.ActualThemeChanged -= onThemeChanged; }
        }

        /// <summary>Moves the keyboard focus to the last button, which changes nothing, so a key that was meant for something else does no harm.</summary>
        /// <param name="dialog">The visible dialog.</param>
        public static void FocusLastButton(ContentDialog dialog) => (FocusManager.FindLastFocusableElement(dialog) as Control)?.Focus(FocusState.Programmatic);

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
