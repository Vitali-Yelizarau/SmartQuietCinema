using System.Collections.Concurrent;
using System.Runtime.Versioning;
using SmartQuietCinema.Maui.WinUI.SingleInstance;

namespace SmartQuietCinema.Tests
{
    /// <summary>
    /// Checks the single-instance rule with the real synchronization objects of Windows. A dedicated thread stands for each process, because a
    /// mutex belongs to a thread. Every test uses its own object names, so it can meet neither another test nor the installed application.
    /// </summary>
    /// <remarks>
    /// The end of a thread abandons a mutex like the end of a process, but the other objects stay open. This is the harder case: all signals of
    /// the ended instance remain. Separate processes, sessions and users are not covered here.
    /// </remarks>
    [SupportedOSPlatform("windows")]
    public sealed class SingleInstanceGateTests : IDisposable
    {
        /// <summary>A limit that a working test never reaches.</summary>
        private static readonly TimeSpan Unreached = TimeSpan.FromSeconds(30);

        /// <summary>A limit that a test waits for.</summary>
        private static readonly TimeSpan Reached = TimeSpan.FromMilliseconds(200);

        /// <summary>A period in which a decision that must still wait would already be visible. It exceeds the confirmation time of a request.</summary>
        private static readonly TimeSpan Observation = TimeSpan.FromMilliseconds(800);

        private readonly string _name = $"SmartQuietCinema.Tests.{Guid.NewGuid():N}";
        private readonly List<Instance> _instances = [];

        /// <summary>Ends all simulated processes of the test.</summary>
        public void Dispose() => _instances.ForEach(instance => instance.Dispose());

        /// <summary>Creates a simulated process that has not started yet.</summary>
        /// <param name="limit">Longest wait for another instance, or null for a limit that is not reached.</param>
        /// <param name="onRequest">Additional reaction to an activation request, or null.</param>
        /// <returns>The process.</returns>
        private Instance Create(TimeSpan? limit = null, Action? onRequest = null)
        {
            var instance = new Instance(_name, limit ?? Unreached, onRequest);
            _instances.Add(instance);
            return instance;
        }

        /// <summary>Starts a process that becomes the owner.</summary>
        /// <param name="onRequest">Additional reaction to an activation request, or null.</param>
        /// <returns>The process.</returns>
        private async Task<Instance> StartOwnerAsync(Action? onRequest = null)
        {
            Instance owner = Create(onRequest: onRequest);
            Assert.Equal(StartupDecision.Start, await owner.EnterAsync().WaitAsync(Unreached));
            return owner;
        }

        /// <summary>
        /// Starts while an instance operates. The start must pass its foreground right, activate the instance once and end, so it opens no second
        /// window and touches neither audio nor settings.
        /// </summary>
        [Fact]
        public async Task LaterStartActivatesRunningInstance()
        {
            Instance owner = await StartOwnerAsync();
            Instance later = Create();

            Assert.Equal(StartupDecision.ActivatedExisting, await later.EnterAsync().WaitAsync(Unreached));
            Assert.Equal(1, owner.Requests);
            Assert.Equal(1, later.PassedForegroundRights);
            Assert.Equal(0, owner.PassedForegroundRights);
        }

        /// <summary>
        /// Starts while the owner is closing. The start must send no request and must not operate before the owner has released everything, so two
        /// instances never use the audio devices and the recovery state at the same time.
        /// </summary>
        [Fact]
        public async Task StartWaitsForClosingInstance()
        {
            Instance owner = await StartOwnerAsync();
            owner.Gate.BeginClosing();
            Task<StartupDecision> later = Create().EnterAsync();

            Assert.NotSame(later, await Task.WhenAny(later, Task.Delay(Observation)));
            Assert.Equal(0, owner.Requests);

            await owner.ReleaseAsync();
            Assert.Equal(StartupDecision.Start, await later.WaitAsync(Unreached));
        }

        /// <summary>
        /// Lets several starts wait for the same closing instance. One must take over; the others must notice the new owner and activate it at
        /// once. Prevents starts that wait for the mutex until their limit ends and then show an error although the application runs.
        /// </summary>
        [Fact]
        public async Task WaitingStartsActivateTheNewOwner()
        {
            const int starts = 5;
            Instance owner = await StartOwnerAsync();
            owner.Gate.BeginClosing();
            Instance[] waiting = [.. Enumerable.Range(0, starts).Select(_ => Create())];
            Task<StartupDecision[]> decisions = Task.WhenAll(waiting.Select(instance => instance.EnterAsync()));

            await Task.Delay(Observation);
            Assert.False(decisions.IsCompleted);
            await owner.ReleaseAsync();

            StartupDecision[] results = await decisions.WaitAsync(Unreached / 2);
            Assert.Single(results, StartupDecision.Start);
            Assert.Equal(starts - 1, results.Count(decision => decision == StartupDecision.ActivatedExisting));
            Assert.InRange(waiting.Sum(instance => instance.Requests), 1, starts - 1);
        }

