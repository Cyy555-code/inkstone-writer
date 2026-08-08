using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class LocalProfilePage : ContentPage
{
    private readonly LocalProfileViewModel _viewModel;
    private bool _hasRevealed;
    private bool _isPreparing;

    public LocalProfilePage(LocalProfileViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_isPreparing) return;

        _isPreparing = true;
        try
        {
            await _viewModel.InitializeAsync();
            if (_hasRevealed || Window is null || Handler is null) return;

            _hasRevealed = true;
            UiAnimations.Reveal(ProfileContent, 8, 280);
        }
        finally
        {
            _isPreparing = false;
        }
    }
}
