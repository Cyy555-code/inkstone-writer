using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Services;

namespace Inkstone.Mobile.ViewModels;

public partial class UserProfileViewModel(IAuthService authService) : ObservableObject
{
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool canSave = true;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private string displayName = string.Empty;
    [ObservableProperty] private string avatarInitial = "本";
    [ObservableProperty] private string createdAtText = "--";
    [ObservableProperty] private string updatedAtText = "--";
    [ObservableProperty] private string statusMessage = string.Empty;

    partial void OnIsBusyChanged(bool value) => CanSave = !value;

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

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        HasStatus = false;
        try
        {
            var session = await authService.GetCurrentSessionAsync();
            if (session is null)
            {
                await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/profile");
                return;
            }

            DisplayName = session.DisplayName;
            UpdateMetadata(session.CreatedAt, session.UpdatedAt);
        }
        catch (Exception error)
        {
            SetStatus($"无法读取本地身份：{error.Message}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy) return;
        var name = DisplayName.Trim();
        if (name.Length == 0)
        {
            SetStatus("请输入你的称呼。", true);
            return;
        }

        IsBusy = true;
        SetStatus("正在保存…", false);
        try
        {
            var session = await authService.StartLocalSessionAsync(name);
            DisplayName = session.DisplayName;
            UpdateMetadata(session.CreatedAt, session.UpdatedAt);
            SetStatus("身份信息已保存，作品数据保持不变。", false);
        }
        catch (Exception error)
        {
            SetStatus($"保存失败：{error.Message}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateMetadata(DateTimeOffset createdAt, DateTimeOffset updatedAt)
    {
        CreatedAtText = createdAt.ToLocalTime().ToString("yyyy.MM.dd");
        UpdatedAtText = updatedAt.ToLocalTime().ToString("yyyy.MM.dd HH:mm");
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        HasError = isError;
        HasStatus = true;
    }
}
