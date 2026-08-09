using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class AiTasksPage : ContentPage
{
    private readonly AiTaskCenterViewModel _viewModel;

    public AiTasksPage(AiTaskCenterViewModel viewModel)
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
