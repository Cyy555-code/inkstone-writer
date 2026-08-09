using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class PublishingPlatformManagerWindow : Window
{
    private readonly PublishingPlatformSettingsStore _store;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ObservableCollection<PublishingPlatformManagerListItem> _items = [];
    private List<PublishingPlatformDefinition> _customPlatforms = [];
    private PublishingPlatformDefinition? _editingDefinition;
    private bool _isNew;
    private bool _isBusy;
    private bool _deleteArmed;

    public PublishingPlatformManagerWindow(PublishingPlatformSettingsStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        InitializeComponent();
        PlatformList.ItemsSource = _items;
    }

    public bool HasChanges { get; private set; }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        AnimateEntrance();
        SetBusy(true, "正在读取平台配置...");
        try
        {
            _customPlatforms = (await _store.LoadAsync(_lifetime.Token))
                .Select(definition => definition.Copy())
                .ToList();
            RefreshList();
            PlatformList.SelectedIndex = 0;
            SetStatus("内置平台规则随应用更新；自定义平台保存在本机。", PlatformManagerStatus.Information);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            SetStatus($"无法读取平台配置：{error.Message}", PlatformManagerStatus.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void PlatformList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PlatformList.SelectedItem is not PublishingPlatformManagerListItem item) return;
        _isNew = false;
        _deleteArmed = false;
        _editingDefinition = item.Definition.Copy();
        LoadForm(_editingDefinition);
    }

    private void AddPlatform_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        PlatformList.SelectedItem = null;
        _isNew = true;
        _deleteArmed = false;
        _editingDefinition = new PublishingPlatformDefinition
        {
            DisplayName = string.Empty,
            Region = "自定义",
            SortOrder = 1_000 + _customPlatforms.Count,
        };
        LoadForm(_editingDefinition);
        PlatformNameBox.Focus();
        SetStatus("填写名称和作者后台地址后保存。", PlatformManagerStatus.Information);
    }

    private async void SavePlatform_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _editingDefinition is null || _editingDefinition.IsBuiltIn) return;
        if (!TryReadForm(out var definition, out var errorMessage))
        {
            SetStatus(errorMessage, PlatformManagerStatus.Error);
            return;
        }

        SetBusy(true, "正在保存平台配置...");
        var previousPlatforms = _customPlatforms.Select(item => item.Copy()).ToList();
        try
        {
            var existingIndex = _customPlatforms.FindIndex(item =>
                string.Equals(item.Id, definition.Id, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0) _customPlatforms[existingIndex] = definition;
            else _customPlatforms.Add(definition);
            await _store.SaveAsync(_customPlatforms, _lifetime.Token);
            HasChanges = true;
            _isNew = false;
            _editingDefinition = definition.Copy();
            RefreshList(definition.Id);
            SetStatus($"“{definition.DisplayName}”已保存。", PlatformManagerStatus.Success);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _customPlatforms = previousPlatforms;
            RefreshList(_editingDefinition?.Id);
            SetStatus($"保存失败：{error.Message}", PlatformManagerStatus.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void DeletePlatform_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _editingDefinition is null || _editingDefinition.IsBuiltIn) return;
        if (!_deleteArmed)
        {
            _deleteArmed = true;
            DeletePlatformButton.Content = "再次点击确认";
            SetStatus("再次点击删除；已有章节发布记录会保留。", PlatformManagerStatus.Warning);
            return;
        }

        var deletedName = _editingDefinition.DisplayName;
        var previousPlatforms = _customPlatforms.Select(item => item.Copy()).ToList();
        _customPlatforms.RemoveAll(item =>
            string.Equals(item.Id, _editingDefinition.Id, StringComparison.OrdinalIgnoreCase));
        SetBusy(true, "正在删除平台配置...");
        try
        {
            await _store.SaveAsync(_customPlatforms, _lifetime.Token);
            HasChanges = true;
            _editingDefinition = null;
            _deleteArmed = false;
            RefreshList();
            PlatformList.SelectedIndex = 0;
            SetStatus($"“{deletedName}”已删除，历史发布记录未清除。", PlatformManagerStatus.Success);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _customPlatforms = previousPlatforms;
            RefreshList(_editingDefinition?.Id);
            SetStatus($"删除失败：{error.Message}", PlatformManagerStatus.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RefreshList(string? selectedId = null)
    {
        var definitions = PublishingPlatformCatalog.BuiltInPlatforms
            .Concat(_customPlatforms.Select(definition => definition.Copy()))
            .OrderBy(definition => definition.SortOrder)
            .ThenBy(definition => definition.DisplayName, StringComparer.CurrentCulture)
            .ToList();
        _items.Clear();
        foreach (var definition in definitions)
            _items.Add(new PublishingPlatformManagerListItem(definition));

        HeaderSummaryText.Text = $"{PublishingPlatformCatalog.BuiltInPlatforms.Count:N0} 个内置平台 · {_customPlatforms.Count:N0} 个自定义平台";
        if (!string.IsNullOrWhiteSpace(selectedId))
            PlatformList.SelectedItem = _items.FirstOrDefault(item =>
                string.Equals(item.Definition.Id, selectedId, StringComparison.OrdinalIgnoreCase));
    }

    private void LoadForm(PublishingPlatformDefinition definition)
    {
        PlatformNameBox.Text = definition.DisplayName;
        RegionBox.Text = definition.Region;
        AuthorPortalUrlBox.Text = definition.AuthorPortalUrl;
        HelpUrlBox.Text = definition.HelpUrl;
        CountUnitCombo.SelectedIndex = definition.CountUnit == PublishingCountUnit.Words ? 1 : 0;
        MaximumTitleBox.Text = OptionalNumber(definition.MaximumTitleUnits);
        MinimumContentBox.Text = OptionalNumber(definition.MinimumContentUnits);
        MaximumContentBox.Text = OptionalNumber(definition.MaximumContentUnits);
        SynopsisReminderCheck.IsChecked = definition.RemindAboutSynopsis;
        CoverReminderCheck.IsChecked = definition.RemindAboutCover;

        EditorTitleText.Text = _isNew ? "添加自定义平台" : definition.DisplayName;
        EditorSubtitleText.Text = definition.IsBuiltIn
            ? "内置平台 · 规则随应用更新"
            : "自定义平台 · 辅助发布";
        FormPanel.IsEnabled = !definition.IsBuiltIn && !_isBusy;
        SavePlatformButton.Visibility = definition.IsBuiltIn ? Visibility.Collapsed : Visibility.Visible;
        DeletePlatformButton.Visibility = definition.IsBuiltIn || _isNew ? Visibility.Collapsed : Visibility.Visible;
        DeletePlatformButton.Content = "删除";
        FormHintText.Text = definition.IsBuiltIn
            ? "内置入口仅打开官方作者后台，不会读取浏览器登录信息。"
            : "只配置辅助发布入口与校验规则，不保存平台登录凭据。";
    }

    private bool TryReadForm(
        out PublishingPlatformDefinition definition,
        out string errorMessage)
    {
        definition = new PublishingPlatformDefinition();
        errorMessage = string.Empty;
        var name = PlatformNameBox.Text.Trim();
        if (name.Length == 0)
        {
            errorMessage = "请输入平台名称。";
            return false;
        }
        if (!PublishingPlatformSettingsStore.TryNormalizeWebUrl(AuthorPortalUrlBox.Text, out var portalUrl))
        {
            errorMessage = "请输入有效的 http 或 https 作者后台地址。";
            return false;
        }
        var helpUrl = string.Empty;
        if (!string.IsNullOrWhiteSpace(HelpUrlBox.Text)
            && !PublishingPlatformSettingsStore.TryNormalizeWebUrl(HelpUrlBox.Text, out helpUrl))
        {
            errorMessage = "规则帮助地址无效，可留空或填写 http/https 地址。";
            return false;
        }
        if (!TryReadOptionalNumber(MaximumTitleBox.Text, "标题上限", 10_000, out var maximumTitle, out errorMessage)
            || !TryReadOptionalNumber(MinimumContentBox.Text, "正文下限", 10_000_000, out var minimumContent, out errorMessage)
            || !TryReadOptionalNumber(MaximumContentBox.Text, "正文上限", 10_000_000, out var maximumContent, out errorMessage))
            return false;
        if (minimumContent > 0 && maximumContent > 0 && minimumContent > maximumContent)
        {
            errorMessage = "正文下限不能大于正文上限。";
            return false;
        }

        definition = PublishingPlatformSettingsStore.NormalizeCustomDefinition(new PublishingPlatformDefinition
        {
            Id = _editingDefinition?.Id ?? string.Empty,
            DisplayName = name,
            Region = RegionBox.Text,
            AuthorPortalUrl = portalUrl,
            HelpUrl = helpUrl,
            CountUnit = CountUnitCombo.SelectedIndex == 1
                ? PublishingCountUnit.Words
                : PublishingCountUnit.Characters,
            MaximumTitleUnits = maximumTitle,
            MinimumContentUnits = minimumContent,
            MaximumContentUnits = maximumContent,
            RemindAboutSynopsis = SynopsisReminderCheck.IsChecked == true,
            RemindAboutCover = CoverReminderCheck.IsChecked == true,
            SortOrder = _editingDefinition?.SortOrder ?? 1_000 + _customPlatforms.Count,
        });
        return true;
    }

    private static bool TryReadOptionalNumber(
        string value,
        string label,
        int maximum,
        out int number,
        out string errorMessage)
    {
        number = 0;
        errorMessage = string.Empty;
        var normalized = value.Trim();
        if (normalized.Length == 0) return true;
        if (!int.TryParse(normalized, out number) || number < 0 || number > maximum)
        {
            errorMessage = $"{label}请输入 0 至 {maximum:N0} 之间的整数，或留空。";
            return false;
        }
        return true;
    }

    private void SetBusy(bool isBusy, string? message = null)
    {
        _isBusy = isBusy;
        BusyProgress.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        PlatformList.IsEnabled = !isBusy;
        AddPlatformButton.IsEnabled = !isBusy;
        DeletePlatformButton.IsEnabled = !isBusy;
        if (_editingDefinition is not null)
            FormPanel.IsEnabled = !isBusy && !_editingDefinition.IsBuiltIn;
        if (!string.IsNullOrWhiteSpace(message))
            SetStatus(message, PlatformManagerStatus.Information);
    }

    private void SetStatus(string message, PlatformManagerStatus status)
    {
        StatusText.Text = message;
        (StatusIconText.Text, StatusIconText.Foreground, StatusText.Foreground) = status switch
        {
            PlatformManagerStatus.Success =>
                ("\uE73E", ResourceBrush("TealBrush", "#20756B"), ResourceBrush("TealBrush", "#20756B")),
            PlatformManagerStatus.Warning =>
                ("\uE7BA", ResourceBrush("AmberBrush", "#9B681C"), ResourceBrush("AmberBrush", "#9B681C")),
            PlatformManagerStatus.Error =>
                ("\uEA39", ResourceBrush("AccentBrush", "#C94F42"), ResourceBrush("AccentBrush", "#C94F42")),
            _ =>
                ("\uE946", ResourceBrush("InkFaintBrush", "#87908A"), ResourceBrush("InkSoftBrush", "#58605B")),
        };
    }

    private void AnimateEntrance()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var easing = (IEasingFunction)FindResource("InterfaceEase");
        RootGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = easing,
        });
        if (RootGrid.RenderTransform is TranslateTransform translate)
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = easing,
            });
    }

    private static string OptionalNumber(int value) => value > 0 ? value.ToString() : string.Empty;

    private static Brush ResourceBrush(string key, string fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush) return brush;
        var created = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback));
        created.Freeze();
        return created;
    }
}

