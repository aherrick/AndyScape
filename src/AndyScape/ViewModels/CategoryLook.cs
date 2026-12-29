using AndyScape.Models;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace AndyScape.ViewModels;

/// <summary>What each category is called, and its picture, drawn in a 20 by 20 box. The user's own all get the same one.</summary>
public static class CategoryLook
{
    public static (string Name, Geometry Icon) For(string category)
    {
        var (name, icon) = category switch
        {
            PhotoCategory.Space => ("Space", "M5.4,10 A4.6,4.6 0 1 1 14.6,10 A4.6,4.6 0 1 1 5.4,10 M6,12.3 C3.2,14 1.4,15.6 2,16.6 C2.8,18 8,16 12.6,13 C17,10.1 19.6,6.4 18.6,4.6 C18,3.6 15.6,4.2 13.2,5.5 M3.5,2.5 V5.5 M2,4 H5"),
            PhotoCategory.Mountains => ("Mountains", "M2,16 L8.2,5 L11.2,10.2 L13,7.6 L18,16 Z"),
            PhotoCategory.Water => ("Water", string.Concat(new[] { 6, 10, 14 }.Select(y => FormattableString.Invariant($"M2,{y} C3.3,{y - 1.3} 4.7,{y - 1.3} 6,{y} C7.3,{y + 1.3} 8.7,{y + 1.3} 10,{y} C11.3,{y - 1.3} 12.7,{y - 1.3} 14,{y} C15.3,{y + 1.3} 16.7,{y + 1.3} 18,{y} ")))),
            PhotoCategory.Cities => ("Cities", "M3,17 V5 H10 V17 M10,9 H17 V17 M1.5,17 H18.5 M5.5,8 H7.5 M5.5,11 H7.5 M5.5,14 H7.5 M12.5,12 H14.5 M12.5,14.6 H14.5"),
            PhotoCategory.Nature => ("Nature", "M10,2.5 L14,8 H12.4 L16,13.5 H4 L7.6,8 H6 Z M10,13.5 V17.5"),
            PhotoCategory.Tropical => ("Tropical", "M9.6,8 C10.6,11 10.6,14 9.4,17.5 M9.6,8 C7.5,5 4.5,4.8 2.5,6.8 M9.6,8 C6.8,7.8 4.8,9.4 4.4,12 M9.6,8 C9.6,5 12,3 15,3.6 M9.6,8 C12.4,6.4 15.6,7.2 17,10 M9.6,8 C12,8.6 13.4,10.6 13.2,13 M5.5,17.5 H14.5"),
            PhotoCategory.Earth => ("Earth", "M2.5,10 A7.5,7.5 0 1 1 17.5,10 A7.5,7.5 0 1 1 2.5,10 M10,2.5 C6.2,6.5 6.2,13.5 10,17.5 C13.8,13.5 13.8,6.5 10,2.5 M3.3,7.5 H16.7 M3.3,12.5 H16.7"),
            PhotoCategory.NightSky => ("Night sky", "M16.5,12.4 A7,7 0 1 1 8.2,3.2 A5.6,5.6 0 0 0 16.5,12.4 Z M14.5,3 V6.6 M12.7,4.8 H16.3"),
            _ => (category, "M2.5,4 H17.5 V16 H2.5 Z M2.5,13.4 L7,8.8 L11,12.8 L13.3,10.6 L17.5,14.6 M12.6,7.3 A1.1,1.1 0 1 1 14.8,7.3 A1.1,1.1 0 1 1 12.6,7.3"),
        };
        return (name, (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), icon));
    }
}
