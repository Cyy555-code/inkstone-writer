using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class PlanningPage : ContentPage
{
    private readonly PlanningViewModel _viewModel;

    public PlanningPage(PlanningViewModel viewModel)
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
