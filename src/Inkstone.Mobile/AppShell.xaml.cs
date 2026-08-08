namespace Inkstone.Mobile;

public partial class AppShell : Shell
{
	private readonly Services.MobileAutoReviewService _autoReviewService;
	private readonly Inkstone.Core.Services.IAuthService _authService;
	private readonly Task<string> _initialRouteTask;
	private bool _hasCompletedInitialNavigation;
	private bool _isInitialRoutePending = true;

	public AppShell(
		LocalProfilePage profilePage,
		MainPage mainPage,
		WorkspaceToolsPage toolsPage,
		ReviewPage reviewPage,
		AiSettingsPage settingsPage,
		UserProfilePage userProfilePage,
		Inkstone.Core.Services.IAuthService authService,
		Services.MobileAutoReviewService autoReviewService)
	{
		InitializeComponent();
		Routing.RegisterRoute("reviewrules", typeof(ReviewSettingsPage));
		Routing.RegisterRoute("aitasks", typeof(AiTasksPage));
		Routing.RegisterRoute("planning", typeof(PlanningPage));
		Routing.RegisterRoute("advancedexport", typeof(AdvancedExportPage));
		Routing.RegisterRoute("appupdate", typeof(AppUpdatePage));
		Routing.RegisterRoute("devicesync", typeof(DeviceSyncPage));
		_autoReviewService = autoReviewService;
		_authService = authService;
		_initialRouteTask = ResolveInitialRouteAsync();
		var tabs = new TabBar { Route = "main" };
		var startupContent = new ShellContent
		{
			Title = string.Empty,
			Route = "startup",
			Content = new ContentPage
			{
				BackgroundColor = Color.FromArgb("#F1F3F1"),
			},
		};
		var profileContent = new ShellContent
		{
			Title = "本地身份",
			Route = "profile",
			Content = profilePage,
		};
		tabs.Items.Add(startupContent);
		tabs.Items.Add(profileContent);
		tabs.Items.Add(new ShellContent
		{
			Title = "写作",
			Route = "write",
			Content = mainPage,
		});
		tabs.Items.Add(new ShellContent
		{
			Title = "创作工具",
			Route = "tools",
			Content = toolsPage,
		});
		tabs.Items.Add(new ShellContent
		{
			Title = "AI 审校",
			Route = "review",
			Content = reviewPage,
		});
		tabs.Items.Add(new ShellContent
		{
			Title = "设置",
			Route = "settings",
			Content = settingsPage,
		});
		tabs.Items.Add(new ShellContent
		{
			Title = "用户主页",
			Route = "account",
			Content = userProfilePage,
		});
		tabs.CurrentItem = startupContent;
		Items.Add(tabs);
		Navigating += OnInitialNavigating;
		Loaded += OnLoaded;
	}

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

		await _autoReviewService.StartAsync();
	}
}
