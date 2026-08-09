using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class PublishingCenterWindow : Window
{
    private const double MappingEditorExpandedHeight = 150;
    private readonly ProjectDocument _project;
    private readonly PublishingStateStore _stateStore;
    private readonly PublishingPlatformSettingsStore _platformSettingsStore;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ObservableCollection<PublishingChapterListItem> _chapters = [];

    private PublishingProviderRegistry _providerRegistry = PublishingProviderRegistry.CreateDefault();
    private PublishingProjectState? _projectState;
    private IPublishingProvider? _currentProvider;
    private PublishingTarget? _currentTarget;
    private Chapter? _selectedChapter;
    private PublishingPreparedChapter? _preparedChapter;
    private PublishingValidationResult? _currentValidation;
    private bool _isLoaded;
    private bool _isBusy;
    private bool _refreshingChapters;
    private bool _mappingEditorOpen;

    public PublishingCenterWindow(ProjectDocument project, PublishingStateStore stateStore)
        : this(project, stateStore, CreatePlatformSettingsStore(stateStore))
    {
    }

    public PublishingCenterWindow(
        ProjectDocument project,
        PublishingStateStore stateStore,
        PublishingPlatformSettingsStore platformSettingsStore)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stateStore);
        ArgumentNullException.ThrowIfNull(platformSettingsStore);

        InitializeComponent();
        _project = project;
        _stateStore = stateStore;
        _platformSettingsStore = platformSettingsStore;

        HeaderMetaText.Text = $"{project.Title} · {project.Chapters.Count:N0} 章 · {project.Chapters.Sum(chapter => ProofreadingService.CountWords(chapter.Content)):N0} 字";
        ChapterList.ItemsSource = _chapters;
        RefreshActionAvailability();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isLoaded) return;
        _isLoaded = true;
        AnimateEntrance();
        SetBusy(true, "正在读取本机发布状态...");
        try
        {
            _projectState = await _stateStore.LoadProjectAsync(_project.Id, _lifetime.Token);
            IReadOnlyList<PublishingPlatformDefinition> customPlatforms = [];
            try
            {
                customPlatforms = await _platformSettingsStore.LoadAsync(_lifetime.Token);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                SetFooterStatus($"自定义平台读取失败，已继续加载内置平台：{error.Message}", FooterStatusKind.Warning);
            }
            ReloadPlatformItems(customPlatforms, PublishingPlatformIds.Fanqie);

            if (_currentProvider is not null)
                SetFooterStatus("已加载发布状态；选择章节即可校验和准备稿件。", FooterStatusKind.Information);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SetFooterStatus($"无法读取发布状态：{ex.Message}", FooterStatusKind.Error);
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

    private void ReloadPlatformItems(
        IEnumerable<PublishingPlatformDefinition> customPlatforms,
        string? preferredProviderId)
    {
        _providerRegistry = PublishingProviderRegistry.CreateDefault(customPlatforms);
        var items = _providerRegistry.Providers
            .Select(provider => new PublishingProviderListItem(provider))
            .ToList();
        _currentProvider = null;
        _currentTarget = null;
        PlatformCombo.ItemsSource = items;
        PlatformCombo.SelectedItem = items.FirstOrDefault(item =>
                                         string.Equals(
                                             item.Provider.Descriptor.Id,
                                             preferredProviderId,
                                             StringComparison.OrdinalIgnoreCase))
                                     ?? items.FirstOrDefault();
        if (items.Count == 0)
            SetFooterStatus("尚未安装可用的发布平台。", FooterStatusKind.Warning);
    }

    private void PlatformCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_projectState is null || PlatformCombo.SelectedItem is not PublishingProviderListItem selected) return;

        _currentProvider = selected.Provider;
        _currentTarget = PublishingService.EnsureTarget(_projectState, selected.Provider);
        AccountLabelBox.Text = _currentTarget.AccountLabel;
        RemoteBookTitleBox.Text = _currentTarget.RemoteBookTitle;
        RemoteBookIdBox.Text = _currentTarget.RemoteBookId;
        OpenPortalButtonText.Text = $"打开{_currentProvider.Descriptor.DisplayName}作者后台";
        MappingPlatformInitialText.Text = selected.Initial;
        PortalHelpButton.Visibility = string.IsNullOrWhiteSpace(_currentProvider.Descriptor.HelpUrl)
            ? Visibility.Collapsed
            : Visibility.Visible;
        UpdateMappingSummary();
        SetMappingEditorOpen(false, animate: false);
        RefreshChapterList(_project.ActiveChapterId);
        RefreshActionAvailability();
    }

    private async void ManagePlatforms_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selectedProviderId = _currentProvider?.Descriptor.Id;
        var dialog = new PublishingPlatformManagerWindow(_platformSettingsStore) { Owner = this };
        dialog.ShowDialog();
        if (!dialog.HasChanges) return;

        SetBusy(true, "正在刷新发布平台...");
        try
        {
            var customPlatforms = await _platformSettingsStore.LoadAsync(_lifetime.Token);
            ReloadPlatformItems(customPlatforms, selectedProviderId);
            SetFooterStatus("发布平台列表已更新。", FooterStatusKind.Success);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            SetFooterStatus($"无法刷新发布平台：{error.Message}", FooterStatusKind.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ChapterSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isLoaded || _currentTarget is null) return;
        RefreshChapterList(_selectedChapter?.Id ?? _project.ActiveChapterId);
    }

    private void ChapterFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded || _currentTarget is null) return;
        RefreshChapterList(_selectedChapter?.Id ?? _project.ActiveChapterId);
    }

    private void ChapterList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingChapters) return;
        if (ChapterList.SelectedItem is not PublishingChapterListItem selected)
        {
            _selectedChapter = null;
            _preparedChapter = null;
            _currentValidation = null;
            RefreshChapterDetails(animate: false);
            return;
        }

        _selectedChapter = selected.Chapter;
        RefreshChapterDetails(animate: true);
    }

    private async void SaveMapping_Click(object sender, RoutedEventArgs e)
    {
        if (_projectState is null || _currentTarget is null || _isBusy) return;
        var saved = await SaveMutationAsync(
            () => PublishingService.UpdateTargetMapping(
                _projectState,
                _currentTarget,
                AccountLabelBox.Text,
                RemoteBookIdBox.Text,
                RemoteBookTitleBox.Text),
            "作品映射已保存到本机。",
            refreshChapters: false);
        UpdateMappingSummary();
        if (saved) SetMappingEditorOpen(false, animate: true);
    }

    private async void PrepareChapter_Click(object sender, RoutedEventArgs e)
    {
        if (_projectState is null || _currentTarget is null || _selectedChapter is null || _preparedChapter is null || _isBusy)
            return;
        if (_currentValidation?.CanContinue != true)
        {
            SetFooterStatus("请先处理平台校验中的错误，再准备稿件。", FooterStatusKind.Warning);
            return;
        }

        var chapter = _selectedChapter;
        await SaveMutationAsync(
            () => PublishingService.MarkPrepared(_projectState, _currentTarget, chapter),
            $"《{chapter.Title}》已准备；复制后可到官方后台提交。",
            refreshChapters: true,
            selectedChapterId: chapter.Id);
    }

    private void CopyTitle_Click(object sender, RoutedEventArgs e) =>
        CopyToClipboard(_preparedChapter?.Title, "章节标题");

    private void CopyContent_Click(object sender, RoutedEventArgs e) =>
        CopyToClipboard(_preparedChapter?.Content, "规范正文");

    private void ToggleMapping_Click(object sender, RoutedEventArgs e) =>
        SetMappingEditorOpen(!_mappingEditorOpen, animate: true);

    private async void OpenPortal_Click(object sender, RoutedEventArgs e)
    {
        if (_currentProvider is null || _currentTarget is null || _isBusy) return;
        SetBusy(true, "正在打开官方作者后台...");
        try
        {
            var result = _selectedChapter is null
                ? await _currentProvider.ConnectAsync(_currentTarget, _lifetime.Token)
                : await _currentProvider.PublishChapterAsync(
                    _project,
                    _selectedChapter,
                    _currentTarget,
                    cancellationToken: _lifetime.Token);
            var url = string.IsNullOrWhiteSpace(result.ActionUrl)
                ? _currentProvider.Descriptor.AuthorPortalUrl
                : result.ActionUrl;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                throw new InvalidOperationException("发布渠道没有提供有效的官方后台地址。");

            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            SetFooterStatus(result.Message, FooterStatusKind.Information);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SetFooterStatus($"无法打开作者后台：{ex.Message}", FooterStatusKind.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OpenHelp_Click(object sender, RoutedEventArgs e)
    {
        if (_currentProvider is null || _isBusy) return;
        var url = _currentProvider.Descriptor.HelpUrl;
        if (!TryOpenWebUrl(url, out var errorMessage))
            SetFooterStatus(errorMessage, FooterStatusKind.Error);
        else
            SetFooterStatus($"已打开{_currentProvider.Descriptor.DisplayName}规则帮助。", FooterStatusKind.Information);
    }

    private async void MarkPublished_Click(object sender, RoutedEventArgs e)
    {
        if (_projectState is null || _currentTarget is null || _selectedChapter is null || _preparedChapter is null || _isBusy)
            return;
        if (_currentValidation?.CanContinue != true)
        {
            SetFooterStatus("当前稿件不符合平台规则，无法标记为已发布。", FooterStatusKind.Warning);
            return;
        }

        var chapter = _selectedChapter;
        var remoteChapterId = RemoteChapterIdBox.Text;
        await SaveMutationAsync(
            () => PublishingService.MarkPublished(_projectState, _currentTarget, chapter, remoteChapterId),
            $"《{chapter.Title}》已标记为发布；后续改动会显示为“内容有修改”。",
            refreshChapters: true,
            selectedChapterId: chapter.Id);
    }

    private async Task<bool> SaveMutationAsync(
        Action mutation,
        string successMessage,
        bool refreshChapters,
        string? selectedChapterId = null)
    {
        if (_projectState is null || _isBusy) return false;
        var previousState = _projectState.Copy();
        SetBusy(true, "正在保存发布状态...");
        try
        {
            mutation();
            await _stateStore.SaveProjectAsync(_projectState, _lifetime.Token);
            if (refreshChapters)
                RefreshChapterList(selectedChapterId);
            SetFooterStatus(successMessage, FooterStatusKind.Success);
            return true;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            RestoreMutation(previousState, refreshChapters, selectedChapterId);
            return false;
        }
        catch (Exception ex)
        {
            RestoreMutation(previousState, refreshChapters, selectedChapterId);
            SetFooterStatus($"发布状态保存失败：{ex.Message}", FooterStatusKind.Error);
            return false;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RestoreMutation(
        PublishingProjectState previousState,
        bool refreshChapters,
        string? selectedChapterId)
    {
        _projectState = previousState;
        if (_currentProvider is null) return;

        _currentTarget = previousState.Targets.FirstOrDefault(target =>
            string.Equals(target.ProviderId, _currentProvider.Descriptor.Id, StringComparison.OrdinalIgnoreCase));
        if (_currentTarget is null) return;

        AccountLabelBox.Text = _currentTarget.AccountLabel;
        RemoteBookTitleBox.Text = _currentTarget.RemoteBookTitle;
        RemoteBookIdBox.Text = _currentTarget.RemoteBookId;
        UpdateMappingSummary();
        if (refreshChapters)
            RefreshChapterList(selectedChapterId);
        else
            RefreshChapterDetails(animate: false);
    }

    private void RefreshChapterList(string? selectedChapterId)
    {
        if (_currentTarget is null) return;
        var query = ChapterSearchBox.Text.Trim();
        var filter = (ChapterFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";
        var volumes = _project.Volumes.ToDictionary(volume => volume.Id, volume => volume.Title, StringComparer.Ordinal);
        var visible = _project.Chapters
            .Select(chapter => new
            {
                Chapter = chapter,
                VolumeTitle = volumes.GetValueOrDefault(chapter.VolumeId) ?? "未分卷",
                Status = PublishingService.GetDisplayStatus(_currentTarget, chapter),
            })
            .Where(item => query.Length == 0
                           || item.Chapter.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                           || item.VolumeTitle.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Where(item => filter switch
            {
                "Pending" => item.Status is not PublishingChapterDisplayStatus.Published
                    and not PublishingChapterDisplayStatus.Changed,
                "Changed" => item.Status == PublishingChapterDisplayStatus.Changed,
                "Published" => item.Status == PublishingChapterDisplayStatus.Published,
                _ => true,
            })
            .Select(item => new PublishingChapterListItem(
                item.Chapter,
                item.VolumeTitle,
                ProofreadingService.CountWords(item.Chapter.Content),
                item.Status))
            .ToList();

        _refreshingChapters = true;
        try
        {
            _chapters.Clear();
            foreach (var item in visible) _chapters.Add(item);
            ChapterList.SelectedItem = _chapters.FirstOrDefault(item => item.Chapter.Id == selectedChapterId)
                                       ?? _chapters.FirstOrDefault();
        }
        finally
        {
            _refreshingChapters = false;
        }

        var allStatuses = _project.Chapters
            .Select(chapter => PublishingService.GetDisplayStatus(_currentTarget, chapter))
            .ToList();
        var published = allStatuses.Count(status => status == PublishingChapterDisplayStatus.Published);
        var changed = allStatuses.Count(status => status == PublishingChapterDisplayStatus.Changed);
        ChapterSummaryText.Text = query.Length == 0 && filter == "All"
            ? $"共 {_project.Chapters.Count:N0} 章 · 按当前书稿顺序"
            : $"显示 {_chapters.Count:N0} / {_project.Chapters.Count:N0} 章";
        PublishedCountText.Text = changed > 0
            ? $"{published:N0} 已发布 · {changed:N0} 有修改"
            : $"{published:N0} 已发布";

        if (ChapterList.SelectedItem is PublishingChapterListItem current)
            _selectedChapter = current.Chapter;
        else
            _selectedChapter = null;
        RefreshChapterDetails(animate: false);
    }

    private void RefreshChapterDetails(bool animate)
    {
        if (_currentProvider is null || _currentTarget is null || _selectedChapter is null)
        {
            _preparedChapter = null;
            _currentValidation = null;
            SelectedChapterTitleText.Text = "选择一个章节";
            SelectedChapterMetaText.Text = "查看平台校验和规范稿件";
            SelectedStatusText.Text = "未选择";
            PreviewTitleBox.Text = string.Empty;
            PreviewContentBox.Text = string.Empty;
            PreviewCountText.Text = string.Empty;
            RemoteChapterIdBox.Text = string.Empty;
            ValidationIssueList.ItemsSource = null;
            ValidationEmptyText.Visibility = Visibility.Collapsed;
            SetValidationAppearance(null);
            RefreshActionAvailability();
            return;
        }

        _preparedChapter = _currentProvider.PrepareChapter(_project, _selectedChapter, _currentTarget);
        var projectValidation = _currentProvider.ValidateProject(_project);
        _currentValidation = new PublishingValidationResult
        {
            Issues = projectValidation.Issues
                .Concat(_preparedChapter.Validation.Issues)
                .ToList(),
        };
        var displayStatus = PublishingService.GetDisplayStatus(_currentTarget, _selectedChapter);
        var volume = _project.Volumes.FirstOrDefault(item => item.Id == _selectedChapter.VolumeId)?.Title ?? "未分卷";
        var chapterState = PublishingService.FindChapterState(_currentTarget, _selectedChapter.Id);

        SelectedChapterTitleText.Text = _selectedChapter.Title;
        var countUnitText = _currentProvider.Descriptor.CountUnit == PublishingCountUnit.Words ? "词" : "字";
        SelectedChapterMetaText.Text = $"{volume} · {_preparedChapter.CharacterCount:N0} {countUnitText} · {_currentProvider.Descriptor.DisplayName}";
        SelectedStatusText.Text = PublishingChapterListItem.GetStatusText(displayStatus);
        SelectedStatusText.Foreground = PublishingChapterListItem.GetStatusForeground(displayStatus);
        PreviewTitleBox.Text = _preparedChapter.Title;
        PreviewContentBox.Text = _preparedChapter.Content;
        PreviewCountText.Text = $"{_preparedChapter.CharacterCount:N0} {countUnitText}";
        RemoteChapterIdBox.Text = chapterState?.RemoteChapterId ?? string.Empty;

        var issueItems = _currentValidation.Issues
            .Select(issue => new PublishingValidationListItem(issue))
            .ToList();
        ValidationIssueList.ItemsSource = issueItems;
        ValidationEmptyText.Visibility = issueItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SetValidationAppearance(_currentValidation);
        RefreshActionAvailability();
        if (animate) AnimateDetailChange();
    }

    private void SetValidationAppearance(PublishingValidationResult? validation)
    {
        if (validation is null)
        {
            ValidationTitleText.Text = "等待校验";
            ValidationSummaryText.Text = "选择章节后自动检查平台规则";
            ValidationIconText.Text = "\uE946";
            ValidationIconBorder.Background = ResourceBrush("PaperSoftBrush", "#F8F9F7");
            ValidationIconText.Foreground = ResourceBrush("InkFaintBrush", "#87908A");
            ValidationPanel.BorderBrush = ResourceBrush("LineBrush", "#E2E6E2");
            return;
        }

        if (!validation.CanContinue)
        {
            ValidationTitleText.Text = "需要处理后再发布";
            ValidationSummaryText.Text = $"{validation.ErrorCount:N0} 个错误 · {validation.WarningCount:N0} 个提醒";
            ValidationIconText.Text = "\uEA39";
            ValidationIconBorder.Background = ResourceBrush("AccentSoftBrush", "#FFF1EF");
            ValidationIconText.Foreground = ResourceBrush("AccentBrush", "#C94F42");
            ValidationPanel.BorderBrush = ResourceBrush("AccentBrush", "#C94F42");
        }
        else if (validation.WarningCount > 0)
        {
            ValidationTitleText.Text = "可以继续，建议先确认提醒";
            ValidationSummaryText.Text = $"没有阻止发布的错误 · {validation.WarningCount:N0} 个提醒";
            ValidationIconText.Text = "\uE7BA";
            ValidationIconBorder.Background = ResourceBrush("AmberSoftBrush", "#FFF6E4");
            ValidationIconText.Foreground = ResourceBrush("AmberBrush", "#9B681C");
            ValidationPanel.BorderBrush = ResourceBrush("AmberBrush", "#9B681C");
        }
        else
        {
            ValidationTitleText.Text = "符合当前平台规则";
            ValidationSummaryText.Text = "没有发现阻止继续的校验问题";
            ValidationIconText.Text = "\uE73E";
            ValidationIconBorder.Background = ResourceBrush("TealSoftBrush", "#EAF5F2");
            ValidationIconText.Foreground = ResourceBrush("TealBrush", "#20756B");
            ValidationPanel.BorderBrush = ResourceBrush("TealBrush", "#20756B");
        }
    }

    private void CopyToClipboard(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            SetFooterStatus($"当前没有可复制的{label}。", FooterStatusKind.Warning);
            return;
        }

        try
        {
            Clipboard.SetText(value);
            SetFooterStatus($"{label}已复制到剪贴板。", FooterStatusKind.Success);
        }
        catch (Exception ex)
        {
            SetFooterStatus($"无法写入剪贴板：{ex.Message}", FooterStatusKind.Error);
        }
    }

    private void UpdateMappingSummary()
    {
        if (_currentTarget is null)
        {
            MappingSummaryText.Text = "尚未填写平台作品信息";
            return;
        }

        var parts = new[]
            {
                _currentTarget.RemoteBookTitle,
                _currentTarget.AccountLabel,
                string.IsNullOrWhiteSpace(_currentTarget.RemoteBookId)
                    ? string.Empty
                    : $"ID {_currentTarget.RemoteBookId}",
            }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();
        MappingSummaryText.Text = parts.Count == 0
            ? "尚未填写平台作品信息"
            : string.Join(" · ", parts);
    }

    private void SetMappingEditorOpen(bool isOpen, bool animate)
    {
        _mappingEditorOpen = isOpen;
        MappingToggleIconText.Text = isOpen ? "\uE70E" : "\uE70D";
        ToggleMappingButton.ToolTip = isOpen ? "收起作品映射" : "编辑作品映射";
        MappingEditorPanel.IsHitTestVisible = isOpen;

        MappingEditorPanel.BeginAnimation(HeightProperty, null);
        MappingEditorPanel.BeginAnimation(OpacityProperty, null);
        if (!animate || !SystemParameters.ClientAreaAnimation)
        {
            MappingEditorPanel.Height = isOpen ? MappingEditorExpandedHeight : 0;
            MappingEditorPanel.Opacity = isOpen ? 1 : 0;
            MappingEditorPanel.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (isOpen) MappingEditorPanel.Visibility = Visibility.Visible;
        var easing = (IEasingFunction)FindResource("InterfaceEase");
        var heightAnimation = new DoubleAnimation(
            MappingEditorPanel.ActualHeight,
            isOpen ? MappingEditorExpandedHeight : 0,
            TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = easing,
        };
        heightAnimation.Completed += (_, _) =>
        {
            if (_mappingEditorOpen != isOpen) return;
            MappingEditorPanel.BeginAnimation(HeightProperty, null);
            MappingEditorPanel.Height = isOpen ? MappingEditorExpandedHeight : 0;
            if (!isOpen) MappingEditorPanel.Visibility = Visibility.Collapsed;
        };
        MappingEditorPanel.BeginAnimation(HeightProperty, heightAnimation);
        MappingEditorPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(
            MappingEditorPanel.Opacity,
            isOpen ? 1 : 0,
            TimeSpan.FromMilliseconds(isOpen ? 170 : 125))
        {
            EasingFunction = easing,
        });
    }

    private static bool TryOpenWebUrl(string? value, out string errorMessage)
    {
        errorMessage = string.Empty;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            errorMessage = "当前平台没有提供有效的网页地址。";
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception error)
        {
            errorMessage = $"无法打开网页：{error.Message}";
            return false;
        }
    }

    private void SetBusy(bool isBusy, string? message = null)
    {
        _isBusy = isBusy;
        BusyProgress.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceGrid.IsEnabled = !isBusy;
        PlatformCombo.IsEnabled = !isBusy;
        ManagePlatformsButton.IsEnabled = !isBusy;
        if (!string.IsNullOrWhiteSpace(message))
            SetFooterStatus(message, FooterStatusKind.Information);
        RefreshActionAvailability();
    }

    private void RefreshActionAvailability()
    {
        var hasProvider = _currentProvider is not null && _currentTarget is not null;
        var canContinue = !_isBusy
                          && _selectedChapter is not null
                          && _currentValidation?.CanContinue == true;
        SaveMappingButton.IsEnabled = !_isBusy && hasProvider;
        ToggleMappingButton.IsEnabled = !_isBusy && hasProvider;
        PrepareButton.IsEnabled = canContinue;
        CopyTitleButton.IsEnabled = canContinue && !string.IsNullOrWhiteSpace(_preparedChapter?.Title);
        CopyContentButton.IsEnabled = canContinue && !string.IsNullOrWhiteSpace(_preparedChapter?.Content);
        OpenPortalButton.IsEnabled = !_isBusy && hasProvider;
        PortalHelpButton.IsEnabled = !_isBusy && hasProvider && !string.IsNullOrWhiteSpace(_currentProvider?.Descriptor.HelpUrl);
        MarkPublishedButton.IsEnabled = canContinue;
        RemoteChapterIdBox.IsEnabled = canContinue;
    }

    private void SetFooterStatus(string message, FooterStatusKind kind)
    {
        FooterStatusText.Text = message;
        switch (kind)
        {
            case FooterStatusKind.Success:
                FooterStatusIcon.Text = "\uE73E";
                FooterStatusIcon.Foreground = ResourceBrush("TealBrush", "#20756B");
                FooterStatusText.Foreground = ResourceBrush("TealBrush", "#20756B");
                break;
            case FooterStatusKind.Warning:
                FooterStatusIcon.Text = "\uE7BA";
                FooterStatusIcon.Foreground = ResourceBrush("AmberBrush", "#9B681C");
                FooterStatusText.Foreground = ResourceBrush("AmberBrush", "#9B681C");
                break;
            case FooterStatusKind.Error:
                FooterStatusIcon.Text = "\uEA39";
                FooterStatusIcon.Foreground = ResourceBrush("AccentBrush", "#C94F42");
                FooterStatusText.Foreground = ResourceBrush("AccentBrush", "#C94F42");
                break;
            default:
                FooterStatusIcon.Text = "\uE946";
                FooterStatusIcon.Foreground = ResourceBrush("InkFaintBrush", "#87908A");
                FooterStatusText.Foreground = ResourceBrush("InkSoftBrush", "#58605B");
                break;
        }
    }

    private void AnimateEntrance()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var easing = (IEasingFunction)FindResource("InterfaceEase");
        RootGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = easing,
        });
        if (RootGrid.RenderTransform is TranslateTransform translate)
        {
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(210))
            {
                EasingFunction = easing,
            });
        }
    }

    private void AnimateDetailChange()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var easing = (IEasingFunction)FindResource("InterfaceEase");
        DetailContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = easing,
        });
        if (DetailContent.RenderTransform is TranslateTransform translate)
        {
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = easing,
            });
        }
    }

    private static Brush ResourceBrush(string key, string fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush) return brush;
        var color = (Color)ColorConverter.ConvertFromString(fallback);
        var created = new SolidColorBrush(color);
        created.Freeze();
        return created;
    }

    private static PublishingPlatformSettingsStore CreatePlatformSettingsStore(
        PublishingStateStore stateStore)
    {
        ArgumentNullException.ThrowIfNull(stateStore);
        var directory = Path.GetDirectoryName(Path.GetFullPath(stateStore.FilePath));
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("发布状态文件缺少数据目录。", nameof(stateStore));
        return new PublishingPlatformSettingsStore(directory);
    }
}

