using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class AdvancedExportPage : ContentPage
{
    private readonly AdvancedExportViewModel _viewModel;

    public AdvancedExportPage(AdvancedExportViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }

    private async void OnBackClicked(object? sender, EventArgs e) =>
        await UiAnimations.NavigateAsync(this, "..", sender as VisualElement, -1);
}
