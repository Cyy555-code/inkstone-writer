using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class UserProfilePage : ContentPage
{
    private readonly UserProfileViewModel _viewModel;

    public UserProfilePage(UserProfileViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!await UiAnimations.WaitForNavigationSettledAsync(this)) return;
        await _viewModel.LoadAsync();
    }

    private async void OnBackClicked(object? sender, EventArgs e)
    {
        await UiAnimations.NavigateAsync(this, "//main/settings", sender as VisualElement, -1);
    }

    protected override bool OnBackButtonPressed() =>
        UiAnimations.HandleMainRootBack(this, "account") || base.OnBackButtonPressed();
}
