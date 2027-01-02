#if WINDOWS
using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Platform.Windows.Applications;
using SmartQuietCinema.Platform.Windows.Devices;
using SmartQuietCinema.Maui.ViewModels;
using SmartQuietCinema.Platform.Windows.Capture;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Diagnostics;
using SmartQuietCinema.Platform.Windows.Elevation;
using SmartQuietCinema.Platform.Windows.Maintenance;
using SmartQuietCinema.Platform.Windows.Power;
using SmartQuietCinema.Platform.Windows.Routing;
using Microsoft.Maui.LifecycleEvents;
#endif

using System.Globalization;
using Microsoft.Extensions.Logging;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Maui
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
#if !WINDOWS
            // Read the system interface language before anything can change the culture of the application.
            CultureInfo systemCulture = CultureInfo.CurrentUICulture;
#endif

            var builder = MauiApp.CreateBuilder();

#if !WINDOWS
            // Register the application localization service and the store of the language selected by the user.
            builder.Services.AddSingleton<ILanguagePreferenceStore, LanguagePreferenceStore>();
            builder.Services.AddSingleton(services => new LocalizationService(systemCulture, services.GetRequiredService<ILanguagePreferenceStore>()));
#endif

#if WINDOWS
            // Register what the entry point has created before the user interface: the language, the log, and the knowledge about the previous run.
            WinUI.ApplicationRun run = WinUI.Program.CurrentRun;
            builder.Services.AddSingleton(run);
            builder.Services.AddSingleton(run.Localization);
            builder.Services.AddSingleton(run.Log);
            builder.Services.AddSingleton(new SessionRecovery(run.Previous));

            // Register the access to the folder of the log for an explicit request of the user. No control uses it yet.
            builder.Services.AddSingleton(WindowsDiagnosticLogFolder.Create(run.Log));

            // Register the Windows-specific audio output device provider.
            builder.Services.AddSingleton<IAudioOutputDeviceProvider, WindowsAudioDeviceEnumerator>();

            // Register the correction intensity shared by the slider and the audio route, and the store of the selected value.
            builder.Services.AddSingleton<CorrectionIntensity>();
            builder.Services.AddSingleton<ICorrectionIntensityStore, CorrectionIntensityStore>();
            builder.Services.AddSingleton(services => new CorrectionIntensitySettings(services.GetRequiredService<CorrectionIntensity>(), services.GetRequiredService<ICorrectionIntensityStore>(), TimeProvider.System, services.GetRequiredService<IDiagnosticLog>()));

            // Register the notifications about sleep and resume, and the check whether a user can answer a question afterwards.
            builder.Services.AddSingleton<ISystemPowerMonitor, WindowsPowerMonitor>();
            builder.Services.AddSingleton<WindowsUserPresence>();
            builder.Services.AddSingleton<IUserPresence>(services => services.GetRequiredService<WindowsUserPresence>());
            builder.Services.AddSingleton<ResumeCoordinator>();

            // Register the production audio route and the controller behind the processing toggle.
            builder.Services.AddSingleton<IAudioRouteSessionFactory, WindowsAudioRouteSessionFactory>();
            builder.Services.AddSingleton<IDefaultRenderEndpoints, WindowsDefaultRenderEndpoints>();
            builder.Services.AddSingleton<IRoutingRecoveryStore, WindowsRoutingRecoveryStore>();
            builder.Services.AddSingleton<IAudioEndpointMonitor, WindowsAudioEndpointMonitor>();
            builder.Services.AddSingleton(TimeProvider.System);
            // Register the routing of single applications. Its recovery store is a separate file, so it is not registered as a second IRoutingRecoveryStore.
            builder.Services.AddSingleton<IAudioApplicationSource>(services => WindowsAudioApplications.Create(services.GetRequiredService<IDefaultRenderEndpoints>(), services.GetRequiredService<IDiagnosticLog>()));
            builder.Services.AddSingleton<IAudioSessionMonitor, WindowsAudioSessionMonitor>();
            builder.Services.AddSingleton<IFullscreenState, WindowsFullscreenState>();
            builder.Services.AddSingleton(services => new ApplicationRoutingPorts(services.GetRequiredService<IAudioApplicationSource>(), WindowsRoutingRecoveryStore.ForApplications(), services.GetRequiredService<IAudioSessionMonitor>(), services.GetRequiredService<IFullscreenState>()));
            builder.Services.AddSingleton<AudioProcessingController>();
            builder.Services.AddSingleton<ApplicationCoordinator>();

            // Register the management of VB-CABLE. One instance, because it prevents two operations at the same time. Nothing is changed without a click of the user.
            builder.Services.AddSingleton(services => WindowsVbCableManagement.Create(services.GetRequiredService<AudioProcessingController>(), TimeProvider.System, services.GetRequiredService<IDiagnosticLog>()));
            builder.Services.AddSingleton(services => new VbCableCoordinator(services.GetRequiredService<VbCableManager>(), new WindowsVbCablePackageSource(), new WindowsTools(), services.GetRequiredService<ApplicationCoordinator>(), uri => Launcher.Default.OpenAsync(uri), services.GetRequiredService<LocalizationService>(), TimeProvider.System, services.GetRequiredService<IDiagnosticLog>()));

            // Register the decision whether the application may close, and forward the end and the lock of the Windows session.
            builder.Services.AddSingleton<ExitCoordinator>();
            builder.ConfigureLifecycleEvents(events => events.AddWindows(windows => windows.OnPlatformMessage((_, message) => (Application.Current as App)?.OnPlatformMessage(message))));

            // Register the visibility of the diagnostic controls. The command line decides how it starts.
            builder.Services.AddSingleton(new DiagnosticMode(WinUI.Program.Options.IsDiagnosticMode, run.Log));

            // Register the main page ViewModel. The window shutdown handler must reach the instance that owns the audio sessions.
            builder.Services.AddSingleton<MainPageViewModel>();

            // Register the main application page and the appearance of its device selection.
            WinUI.PickerPlaceholder.Register();
            builder.Services.AddTransient<MainPage>();

            // Register the Windows audio capture session factory.
            builder.Services.AddSingleton<IAudioCaptureSessionFactory, WindowsAudioCaptureSessionFactory>();
        
#endif

            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

        #if DEBUG
    		builder.Logging.AddDebug();
        #endif

            return builder.Build();
        }
    }
}
