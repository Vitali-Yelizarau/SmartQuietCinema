using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Turns repeated, delayed and missing power notifications into numbered sleep cycles. It decides nothing about audio, so
    /// <see cref="AudioProcessingController"/> stays the only owner of the route. Thread-safe, and no member waits.
    /// </summary>
    /// <remarks>
    /// A cycle begins with a notification, or with the discovery that the computer has slept without one. It ends with the first sign that the computer runs
    /// again. Further signs change nothing, so every sleep is handled once.
    /// </remarks>
    /// <param name="power">Supplies the measured sleep time.</param>
    internal sealed class SleepCycleTracker(ISystemPowerMonitor power)
    {
        /// <summary>
        /// The shortest increase of the sleep time that counts as sleep. It must exceed the jitter of the measurement, which is one tick of the system
        /// timer (up to 16 ms), and stay below every real sleep, which takes seconds. A lower value could end a running route without reason.
        /// </summary>
        public static readonly TimeSpan MinimumSleep = TimeSpan.FromMilliseconds(500);

        private readonly Lock _lock = new();
        private TimeSpan _knownSleepTime = power.SleepTime;
        // Changed while holding _lock; the audio threads read it without the lock.
        private int _cycle;
        private bool _isAsleep;

        /// <summary>Gets the number of the last cycle, or zero before the first one, and whether the computer is still expected to sleep.</summary>
        public (int Cycle, bool IsAsleep) Current { get { lock (_lock) return (_cycle, _isAsleep); } }

        /// <summary>Gets how long the computer slept in the last finished cycle. Zero when the sleep was announced but did not happen.</summary>
        public TimeSpan LastSleep { get; private set; }

        /// <summary>Begins a cycle because the system announced a sleep. A repeated announcement belongs to the same cycle.</summary>
        public void OnSuspending() { lock (_lock) if (!_isAsleep) Begin(isAsleep: true); }

        /// <summary>Records that the system reported a resume. A resume without an announced sleep begins a cycle of its own if the computer has slept.</summary>
        /// <returns>Whether that was new. False for a repeated notification.</returns>
        public bool OnResumed()
        {
            lock (_lock)
            {
                if (DetectSleep()) return true;
                if (!_isAsleep) return false;
                (_isAsleep, LastSleep) = (false, TimeSpan.Zero);
                return true;
            }
        }

        /// <summary>Looks for a sleep that no notification has reported yet.</summary>
        /// <returns>Whether the computer has slept since the last look. The cycle is over then, because this code is running.</returns>
        public bool DetectSleep()
        {
            lock (_lock)
            {
                TimeSpan sleepTime = power.SleepTime, slept = sleepTime - _knownSleepTime;
                if (slept < MinimumSleep) return false;
                (_knownSleepTime, LastSleep) = (sleepTime, slept);
                if (_isAsleep) _isAsleep = false; // The announced sleep; its resume notification is still on the way.
                else Begin(isAsleep: false);
                return true;
            }
        }

        /// <summary>Ends a cycle whose resume was never reported.</summary>
        /// <param name="cycle">The cycle that the caller has waited for.</param>
        /// <returns>Whether that cycle was still open.</returns>
        public bool AssumeResumed(int cycle)
        {
            lock (_lock) return _cycle == cycle && _isAsleep && OnResumed();
        }

        /// <summary>
        /// Creates the check that an audio route uses to recognize that its buffers are obsolete: a newer cycle has begun, or the computer has slept and
        /// nobody has noticed it yet.
        /// </summary>
        /// <param name="cycle">The cycle after which the route is opened.</param>
        /// <returns>A check that takes no lock and allocates nothing.</returns>
        public Func<bool> CreateGuard(int cycle)
        {
            TimeSpan opened = power.SleepTime;
            return () => Volatile.Read(ref _cycle) != cycle || power.SleepTime - opened >= MinimumSleep;
        }

        /// <summary>Begins a cycle, which makes every route of the time before it obsolete. The caller holds the lock.</summary>
        /// <param name="isAsleep">Whether the sleep is still ahead.</param>
        private void Begin(bool isAsleep)
        {
            _isAsleep = isAsleep;
            Volatile.Write(ref _cycle, _cycle + 1);
        }
    }
}
