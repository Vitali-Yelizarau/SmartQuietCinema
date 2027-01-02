using System.ComponentModel;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>
    /// The content and the decisions of the dialog that lists the applications without their original output. It does not depend on a UI framework. The user opens
    /// it; it never appears by itself.
    /// </summary>
    /// <remarks>
    /// Closing it keeps every entry. The dialog disappears when nothing waits anymore and when processing starts or stops. Must be created and used on one thread
    /// with a synchronization context, normally the UI thread.
    /// </remarks>
    public sealed class ApplicationRecoveryPrompt : INotifyPropertyChanged, IDisposable
    {
        private readonly AudioProcessingController _controller;
        private readonly ApplicationProcessing _applications;
        private readonly LocalizationService _localization;
        private readonly AudioProcessingState _state;
        private readonly SynchronizationContext _context = SynchronizationContext.Current ?? throw new InvalidOperationException("The prompt needs the synchronization context of the UI thread.");
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _isBusy;
        // The application whose entry is removed when the user confirms the visible question.
        private PendingApplicationRestoration? _questioned;

        /// <summary>Creates the prompt.</summary>
        /// <param name="controller">Tells when processing starts.</param>
        /// <param name="applications">Owns the waiting restorations.</param>
        /// <param name="localization">The selected language.</param>
        public ApplicationRecoveryPrompt(AudioProcessingController controller, ApplicationProcessing applications, LocalizationService localization)
        {
            (_controller, _applications, _localization) = (controller, applications, localization);
            _state = controller.Status.State;
            _controller.StatusChanged += OnChanged;
            _applications.Changed += OnChanged;
            _localization.PropertyChanged += OnLanguageChanged;
            Refresh();
        }

        /// <summary>Occurs when the content changed. The whole content should be read again.</summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Gets the task that completes when the dialog should disappear.</summary>
        public Task Completion => _completion.Task;

        /// <summary>Gets the waiting applications.</summary>
        public IReadOnlyList<PendingApplicationRestoration> Pending { get; private set; } = [];

        /// <summary>Gets whether an order can be given.</summary>
        public bool CanAct => !_isBusy && _questioned is null && !Completion.IsCompleted;

        /// <summary>Gets whether another attempt can restore at least one application without a decision. If not, the dialog does not offer it.</summary>
        public bool CanRetry => Pending.Any(pending => pending.CanRetry);

        /// <summary>Gets the question before an entry is removed, or null.</summary>
        public string? ForgetQuestion => _questioned is null ? null : ApplicationMessages.Format(_localization, nameof(AppResources.RecoveryForgetQuestion), _questioned.DisplayName);

        /// <summary>Describes a waiting application.</summary>
        /// <param name="pending">The application.</param>
        /// <returns>The original output, the present one if it is known, and the reason, in separate lines.</returns>
        public string GetDetails(PendingApplicationRestoration pending)
        {
            List<string> lines = [ApplicationMessages.GetOriginal(pending, _localization)];
            if (pending.Current is { IsConfirmed: true, FollowsDefault: true }) lines.Add(ApplicationMessages.Format(_localization, nameof(AppResources.RecoveryCurrent), _localization[nameof(AppResources.ApplicationsDefaultOutput)]));
            lines.Add(ApplicationMessages.GetReason(pending, _localization));
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>Tries everything again that needs no decision.</summary>
        /// <returns>A task that completes after the attempt.</returns>
        public Task RetryAsync() => RunAsync(_applications.RetryRestorationsAsync);

        /// <summary>Restores one application, because the user has read why it needs a decision.</summary>
        /// <param name="pending">The application.</param>
        /// <returns>A task that completes after the attempt.</returns>
        public Task RestoreAsync(PendingApplicationRestoration pending) => pending.CanRestoreAfterReview ? RunAsync(() => _applications.RestoreReviewedAsync(pending.Application)) : Task.CompletedTask;

        /// <summary>Asks whether an entry should be removed. Nothing changes yet.</summary>
        /// <param name="pending">The application.</param>
        public void AskToForget(PendingApplicationRestoration pending) => Question(CanAct ? pending : _questioned);

        /// <summary>Removes the entry of the question. No setting of Windows changes.</summary>
        /// <returns>A task that completes when it is removed.</returns>
        public async Task ForgetAsync()
        {
            if (_questioned is not PendingApplicationRestoration pending) return;
            _questioned = null;
            await RunAsync(() => _applications.AbandonAsync(pending.Application));
        }

        /// <summary>Withdraws the question and keeps the entry.</summary>
        public void Keep() => Question(null);

        /// <summary>Closes the dialog. Every entry stays.</summary>
        public void Close() => Complete();

        /// <summary>Stops observing the situation.</summary>
        public void Dispose()
        {
            _controller.StatusChanged -= OnChanged;
            _applications.Changed -= OnChanged;
            _localization.PropertyChanged -= OnLanguageChanged;
        }

        /// <summary>Shows or withdraws the question.</summary>
        /// <param name="pending">The application, or null.</param>
        private void Question(PendingApplicationRestoration? pending)
        {
            _questioned = pending;
            RaiseChanged();
        }

        /// <summary>Runs one order and refuses others meanwhile.</summary>
        /// <param name="action">The order.</param>
        /// <returns>A task that completes when the result is displayed.</returns>
        private async Task RunAsync(Func<Task> action)
        {
            if (!CanAct) return;
            _isBusy = true;
            RaiseChanged();
            try { await action(); }
            finally
            {
                _isBusy = false;
                Refresh();
            }
        }

        /// <summary>Passes a change to the UI thread. Called on a background thread.</summary>
        private void OnChanged() => _context.Post(_ => Refresh(), null);

        /// <summary>Shows the content in the new language.</summary>
        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => RaiseChanged();

        /// <summary>Reads the waiting applications, and ends the prompt when nothing is left to decide.</summary>
        private void Refresh()
        {
            Pending = _applications.Status.Pending;
            if (_questioned is not null && !Pending.Any(pending => pending.Application == _questioned.Application)) _questioned = null;
            if (Pending.Count == 0 || _controller.Status.State != _state) Complete();
            else RaiseChanged();
        }

        /// <summary>Ends the prompt once.</summary>
        private void Complete()
        {
            if (_completion.TrySetResult()) RaiseChanged();
        }

        /// <summary>Announces that the content changed.</summary>
        private void RaiseChanged() => PropertyChanged?.Invoke(this, new(string.Empty));
    }
}
