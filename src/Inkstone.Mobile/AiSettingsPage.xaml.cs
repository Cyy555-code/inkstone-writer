using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class AiSettingsPage : ContentPage
{
    private readonly AiSettingsViewModel _viewModel;

    public AiSettingsPage(AiSettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
        await _viewModel.RefreshProfileAsync();
        _viewModel.RefreshStatistics();
    }

    private async void OnProfileTapped(object? sender, TappedEventArgs e)
    {
        await UiAnimations.NavigateAsync(this, "//main/account", direction: 1);
    }

    private async void OnUpdateTapped(object? sender, TappedEventArgs e)
    {
        await UiAnimations.NavigateAsync(this, "appupdate", direction: 1);
    }

    private async void OnDeviceSyncTapped(object? sender, TappedEventArgs e)
    {
        await UiAnimations.NavigateAsync(this, "devicesync", direction: 1);
    }
}
