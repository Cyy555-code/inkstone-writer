namespace Inkstone.Mobile.Controls;

public partial class FloatingTabBar : ContentView
{
	private bool _isNavigating;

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

    private async void NavigateTo(string route, VisualElement? source)
    {
        if (_isNavigating
            || ActiveRoute == route
            || Shell.Current is null
            || !IsLoaded
            || Handler is null)
            return;
        Element? parent = this;
        while (parent is not null && parent is not ContentPage) parent = parent.Parent;
        if (parent is ContentPage page)
        {
			_isNavigating = true;
			try
			{
				var direction = RouteIndex(route) >= RouteIndex(ActiveRoute) ? 1 : -1;
				await UiAnimations.NavigateAsync(page, $"//main/{route}", source, direction);
			}
			finally
			{
				_isNavigating = false;
			}
        }
    }

	private static int RouteIndex(string route) => route switch
	{
		"write" => 0,
		"review" => 1,
		"settings" => 2,
		_ => 0,
	};
}
