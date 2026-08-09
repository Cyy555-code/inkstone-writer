using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class DeviceSyncPage : ContentPage
{
    private readonly DeviceSyncViewModel _viewModel;

    public DeviceSyncPage(DeviceSyncViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }

    private async void OnBackClicked(object? sender, EventArgs e)
    {
        await UiAnimations.NavigateAsync(this, "..", sender as VisualElement, -1);
    }
}
