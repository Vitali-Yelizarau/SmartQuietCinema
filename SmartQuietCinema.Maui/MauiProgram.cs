#if WINDOWS
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Platform.Windows.Devices;
using SmartQuietCinema.Maui.ViewModels;
using SmartQuietCinema.Platform.Windows.Capture;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Platform.Windows.Routing;
#endif

using Microsoft.Extensions.Logging;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Maui
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();

            // Register the application localization service.
            builder.Services.AddSingleton<LocalizationService>();


#if WINDOWS
            // Register the Windows-specific audio output device provider.
            builder.Services.AddSingleton<IAudioOutputDeviceProvider, WindowsAudioDeviceEnumerator>();

            // Register the production audio route and the controller behind the processing toggle.
            builder.Services.AddSingleton<IAudioRouteSessionFactory, WindowsAudioRouteSessionFactory>();
            builder.Services.AddSingleton<IDefaultRenderEndpoints, WindowsDefaultRenderEndpoints>();
            builder.Services.AddSingleton<IRoutingRecoveryStore, WindowsRoutingRecoveryStore>();
            builder.Services.AddSingleton<AudioProcessingController>();

            // Register the main page ViewModel. The window shutdown handler must reach the instance that owns the audio sessions.
            builder.Services.AddSingleton<MainPageViewModel>();

            // Register the main application page.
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
