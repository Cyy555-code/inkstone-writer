using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class ReviewPage : ContentPage
{
    private readonly ReviewViewModel _viewModel;

    public ReviewPage(ReviewViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.RefreshAsync();
    }

    private async void OnReviewSettingsClicked(object? sender, EventArgs e)
    {
        await UiAnimations.NavigateAsync(this, "reviewrules", sender as VisualElement, 1);
    }
}
