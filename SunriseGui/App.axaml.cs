using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SunriseGui.ViewModels;
using SunriseGui.Views;

namespace SunriseGui;

// Avalonia Application class: loads XAML resources and wires up the main window.
public partial class App : Application
{
    public override void Initialize()
    {
        // Load App.axaml (styles, themes, resources).
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // For desktop lifetime, create the main window and assign its ViewModel.
        // This is the MVVM hookup: View (MainWindow) gets its DataContext (MainViewModel).
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainViewModel(),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