public sealed class PublishingProviderListItem
{
    public PublishingProviderListItem(IPublishingProvider provider)
    {
        Provider = provider;
    }

    public IPublishingProvider Provider { get; }
    public string DisplayName => Provider.Descriptor.DisplayName;
    public string Initial => string.IsNullOrWhiteSpace(DisplayName) ? "渠" : DisplayName[..1];
    public string ModeText => Provider.Descriptor.ConnectionMode == PublishingConnectionMode.Assisted
        ? "辅助发布 · 官方后台"
        : "官方接口连接";
}

public sealed class PublishingChapterListItem
{
    public PublishingChapterListItem(
        Chapter chapter,
        string volumeTitle,
        int characterCount,
        PublishingChapterDisplayStatus status)
    {
        Chapter = chapter;
        Title = chapter.Title;
        Meta = $"{volumeTitle} · {characterCount:N0} 字";
        StatusText = GetStatusText(status);
        StatusForeground = GetStatusForeground(status);
        StatusBackground = GetStatusBackground(status);
    }

    public Chapter Chapter { get; }
    public string Title { get; }
    public string Meta { get; }
    public string StatusText { get; }
    public Brush StatusForeground { get; }
    public Brush StatusBackground { get; }

    public static string GetStatusText(PublishingChapterDisplayStatus status) => status switch
    {
        PublishingChapterDisplayStatus.Prepared => "已准备",
        PublishingChapterDisplayStatus.Scheduled => "已定时",
        PublishingChapterDisplayStatus.Reviewing => "审核中",
        PublishingChapterDisplayStatus.Published => "已发布",
        PublishingChapterDisplayStatus.Changed => "内容有修改",
        PublishingChapterDisplayStatus.Rejected => "未通过",
        PublishingChapterDisplayStatus.Failed => "发布失败",
        _ => "未准备",
    };

