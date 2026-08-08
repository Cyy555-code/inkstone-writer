using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class WorkspaceToolsPage : ContentPage
{
    private readonly WorkspaceToolsViewModel _viewModel;

    public WorkspaceToolsPage(WorkspaceToolsViewModel viewModel)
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
        await UiAnimations.NavigateAsync(this, "//main/write", sender as VisualElement, -1);
    }
}
