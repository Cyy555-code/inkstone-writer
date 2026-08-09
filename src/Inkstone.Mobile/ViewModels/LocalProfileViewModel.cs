using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Services;

namespace Inkstone.Mobile.ViewModels;

public partial class LocalProfileViewModel(
    IAuthService authService,
    ISyncService syncService) : ObservableObject
{
    [ObservableProperty] private bool isInitialized;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool canContinue = true;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private bool hasExistingProfile;
    [ObservableProperty] private bool canSkipProfile = true;
    [ObservableProperty] private string heading = "设置本地身份";
    [ObservableProperty] private string displayName = string.Empty;
    [ObservableProperty] private string avatarInitial = "本";
    [ObservableProperty] private string continueButtonText = "创建本地身份并进入";
    [ObservableProperty] private string statusMessage = string.Empty;

    partial void OnIsBusyChanged(bool value) => CanContinue = !value;

    partial void OnDisplayNameChanged(string value)
    {
        var trimmed = value.Trim();
        AvatarInitial = trimmed.Length == 0 ? "本" : trimmed[..1];
        if (HasError)
        {
            HasError = false;
            HasStatus = false;
        }
    }

    public async Task InitializeAsync()
    {
        if (IsInitialized || IsBusy) return;
        IsBusy = true;
        try
        {
            var session = await authService.GetCurrentSessionAsync();
            if (session is not null)
            {
                HasExistingProfile = true;
                CanSkipProfile = false;
                Heading = "欢迎回来";
                DisplayName = session.DisplayName;
                ContinueButtonText = "继续写作";
            }
            IsInitialized = true;
        }
        catch (Exception error)
        {
            HasExistingProfile = false;
            SetStatus($"本地身份需要重新创建，小说不会受影响：{error.Message}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task ContinueAsync() => OpenWorkspaceAsync(DisplayName);

    [RelayCommand]
    private Task SkipAsync() => OpenWorkspaceAsync(LocalAuthService.DefaultDisplayName);

    private async Task OpenWorkspaceAsync(string displayName)
    {
        if (IsBusy) return;
        displayName = displayName.Trim();
        if (displayName.Length == 0)
        {
            SetStatus("请输入称呼，或选择暂不设置。", true);
            return;
        }

        IsBusy = true;
        SetStatus("正在打开本地工作区…", false);
        try
        {
            await authService.StartLocalSessionAsync(displayName);
            await syncService.SynchronizeAsync();
            await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/write");
        }
        catch (Exception error)
        {
            SetStatus($"无法保存本地身份：{error.Message}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        HasError = isError;
        HasStatus = true;
    }
}
