using Avalonia;
using System;

namespace SunriseGui;

// Application entry point. Configures and starts the Avalonia desktop app.
sealed class Program
{
    // STAThread is required by some desktop platform backends.
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    // Builds the Avalonia app: picks platform backend, fonts, logging, and the App class.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
