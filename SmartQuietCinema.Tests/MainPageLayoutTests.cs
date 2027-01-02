using System.Xml.Linq;

namespace SmartQuietCinema.Tests
{
    /// <summary>
    /// Tests the structure of the main page: which controls belong to the diagnostic mode, and which ones every user sees. The page itself needs WinUI, so
    /// the tests read its XAML, which is embedded in the test assembly.
    /// </summary>
    public class MainPageLayoutTests
    {
        private const string DiagnosticVisibility = "{Binding DiagnosticMode.IsEnabled}";

        private static readonly XElement Page = LoadPage();

        /// <summary>
        /// Looks for each diagnostic control. It must be inside an area that is only visible in the diagnostic mode. Prevents that a control returns to the
        /// normal window or leaves empty space there, because a hidden area takes no space together with its children.
        /// </summary>
        /// <param name="binding">The binding that identifies the control.</param>
        [Theory]
        [InlineData("{Binding StartCaptureCommand}")]
        [InlineData("{Binding StopCaptureCommand}")]
        [InlineData("{Binding CaptureStatus}")]
        [InlineData("{Binding CapturedBytesText}")]
        public void DiagnosticControlsNeedTheDiagnosticMode(string binding)
        {
            XElement control = Assert.Single(FindControls(binding));

            Assert.Contains(control.AncestorsAndSelf(), element => element.Attribute("IsVisible")?.Value == DiagnosticVisibility);
        }

        /// <summary>The name of the captured device is only visible during a capture, which needs the diagnostic controls.</summary>
        [Fact]
        public void CaptureSourceNeedsACapture()
            => Assert.Equal("{Binding HasActiveCaptureSource}", Assert.Single(FindControls("{Binding ActiveCaptureSourceText}")).Attribute("IsVisible")?.Value);

        /// <summary>
        /// Looks for the controls of the normal window. They must exist and must not depend on the diagnostic mode. Prevents that the simplified page loses a
        /// function.
        /// </summary>
        /// <param name="binding">The binding that identifies the control.</param>
        [Theory]
        [InlineData("{Binding SelectedOutputDevice}")]
        [InlineData("{Binding CorrectionIntensityPercent}")]
        [InlineData("{Binding CorrectionIntensityText}")]
        [InlineData("{Binding IsProcessingEnabled}")]
        [InlineData("{Binding ProcessingStatusText}")]
        [InlineData("{Binding ToggleLanguageMenuCommand}")]
        [InlineData("{Binding NoticeTitle}")]
        [InlineData("{Binding NoticeDetails}")]
        [InlineData("{Binding ContinueProcessingCommand}")]
        [InlineData("{Binding KeepProcessingCommand}")]
        public void NormalControlsAreAlwaysAvailable(string binding)
            => Assert.DoesNotContain(Assert.Single(FindControls(binding)).AncestorsAndSelf(), element => element.Attribute("IsVisible")?.Value == DiagnosticVisibility);

        /// <summary>Every button must do something. Prevents a button without a function, as the removed one for applying settings.</summary>
        [Fact]
        public void EveryButtonHasACommand()
            => Assert.All(Page.Descendants().Where(element => element.Name.LocalName == "Button"), button => Assert.True(button.Attribute("Command") is not null || button.Attribute("Clicked") is not null));

        /// <summary>Controls without a visible caption of their own must have a description for screen readers.</summary>
        /// <param name="control">The type of the control.</param>
        [Theory]
        [InlineData("Picker")]
        [InlineData("Slider")]
        [InlineData("Switch")]
        public void InputsHaveADescription(string control)
            => Assert.All(Page.Descendants().Where(element => element.Name.LocalName == control), element => Assert.StartsWith("{Binding Localization[", element.Attribute("SemanticProperties.Description")?.Value));

        /// <summary>The content must stay in a scrolling area, because a small monitor or very large text can need more space than there is.</summary>
        [Fact]
        public void ContentCanScroll() => Assert.Contains(Assert.Single(FindControls("{Binding ProcessingStatusText}")).Ancestors(), element => element.Name.LocalName == "ScrollView");

        /// <summary>
        /// The button that closes a notification must be the secondary one, and its action the primary one, which is the style without a name. The secondary style must remove the colors,
        /// because only then the system gives it the colors of every theme. Prevents two equally important buttons, and a button that is unreadable with high contrast.
        /// </summary>
        [Fact]
        public void ClosingANoticeIsTheSecondaryAction()
        {
            Assert.Equal("{StaticResource SecondaryButton}", Assert.Single(FindControls("{Binding DismissNoticeCommand}")).Attribute("Style")?.Value);
            Assert.Null(Assert.Single(FindControls("{Binding NoticeActionCommand}")).Attribute("Style"));

            XElement styles = XElement.Load(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "SmartQuietCinema.Maui", "Resources", "Styles", "Styles.xaml"));
            XElement secondary = Assert.Single(styles.Elements(), element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Key" && attribute.Value == "SecondaryButton"));
            // The style without a name also applies to this button, so a color that is not removed here would stay.
            Assert.All(["TextColor", "BackgroundColor"], name => Assert.Equal("{x:Null}", Assert.Single(secondary.Elements(), setter => setter.Attribute("Property")?.Value == name).Attribute("Value")?.Value));
            Assert.DoesNotContain(secondary.Descendants(), setter => setter.Attribute("Property")?.Value is "Background" or "BorderColor");
        }

        /// <summary>Finds the controls with a binding.</summary>
        /// <param name="binding">The value of one of the attributes.</param>
        /// <returns>The controls.</returns>
        private static IEnumerable<XElement> FindControls(string binding) => Page.Descendants().Where(element => element.Attributes().Any(attribute => attribute.Value == binding));

        /// <summary>Reads the embedded page.</summary>
        /// <returns>The root element.</returns>
        private static XElement LoadPage()
        {
            using Stream stream = typeof(MainPageLayoutTests).Assembly.GetManifestResourceStream("MainPage.xaml")!;
            return XElement.Load(stream);
        }
    }
}
