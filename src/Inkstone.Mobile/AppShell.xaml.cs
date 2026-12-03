namespace Inkstone.Mobile;

public partial class AppShell : Shell
{
	private readonly Services.MobileAutoReviewService _autoReviewService;
	private readonly Inkstone.Core.Services.IAuthService _authService;
	private readonly IServiceProvider _services;
	private readonly Task<string> _initialRouteTask;
	private bool _hasCompletedInitialNavigation;
	private bool _isInitialRoutePending = true;

	public AppShell(
		IServiceProvider services,
		Inkstone.Core.Services.IAuthService authService,
		Services.MobileAutoReviewService autoReviewService)
	{
		InitializeComponent();
		Routing.RegisterRoute("reviewrules", typeof(ReviewSettingsPage));
		Routing.RegisterRoute("aitasks", typeof(AiTasksPage));
		Routing.RegisterRoute("planning", typeof(PlanningPage));
		Routing.RegisterRoute("advancedexport", typeof(AdvancedExportPage));
		Routing.RegisterRoute("manuscriptimport", typeof(ManuscriptImportPage));
		Routing.RegisterRoute("appupdate", typeof(AppUpdatePage));
		Routing.RegisterRoute("devicesync", typeof(DeviceSyncPage));
		_autoReviewService = autoReviewService;
		_authService = authService;
		_services = services;
		_initialRouteTask = ResolveInitialRouteAsync();
		var tabs = new TabBar { Route = "main" };
		var startupContent = new ShellContent
		{
			Title = string.Empty,
			Route = "startup",
			Content = new ContentPage
			{
				BackgroundColor = Color.FromArgb("#F2F4F3"),
			},
		};
		tabs.Items.Add(startupContent);
		tabs.Items.Add(CreateContent<LocalProfilePage>("本地身份", "profile"));
		tabs.Items.Add(CreateContent<PrimaryWorkspacePage>("写作", "write"));
		tabs.Items.Add(CreateContent<WorkspaceToolsPage>("创作工具", "tools"));
		tabs.Items.Add(CreateContent<UserProfilePage>("用户主页", "account"));
		tabs.CurrentItem = startupContent;
		Items.Add(tabs);
		Navigating += OnInitialNavigating;
		Loaded += OnLoaded;
	}

	private ShellContent CreateContent<TPage>(string title, string route)
		where TPage : Page => new()
	{
		Title = title,
		Route = route,
		ContentTemplate = new DataTemplate(() =>
			Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
				.GetRequiredService<TPage>(_services)),
	};

	private async Task<string> ResolveInitialRouteAsync()
	{
		try
		{
			return await _authService.GetCurrentSessionAsync() is not null
				? "//main/write"
				: "//main/profile";
		}
		catch (Exception error)
		{
			// The onboarding page can repair an invalid or unreadable local profile.
			System.Diagnostics.Debug.WriteLine($"Initial session could not be read: {error.Message}");
			return "//main/profile";
		}
	}

	private void OnInitialNavigating(object? sender, ShellNavigatingEventArgs args)
	{
		if (_isInitialRoutePending && args.CanCancel) args.Cancel();
	}

	private async void OnLoaded(object? sender, EventArgs e)
	{
		if (!_hasCompletedInitialNavigation)
		{
			_hasCompletedInitialNavigation = true;
			// Android restores the previous Shell route just after Loaded.
			await Task.Delay(250);
			var route = await _initialRouteTask;
			_isInitialRoutePending = false;
			Navigating -= OnInitialNavigating;
			try
			{
				await GoToAsync(route, false);
			}
			catch (Exception error) when (
				error is ObjectDisposedException
				or OperationCanceledException
				or InvalidOperationException
				|| Window is null
				|| Handler is null)
			{
				System.Diagnostics.Debug.WriteLine($"Initial navigation was interrupted: {error.Message}");
			}
		}

		try
		{
			await _autoReviewService.StartAsync();
		}
		catch (Exception error)
		{
			System.Diagnostics.Debug.WriteLine($"Automatic review could not start: {error.Message}");
		}
	}
}
