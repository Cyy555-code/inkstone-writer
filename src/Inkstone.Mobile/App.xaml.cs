using Microsoft.Extensions.DependencyInjection;

using Inkstone.Mobile.Services;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class App : Application
{
	private readonly AppShell _shell;
	private readonly WorkspaceViewModel _workspace;

	public App(IServiceProvider services)
	{
		InitializeComponent();
		MobileCache.CleanupStaleFiles();
		_workspace = services.GetRequiredService<WorkspaceViewModel>();
		_shell = services.GetRequiredService<AppShell>();
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		var window = new Window(_shell);
		window.Destroying += (_, _) => _ = _workspace.SaveNowAsync();
		return window;
	}
}
