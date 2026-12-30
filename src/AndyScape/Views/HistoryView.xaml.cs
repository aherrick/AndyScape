using AndyScape.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace AndyScape.Views;

/// <summary>The photos that were on the desktop lately, to bring one back or to see what it was.</summary>
public sealed partial class HistoryView : UserControl
{
    public HistoryView(HistoryViewModel history)
    {
        History = history;
        InitializeComponent();
    }

    public HistoryViewModel History { get; }
}
