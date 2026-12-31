using System.Globalization;
using System.Text.Json;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Maui.WinUI.SingleInstance;

namespace SmartQuietCinema.Tests
{
    /// <summary>
    /// Checks the language of the message for a refused start, which appears before the application and its services exist. The texts are checked
    /// together with the other resources in <see cref="LocalizationResourceTests"/>.
    /// </summary>
    public sealed class StartupErrorTextTests
    {
        /// <summary>
        /// Selects the language for a user who chose a language other than the one of the system. The message must use the chosen language, and the
        /// store must only be read: a refused start may not change the settings of the running instance.
        /// </summary>
        [Fact]
        public void SelectedLanguageHasPriorityAndIsOnlyRead()
        {
            var preferences = new FakePreferences(() => "be-Latn");

            Assert.Equal("be-Latn", StartupErrorText.SelectLanguage(CultureInfo.GetCultureInfo("es-ES"), preferences).Culture.Name);
            Assert.Equal(0, preferences.Writes);
        }

        /// <summary>
        /// Lets reading the selection fail in expected and unexpected ways. The message must then use the system language, because a start that
        /// ends without any explanation would look like a broken application.
        /// </summary>
        [Fact]
        public void UnreadablePreferenceFallsBackToSystemLanguage()
        {
            Exception[] failures = [new IOException(), new UnauthorizedAccessException(), new JsonException()];

            Assert.All(failures, failure => Assert.Equal("es", StartupErrorText.SelectLanguage(CultureInfo.GetCultureInfo("es-ES"), new FakePreferences(() => throw failure)).Culture.Name));
        }

        /// <summary>A store with a controlled answer.</summary>
        /// <param name="read">Returns the stored language or throws.</param>
        private sealed class FakePreferences(Func<string?> read) : ILanguagePreferenceStore
        {
            /// <summary>Gets the number of write attempts.</summary>
            public int Writes { get; private set; }

            /// <inheritdoc/>
            public string? Read() => read();

            /// <inheritdoc/>
            public void Write(string cultureCode) => Writes++;
        }
    }
}
