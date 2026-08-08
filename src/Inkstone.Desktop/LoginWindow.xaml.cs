using System.Reflection;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class LoginWindow : Window
{
    private readonly IAuthService _authService;
    private UserSession? _session;
    private bool _profileNeedsReset;
    private bool _isOpeningWorkspace;

    public event EventHandler? LocalWorkspaceRequested;
    public UserSession? CurrentSession => _session;

    public LoginWindow() : this(new LocalAuthService(new ProjectStorage().DataDirectory))
    {
    }

    public LoginWindow(IAuthService authService)
    {
        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        InitializeComponent();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = version is null
            ? "本地工作区"
            : $"本地工作区 · v{version.Major}.{version.Minor}.{version.Build}";

        AnimateEntrance(BrandPanel, 220);
        AnimateEntrance(LoginPanel, 290);

        try
        {
            var session = await _authService.GetCurrentSessionAsync();
            await RunOnUiAsync(() =>
            {
                _session = session;
                if (_session is null) return;
                DisplayNameBox.Text = _session.DisplayName;
                ProfileTitleText.Text = "欢迎回来";
                ProfileHintText.Text = "本地身份已载入，可修改称呼后继续";
                LocalWorkspaceButtonText.Text = "继续写作";
                SkipProfileButton.Visibility = Visibility.Collapsed;
            });
        }
        catch (Exception error)
        {
            await RunOnUiAsync(() =>
            {
                _profileNeedsReset = true;
                ShowProfileStatus($"本地身份需要重新创建，小说不会受影响：{error.Message}");
            });
        }
        finally
        {
            await RunOnUiAsync(() =>
            {
                LocalWorkspaceButton.IsEnabled = true;
                SkipProfileButton.IsEnabled = true;
                DisplayNameBox.Focus();
                DisplayNameBox.SelectAll();
                UpdateAvatarInitial();
            });
        }
    }

    private async void LocalWorkspace_Click(object sender, RoutedEventArgs e) =>
        await ContinueLocallyAsync(DisplayNameBox.Text);

    private async void SkipProfile_Click(object sender, RoutedEventArgs e) =>
        await ContinueLocallyAsync(LocalAuthService.DefaultDisplayName);

    private void DisplayNameBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (ProfileStatusBorder.Visibility == Visibility.Visible && !_profileNeedsReset)
            ProfileStatusBorder.Visibility = Visibility.Collapsed;
        UpdateAvatarInitial();
    }

    private async Task ContinueLocallyAsync(string displayName)
    {
        if (_isOpeningWorkspace) return;
        displayName = displayName.Trim();
        if (displayName.Length == 0)
        {
            ShowProfileStatus("请输入称呼，或选择“暂不设置，直接进入”。");
            DisplayNameBox.Focus();
            return;
        }

        _isOpeningWorkspace = true;
        LocalWorkspaceButton.IsEnabled = false;
        SkipProfileButton.IsEnabled = false;
        try
        {
            if (_profileNeedsReset) await _authService.SignOutAsync();
            var session = await _authService.StartLocalSessionAsync(displayName);
            await RunOnUiAsync(() =>
            {
                _session = session;
                LocalWorkspaceRequested?.Invoke(this, EventArgs.Empty);
            });
        }
        catch (Exception error)
        {
            await RunOnUiAsync(() =>
            {
                ShowProfileStatus($"无法保存本地身份：{error.Message}");
                _isOpeningWorkspace = false;
                LocalWorkspaceButton.IsEnabled = true;
                SkipProfileButton.IsEnabled = true;
            });
        }
    }

    private void UpdateAvatarInitial()
    {
        if (!IsInitialized || AvatarInitialText is null) return;
        var displayName = DisplayNameBox.Text.Trim();
        AvatarInitialText.Text = displayName.Length == 0
            ? "本"
            : displayName[..1];
    }

    private void ShowProfileStatus(string message)
    {
        ProfileStatusText.Text = message;
        ProfileStatusBorder.Visibility = Visibility.Visible;
        AnimateEntrance(ProfileStatusBorder, 150);
    }

    private static void AnimateEntrance(FrameworkElement element, int durationMilliseconds)
    {
        element.BeginAnimation(OpacityProperty, null);
        var transform = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = transform;

        if (!SystemParameters.ClientAreaAnimation || durationMilliseconds <= 0)
        {
            element.Opacity = 1;
            transform.Y = 0;
            return;
        }

        var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMilliseconds))
        {
            EasingFunction = easing,
        });
        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(transform.Y, 0, TimeSpan.FromMilliseconds(durationMilliseconds))
        {
            EasingFunction = easing,
        });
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
