using Microsoft.UI.Xaml;

namespace AndyScape.Views;

/// <summary>For tooltips that say in full what there's no room for. Without a need, there's none in the way.</summary>
public static class FullText
{
    public static string? IfCut(string text, bool isCut) => isCut ? text : null;

    public static string? IfHidden(string text, Visibility label) => label == Visibility.Collapsed ? text : null;
}
