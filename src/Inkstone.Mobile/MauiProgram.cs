using Microsoft.Extensions.Logging;

using Inkstone.Core.Services;
using Inkstone.Mobile.Services;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			});

#if DEBUG
		builder.Logging.AddDebug();
#endif

		builder.Services.AddSingleton(_ => new ProjectStorage(FileSystem.AppDataDirectory));
		builder.Services.AddSingleton<IProjectStorage>(services =>
			services.GetRequiredService<ProjectStorage>());
		builder.Services.AddSingleton<IAuthService>(services =>
			new LocalAuthService(services.GetRequiredService<ProjectStorage>().DataDirectory));
		builder.Services.AddSingleton<ISyncService, LocalSyncService>();
		builder.Services.AddSingleton<LibraryBackupService>();
		builder.Services.AddSingleton<WorkspaceSyncService>();
		builder.Services.AddSingleton(services =>
			new EditorPreferencesStore(services.GetRequiredService<ProjectStorage>().DataDirectory));
		builder.Services.AddSingleton(services =>
			new AppUpdateSettingsStore(services.GetRequiredService<ProjectStorage>().DataDirectory));
		builder.Services.AddSingleton<AppUpdateService>();
		builder.Services.AddSingleton<IMobilePackageInstaller, AndroidPackageInstaller>();
		builder.Services.AddSingleton<AiService>();
		builder.Services.AddSingleton<ProofreadingService>();
		builder.Services.AddSingleton<WorkspaceOperationGate>();
		builder.Services.AddSingleton<IMobileDialogService, MobileDialogService>();
		builder.Services.AddSingleton<IAiSecretStore, MauiAiSecretStore>();
		builder.Services.AddSingleton<IAiConfigStore, SeparatedAiConfigStore>();
		builder.Services.AddSingleton<WorkspaceViewModel>();
		builder.Services.AddSingleton<LocalProfileViewModel>();
		builder.Services.AddSingleton<UserProfileViewModel>();
		builder.Services.AddSingleton<WorkspaceToolsViewModel>();
		builder.Services.AddSingleton<ReviewViewModel>();
		builder.Services.AddSingleton<ReviewSettingsViewModel>();
		builder.Services.AddSingleton<AiTaskCenterViewModel>();
		builder.Services.AddSingleton<PlanningViewModel>();
		builder.Services.AddSingleton<AdvancedExportViewModel>();
		builder.Services.AddSingleton<DeviceSyncViewModel>();
		builder.Services.AddSingleton<AppUpdateViewModel>();
		builder.Services.AddSingleton<MobileAutoReviewService>();
		builder.Services.AddSingleton<AiSettingsViewModel>();
		builder.Services.AddSingleton<MainPage>();
		builder.Services.AddSingleton<LocalProfilePage>();
		builder.Services.AddSingleton<UserProfilePage>();
		builder.Services.AddSingleton<WorkspaceToolsPage>();
		builder.Services.AddSingleton<ReviewPage>();
		builder.Services.AddSingleton<ReviewSettingsPage>();
		builder.Services.AddSingleton<AiTasksPage>();
		builder.Services.AddSingleton<PlanningPage>();
		builder.Services.AddSingleton<AdvancedExportPage>();
		builder.Services.AddSingleton<DeviceSyncPage>();
		builder.Services.AddSingleton<AppUpdatePage>();
		builder.Services.AddSingleton<AiSettingsPage>();
		builder.Services.AddSingleton<PrimaryWorkspacePage>();
		builder.Services.AddSingleton<AppShell>();

		return builder.Build();
	}
}
