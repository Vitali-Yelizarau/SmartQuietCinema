using SmartQuietCinema.Maui.WinUI.SingleInstance;

namespace SmartQuietCinema.Tests
{
    /// <summary>
    /// Checks how activation requests of later starts reach the main window before it exists, while it is open and while it is closing.
    /// </summary>
    public sealed class MainWindowActivationTests
    {
        /// <summary>Longest wait of a working test.</summary>
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Sends several requests before the window exists. The window must be activated once as soon as it is connected, so a second start
        /// during a slow first start is neither lost nor repeated.
        /// </summary>
        [Fact]
        public void EarlyRequestsActivateWindowOnce()
        {
            var activation = new MainWindowActivation();
            int activations = 0;

            activation.Request();
            activation.Request();
            Assert.Equal(0, activations);

            activation.Attach(() => activations++);
            Assert.Equal(1, activations);
        }

        /// <summary>Connects the window without an earlier request. It must not be activated by itself, but by every later request.</summary>
        [Fact]
        public void EveryLaterRequestActivatesWindow()
        {
            var activation = new MainWindowActivation();
            int activations = 0;

            activation.Attach(() => activations++);
            Assert.Equal(0, activations);

            activation.Request();
            activation.Request();
            Assert.Equal(2, activations);
        }

        /// <summary>
        /// Sends requests after closing began, also when a window is connected afterwards. They must have no effect, because the sender sees the
        /// released main role and starts a new instance; activating the disappearing window would only disturb.
        /// </summary>
        [Fact]
        public void ClosingWindowIgnoresRequests()
        {
            var activation = new MainWindowActivation();
            int activations = 0;

            activation.Attach(() => activations++);
            activation.Close();
            activation.Request();
            activation.Attach(() => activations++);

            Assert.Equal(0, activations);
        }

        /// <summary>
        /// Sends a request from another thread while the first one is still being scheduled. It must return, because a request that blocks a
        /// platform thread delays the other starts and can end the application together with its audio.
        /// </summary>
        [Fact]
        public async Task RequestDoesNotWaitForAnotherRequest()
        {
            var activation = new MainWindowActivation();
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int activations = 0;

            activation.Attach(() =>
            {
                if (Interlocked.Increment(ref activations) > 1) return;
                entered.SetResult();
                release.Wait(Limit);
            });

            Task first = Task.Run(activation.Request);
            await entered.Task.WaitAsync(Limit);

            await Task.Run(activation.Request).WaitAsync(Limit);
            Assert.False(first.IsCompleted);

            release.Set();
            await first.WaitAsync(Limit);
            Assert.Equal(2, activations);
        }

        /// <summary>
        /// Lets a request arrive at the same moment as the window. It must activate the window exactly once in every order, otherwise a second
        /// start during the initialization would sometimes have no effect.
        /// </summary>
        [Fact]
        public void RequestDuringAttachIsNotLost()
        {
            const int repetitions = 2000;

            for (int repetition = 0; repetition < repetitions; repetition++)
            {
                var activation = new MainWindowActivation();
                int activations = 0;

                Parallel.Invoke(activation.Request, () => activation.Attach(() => Interlocked.Increment(ref activations)));

                Assert.Equal(1, activations);
            }
        }
    }
}
