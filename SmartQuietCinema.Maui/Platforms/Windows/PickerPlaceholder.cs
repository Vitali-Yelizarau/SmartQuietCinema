using Microsoft.Maui.Handlers;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>
    /// Shows the title of a picker inside the box while nothing is selected. MAUI shows it as a separate line above the box on Windows, which repeats the
    /// caption of the page and needs space even when a selected device makes the instruction pointless.
    /// </summary>
    internal static class PickerPlaceholder
    {
        /// <summary>Extends the mapping of all pickers. Must be called once, before the first page is created.</summary>
        /// <remarks>
        /// MAUI writes the header again whenever the title or its color changes, for example with the language or the theme, so both mappings are extended.
        /// </remarks>
        public static void Register()
        {
            PickerHandler.Mapper.AppendToMapping(nameof(IPicker.Title), ShowTitleInside);
            PickerHandler.Mapper.AppendToMapping(nameof(IPicker.TitleColor), ShowTitleInside);
        }

        /// <summary>Moves the title from the header into the box.</summary>
        /// <param name="handler">The handler of the picker.</param>
        /// <param name="picker">The picker with the localized title.</param>
        private static void ShowTitleInside(IPickerHandler handler, IPicker picker) => (handler.PlatformView.Header, handler.PlatformView.HeaderTemplate, handler.PlatformView.PlaceholderText) = (null, null, picker.Title ?? string.Empty);
    }
}
