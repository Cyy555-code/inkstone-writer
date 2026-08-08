using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile.Services;

public sealed class MobileAutoReviewService(
    IAiConfigStore configStore,
    ReviewViewModel reviewViewModel) : IDisposable
{
    private IDispatcherTimer? _timer;
    private bool _running;

    public async Task StartAsync()
    {
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_timer is not null) return;
            var dispatcher = Application.Current?.Dispatcher
                ?? throw new InvalidOperationException("应用调度器尚未就绪。");
            _timer = dispatcher.CreateTimer();
            _timer.Tick += OnTick;
        });
        await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        var config = await configStore.LoadAsync();
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_timer is null) return;
            _timer.Stop();
            if (!config.AutoReviewEnabled || !config.IsComplete) return;
            _timer.Interval = TimeSpan.FromMinutes(
                AiConfig.NormalizeAutoReviewInterval(config.AutoReviewIntervalMinutes));
            _timer.Start();
        });
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_running || _timer is null) return;
        _running = true;
        _timer.Stop();
        try
        {
            await reviewViewModel.RunAutomaticAiReviewAsync();
        }
        finally
        {
            _running = false;
            await RefreshAsync();
        }
    }

    public void Dispose()
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer = null;
    }
}
