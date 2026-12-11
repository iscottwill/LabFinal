using System;
using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using SunriseGui.ViewModels;

namespace SunriseGui;

// Resolves a View for a given ViewModel by naming convention (FooViewModel -> FooView).
// Used by Avalonia's data-template system; keeps view lookup automatic in MVVM.
[RequiresUnreferencedCode(
    "Default implementation of ViewLocator involves reflection which may be trimmed away.",
    Url = "https://docs.avaloniaui.net/docs/concepts/view-locator")]
public class ViewLocator : IDataTemplate
{
    // Create the View control instance that corresponds to the ViewModel instance.
    public Control? Build(object? param)
    {
        if (param is null)
            return null;

        var name = param.GetType().FullName!.Replace("ViewModel", "View", StringComparison.Ordinal);
        var type = Type.GetType(name);

        if (type != null)
        {
            return (Control)Activator.CreateInstance(type)!;
        }

        return new TextBlock { Text = "Not Found: " + name };
    }

    // This locator handles any object that derives from ViewModelBase.
    public bool Match(object? data)
    {
        return data is ViewModelBase;
    }
}