public sealed class PublishingPlatformManagerListItem
{
    public PublishingPlatformManagerListItem(PublishingPlatformDefinition definition)
    {
        Definition = definition.Copy();
    }

    public PublishingPlatformDefinition Definition { get; }
    public string DisplayName => Definition.DisplayName;
    public string Initial => string.IsNullOrWhiteSpace(DisplayName) ? "平" : DisplayName[..1];
    public string RegionAndUnit => $"{Definition.Region} · {(Definition.CountUnit == PublishingCountUnit.Words ? "按词计数" : "按字计数")}";
    public string BadgeText => Definition.IsBuiltIn ? "内置" : "自定义";
    public Brush InitialBackground => Definition.IsBuiltIn
        ? PublishingCenterWindowResource.Brush("TealSoftBrush", "#EAF5F2")
        : PublishingCenterWindowResource.Brush("AmberSoftBrush", "#FFF6E4");
    public Brush InitialForeground => Definition.IsBuiltIn
        ? PublishingCenterWindowResource.Brush("TealBrush", "#20756B")
        : PublishingCenterWindowResource.Brush("AmberBrush", "#9B681C");
    public Brush BadgeBackground => InitialBackground;
    public Brush BadgeForeground => InitialForeground;
}

internal enum PlatformManagerStatus
{
    Information,
    Success,
    Warning,
    Error,
}
