using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class ReviewSettingsPage : ContentPage
{
    private readonly ReviewSettingsViewModel _viewModel;

    public ReviewSettingsPage(ReviewSettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }

    private async void OnBackClicked(object? sender, EventArgs e)
    {
        await UiAnimations.NavigateAsync(this, "..", sender as VisualElement, -1);
    }
}
