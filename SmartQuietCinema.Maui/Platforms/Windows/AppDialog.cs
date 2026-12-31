using Microsoft.Maui.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Setter = Microsoft.UI.Xaml.Setter;
using SolidColorBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;
using Style = Microsoft.UI.Xaml.Style;
using VisualTreeHelper = Microsoft.UI.Xaml.Media.VisualTreeHelper;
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
        /// smallest window is slightly wider, see <see cref="WindowSizer.MinimumWidth"/>.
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

        /// <summary>Names of the template parts of the WinUI dialog: the visible area, and the part of it that scrolls if the window is too small.</summary>
        private const string DialogArea = "BackgroundElement", ScrollingContent = "ContentScrollViewer";

        /// <summary>The visible dialog, or null. WinUI shows only one dialog at a time.</summary>
        private static ContentDialog? _visible;

        /// <summary>Occurs on the UI thread when a dialog has disappeared.</summary>
        public static event Action? Closed;

        /// <summary>Gets whether a dialog waits for a decision of the user. Must be read on the UI thread.</summary>
        public static bool IsVisible => _visible is not null;

        /// <summary>
        /// Gets the height the visible dialog needs to show its whole content without scrolling, in device-independent pixels, or null without a dialog.
        /// Must be read on the UI thread.
        /// </summary>
        /// <remarks>
        /// The current height plus the part of the content that is scrolled out. WinUI limits both to the window, so their sum stays the same while the window
        /// grows. The template also has a fixed largest height, which a higher window would not change.
        /// </remarks>
        public static double? RequiredHeight
        {
            get
            {
                if (_visible is null || FindPart(_visible, DialogArea) is not { ActualHeight: > 0 } area) return null;
                double hidden = FindPart(area, ScrollingContent) is ScrollViewer content ? Math.Max(0, content.ExtentHeight - content.ViewportHeight) : 0;
                return Math.Min(area.ActualHeight + hidden, area.MaxHeight);
            }
        }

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
            _visible = dialog;
            try { await dialog.ShowAsync(); }
            finally
            {
                _visible = null;
                page.ActualThemeChanged -= onThemeChanged;
                // The window can have grown for the dialog. The next layout returns it to its previous size.
                page.InvalidateMeasure();
                Closed?.Invoke();
            }
        }

        /// <summary>Finds a named part of a template.</summary>
        /// <param name="root">The element to search.</param>
        /// <param name="name">The name of the part.</param>
        /// <returns>The part, or null before the template is loaded.</returns>
        private static FrameworkElement? FindPart(DependencyObject root, string name)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, index);
                if (child is FrameworkElement element && element.Name == name) return element;
                if (FindPart(child, name) is FrameworkElement found) return found;
            }

            return null;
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
