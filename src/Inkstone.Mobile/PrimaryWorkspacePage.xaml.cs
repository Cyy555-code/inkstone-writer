using System.ComponentModel;
using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class PrimaryWorkspacePage : ContentPage
{
    private const int SectionAnimationTimeoutMilliseconds = 520;
    private const uint SectionSwipeThreshold = 55;
    private readonly IPrimarySectionView[] _sections;
    private readonly WorkspaceViewModel _workspaceViewModel;
    private readonly SemaphoreSlim _navigationGate = new(1, 1);
    private readonly SemaphoreSlim _activationGate = new(1, 1);
    private TaskCompletionSource<int>? _positionChanged;
    private long _ignoreSwipesUntil;
    private int _activeIndex;
    private int _activatedIndex = -1;
    private bool _isPageVisible;

    public PrimaryWorkspacePage(
        MainPage writing,
        ReviewPage review,
        AiSettingsPage settings,
        WorkspaceViewModel workspaceViewModel)
    {
        InitializeComponent();
        _sections = [writing, review, settings];
        _workspaceViewModel = workspaceViewModel;

        SectionCarousel.ItemTemplate = new DataTemplate(() => new PrimarySectionPresenter());
        SectionCarousel.ItemsSource = _sections
            .Select(section => new PrimarySectionItem(section))
            .ToArray();
        SectionCarousel.Position = 0;

        for (var index = 0; index < _sections.Length; index++)
            RegisterSafeSwipes(_sections[index].SwipeSurface, index);

        _workspaceViewModel.PropertyChanged += OnWorkspacePropertyChanged;
        UpdateNavigationChrome();
    }

    public string ActiveRoute => _sections[_activeIndex].Route;

    public async Task SelectSectionAsync(
        string route,
        VisualElement? source = null,
        bool animate = true)
    {
        var targetIndex = Array.FindIndex(
            _sections,
            section => string.Equals(section.Route, route, StringComparison.OrdinalIgnoreCase));
        if (targetIndex < 0 || targetIndex == _activeIndex) return;
        if (!_navigationGate.Wait(0)) return;

        try
        {
            if (source is not null) UiAnimations.Tap(source);
            await ActivateSectionAsync(targetIndex);

            _positionChanged = new TaskCompletionSource<int>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            if (animate)
            {
                SectionCarousel.ScrollTo(
                    targetIndex,
                    position: ScrollToPosition.Center,
                    animate: true);
                await Task.WhenAny(
                    _positionChanged.Task,
                    Task.Delay(SectionAnimationTimeoutMilliseconds));
            }
            else
            {
                SectionCarousel.Position = targetIndex;
                await Task.Yield();
            }

            _activeIndex = targetIndex;
            UpdateNavigationChrome();
        }
        catch (ObjectDisposedException)
        {
            // The page can be detached while a Shell navigation is completing.
        }
        catch (OperationCanceledException)
        {
            // A background transition can cancel a pending pager request.
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(
                $"Primary section '{route}' could not be selected: {error.Message}");
        }
        finally
        {
            _positionChanged = null;
            _navigationGate.Release();
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _isPageVisible = true;
        await ActivateSectionAsync(_activeIndex);
        UpdateNavigationChrome();
    }

    protected override void OnDisappearing()
    {
        _isPageVisible = false;
        if (_activatedIndex >= 0)
        {
            _sections[_activatedIndex].Deactivate();
            _activatedIndex = -1;
        }
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        if (_sections[_activeIndex].HandleBack()) return true;
        if (_activeIndex == 0) return base.OnBackButtonPressed();

        _ = SelectSectionAsync("write", animate: true);
        return true;
    }

    private async Task ActivateSectionAsync(int index)
    {
        await _activationGate.WaitAsync();
        try
        {
            if (_activatedIndex == index) return;
            if (_activatedIndex >= 0) _sections[_activatedIndex].Deactivate();

            await _sections[index].ActivateAsync();
            if (_isPageVisible)
            {
                _activatedIndex = index;
            }
            else
            {
                _sections[index].Deactivate();
                _activatedIndex = -1;
            }
        }
        finally
        {
            _activationGate.Release();
        }
    }

    private void RegisterSafeSwipes(View surface, int sourceIndex)
    {
        var directions = 0;
        if (sourceIndex < _sections.Length - 1)
            directions |= (int)SwipeDirection.Left;
        if (sourceIndex > 0)
            directions |= (int)SwipeDirection.Right;
        if (directions == 0) return;

        var gesture = new SwipeGestureRecognizer
        {
            Direction = (SwipeDirection)directions,
            Threshold = SectionSwipeThreshold,
        };
        gesture.Swiped += async (_, eventArgs) =>
        {
            var targetIndex = eventArgs.Direction switch
            {
                SwipeDirection.Left => sourceIndex + 1,
                SwipeDirection.Right => sourceIndex - 1,
                _ => -1,
            };
            var now = Environment.TickCount64;
            if (targetIndex < 0
                || targetIndex >= _sections.Length
                || sourceIndex != _activeIndex
                || now < Interlocked.Read(ref _ignoreSwipesUntil))
                return;

            Interlocked.Exchange(
                ref _ignoreSwipesUntil,
                now + SectionAnimationTimeoutMilliseconds);
            await SelectSectionAsync(_sections[targetIndex].Route, animate: true);
        };
        surface.GestureRecognizers.Add(gesture);
    }

    private async void OnSectionRequested(
        object? sender,
        PrimarySectionRequestedEventArgs e) =>
        await SelectSectionAsync(e.Route, e.Source, animate: true);

    private void OnPositionChanged(object? sender, PositionChangedEventArgs e)
    {
        if (e.CurrentPosition < 0 || e.CurrentPosition >= _sections.Length) return;
        _activeIndex = e.CurrentPosition;
        UpdateNavigationChrome();
        _positionChanged?.TrySetResult(e.CurrentPosition);
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceViewModel.IsChromeVisible))
            Dispatcher.Dispatch(UpdateNavigationChrome);
    }

    private void UpdateNavigationChrome()
    {
        FloatingNavigation.ActiveRoute = ActiveRoute;
        FloatingNavigation.HasLeadingAccessory = _activeIndex == 0;
        FloatingNavigation.IsVisible = _activeIndex != 0
            || _workspaceViewModel.IsChromeVisible;
    }

    private sealed record PrimarySectionItem(IPrimarySectionView Section);

    private sealed class PrimarySectionPresenter : ContentView
    {
        protected override void OnBindingContextChanged()
        {
            base.OnBindingContextChanged();
            var next = (BindingContext as PrimarySectionItem)?.Section as ContentView;
            if (ReferenceEquals(Content, next)) return;

            Content = null;
            if (next?.Parent is PrimarySectionPresenter previous
                && !ReferenceEquals(previous, this))
                previous.Content = null;
            Content = next;
        }
    }
}
