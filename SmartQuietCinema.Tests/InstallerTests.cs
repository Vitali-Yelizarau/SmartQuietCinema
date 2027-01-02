using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using SmartQuietCinema.Maui.WinUI.SingleInstance;
using SmartQuietCinema.Platform.Windows.Elevation;
using SmartQuietCinema.Platform.Windows.Maintenance;

namespace SmartQuietCinema.Tests
{
    /// <summary>
    /// Compares the script of the installer with the code that it depends on, and checks its texts. The script is no C#, so the compiler cannot notice a changed name. Its behavior is
    /// tested by <c>Installer.Tests.ps1</c>.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed partial class InstallerTests
    {
        private static readonly string[] Languages = ["en", "de", "es", "uk", "ru", "be", "belatn"];
        private static readonly string Folder = Path.GetFullPath(Path.Combine(GetSourceFolder(), "..", "Installer"));
        private static readonly string Script = File.ReadAllText(Path.Combine(Folder, "SmartQuietCinema.iss"));

        /// <summary>The installer finds the running application, asks it to close and keeps it away with these names. A renamed object would silently end this protection.</summary>
        [Fact]
        public void ObjectNamesAreThoseOfTheApplication()
        {
            const string Prefix = "{#ObjectPrefix}";
            Assert.Contains($"ApplicationMutex = 'Local\\{Prefix}{SingleInstanceGate.DefaultName}.Main';", Script, StringComparison.Ordinal);
            Assert.Contains($"CloseEvent = 'Local\\{Prefix}{SingleInstanceGate.DefaultName}.Close';", Script, StringComparison.Ordinal);
            Assert.Contains($"MaintenanceMutex = '{MaintenanceLock.InstallationName.Replace("Global\\", "Global\\" + Prefix, StringComparison.Ordinal)}';", Script, StringComparison.Ordinal);
            Assert.Contains($"DeviceMutex = '{MaintenanceLock.DeviceName.Replace("Global\\", "Global\\" + Prefix, StringComparison.Ordinal)}';", Script, StringComparison.Ordinal);
        }

        /// <summary>The flags travel as numbers in an exit code, so both sides must use the same ones.</summary>
        [Theory]
        [InlineData("OtherUserFlag", UserDataState.OtherUser)]
        [InlineData("SettingsFlag", UserDataState.Settings)]
        [InlineData("LogsFlag", UserDataState.Logs)]
        [InlineData("WaitingFlags", UserDataState.OutputsWaiting | UserDataState.ApplicationsWaiting)]
        [InlineData("IncompatibleFlag", UserDataState.RecordsIncompatible)]
        [InlineData("CableFlag", UserDataState.VbCable)]
        [InlineData("CableOwnedFlag", UserDataState.VbCableOwned)]
        public void FlagsAreThoseOfTheHelper(string name, UserDataState expected) => Assert.Contains($"  {name} = {(int)expected};", Script, StringComparison.Ordinal);

        /// <summary>Every own text exists in all seven languages with the same placeholders, and without the dashes that the project does not use.</summary>
        [Fact]
        public void CustomMessagesAreComplete()
        {
            string content = File.ReadAllText(Path.Combine(Folder, "Languages", "CustomMessages.iss"));
            var texts = MessagePattern().Matches(content).ToDictionary(match => (Language: match.Groups[1].Value, Key: match.Groups[2].Value), match => match.Groups[3].Value.Trim());
            string[] keys = [.. texts.Keys.Select(item => item.Key).Distinct()];
            Assert.NotEmpty(keys);
            foreach (string key in keys)
            {
                string[] expected = Placeholders(texts[("en", key)]);
                foreach (string language in Languages)
                {
                    Assert.True(texts.TryGetValue((language, key), out string? text) && text.Length > 0, $"{language}.{key} is missing.");
                    Assert.Equal(expected, Placeholders(text));
                }
            }

            foreach (Match used in CustomMessagePattern().Matches(Script)) Assert.Contains(used.Groups[1].Value, keys);
            AssertBelarusianTerms(content);
        }

        /// <summary>Both Belarusian variants of the standard texts are complete and use the approved terms.</summary>
        [Fact]
        public void BelarusianMessagesBelongTogether()
        {
            string cyrillic = File.ReadAllText(Path.Combine(Folder, "Languages", "Belarusian.isl")), latin = File.ReadAllText(Path.Combine(Folder, "Languages", "BelarusianLatin.isl"));
            (string Key, string[] Placeholders)[] first = Read(cyrillic), second = Read(latin);
            Assert.Equal(first.Select(item => item.Key), second.Select(item => item.Key));
            Assert.Equal(first.SelectMany(item => item.Placeholders), second.SelectMany(item => item.Placeholders));
            Assert.Contains("kampjutar", latin, StringComparison.Ordinal);
            Assert.DoesNotMatch("[\u0400-\u04FF]", latin);
            AssertBelarusianTerms(cyrillic + latin);

            static (string, string[])[] Read(string content) => [.. IslPattern().Matches(content[content.IndexOf("[Messages]", StringComparison.Ordinal)..]).Select(match => (match.Groups[1].Value, Placeholders(match.Groups[2].Value)))];
        }

        /// <summary>The optional removals of the uninstallation are off, and nothing is removed without them.</summary>
        [Fact]
        public void TheUninstallationKeepsEverythingByDefault()
        {
            Assert.DoesNotContain(".Checked := True", Script, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(Script, "vbcable-"));
            Assert.Matches(@"if MustRemoveCable then begin\s+RunHelper\('vbcable-remove'\)", Script);
            Assert.DoesNotContain("taskkill", Script, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Checks the decisions of the project owner about the Belarusian words, and the typography.</summary>
        /// <param name="content">The texts.</param>
        private static void AssertBelarusianTerms(string content)
        {
            Assert.DoesNotMatch("[\u2013\u2014]", content);
            Assert.DoesNotMatch("(?i)наладк|настройкі|наладжванн|naładk|nastrojki|naładžvann", content);
        }

        private static string[] Placeholders(string text) => [.. PlaceholderPattern().Matches(text).Select(match => match.Value).Order(StringComparer.Ordinal).Distinct()];

        private static string GetSourceFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

        [GeneratedRegex(@"^(\w+)\.(\w+)=(.*)$", RegexOptions.Multiline)]
        private static partial Regex MessagePattern();

        [GeneratedRegex(@"^(\w+)=(.*)$", RegexOptions.Multiline)]
        private static partial Regex IslPattern();

        [GeneratedRegex(@"CustomMessage\('(\w+)'\)")]
        private static partial Regex CustomMessagePattern();

        [GeneratedRegex(@"%\d|\[[a-z/]+\]")]
        private static partial Regex PlaceholderPattern();
    }
}
