using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Substratal.Hub.Views;

/// <summary>Helpers shared by the pages that live inside the shell.</summary>
public static class PageExtensions
{
    /// <summary>The shell hosting this page, for opening other screens (drill-ins, wizards).</summary>
    public static ShellPage? Shell(this DependencyObject element)
    {
        for (var node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is ShellPage shell) return shell;
        return null;
    }
}