        /// <summary>
        /// Lets the owner receive a request but start to close at the same moment, so it ignores the request. The start must not report success:
        /// it has to take over after the owner ended, otherwise the user would see no window at all.
        /// </summary>
        [Fact]
        public async Task StartTakesOverWhenActivatedInstanceCloses()
        {
            Instance? owner = null;
            owner = await StartOwnerAsync(() => owner!.Gate.BeginClosing());
            Task<StartupDecision> later = Create().EnterAsync();

            Assert.NotSame(later, await Task.WhenAny(later, Task.Delay(Observation)));
            Assert.Equal(1, owner.Requests);

            await owner.ReleaseAsync();
            Assert.Equal(StartupDecision.Start, await later.WaitAsync(Unreached));
        }

        /// <summary>Lets a closing instance hang. The start must end within its limit without operating beside it.</summary>
        [Fact]
        public async Task HangingClosingInstanceRefusesStart()
        {
            Instance owner = await StartOwnerAsync();
            owner.Gate.BeginClosing();

            Assert.Equal(StartupDecision.TimedOut, await Create(Reached).EnterAsync().WaitAsync(Unreached));
        }

        /// <summary>
        /// Ends the owner without a release, as in a crash, while its accepting signal stays set. The next start must operate instead of sending a
        /// request to nobody; its normal initialization then restores the outputs left by the crash.
        /// </summary>
        [Fact]
        public async Task StartReplacesCrashedInstanceDespiteItsSignal()
        {
            Instance owner = await StartOwnerAsync();
            owner.Crash();
            owner.WaitForEnd(); // Until the thread is gone it still owns the mutex, so a start at that moment correctly tries to activate it.
            Instance next = Create();

            Assert.Equal(StartupDecision.Start, await next.EnterAsync().WaitAsync(Unreached));
            Assert.Equal(0, next.PassedForegroundRights);
            Assert.Equal(StartupDecision.ActivatedExisting, await Create().EnterAsync().WaitAsync(Unreached));
        }

        /// <summary>Ends the owner at the moment it receives a request. The start that sent it must notice the end and operate itself.</summary>
        [Fact]
        public async Task StartReplacesInstanceThatCrashesDuringActivation()
        {
            Instance? owner = null;
            owner = await StartOwnerAsync(() => owner!.Crash());

            Assert.Equal(StartupDecision.Start, await Create().EnterAsync().WaitAsync(Unreached));
            Assert.Equal(1, owner.Requests);
        }

        /// <summary>
        /// Leaves an unanswered request in the event before the first instance starts. The instance must operate and receive the request once. A
        /// remainder of an ended instance must neither block a start nor be repeated.
        /// </summary>
        [Fact]
        public async Task OldRequestReachesTheNewOwnerOnce()
        {
            using var activation = new EventWaitHandle(false, EventResetMode.AutoReset, _name + ".Activation", default(NamedWaitHandleOptions));
            activation.Set();

            Instance owner = await StartOwnerAsync();
            await Task.Delay(Observation);

            Assert.Equal(1, owner.Requests);
        }

