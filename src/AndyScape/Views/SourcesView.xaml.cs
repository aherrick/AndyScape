using AndyScape.Models;
using AndyScape.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AndyScape.Views;

/// <summary>Where the photos in each category come from. For those who want to know, so it's one step away from the main page.</summary>
public sealed partial class SourcesView : UserControl
{
    private ContentDialog? _dialog;

    public SourcesView(SourcesViewModel sources)
    {
        Sources = sources;
        InitializeComponent();
    }

    public SourcesViewModel Sources { get; }

    /// <summary>To be called when the page goes away. Its dialog would stay otherwise.</summary>
    public void Close()
    {
        _dialog?.Hide();
        Sources.Close();
    }

    /// <summary>What to show under a photo's title. Feeds rarely say whom to credit.</summary>
    public static string Detail(string? credit, string? description) => credit ?? description ?? "";

    private async void OnAddSource(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is SourceGroup group)
        {
            await ShowAsync(new AddSourceDialog(group));
        }
    }

    private async void OnAddCategory(object sender, RoutedEventArgs e) => await ShowAsync(new AddSourceDialog(Sources));

    private void OnOpenLog(object sender, RoutedEventArgs e) => Work.OpenLog();

    private async void OnShowPhotos(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not SourceRow row || Sources.Groups.FirstOrDefault(g => g.Category == row.Source.Category) is not { } group)
        {
            return;
        }

        var list = new ListView
        {
            ItemsSource = await group.PhotosAsync(row),
            ItemTemplate = (DataTemplate)Resources["PhotoTemplate"],
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
        };
        list.ItemClick += (_, click) => Work.OpenPage((click.ClickedItem as Photo)?.PageUrl);
        await ShowAsync(new ContentDialog
        {
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = $"Photos from {row.Name}",
            Content = list,
            CloseButtonText = "Close",
        });
    }

    private async Task ShowAsync(ContentDialog dialog)
    {
        _dialog = dialog;
        dialog.XamlRoot = XamlRoot;
        await dialog.ShowAsync();
        _dialog = null;
    }
}
