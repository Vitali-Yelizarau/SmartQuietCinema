using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Tests
{
    /// <summary>
    /// Checks how the slider position reaches the audio processing and the stored preference, without a user interface or real files.
    /// </summary>
    public sealed class CorrectionIntensitySettingsTests
    {
        private readonly CorrectionIntensity _intensity = new();
        private readonly ManualTime _time = new();

        /// <summary>
        /// Starts with a stored value that is missing, damaged or outside the range. Processing must use 50 percent and the store must stay
        /// untouched, so a damaged file can neither stop the application nor cause an unexpected loudness.
        /// </summary>
        /// <param name="stored">The stored text.</param>
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("abc")]
        [InlineData("-1")]
        [InlineData("101")]
        [InlineData("75.5")]
        [InlineData("75 %")]
        [InlineData("99999999999999999999")]
        public void InvalidStoredValueSelectsDefault(string? stored)
        {
            var store = new MemoryStore { Text = stored };
            _intensity.Percent = 90;

            var settings = new CorrectionIntensitySettings(_intensity, store, _time);
            settings.Save();

            Assert.Equal(50, settings.Percent);
            Assert.Equal(50, _intensity.Percent);
            Assert.Equal(0, store.Writes);
        }

        /// <summary>Stores the boundaries and an inner value and starts again. The new start must apply the same value to the processing.</summary>
        /// <param name="percent">The selected intensity.</param>
        [Theory]
        [InlineData(0)]
        [InlineData(50)]
        [InlineData(73)]
        [InlineData(100)]
        public void SelectedValueSurvivesRestart(int percent)
        {
            var store = new MemoryStore { Text = "20" };
            var settings = new CorrectionIntensitySettings(_intensity, store, _time);
            Assert.True(settings.Select(percent));
            settings.Save();

            var restarted = new CorrectionIntensity();
            Assert.Equal(percent, new CorrectionIntensitySettings(restarted, store, _time).Percent);
            Assert.Equal(percent, restarted.Percent);
        }

        /// <summary>
        /// Drags the slider for two seconds with a check every 250 ms, as the page timer does. Every position must reach the processing at
        /// once, nothing may be stored during the drag, and exactly the last value must be stored after 500 ms of rest.
        /// </summary>
        [Fact]
        public void DragAppliesImmediatelyAndStoresOnce()
        {
            var store = new MemoryStore();
            var settings = new CorrectionIntensitySettings(_intensity, store, _time);
            for (int i = 1; i <= 40; i++)
            {
                settings.Select(50 + i);
                Assert.Equal(50 + i, _intensity.Percent);
                _time.Advance(50);
                if (i % 5 == 0) settings.SaveIfSettled();
            }
            Assert.Equal(0, store.Writes);

            _time.Advance(449);
            settings.SaveIfSettled();
            Assert.Equal(0, store.Writes);
            _time.Advance(1);
            settings.SaveIfSettled();
            Assert.Equal("90", store.Text);

            _time.Advance(5000);
            settings.SaveIfSettled();
            settings.Save();
            Assert.Equal(1, store.Writes);
        }

        /// <summary>Closes the application directly after a change. The pending value must be stored without waiting for the delay.</summary>
        [Fact]
        public void ShutdownStoresPendingValue()
        {
            var store = new MemoryStore();
            var settings = new CorrectionIntensitySettings(_intensity, store, _time);
            settings.Select(12);

            settings.Save();

            Assert.Equal("12", store.Text);
        }

        /// <summary>
        /// Moves the slider in fractions of a percent and beyond its range. The value must be rounded and limited, and a movement that does
        /// not change the whole percentage must not be stored.
        /// </summary>
        [Fact]
        public void SliderPositionsAreRoundedAndLimited()
        {
            var store = new MemoryStore();
            var settings = new CorrectionIntensitySettings(_intensity, store, _time);
            Assert.False(settings.Select(50.4));
            Assert.False(settings.Select(double.NaN));
            settings.Save();
            Assert.Equal(0, store.Writes);

            Assert.True(settings.Select(50.6));
            Assert.Equal(51, settings.Percent);
            Assert.True(settings.Select(250));
            Assert.Equal(100, settings.Percent);
            Assert.True(settings.Select(-3));
            Assert.Equal(0, settings.Percent);
        }

        /// <summary>
        /// Uses a store that cannot be read or written. The application must start with the default and keep applying the slider, because
        /// losing the preference is less serious than losing the control.
        /// </summary>
        [Fact]
        public void UnavailableStoreDoesNotDisableControl()
        {
            var settings = new CorrectionIntensitySettings(_intensity, new BrokenStore(), _time);
            Assert.Equal(50, settings.Percent);

            Assert.True(settings.Select(70));
            settings.Save();

            Assert.Equal(70, _intensity.Percent);
        }

        /// <summary>Keeps the stored text in memory and counts writes.</summary>
        private sealed class MemoryStore : ICorrectionIntensityStore
        {
            public string? Text { get; set; }
            public int Writes { get; private set; }

            /// <inheritdoc />
            public string? Read() => Text;

            /// <inheritdoc />
            public void Write(string percent)
            {
                Text = percent;
                Writes++;
            }
        }

        /// <summary>Fails like a preference file that another program has locked.</summary>
        private sealed class BrokenStore : ICorrectionIntensityStore
        {
            /// <inheritdoc />
            public string? Read() => throw new IOException();

            /// <inheritdoc />
            public void Write(string percent) => throw new UnauthorizedAccessException();
        }

        /// <summary>A clock that moves only when a test advances it.</summary>
        private sealed class ManualTime : TimeProvider
        {
            private long _milliseconds;

            /// <inheritdoc />
            public override long TimestampFrequency => 1000;

            /// <inheritdoc />
            public override long GetTimestamp() => _milliseconds;

            /// <summary>Moves the clock forward.</summary>
            /// <param name="milliseconds">The elapsed time.</param>
            public void Advance(long milliseconds) => _milliseconds += milliseconds;
        }
    }
}