        /// <summary>
        /// Occupies the name of the mutex with an object that has ordinary access rights, as another program could do. The start must be refused,
        /// because it cannot know whether the owner of that object is an instance.
        /// </summary>
        [Fact]
        public async Task ForeignMutexRefusesStart()
        {
            using var foreign = new Mutex(false, @"Local\" + _name + ".Main");

            Assert.Equal(StartupDecision.Inaccessible, await Create().EnterAsync().WaitAsync(Unreached));
        }

        /// <summary>
        /// Occupies each name with an object of another type. The start must be refused instead of ending with an unhandled exception, so the user
        /// gets an explanation.
        /// </summary>
        /// <param name="suffix">The occupied name.</param>
        [Theory]
        [InlineData(".Main")]
        [InlineData(".Accepting")]
        [InlineData(".Activation")]
        public async Task ObjectOfAnotherTypeRefusesStart(string suffix)
        {
            using var foreign = new Semaphore(0, 1, _name + suffix, default(NamedWaitHandleOptions));

            Assert.Equal(StartupDecision.Inaccessible, await Create().EnterAsync().WaitAsync(Unreached));
        }

        /// <summary>
        /// Lets the reaction to every request fail. The owner must survive and receive the next request: an unhandled exception on a pool thread
        /// would end the application together with its audio, which was the reason to abandon the earlier implementation.
        /// </summary>
        [Fact]
        public async Task FailedReactionDoesNotEndTheOwner()
        {
            Instance owner = await StartOwnerAsync(() => throw new InvalidOperationException("The window is gone."));

            Assert.Equal(StartupDecision.ActivatedExisting, await Create().EnterAsync().WaitAsync(Unreached));
            Assert.Equal(StartupDecision.ActivatedExisting, await Create().EnterAsync().WaitAsync(Unreached));
            Assert.Equal(2, owner.Requests);
        }

        /// <summary>
        /// Starts ten processes at once. Exactly one must operate and the others must activate it, regardless of the order in which they open the
        /// objects and reach the mutex.
        /// </summary>
        [Fact]
        public async Task SimultaneousStartsOperateOnce()
        {
            const int starts = 10;
            using var ready = new Barrier(starts);
            Instance[] instances = [.. Enumerable.Range(0, starts).Select(_ => Create())];

            StartupDecision[] decisions = await Task.WhenAll(instances.Select(instance => instance.EnterAsync(ready))).WaitAsync(Unreached);

            Assert.Single(decisions, StartupDecision.Start);
            Assert.Equal(starts - 1, decisions.Count(decision => decision == StartupDecision.ActivatedExisting));
            Assert.InRange(instances[Array.IndexOf(decisions, StartupDecision.Start)].Requests, 1, starts - 1);
        }

        /// <summary>
        /// Closes and starts many times in a row. Every start must operate at once, and a request must reach the current instance only. Prevents
        /// signals and receivers of an ended instance from piling up and taking requests away.
        /// </summary>
        [Fact]
        public async Task RepeatedRestartsStayIndependent()
        {
            const int restarts = 50;
            Instance? previous = null;
            for (int restart = 0; restart < restarts; restart++)
            {
                Instance current = await StartOwnerAsync();
                current.Gate.BeginClosing();
                await current.ReleaseAsync();
                previous = current;
            }

            Instance last = await StartOwnerAsync();
            Assert.Equal(StartupDecision.ActivatedExisting, await Create().EnterAsync().WaitAsync(Unreached));
            Assert.Equal(1, last.Requests);
            Assert.Equal(0, previous!.Requests);
        }

        /// <summary>A simulated process: one thread that enters the gate, owns the mutex and ends with or without a release.</summary>
        private sealed class Instance : IDisposable
        {
            private readonly BlockingCollection<Action> _work = [];
            private readonly Thread _thread;
            private int _requests;
            private int _passedForegroundRights;

            /// <summary>Creates the process.</summary>
            /// <param name="name">The object names of the test.</param>
            /// <param name="limit">Longest wait for another instance.</param>
            /// <param name="onRequest">Additional reaction to an activation request, or null.</param>
            public Instance(string name, TimeSpan limit, Action? onRequest)
            {
                Gate = new SingleInstanceGate(name, () =>
                {
                    Interlocked.Increment(ref _requests);
                    onRequest?.Invoke();
                }, () => Interlocked.Increment(ref _passedForegroundRights), limit);

                _thread = new Thread(() =>
                {
                    foreach (Action action in _work.GetConsumingEnumerable()) action();
                }) { IsBackground = true };
                _thread.Start();
            }

            /// <summary>Gets the tested gate.</summary>
            public SingleInstanceGate Gate { get; }

            /// <summary>Gets the number of received activation requests.</summary>
            public int Requests => Volatile.Read(ref _requests);

            /// <summary>Gets how often the process passed its foreground right.</summary>
            public int PassedForegroundRights => Volatile.Read(ref _passedForegroundRights);

            /// <summary>Starts the process.</summary>
            /// <param name="ready">Synchronizes the start with other processes, or null.</param>
            /// <returns>The decision.</returns>
            public Task<StartupDecision> EnterAsync(Barrier? ready = null) => RunAsync(() =>
            {
                ready?.SignalAndWait();
                return Gate.Enter();
            });

            /// <summary>Ends the ownership in the regular way.</summary>
            /// <returns>A task that completes after the release.</returns>
            public Task ReleaseAsync() => RunAsync(() =>
            {
                Gate.Dispose();
                return true;
            });

            /// <summary>Ends the thread without a release. Windows then marks an owned mutex as abandoned.</summary>
            public void Crash() => _work.CompleteAdding();

            /// <summary>Waits until the system has noticed the end of the process, which abandons its mutex.</summary>
            public void WaitForEnd() => Assert.True(_thread.Join(Unreached));

            /// <summary>Ends the process after a test. The mutex is abandoned if the process still owned it.</summary>
            public void Dispose()
            {
                _work.CompleteAdding();
                _thread.Join(Unreached);
            }

            /// <summary>Runs a function on the thread of the process.</summary>
            /// <typeparam name="T">The result type.</typeparam>
            /// <param name="function">The function.</param>
            /// <returns>The result.</returns>
            private Task<T> RunAsync<T>(Func<T> function)
            {
                var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
                _work.Add(() =>
                {
                    try
                    {
                        result.SetResult(function());
                    }
                    catch (Exception exception)
                    {
                        result.SetException(exception);
                    }
                });
                return result.Task;
            }
        }
    }
}
