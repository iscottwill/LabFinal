using CommunityToolkit.Mvvm.ComponentModel;

namespace SunriseGui.ViewModels;

// Base class for all ViewModels. Inheriting ObservableObject (from CommunityToolkit.Mvvm)
// provides INotifyPropertyChanged implementation so the UI updates when properties change.
// This is a core MVVM building block: Views bind to properties on ViewModels.
public abstract class ViewModelBase : ObservableObject
{
}
