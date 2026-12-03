using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class ManuscriptImportPage : ContentPage
{
    private readonly ManuscriptImportViewModel _viewModel;

    public ManuscriptImportPage(ManuscriptImportViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!await UiAnimations.WaitForNavigationSettledAsync(this)) return;
        await _viewModel.InitializeAsync();
    }

    private async void OnBackClicked(object? sender, EventArgs e) =>
        await UiAnimations.NavigateAsync(this, "..", sender as VisualElement, -1);
}
