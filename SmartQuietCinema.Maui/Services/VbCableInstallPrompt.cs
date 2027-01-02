using System.ComponentModel;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Maui.Resources.Localization;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>
    /// The content and the decision of the dialog before the installation of VB-CABLE. It names the manufacturer and the conditions, and finds the package that the
    /// user has downloaded. The application never downloads it, and it does not contain it. It does not depend on a UI framework.
    /// </summary>
    /// <remarks>Must be created and used on the UI thread.</remarks>
    /// <param name="source">Finds the package.</param>
    /// <param name="localization">The selected language.</param>
    public sealed class VbCableInstallPrompt(IVbCablePackageSource source, LocalizationService localization) : INotifyPropertyChanged
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _isSearching;
        private bool _hasSearched;

        /// <summary>Occurs when the content changed. The whole content should be read again.</summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Gets the task that completes when the dialog should disappear.</summary>
        public Task Completion => _completion.Task;

        /// <summary>Gets the verified package, or null while none was found.</summary>
        public VbCablePackageFile? Package { get; private set; }

        /// <summary>Gets the package that the user has agreed to install, or null.</summary>
        public VbCablePackageFile? Accepted { get; private set; }

        /// <summary>Gets what VB-CABLE is, who makes it, and under which conditions.</summary>
        public string Introduction => localization[nameof(AppResources.VbCableInstallIntroduction)];

        /// <summary>Gets what the user has to do or what happens next.</summary>
        public string Instruction => localization[Package is not null ? nameof(AppResources.VbCableInstallFound) : _hasSearched ? nameof(AppResources.VbCableInstallDownload) : nameof(AppResources.VbCableCheckingTitle)];

        /// <summary>Gets the caption of the main button: the installation, or the page with the download.</summary>
        public string Caption => localization[Package is not null ? nameof(AppResources.VbCableInstall) : nameof(AppResources.VbCableOpenPage)];

        /// <summary>Looks for the package. Repeated calls during a search have no effect.</summary>
        /// <returns>A task that completes after the search.</returns>
        public async Task SearchAsync()
        {
            if (_isSearching || Package is not null || Completion.IsCompleted) return;
            _isSearching = true;
            try { Package = await Task.Run(() => source.Find(CancellationToken.None)); }
            finally { (_isSearching, _hasSearched) = (false, true); }
            PropertyChanged?.Invoke(this, new(null));
        }

        /// <summary>Agrees to the installation of the verified package.</summary>
        public void Accept()
        {
            if (Package is null || Completion.IsCompleted) return;
            Accepted = Package;
            _completion.TrySetResult();
            PropertyChanged?.Invoke(this, new(null));
        }

        /// <summary>Closes the dialog without an installation.</summary>
        public void Cancel()
        {
            if (!_completion.TrySetResult()) return;
            PropertyChanged?.Invoke(this, new(null));
        }
    }
}
