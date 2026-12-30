using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AndyScape.Views;

/// <summary>A drop-down that leaves the mouse wheel to the page. In Windows' own, a turn changes what was just chosen.</summary>
public sealed partial class DropDown : ComboBox
{
    public DropDown() => Style = (Style)Application.Current.Resources["DefaultComboBoxStyle"];

    protected override void OnPointerWheelChanged(PointerRoutedEventArgs e)
    {
    }
}
