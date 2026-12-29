using AndyScape.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AndyScape.Views;

/// <summary>
/// Asks what to add to a category, or for a new category and its first source. The source is tried out before the dialog
/// closes, so what's added works.
/// </summary>
public sealed partial class AddSourceDialog : ContentDialog
{
    private readonly SourceGroup? _group;
    private readonly SourcesViewModel? _sources;
    private CancellationTokenSource? _check;

    public AddSourceDialog(SourceGroup group)
        : this($"Add a source for {group.Name}") => _group = group;

    public AddSourceDialog(SourcesViewModel sources)
        : this("Add a category")
    {
        _sources = sources;
        Category.Visibility = Visibility.Visible;
        Types.Header = "First source";
    }

    private AddSourceDialog(string title)
    {
        InitializeComponent();
        Title = title;
        Types.ItemsSource = SourceType.All.Select(t => t.Name).ToArray();
        Types.SelectedIndex = 0;
    }

    private SourceType Type => SourceType.All[Types.SelectedIndex];

    private void OnTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        Query.Header = Type.Asks;
        Query.PlaceholderText = Type.Example;
        Hint.Text = Type.Hint;
        Refresh();
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e) => Refresh();

    /// <summary>Sees whether everything is filled in. Whatever the last answer was, it's out of date.</summary>
    private void Refresh()
    {
        var isTaken = _sources?.IsTaken(Category.Text) ?? false;
        var isNamed = _sources is null || !string.IsNullOrWhiteSpace(Category.Text);
        IsPrimaryButtonEnabled = isNamed && !isTaken && !string.IsNullOrWhiteSpace(Query.Text);
        Answer.Text = isTaken ? "There’s already a category with this name." : "";
    }

    private async void OnAdd(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // Stays open until the source has shown that it works.
        args.Cancel = true;
        using var check = _check = new CancellationTokenSource();
        Show(isChecking: true, "Trying it out…");
        string? problem;
        try
        {
            problem = await (_group is null ? _sources!.AddAsync(Category.Text, Type.Kind, Query.Text, check.Token) : _group.AddAsync(Type.Kind, Query.Text, check.Token));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _check = null;
        }

        Show(isChecking: false, problem ?? "");
        if (problem is null)
        {
            Hide();
            return;
        }

        // Back to where it can be put right.
        Query.Focus(FocusState.Programmatic);
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args) => _check?.Cancel();

    private void Show(bool isChecking, string answer)
    {
        Category.IsEnabled = Types.IsEnabled = Query.IsEnabled = IsPrimaryButtonEnabled = !isChecking;
        Checking.IsActive = isChecking;
        Checking.Visibility = isChecking ? Visibility.Visible : Visibility.Collapsed;
        Answer.Text = answer;
    }
}
