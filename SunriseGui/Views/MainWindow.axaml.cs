using Avalonia.Controls;

namespace SunriseGui.Views;

// Code-behind for the main window. Kept minimal in MVVM: logic lives in the ViewModel.
// InitializeComponent() loads the matching XAML layout/bindings.
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }
}