    public static Brush GetStatusForeground(PublishingChapterDisplayStatus status) => status switch
    {
        PublishingChapterDisplayStatus.Prepared or PublishingChapterDisplayStatus.Published =>
            PublishingCenterWindowResource.Brush("TealBrush", "#20756B"),
        PublishingChapterDisplayStatus.Scheduled or PublishingChapterDisplayStatus.Reviewing or PublishingChapterDisplayStatus.Changed =>
            PublishingCenterWindowResource.Brush("AmberBrush", "#9B681C"),
        PublishingChapterDisplayStatus.Rejected or PublishingChapterDisplayStatus.Failed =>
            PublishingCenterWindowResource.Brush("AccentBrush", "#C94F42"),
        _ => PublishingCenterWindowResource.Brush("InkSoftBrush", "#58605B"),
    };

    private static Brush GetStatusBackground(PublishingChapterDisplayStatus status) => status switch
    {
        PublishingChapterDisplayStatus.Prepared or PublishingChapterDisplayStatus.Published =>
            PublishingCenterWindowResource.Brush("TealSoftBrush", "#EAF5F2"),
        PublishingChapterDisplayStatus.Scheduled or PublishingChapterDisplayStatus.Reviewing or PublishingChapterDisplayStatus.Changed =>
            PublishingCenterWindowResource.Brush("AmberSoftBrush", "#FFF6E4"),
        PublishingChapterDisplayStatus.Rejected or PublishingChapterDisplayStatus.Failed =>
            PublishingCenterWindowResource.Brush("AccentSoftBrush", "#FFF1EF"),
        _ => PublishingCenterWindowResource.Brush("PaperSoftBrush", "#F8F9F7"),
    };
}

