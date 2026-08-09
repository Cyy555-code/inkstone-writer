using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class ReviewPage : ContentView, IPrimarySectionView
{
    private readonly ReviewViewModel _viewModel;

    public ReviewPage(ReviewViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public string Route => "review";
    public View SwipeSurface => PrimarySwipeSurface;
    public Task ActivateAsync() => _viewModel.RefreshAsync();
    public void Deactivate() { }
    public bool HandleBack() => false;

    private async void OnReviewSettingsClicked(object? sender, EventArgs e)
    {
        await UiAnimations.NavigateAsync(this, "reviewrules", sender as VisualElement, 1);
    }

}
