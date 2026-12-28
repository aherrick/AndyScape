using AndyScape.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AndyScape.Views;

/// <summary>Asks what to add to a category. The source is tried out before the dialog closes, so what's added works.</summary>
public sealed partial class AddSourceDialog : ContentDialog
{
    private readonly SourceGroup _group;
    private CancellationTokenSource? _check;

    public AddSourceDialog(SourceGroup group)
    {
        _group = group;
        InitializeComponent();
        Title = $"Add a source for {group.Name}";
        Types.ItemsSource = SourceType.All.Select(t => t.Name).ToArray();
        Types.SelectedIndex = 0;
    }

    private SourceType Type => SourceType.All[Types.SelectedIndex];

    private void OnTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        Query.Header = Type.Asks;
        Query.PlaceholderText = Type.Example;
        Hint.Text = Type.Hint;
        Answer.Text = "";
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(Query.Text);
        Answer.Text = "";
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
            problem = await _group.AddAsync(Type.Kind, Query.Text, check.Token);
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
        Types.IsEnabled = Query.IsEnabled = IsPrimaryButtonEnabled = !isChecking;
        Checking.IsActive = isChecking;
        Checking.Visibility = isChecking ? Visibility.Visible : Visibility.Collapsed;
        Answer.Text = answer;
    }
}