public sealed class PublishingValidationListItem
{
    public PublishingValidationListItem(PublishingValidationIssue issue)
    {
        Message = issue.Message;
        (Icon, Foreground, Background) = issue.Severity switch
        {
            PublishingValidationSeverity.Error =>
                ("!", PublishingCenterWindowResource.Brush("AccentBrush", "#C94F42"), PublishingCenterWindowResource.Brush("AccentSoftBrush", "#FFF1EF")),
            PublishingValidationSeverity.Warning =>
                ("!", PublishingCenterWindowResource.Brush("AmberBrush", "#9B681C"), PublishingCenterWindowResource.Brush("AmberSoftBrush", "#FFF6E4")),
            _ =>
                ("i", PublishingCenterWindowResource.Brush("TealBrush", "#20756B"), PublishingCenterWindowResource.Brush("TealSoftBrush", "#EAF5F2")),
        };
    }

    public string Icon { get; }
    public string Message { get; }
    public Brush Foreground { get; }
    public Brush Background { get; }
}

internal static class PublishingCenterWindowResource
{
    public static Brush Brush(string key, string fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush) return brush;
        var color = (Color)ColorConverter.ConvertFromString(fallback);
        var created = new SolidColorBrush(color);
        created.Freeze();
        return created;
    }
}

internal enum FooterStatusKind
{
    Information,
    Success,
    Warning,
    Error,
}
