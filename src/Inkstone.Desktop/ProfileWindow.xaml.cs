using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class ProfileWindow : Window
{
    private readonly IAuthService _authService;

    public ProfileWindow(IAuthService authService, UserSession session)
    {
        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        CurrentSession = session ?? throw new ArgumentNullException(nameof(session));
        InitializeComponent();
        DisplayNameBox.Text = CurrentSession.DisplayName;
        UserIdText.Text = CurrentSession.UserId;
        CreatedAtText.Text = CurrentSession.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        RefreshIdentityPreview();
        Loaded += (_, _) =>
        {
            DisplayNameBox.Focus();
            DisplayNameBox.SelectAll();
        };
    }

    public UserSession CurrentSession { get; private set; }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var displayName = DisplayNameBox.Text.Trim();
        if (displayName.Length == 0)
        {
            ShowStatus("请输入本地称呼。", success: false);
            DisplayNameBox.Focus();
            return;
        }

        SaveButton.IsEnabled = false;
        try
        {
            var updatedSession = await _authService.StartLocalSessionAsync(displayName);
            await RunOnUiAsync(() =>
            {
                CurrentSession = updatedSession;
                DisplayNameBox.Text = CurrentSession.DisplayName;
                RefreshIdentityPreview();
                ShowStatus("本地身份已更新。", success: true);
            });
        }
        catch (Exception error)
        {
            await RunOnUiAsync(() => ShowStatus($"保存失败：{error.Message}", success: false));
        }
        finally
        {
            await RunOnUiAsync(() => SaveButton.IsEnabled = true);
        }
    }

    private void CopyUserId_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(CurrentSession.UserId);
            ShowStatus("本地 ID 已复制。", success: true);
        }
        catch (Exception error)
        {
            ShowStatus($"复制失败：{error.Message}", success: false);
        }
    }

    private void DisplayNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (StatusBorder is not null) StatusBorder.Visibility = Visibility.Collapsed;
        if (AvatarInitialText is not null) UpdateAvatar(DisplayNameBox.Text);
    }

    private void RefreshIdentityPreview()
    {
        ProfileNameText.Text = CurrentSession.DisplayName;
        UserIdText.Text = CurrentSession.UserId;
        UpdateAvatar(CurrentSession.DisplayName);
    }

    private void UpdateAvatar(string displayName)
    {
        displayName = displayName.Trim();
        AvatarInitialText.Text = displayName.Length == 0 ? "本" : displayName[..1];
    }

    private void ShowStatus(string message, bool success)
    {
        StatusText.Text = message;
        StatusText.Foreground = (Brush)FindResource(success ? "TealBrush" : "AccentBrush");
        StatusBorder.Background = (Brush)FindResource(success ? "TealSoftBrush" : "AccentSoftBrush");
        StatusBorder.BorderBrush = (Brush)FindResource(success ? "TealBrush" : "AccentBrush");
        StatusBorder.Visibility = Visibility.Visible;
    }

    private Task RunOnUiAsync(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        return Dispatcher.InvokeAsync(action).Task;
    }
}
