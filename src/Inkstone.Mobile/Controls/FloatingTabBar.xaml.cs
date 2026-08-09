namespace Inkstone.Mobile.Controls;

public partial class FloatingTabBar : ContentView
{
    public static readonly BindableProperty ActiveRouteProperty = BindableProperty.Create(
        nameof(ActiveRoute),
        typeof(string),
        typeof(FloatingTabBar),
        string.Empty);

    public static readonly BindableProperty HasLeadingAccessoryProperty = BindableProperty.Create(
        nameof(HasLeadingAccessory),
        typeof(bool),
        typeof(FloatingTabBar),
        false);

    public FloatingTabBar()
    {
        InitializeComponent();
    }

    public event EventHandler<PrimarySectionRequestedEventArgs>? SectionRequested;

    public string ActiveRoute
    {
        get => (string)GetValue(ActiveRouteProperty);
        set => SetValue(ActiveRouteProperty, value);
    }

    public bool HasLeadingAccessory
    {
        get => (bool)GetValue(HasLeadingAccessoryProperty);
        set => SetValue(HasLeadingAccessoryProperty, value);
    }

    private void OnWriteClicked(object? sender, EventArgs e) => NavigateTo("write", sender as VisualElement);
    private void OnReviewClicked(object? sender, EventArgs e) => NavigateTo("review", sender as VisualElement);
    private void OnSettingsClicked(object? sender, EventArgs e) => NavigateTo("settings", sender as VisualElement);

    private void NavigateTo(string route, VisualElement? source)
    {
        if (ActiveRoute == route
            || !IsLoaded
            || Handler is null)
            return;

        SectionRequested?.Invoke(
            this,
            new PrimarySectionRequestedEventArgs(route, source));
    }
}

public sealed class PrimarySectionRequestedEventArgs(
    string route,
    VisualElement? source) : EventArgs
{
    public string Route { get; } = route;
    public VisualElement? Source { get; } = source;
}
