using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class AppUpdatePage : ContentPage
{
    private readonly AppUpdateViewModel _viewModel;
    private Window? _observedWindow;

    public AppUpdatePage(AppUpdateViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ObserveWindowResume();
        await _viewModel.InitializeAsync();
        await _viewModel.ResumePendingInstallAsync();
    }

    protected override void OnDisappearing()
    {
        StopObservingWindowResume();
        base.OnDisappearing();
    }

    private void ObserveWindowResume()
    {
        if (ReferenceEquals(_observedWindow, Window)) return;
        StopObservingWindowResume();
        _observedWindow = Window;
        if (_observedWindow is not null) _observedWindow.Resumed += OnWindowResumed;
    }

    private void StopObservingWindowResume()
    {
        if (_observedWindow is not null) _observedWindow.Resumed -= OnWindowResumed;
        _observedWindow = null;
    }

    private async void OnWindowResumed(object? sender, EventArgs e) =>
        await _viewModel.ResumePendingInstallAsync();

    private async void OnBackClicked(object? sender, EventArgs e) =>
        await UiAnimations.NavigateAsync(this, "..", sender as VisualElement, -1);
}
