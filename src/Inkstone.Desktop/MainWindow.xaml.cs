using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Microsoft.Win32;

namespace Inkstone.Desktop;

public partial class MainWindow : Window
{
    private const double SidebarExpandedWidth = 280;
    private const double SidebarCollapsedWidth = 72;
    private const double InspectorPanelWidth = 335;
    private const double InspectorHostExpandedWidth = 355;
    private const double InspectorHostCollapsedWidth = 72;
    private const double InspectorCollapseThreshold = 1050;
    private const double SidebarCollapseThreshold = 900;
    private readonly ProjectStorage _storage;
    private readonly ProofreadingService _proofreader = new();
    private readonly AiService _aiService = new();
    private readonly ReviewUndoHistory _reviewUndoHistory = new();
    private LibraryBackupService _backupService;
    private readonly BackupSettingsStore _backupSettingsStore;
    private readonly IAiConfigStore _aiConfigStore;
    private readonly IAuthService _authService;
    private readonly EditorPreferencesStore _editorPreferencesStore;
    private readonly AppUpdateSettingsStore _updateSettingsStore;
    private readonly AppUpdateService _appUpdateService = new();
    private readonly WorkspaceSyncService _workspaceSyncService;
    private readonly PublishingStateStore _publishingStateStore;
    private readonly CloudBackupCoordinator _cloudBackupCoordinator;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _responsiveTimer;
    private readonly DispatcherTimer _autoReviewTimer;
    private readonly DispatcherTimer _writingDateTimer;
    private LibraryDocument _library = LibraryDocument.CreateSample();
    private ProjectDocument _project = null!;
    private AiConfig _aiConfig = new();
    private EditorPreferences _editorPreferences = new();
    private AppUpdateSettings _updateSettings = new();
    private BackupSettings _backupSettings = new();
    private AppUpdateCheckResult? _availableUpdate;
    private UserSession? _userSession;
    private bool _isLoading = true;
    private bool _activeChapterNeedsInitialIndent;
    private bool _isFocusMode;
    private bool _isSidebarCollapsed;
    private bool _isSidebarAnimating;
    private bool _isSidebarAutoCollapsed;
    private bool _isSidebarManuallyExpanded;
    private bool _isInspectorCollapsed;
    private bool _isInspectorAnimating;
    private bool _isInspectorAutoCollapsed;
    private bool _isInspectorManuallyExpanded;
    private bool _isNewProjectPanelOpen;
    private string _newProjectReturnView = "Home";
    private bool _isPublishingCenterOpen;
    private string _publishingReturnView = "Home";
    private bool _preservePublishingReturnView;
    private bool _isBusy;
    private bool _isRestoringLibrary;
    private bool _isManualSaveInProgress;
    private bool _isApplyingTypoBatch;
    private readonly HashSet<string> _selectedReviewIssueIds = new(StringComparer.Ordinal);
    private List<ReviewIssueItem> _reviewItems = [];
    private bool _isToolsDrawerOpen;
    private bool _isInspirationDrawerOpen;
    private string _activeInspirationGenerationId = string.Empty;
    private string _lastInspirationDefaultPrompt = string.Empty;
    private KnowledgeEntry? _editingKnowledgeEntry;
    private bool _isNewKnowledgeEntry;
    private bool _knowledgeDeleteArmed;
    private CancellationTokenSource? _reviewCancellation;
    private CancellationTokenSource? _consistencyCancellation;
    private CancellationTokenSource? _inspirationCancellation;
    private CancellationTokenSource? _outlineCancellation;
    private DateOnly _displayedWritingDate = DateOnly.FromDateTime(DateTime.Now);
    private bool _isEditorFindOpen;
    private IReadOnlyList<int> _editorFindMatches = [];
    private int _editorFindMatchIndex = -1;
    private bool _typewriterScrollQueued;
    private CancellationTokenSource? _silentUpdateCancellation;
    private Point _sceneDragStart;
    private string _draggedSceneId = string.Empty;
    private ChapterAnnotationAdorner? _chapterAnnotationAdorner;

    public MainWindow() : this(new ProjectStorage())
    {
    }

    public MainWindow(ProjectStorage storage) : this(
        storage,
        new LocalAuthService((storage ?? throw new ArgumentNullException(nameof(storage))).DataDirectory))
    {
    }

    public MainWindow(ProjectStorage storage, IAuthService authService, UserSession? userSession = null)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        _userSession = userSession;
        _project = _library.ActiveProject;
        _workspaceSyncService = new WorkspaceSyncService(_storage);
        _publishingStateStore = new PublishingStateStore(_storage.DataDirectory);
        _backupService = new LibraryBackupService(_storage);
        _backupSettingsStore = new BackupSettingsStore(_storage.DataDirectory);
        _cloudBackupCoordinator = new CloudBackupCoordinator(_storage.DataDirectory);
        _cloudBackupCoordinator.StatusChanged += CloudBackupCoordinator_StatusChanged;
        _aiConfigStore = new SeparatedAiConfigStore(_storage, new WindowsCredentialSecretStore());
        _editorPreferencesStore = new EditorPreferencesStore(_storage.DataDirectory);
        _updateSettingsStore = new AppUpdateSettingsStore(_storage.DataDirectory);
        _aiService.TokenUsageReported += AiService_TokenUsageReported;
        InitializeComponent();
        InlineNewProjectForm.ProjectCreated += InlineNewProjectForm_ProjectCreated;
        InlineNewProjectForm.Cancelled += InlineNewProjectForm_Cancelled;
        ChapterBodyBox.AddHandler(
            TextCompositionManager.TextInputEvent,
            new TextCompositionEventHandler(ChapterBodyBox_TextInput),
            handledEventsToo: true);
        DataObject.AddPastingHandler(ChapterBodyBox, ChapterBodyBox_Pasting);
        UndoButton.CommandTarget = ChapterBodyBox;
        RedoButton.CommandTarget = ChapterBodyBox;
        ChapterBodyBox.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(ChapterBodyBox_ScrollChanged));
        ChapterBodyBox.SizeChanged += ChapterBodyBox_SizeChanged;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _saveTimer.Tick += SaveTimer_Tick;
        _responsiveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _responsiveTimer.Tick += (_, _) =>
        {
            _responsiveTimer.Stop();
            ApplyResponsiveLayout();
        };
        _autoReviewTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(AiConfig.DefaultAutoReviewIntervalMinutes) };
        _autoReviewTimer.Tick += AutoReviewTimer_Tick;
        _writingDateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _writingDateTimer.Tick += WritingDateTimer_Tick;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            try
            {
                _backupSettings = await _backupSettingsStore.LoadAsync();
                _backupService = CreateBackupService(_backupSettings);
            }
            catch
            {
                _backupSettings = new BackupSettings();
                _backupService = CreateBackupService(_backupSettings);
            }
            await _cloudBackupCoordinator.InitializeAsync(_backupService.BackupDirectory);
            _library = await _storage.LoadLibraryAsync();
            var interruptedTasks = AiTaskCenterService.RecoverInterruptedTasks(_library.AiTasks);
            _project = _library.ActiveProject;
            _aiConfig = await _aiConfigStore.LoadAsync();
            try { _editorPreferences = await _editorPreferencesStore.LoadAsync(); }
            catch { _editorPreferences = new EditorPreferences(); }
            try
            {
                _updateSettings = await _updateSettingsStore.LoadAsync();
                var configuredFeed = ConfiguredUpdateFeedUrl();
                if (string.IsNullOrWhiteSpace(_updateSettings.FeedUrl) && configuredFeed.Length > 0)
                {
                    _updateSettings.FeedUrl = configuredFeed;
                    await _updateSettingsStore.SaveAsync(_updateSettings);
                }
            }
            catch { _updateSettings = new AppUpdateSettings(); }
            _userSession ??= await _authService.GetCurrentSessionAsync();
            RefreshAll();
            ApplyEditorPreferences(_editorPreferences, animate: false);
            RefreshProfileButton();
            RefreshUpdateButton();
            // Materialize schema defaults immediately; the workspace store skips unchanged chapter files.
            await _storage.SaveLibraryAsync(_library);
            try
            {
                var backup = await _backupService.CreateAsync(_library, "startup");
                _cloudBackupCoordinator.QueueUpload(backup);
            }
            catch (Exception backupError) { SetStatus($"自动备份暂不可用：{backupError.Message}", "AmberBrush"); }
            SetStatus("已保存", "TealBrush");
            if (interruptedTasks > 0) SetStatus($"已恢复 {interruptedTasks} 个中断的 AI 任务", "AmberBrush");
        }
        catch (Exception error)
        {
            MessageBox.Show(this, $"读取项目失败：{error.Message}", "砚台", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshAll();
        }
        finally
        {
            _isLoading = false;
        }

        AnimateEntrance(ChapterSidebar, 6);
        AnimateEntrance(WritePanel, 8);
        AnimateEntrance(InspectorPanel, 8);
        AnimateEntrance(AiActionGroup, 4);
        AnimateEntrance(WorkActionGroup, 4);
        AnimateEntrance(SystemMenuButton, 4);
        ApplyResponsiveLayout();
        ConfigureAutoReviewTimer();
        _writingDateTimer.Start();
        _ = CheckForUpdatesSilentlyAsync();
    }

    private async Task CheckForUpdatesSilentlyAsync()
    {
        if (!_updateSettings.AutomaticChecksEnabled || string.IsNullOrWhiteSpace(_updateSettings.FeedUrl)) return;
        if (_updateSettings.LastCheckedAtUtc is { } checkedAt
            && DateTimeOffset.UtcNow - checkedAt < TimeSpan.FromHours(_updateSettings.CheckIntervalHours)) return;

        _silentUpdateCancellation?.Cancel();
        _silentUpdateCancellation?.Dispose();
        _silentUpdateCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            _availableUpdate = await _appUpdateService.CheckAsync(
                _updateSettings.FeedUrl, CurrentAppVersion(), _silentUpdateCancellation.Token);
            _updateSettings.LastCheckedAtUtc = DateTimeOffset.UtcNow;
            await _updateSettingsStore.SaveAsync(_updateSettings);
            RefreshUpdateButton();
        }
        catch (OperationCanceledException)
        {
            UpdateButton.ToolTip = "应用更新 · 自动检查超时，点击重试";
        }
        catch
        {
            UpdateButton.ToolTip = "应用更新 · 自动检查失败，点击重试";
        }
    }

    private async void OpenUpdate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _updateSettings = await _updateSettingsStore.LoadAsync();
            var dialog = new UpdateWindow(
                CurrentAppVersion(), _storage.DataDirectory, _updateSettings,
                _updateSettingsStore, _appUpdateService, _availableUpdate)
            {
                Owner = this,
            };
            dialog.ShowDialog();
            _updateSettings = dialog.Settings;
            _availableUpdate = dialog.LatestResult;
            RefreshUpdateButton();
        }
        catch (Exception error)
        {
            SetStatus($"无法打开更新中心：{error.Message}", "AccentBrush");
        }
    }

    private void RefreshUpdateButton()
    {
        var available = _availableUpdate?.IsUpdateAvailable == true;
        UpdateBadge.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.Header = available
            ? $"应用更新 · v{_availableUpdate!.Manifest.Version}…"
            : "应用更新…";
        UpdateButton.ToolTip = available
            ? $"应用更新 · v{_availableUpdate!.Manifest.Version} 可用"
            : string.IsNullOrWhiteSpace(_updateSettings.FeedUrl)
                ? "应用更新 · 未配置更新源"
                : "应用更新";
        var displayName = _userSession?.DisplayName?.Trim();
        SystemMenuButton.ToolTip = available
            ? $"系统与账户 · v{_availableUpdate!.Manifest.Version} 可更新"
            : string.IsNullOrEmpty(displayName)
                ? "系统与账户"
                : $"系统与账户 · {displayName}";
    }

    private static string CurrentAppVersion()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
        return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }

    private static string ConfiguredUpdateFeedUrl() => Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => string.Equals(attribute.Key, "UpdateFeedUrl", StringComparison.Ordinal))
        ?.Value?.Trim() ?? string.Empty;

    private void OpenEditorExperience_Click(object sender, RoutedEventArgs e)
    {
        var original = _editorPreferences.Copy();
        var dialog = new EditorExperienceWindow(
            _editorPreferences,
            _editorPreferencesStore,
            preview =>
            {
                _editorPreferences = preview;
                ApplyEditorPreferences(preview, animate: true);
            })
        {
            Owner = this,
        };
        if (dialog.ShowDialog() == true && dialog.Result is not null)
            _editorPreferences = dialog.Result;
        else
            _editorPreferences = original;
        ApplyEditorPreferences(_editorPreferences, animate: true);
    }

    private void ApplyEditorPreferences(EditorPreferences preferences, bool animate)
    {
        preferences = EditorPreferences.Normalize(preferences.Copy());
        FontFamily fontFamily;
        try { fontFamily = new FontFamily(preferences.FontFamily); }
        catch { fontFamily = new FontFamily("STSong, SimSun"); }
        ChapterTitleBox.FontFamily = fontFamily;
        ChapterBodyBox.FontFamily = fontFamily;
        ChapterBodyBox.FontSize = preferences.FontSize;
        ChapterBodyBox.SetValue(TextBlock.LineHeightProperty, preferences.LineHeight);

        var previousWidth = double.IsFinite(EditorContentHost.MaxWidth)
            ? EditorContentHost.MaxWidth
            : EditorPreferences.DefaultContentWidth;
        EditorContentHost.MaxWidth = preferences.ContentWidth;
        if (animate && IsLoaded && SystemParameters.ClientAreaAnimation)
        {
            EditorContentHost.BeginAnimation(FrameworkElement.MaxWidthProperty, new DoubleAnimation(
                previousWidth, preferences.ContentWidth, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
                FillBehavior = FillBehavior.Stop,
            });
        }
        else
        {
            EditorContentHost.BeginAnimation(FrameworkElement.MaxWidthProperty, null);
        }

        EditorExperienceButton.ToolTip = $"编辑体验 · {preferences.FontSize:0}px / {preferences.LineHeight:0}px 行距";
        if (preferences.TypewriterMode) KeepCaretCentered();
    }

    private void OpenEditorFind()
    {
        if (!_isEditorFindOpen)
        {
            _isEditorFindOpen = true;
            EditorFindBar.Visibility = Visibility.Visible;
            var fromHeight = Math.Max(0, EditorFindBar.ActualHeight);
            EditorFindBar.Height = 86;
            EditorFindBar.Opacity = 1;
            if (SystemParameters.ClientAreaAnimation)
            {
                EditorFindBar.BeginAnimation(FrameworkElement.HeightProperty, new DoubleAnimation(fromHeight, 86, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
                    FillBehavior = FillBehavior.Stop,
                });
                EditorFindBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            }

            var selectedText = ChapterBodyBox.SelectedText;
            if (selectedText.Length is > 0 and <= 80 && !selectedText.Contains('\n') && !selectedText.Contains('\r'))
                EditorFindQueryBox.Text = selectedText;
            RefreshEditorFindMatches();
        }
        Dispatcher.BeginInvoke(() =>
        {
            EditorFindQueryBox.Focus();
            EditorFindQueryBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void CloseEditorFind_Click(object sender, RoutedEventArgs e) => CloseEditorFind();

    private void CloseEditorFind()
    {
        if (!_isEditorFindOpen) return;
        _isEditorFindOpen = false;
        EditorFindBar.BeginAnimation(FrameworkElement.HeightProperty, null);
        EditorFindBar.BeginAnimation(OpacityProperty, null);
        if (!SystemParameters.ClientAreaAnimation)
        {
            EditorFindBar.Height = 0;
            EditorFindBar.Opacity = 0;
            EditorFindBar.Visibility = Visibility.Collapsed;
            ChapterBodyBox.Focus();
            return;
        }

        var heightAnimation = new DoubleAnimation(EditorFindBar.ActualHeight, 0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
        };
        heightAnimation.Completed += (_, _) =>
        {
            if (_isEditorFindOpen) return;
            EditorFindBar.Height = 0;
            EditorFindBar.Opacity = 0;
            EditorFindBar.Visibility = Visibility.Collapsed;
            ChapterBodyBox.Focus();
        };
        EditorFindBar.BeginAnimation(FrameworkElement.HeightProperty, heightAnimation);
        EditorFindBar.BeginAnimation(OpacityProperty, new DoubleAnimation(EditorFindBar.Opacity, 0, TimeSpan.FromMilliseconds(120)));
    }

    private void EditorFindQueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isEditorFindOpen) RefreshEditorFindMatches();
    }

    private void EditorFindOption_Click(object sender, RoutedEventArgs e) => RefreshEditorFindMatches();

    private void EditorFindQueryBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseEditorFind();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        MoveEditorFind((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
        e.Handled = true;
    }

    private void EditorFindPrevious_Click(object sender, RoutedEventArgs e) => MoveEditorFind(-1);
    private void EditorFindNext_Click(object sender, RoutedEventArgs e) => MoveEditorFind(1);

    private void RefreshEditorFindMatches()
    {
        var query = EditorFindQueryBox.Text;
        _editorFindMatches = ChapterTextEditingService.FindAll(
            ChapterBodyBox.Text, query, EditorFindCaseCheckBox.IsChecked == true);
        if (_editorFindMatches.Count == 0)
        {
            _editorFindMatchIndex = -1;
            EditorFindCountText.Text = query.Length == 0 ? "0 / 0" : "无结果";
            return;
        }

        var caret = ChapterBodyBox.SelectionStart;
        _editorFindMatchIndex = _editorFindMatches
            .Select((position, index) => new { position, index })
            .FirstOrDefault(item => item.position >= caret)?.index ?? 0;
        EditorFindCountText.Text = $"{_editorFindMatchIndex + 1} / {_editorFindMatches.Count}";
    }

    private void MoveEditorFind(int direction)
    {
        if (_editorFindMatches.Count == 0)
        {
            RefreshEditorFindMatches();
            if (_editorFindMatches.Count == 0) return;
        }
        _editorFindMatchIndex = _editorFindMatchIndex < 0
            ? direction >= 0 ? 0 : _editorFindMatches.Count - 1
            : (_editorFindMatchIndex + direction + _editorFindMatches.Count) % _editorFindMatches.Count;
        SelectEditorFindMatch();
    }

    private void SelectEditorFindMatch()
    {
        if (_editorFindMatchIndex < 0 || _editorFindMatchIndex >= _editorFindMatches.Count) return;
        var position = _editorFindMatches[_editorFindMatchIndex];
        ChapterBodyBox.Focus();
        ChapterBodyBox.Select(position, EditorFindQueryBox.Text.Length);
        var line = ChapterBodyBox.GetLineIndexFromCharacterIndex(position);
        if (line >= 0) ChapterBodyBox.ScrollToLine(line);
        EditorFindCountText.Text = $"{_editorFindMatchIndex + 1} / {_editorFindMatches.Count}";
    }

    private void EditorReplaceCurrent_Click(object sender, RoutedEventArgs e)
    {
        var query = EditorFindQueryBox.Text;
        if (query.Length == 0 || _editorFindMatches.Count == 0) return;
        if (_editorFindMatchIndex < 0) _editorFindMatchIndex = 0;
        var position = _editorFindMatches[Math.Clamp(_editorFindMatchIndex, 0, _editorFindMatches.Count - 1)];
        ChapterBodyBox.BeginChange();
        try
        {
            ChapterBodyBox.Select(position, query.Length);
            ChapterBodyBox.SelectedText = EditorReplaceBox.Text;
        }
        finally
        {
            ChapterBodyBox.EndChange();
        }
        RefreshEditorFindMatches();
        SetStatus("已替换当前匹配项", "TealBrush");
    }

    private void EditorReplaceAll_Click(object sender, RoutedEventArgs e)
    {
        var result = ChapterTextEditingService.ReplaceAll(
            ChapterBodyBox.Text,
            EditorFindQueryBox.Text,
            EditorReplaceBox.Text,
            EditorFindCaseCheckBox.IsChecked == true);
        if (result.ReplacementCount == 0) return;
        var caret = ChapterBodyBox.CaretIndex;
        ChapterBodyBox.BeginChange();
        try
        {
            ChapterBodyBox.SelectAll();
            ChapterBodyBox.SelectedText = result.Text;
        }
        finally
        {
            ChapterBodyBox.EndChange();
        }
        ChapterBodyBox.CaretIndex = Math.Min(caret, ChapterBodyBox.Text.Length);
        RefreshEditorFindMatches();
        SetStatus($"已替换 {result.ReplacementCount} 处", "TealBrush");
    }

    private void ChapterBodyBox_SelectionChanged(object sender, RoutedEventArgs e) => KeepCaretCentered();

    private void ChapterBodyBox_TextInput(object sender, TextCompositionEventArgs e)
    {
        if (!_activeChapterNeedsInitialIndent
            || WorkTypeCatalog.IsScriptLike(_project.WorkType)
            || string.IsNullOrWhiteSpace(e.Text)) return;
        _activeChapterNeedsInitialIndent = false;
        if (!_editorPreferences.AutoIndentNewParagraph) return;

        var paragraphStart = FindFirstUnindentedParagraphStart(ChapterBodyBox.Text);
        if (paragraphStart < 0) return;

        const string indent = "　　";
        var selectionStart = ChapterBodyBox.SelectionStart;
        var selectionLength = ChapterBodyBox.SelectionLength;
        ChapterBodyBox.BeginChange();
        try
        {
            ChapterBodyBox.Select(paragraphStart, 0);
            ChapterBodyBox.SelectedText = indent;
            ChapterBodyBox.Select(
                selectionStart >= paragraphStart ? selectionStart + indent.Length : selectionStart,
                selectionLength);
        }
        finally
        {
            ChapterBodyBox.EndChange();
        }
    }

    private void ChapterBodyBox_Pasting(object sender, DataObjectPastingEventArgs e) =>
        _activeChapterNeedsInitialIndent = false;

    private void KeepCaretCentered()
    {
        if (!_editorPreferences.TypewriterMode || _typewriterScrollQueued || !ChapterBodyBox.IsKeyboardFocusWithin) return;
        _typewriterScrollQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _typewriterScrollQueued = false;
            if (!_editorPreferences.TypewriterMode || ChapterBodyBox.LineCount == 0) return;
            var line = ChapterBodyBox.GetLineIndexFromCharacterIndex(ChapterBodyBox.CaretIndex);
            var visibleLines = Math.Max(3, (int)(ChapterBodyBox.ActualHeight / Math.Max(1, _editorPreferences.LineHeight)));
            ChapterBodyBox.ScrollToLine(Math.Max(0, line - visibleLines / 2));
        }, DispatcherPriority.Background);
    }

    private void ChapterBodyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (WorkTypeCatalog.IsScriptLike(_project.WorkType)
            || !_editorPreferences.AutoIndentNewParagraph
            || e.Key != Key.Enter
            || Keyboard.Modifiers != ModifierKeys.None) return;
        var insertionStart = ChapterBodyBox.SelectionStart;
        var beforeCaret = ChapterBodyBox.Text[..insertionStart];
        var lineStart = beforeCaret.LastIndexOf('\n') + 1;
        if (string.IsNullOrWhiteSpace(beforeCaret[lineStart..])) return;
        var paragraphBreak = Environment.NewLine + "　　";
        ChapterBodyBox.BeginChange();
        try
        {
            ChapterBodyBox.SelectedText = paragraphBreak;
            ChapterBodyBox.Select(insertionStart + paragraphBreak.Length, 0);
        }
        finally
        {
            ChapterBodyBox.EndChange();
        }
        e.Handled = true;
    }

    private async void OpenProfile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _userSession ??= await _authService.GetCurrentSessionAsync()
                ?? await _authService.StartLocalSessionAsync(LocalAuthService.DefaultDisplayName);
            var dialog = new ProfileWindow(_authService, _userSession) { Owner = this };
            dialog.ShowDialog();
            _userSession = dialog.CurrentSession;
            RefreshProfileButton();
        }
        catch (Exception error)
        {
            SetStatus($"无法打开本地身份：{error.Message}", "AccentBrush");
        }
    }

    private void RefreshProfileButton()
    {
        var displayName = _userSession?.DisplayName?.Trim();
        ProfileAvatarText.Text = string.IsNullOrEmpty(displayName) ? "本" : displayName[..1];
        ProfileButton.Header = string.IsNullOrEmpty(displayName) ? "本地身份…" : $"{displayName} · 本地身份…";
        ProfileButton.ToolTip = string.IsNullOrEmpty(displayName) ? "本地身份" : $"本地身份：{displayName}";
        if (_availableUpdate?.IsUpdateAvailable != true)
            SystemMenuButton.ToolTip = string.IsNullOrEmpty(displayName) ? "系统与账户" : $"系统与账户 · {displayName}";
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ScheduleResponsiveLayout();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isRestoringLibrary)
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            _ = SaveLibraryNowAsync();
            return;
        }

        if (e.Key == Key.Escape && _isEditorFindOpen)
        {
            CloseEditorFind();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _isNewProjectPanelOpen)
        {
            CancelNewProjectPanel();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _isPublishingCenterOpen)
        {
            PublishingCenterView_BackRequested(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _isInspirationDrawerOpen)
        {
            CloseInspirationDrawer();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _isToolsDrawerOpen)
        {
            CloseWorkspaceTools();
            e.Handled = true;
            return;
        }

        if (e.Key != Key.F || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            var drawerTransform = WorkspaceToolsDrawer.RenderTransform as TranslateTransform;
            if (!_isToolsDrawerOpen || WorkspaceToolsDrawer.Visibility != Visibility.Visible || drawerTransform?.X != 0)
                OpenWorkspaceTools();
            SearchToolTab.IsChecked = true;
            SearchQueryBox.Focus();
            SearchQueryBox.SelectAll();
        }
        else
        {
            OpenEditorFind();
        }
        e.Handled = true;
    }

    private void ScheduleResponsiveLayout()
    {
        _responsiveTimer.Stop();
        _responsiveTimer.Start();
    }

    private void ConfigureAutoReviewTimer()
    {
        _autoReviewTimer.Stop();
        if (!_aiConfig.AutoReviewEnabled) return;
        _aiConfig.AutoReviewIntervalMinutes = AiConfig.NormalizeAutoReviewInterval(_aiConfig.AutoReviewIntervalMinutes);
        _autoReviewTimer.Interval = TimeSpan.FromMinutes(_aiConfig.AutoReviewIntervalMinutes);
        _autoReviewTimer.Start();
    }

    private async void AutoReviewTimer_Tick(object? sender, EventArgs e)
    {
        _autoReviewTimer.Stop();
        try
        {
            await RunAiReviewAsync(automatic: true);
        }
        finally
        {
            ConfigureAutoReviewTimer();
        }
    }

    private void ApplyResponsiveLayout()
    {
        if (_isFocusMode) return;
        if (_isInspectorAnimating || _isSidebarAnimating)
        {
            ScheduleResponsiveLayout();
            return;
        }

        var compactTopBar = ActualWidth < 1020;
        var compactHome = ActualWidth < 920;
        BrandTitlePanel.Visibility = compactTopBar ? Visibility.Collapsed : Visibility.Visible;
        TopSaveStatePanel.Visibility = compactTopBar ? Visibility.Collapsed : Visibility.Visible;
        NewProjectButtonText.Visibility = compactTopBar ? Visibility.Collapsed : Visibility.Visible;
        NewProjectButton.Padding = compactTopBar ? new Thickness(0) : new Thickness(10, 0, 10, 0);
        NewProjectButton.Width = compactTopBar ? 34 : double.NaN;
        PublishingButtonText.Visibility = compactTopBar ? Visibility.Collapsed : Visibility.Visible;
        PublishingButton.Padding = compactTopBar ? new Thickness(0) : new Thickness(9, 0, 9, 0);
        PublishingButton.Width = compactTopBar ? 32 : double.NaN;
        ProjectSwitcher.Width = compactTopBar ? 118 : 144;
        foreach (var navigation in new[] { HomeNav, WriteNav, OutlineNav, ReviewNav, PlanningNav, PublishingNav })
        {
            navigation.MinWidth = compactTopBar ? 40 : 64;
            navigation.Padding = compactTopBar ? new Thickness(6, 0, 6, 0) : new Thickness(10, 0, 10, 0);
        }
        var navigationLabelVisibility = compactTopBar ? Visibility.Collapsed : Visibility.Visible;
        HomeNavLabel.Visibility = navigationLabelVisibility;
        WriteNavLabel.Visibility = navigationLabelVisibility;
        OutlineNavLabel.Visibility = navigationLabelVisibility;
        ReviewNavLabel.Visibility = navigationLabelVisibility;
        PlanningNavLabel.Visibility = navigationLabelVisibility;
        PublishingNavLabel.Visibility = navigationLabelVisibility;
        var navigationIconMargin = compactTopBar ? new Thickness(0) : new Thickness(0, 0, 5, 0);
        HomeNavIcon.Margin = navigationIconMargin;
        WriteNavIcon.Margin = navigationIconMargin;
        OutlineNavIcon.Margin = navigationIconMargin;
        ReviewNavIcon.Margin = navigationIconMargin;
        PlanningNavIcon.Margin = navigationIconMargin;
        PublishingNavIcon.Margin = navigationIconMargin;
        RefreshAiTaskChrome();

        HomeContentGrid.Margin = compactHome
            ? new Thickness(24, 24, 24, 30)
            : new Thickness(48, 34, 48, 44);
        HomeCoverColumn.Width = compactHome ? new GridLength(180) : new GridLength(220);
        HomeHeroGutterColumn.Width = compactHome ? new GridLength(24) : new GridLength(36);
        HomeCoverFrame.Width = compactHome ? 180 : 220;
        HomeCoverFrame.Height = compactHome ? 270 : 330;
        HomeGeneratedCover.Margin = compactHome ? new Thickness(18) : new Thickness(24, 24, 22, 22);
        HomeDetailsPanel.MinHeight = compactHome ? 270 : 330;
        OutlineHeaderBorder.Padding = compactHome
            ? new Thickness(14, 0, 14, 0)
            : new Thickness(32, 0, 32, 0);
        OutlineTabsHint.Visibility = compactHome ? Visibility.Collapsed : Visibility.Visible;
        OutlineMainTitleText.FontSize = compactHome ? 20 : 25;
        OutlineProgressBar.Visibility = compactHome ? Visibility.Collapsed : Visibility.Visible;
        OutlinePrimaryActionText.Visibility = compactHome ? Visibility.Collapsed : Visibility.Visible;
        OutlineGenerateActionText.Visibility = compactHome ? Visibility.Collapsed : Visibility.Visible;
        OutlinePrimaryActionGlyph.Margin = compactHome ? new Thickness(0) : new Thickness(0, 0, 7, 0);
        OutlineGenerateGlyph.Margin = compactHome ? new Thickness(0) : new Thickness(0, 0, 7, 0);
        OutlinePrimaryActionButton.Width = compactHome ? 42 : double.NaN;
        GenerateOutlineButton.Width = compactHome ? 42 : double.NaN;

        if (ActualWidth < InspectorCollapseThreshold)
        {
            if (!_isInspectorManuallyExpanded && !_isInspectorCollapsed && !_isInspectorAnimating)
            {
                _isInspectorAutoCollapsed = true;
                SetInspectorCollapsed(true);
            }
        }
        else
        {
            _isInspectorManuallyExpanded = false;
            if (_isInspectorAutoCollapsed && _isInspectorCollapsed && !_isInspectorAnimating)
            {
                _isInspectorAutoCollapsed = false;
                SetInspectorCollapsed(false);
            }
        }

        if (ActualWidth < SidebarCollapseThreshold)
        {
            if (!_isSidebarManuallyExpanded && !_isSidebarCollapsed && !_isSidebarAnimating)
            {
                _isSidebarAutoCollapsed = true;
                SetSidebarCollapsed(true);
            }
        }
        else
        {
            _isSidebarManuallyExpanded = false;
            if (_isSidebarAutoCollapsed && _isSidebarCollapsed && !_isSidebarAnimating)
            {
                _isSidebarAutoCollapsed = false;
                SetSidebarCollapsed(false);
            }
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isLoading) return;
        if (_isRestoringLibrary)
        {
            e.Cancel = true;
            return;
        }

        _saveTimer.Stop();
        try
        {
            _storage.SaveLibrary(_library);
        }
        catch (Exception error)
        {
            var choice = MessageBox.Show(
                this,
                $"关闭前保存失败，当前修改尚未写入。\n\n{error.Message}\n\n选择“是”仍然退出并放弃未保存修改；选择“否”取消退出，可检查问题后按 Ctrl+S 重试。",
                "保存失败",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (choice != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                SetStatus("保存失败 · 当前修改尚未写入", "AccentBrush");
                return;
            }
        }

        _reviewCancellation?.Cancel();
        _consistencyCancellation?.Cancel();
        _inspirationCancellation?.Cancel();
        _responsiveTimer.Stop();
        _autoReviewTimer.Stop();
        _writingDateTimer.Stop();
        _silentUpdateCancellation?.Cancel();
        _silentUpdateCancellation?.Dispose();
        _appUpdateService.Dispose();
        _cloudBackupCoordinator.Dispose();
    }

    private void RefreshAll()
    {
        var wasLoading = _isLoading;
        _isLoading = true;
        RefreshWorkTypeChrome();
        RefreshProjectSwitcher();
        ProjectTitleBox.Text = _project.Title;
        StoryPremiseBox.Text = _project.Premise;
        ResetUndoHistory(ProjectTitleBox);
        ResetUndoHistory(StoryPremiseBox);
        RefreshVolumeSelectors();
        RefreshChapterList();
        RefreshActiveChapter();
        RefreshProjectMeta();
        RefreshHome();
        RefreshWritingProgress();
        RefreshOutline();
        RefreshPlanning();
        RefreshInspirationBadge();
        RefreshAiTaskChrome();
        _isLoading = wasLoading;
        if (_isToolsDrawerOpen) RefreshToolData();
        if (_isInspirationDrawerOpen) RefreshInspirationDrawer();
    }

    private void RefreshWritingWorkspace()
    {
        var wasLoading = _isLoading;
        _isLoading = true;
        RefreshWorkTypeChrome();
        RefreshVolumeSelectors();
        RefreshChapterList();
        RefreshActiveChapter();
        RefreshProjectMeta();
        RefreshHome();
        RefreshWritingProgress();
        _isLoading = wasLoading;
    }

    private void RefreshWorkTypeChrome()
    {
        var descriptor = WorkTypeCatalog.Get(_project.WorkType);
        var isScriptLike = WorkTypeCatalog.IsScriptLike(_project.WorkType);
        ChapterNoteLabel.Text = $"本{descriptor.UnitLabel}意图";
        OutlineChapterTab.Content = WorkTypeCatalog.UnitOutlineLabel(_project.WorkType);
        ChapterOutlinePurposeLabel.Text = isScriptLike ? "场次目的" : "章节作用";
        ChapterOutlineSummaryLabel.Text = isScriptLike ? "场次概述" : "本章概述";
        ChapterOutlineOpeningLabel.Text = isScriptLike ? "开场与场景引入" : "开场与切入";
        ChapterOutlineDevelopmentLabel.Text = isScriptLike ? "场面推进" : "冲突推进";
        ChapterOutlineTurningLabel.Text = isScriptLike ? "关键场面变化" : "关键转折";
        ChapterOutlineEndingLabel.Text = isScriptLike ? "场次结尾 / 悬念" : "章末结果与钩子";
        OutlineTabsHint.Text = isScriptLike
            ? "总纲定方向，场次细纲安排场面，伏笔负责前后呼应"
            : "总纲定方向，细纲落到章节，伏笔负责前后呼应";
        UnitHeadingText.Text = descriptor.UnitLabelPlural;
        AddUnitButtonText.Text = $"新建{descriptor.UnitLabel}";
        AddUnitIconButton.ToolTip = $"新建{descriptor.UnitLabel}";
        AddUnitButton.ToolTip = $"新建{descriptor.UnitLabel}";
        VolumeCombo.ToolTip = $"切换{descriptor.ContainerLabel}";
        VolumeMenuButton.ToolTip = $"管理{descriptor.ContainerLabel}";
        NewVolumeMenuItem.Header = $"新建{descriptor.ContainerLabel}…";
        RenameVolumeMenuItem.Header = $"重命名当前{descriptor.ContainerLabel}…";
        DeleteVolumeMenuItem.Header = $"删除当前{descriptor.ContainerLabel}…";
        SidebarCollapseButton.ToolTip = $"收起{descriptor.UnitLabelPlural}面板";
        SidebarExpandButton.ToolTip = $"展开{descriptor.UnitLabelPlural}面板";
        ChapterTitleImageButton.Visibility = isScriptLike ? Visibility.Collapsed : Visibility.Visible;
        ScreenplayFormatButton.Visibility = isScriptLike ? Visibility.Visible : Visibility.Collapsed;
        ExportFountainMenuItem.Visibility = isScriptLike ? Visibility.Visible : Visibility.Collapsed;
        PublishingButton.Visibility = _project.WorkType == WorkType.Novel && !_isPublishingCenterOpen ? Visibility.Visible : Visibility.Collapsed;
        PublishingExportMenuItem.Visibility = _project.WorkType == WorkType.Novel ? Visibility.Visible : Visibility.Collapsed;
        PublishingNav.Visibility = _project.WorkType == WorkType.Novel ? Visibility.Visible : Visibility.Collapsed;
        ProjectTitleBox.ToolTip = $"{descriptor.Label}名称";
        StoryPremiseBox.ToolTip = _project.WorkType switch
        {
            WorkType.Screenplay => "故事梗概 / Logline",
            WorkType.StagePlay => "戏剧梗概",
            WorkType.Essay => "主题 / 核心观点",
            _ => "故事核心",
        };
    }

    private void RefreshProjectSwitcher()
    {
        ProjectSwitcher.ItemsSource = null;
        ProjectSwitcher.ItemsSource = _library.Projects;
        ProjectSwitcher.SelectedItem = _project;
    }

    private List<Chapter> GetOrderedChapters()
    {
        var ordered = new List<Chapter>(_project.Chapters.Count);
        foreach (var volume in _project.Volumes)
            ordered.AddRange(_project.Chapters.Where(chapter => chapter.VolumeId == volume.Id));

        var includedIds = ordered.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        ordered.AddRange(_project.Chapters.Where(chapter => !includedIds.Contains(chapter.Id)));
        return ordered;
    }

    private void RefreshVolumeSelectors()
    {
        var workType = WorkTypeCatalog.Get(_project.WorkType);
        var items = _project.Volumes.Select((volume, index) => new VolumeListItem
        {
            Id = volume.Id,
            Title = volume.Title,
            DisplayText = $"{volume.Title}  ·  {_project.Chapters.Count(chapter => chapter.VolumeId == volume.Id)}{workType.UnitLabelPlural}",
        }).ToList();

        VolumeCombo.ItemsSource = null;
        VolumeCombo.ItemsSource = items;
        ChapterVolumeCombo.ItemsSource = null;
        ChapterVolumeCombo.ItemsSource = items;
        VolumeCombo.SelectedItem = items.FirstOrDefault(item => item.Id == _project.ActiveVolumeId) ?? items.FirstOrDefault();
        ChapterVolumeCombo.SelectedItem = items.FirstOrDefault(item => item.Id == _project.ActiveChapter.VolumeId) ?? items.FirstOrDefault();
    }

    private void RefreshChapterList()
    {
        var workType = WorkTypeCatalog.Get(_project.WorkType);
        var items = GetOrderedChapters()
            .Select((chapter, index) => new { Chapter = chapter, Index = index })
            .Where(item => item.Chapter.VolumeId == _project.ActiveVolumeId)
            .Select(item => new ChapterListItem
            {
                Id = item.Chapter.Id,
                Number = (item.Index + 1).ToString("00"),
                Title = string.IsNullOrWhiteSpace(item.Chapter.Title) ? "未命名章节" : item.Chapter.Title,
                Meta = $"{ProofreadingService.CountWords(item.Chapter.Content):N0} 字 · {StatusLabel(item.Chapter.Status)}",
                StatusBrush = StatusBrush(item.Chapter.Status),
                PlanningSceneActionVisibility = WorkTypeCatalog.IsScriptLike(_project.WorkType) ? Visibility.Collapsed : Visibility.Visible,
                Scenes = WorkTypeCatalog.IsScriptLike(_project.WorkType)
                    ? []
                    : item.Chapter.Scenes.Select((scene, sceneIndex) => new SceneListItem(
                        scene,
                        item.Chapter.Id,
                        SceneStatusBrush(scene.Status),
                        sceneIndex < item.Chapter.Scenes.Count - 1)).ToList(),
            }).ToList();
        ChapterList.ItemsSource = items;
        ChapterList.SelectedItem = items.FirstOrDefault(item => item.Id == _project.ActiveChapterId) ?? items.FirstOrDefault();
    }

    private void RefreshActiveChapter()
    {
        if (_project.Chapters.Count == 0) return;
        var chapter = _project.ActiveChapter;
        var wasLoading = _isLoading;
        _isLoading = true;
        _project.ActiveVolumeId = chapter.VolumeId;
        ClearReviewStatus();
        UpdateChapterContext();
        VolumeCombo.SelectedItem = VolumeCombo.Items.OfType<VolumeListItem>().FirstOrDefault(item => item.Id == chapter.VolumeId);
        ChapterVolumeCombo.SelectedItem = ChapterVolumeCombo.Items.OfType<VolumeListItem>().FirstOrDefault(item => item.Id == chapter.VolumeId);
        ChapterTitleBox.Text = chapter.Title;
        ChapterBodyBox.Text = chapter.Content;
        _activeChapterNeedsInitialIndent = string.IsNullOrWhiteSpace(chapter.Content);
        ChapterNoteBox.Text = chapter.Note;
        ResetUndoHistory(ChapterTitleBox);
        ResetUndoHistory(ChapterBodyBox);
        ResetUndoHistory(ChapterNoteBox);
        ChapterStatusCombo.SelectedIndex = chapter.Status switch
        {
            ChapterStatus.Draft => 0,
            ChapterStatus.Revising => 1,
            ChapterStatus.Done => 2,
            _ => 0,
        };
        RememberReviewState(_project, chapter);
        RefreshWordStats();
        RefreshChapterTitleImageButton();
        RefreshChapterAnnotationHighlights();
        RefreshReview();
        if (_isEditorFindOpen) RefreshEditorFindMatches();
        if (_isInspirationDrawerOpen) RefreshInspirationDrawer();
        _isLoading = wasLoading;
    }

    private void UpdateChapterContext()
    {
        var workType = WorkTypeCatalog.Get(_project.WorkType);
        var chapter = _project.ActiveChapter;
        var chapters = GetOrderedChapters();
        var chapterIndex = chapters.IndexOf(chapter);
        var volumeIndex = _project.Volumes.FindIndex(volume => volume.Id == chapter.VolumeId);
        var volume = _project.Volumes[Math.Max(0, volumeIndex)];
        var unitNumber = WorkTypeCatalog.IsScriptLike(_project.WorkType)
            ? $"第 {chapterIndex + 1} {workType.UnitLabel}"
            : $"第{ToChineseNumber(chapterIndex + 1)}{workType.UnitLabel}";
        ChapterKickerText.Text = $"{volume.Title}  ·  {unitNumber}  /  {StatusLabel(chapter.Status)}";
        InspectorChapterText.Text = $"{volume.Title} · {unitNumber}";
        CollapsedChapterNumberText.Text = (chapterIndex + 1).ToString("00");
        CollapsedVolumeText.Text = $"{workType.ContainerLabel}{volumeIndex + 1:00} · {workType.UnitLabel}";
        PreviousChapterButton.ToolTip = $"上一{workType.UnitLabel}";
        NextChapterButton.ToolTip = $"下一{workType.UnitLabel}";
        DeleteUnitButton.ToolTip = $"删除{workType.UnitLabel}";
        CollapsedStatusDot.Fill = StatusBrush(chapter.Status);
        PreviousChapterButton.IsEnabled = chapterIndex > 0;
        NextChapterButton.IsEnabled = chapterIndex < chapters.Count - 1;
    }

    private void RefreshChapterTitleImageButton()
    {
        var hasImage = _project.Chapters.Count > 0
            && !string.IsNullOrWhiteSpace(_project.ActiveChapter.TitleImageData);
        ChapterTitleImageGlyph.Foreground = hasImage
            ? (Brush)FindResource("TealBrush")
            : (Brush)FindResource("InkBrush");
        ChapterTitleImageButton.ToolTip = hasImage ? "章节题图 · 已设置" : "章节题图";
        RemoveChapterTitleImageMenuItem.IsEnabled = hasImage;
    }

    private void ChapterTitleImageMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private void ChooseChapterTitleImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择章节题图",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|所有文件|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var imported = NovelCoverImage.Import(dialog.FileName);
            _project.ActiveChapter.TitleImageData = imported.Data;
            _project.ActiveChapter.TitleImageMimeType = imported.MimeType;
            RefreshChapterTitleImageButton();
            ScheduleSave();
            SetStatus("章节题图已更新", "TealBrush");
        }
        catch (Exception error)
        {
            SetStatus($"题图读取失败：{error.Message}", "AccentBrush");
        }
    }

    private void RemoveChapterTitleImage_Click(object sender, RoutedEventArgs e)
    {
        _project.ActiveChapter.TitleImageData = string.Empty;
        _project.ActiveChapter.TitleImageMimeType = string.Empty;
        RefreshChapterTitleImageButton();
        ScheduleSave();
        SetStatus("章节题图已移除", "TealBrush");
    }

    private void RefreshWordStats()
    {
        var words = ProofreadingService.CountWords(_project.ActiveChapter.Content);
        CurrentWordsRun.Text = words.ToString("N0");
        CollapsedWordCountText.Text = words >= 10000 ? $"{words / 1000d:0.#}k" : words.ToString();
        ReadingTimeRun.Text = Math.Max(1, (int)Math.Ceiling(words / 500d)).ToString();
    }

    private void RefreshProjectMeta()
    {
        var workType = WorkTypeCatalog.Get(_project.WorkType);
        var totalWords = _project.Chapters.Sum(chapter => ProofreadingService.CountWords(chapter.Content));
        var completed = _project.Chapters.Count(chapter => chapter.Status == ChapterStatus.Done);
        TotalWordsRun.Text = totalWords.ToString("N0");
        ChapterProgressRun.Text = $"{completed}/{_project.Chapters.Count}";
        UnitProgressSuffixRun.Text = $" {workType.UnitLabelPlural}完成";
        ProjectProgressBar.Maximum = Math.Max(1, _project.Chapters.Count);
        ProjectProgressBar.Value = completed;
        CollapsedProjectProgressBar.Maximum = Math.Max(1, _project.Chapters.Count);
        CollapsedProjectProgressBar.Value = completed;
        RefreshHomeStatistics(totalWords, completed);
    }

    private void RefreshHome()
    {
        if (!IsLoaded && HomeTitleText is null) return;
        _project.Profile ??= new NovelProfile();
        var profile = _project.Profile;
        var title = string.IsNullOrWhiteSpace(_project.Title) ? "未命名作品" : _project.Title.Trim();
        var author = string.IsNullOrWhiteSpace(profile.Author) ? "未设置作者" : profile.Author;
        var genre = string.IsNullOrWhiteSpace(profile.Genre) ? "未设置题材" : profile.Genre;
        var descriptor = WorkTypeCatalog.Get(_project.WorkType);
        var status = _project.WorkType == WorkType.Novel
            ? string.IsNullOrWhiteSpace(profile.SerializationStatus) ? "连载中" : profile.SerializationStatus
            : "创作中";

        HomeTitleText.Text = title;
        HomeTypeLabel.Text = descriptor.Label;
        HomeAuthorText.Text = author;
        HomeGenreText.Text = genre;
        HomeStatusText.Text = status;
        HomeSynopsisHeading.Text = descriptor.HomeDescriptionLabel;
        HomeSynopsisText.Text = string.IsNullOrWhiteSpace(profile.Synopsis) ? $"还没有填写{descriptor.HomeDescriptionLabel}。" : profile.Synopsis;
        HomePremiseHeading.Text = _project.WorkType switch
        {
            WorkType.Screenplay => "故事梗概",
            WorkType.StagePlay => "戏剧梗概",
            WorkType.Essay => "主题 / 核心观点",
            _ => "故事核心",
        };
        HomePremiseText.Text = string.IsNullOrWhiteSpace(_project.Premise) ? $"还没有填写{HomePremiseHeading.Text}。" : _project.Premise;
        HomeUpdatedText.Text = $"更新于 {_project.UpdatedAt.ToLocalTime():MM月dd日 HH:mm}";
        HomeStatusDot.Fill = (Brush)FindResource(status switch
        {
            "暂停更新" => "AmberBrush",
            "筹备中" => "LineStrongBrush",
            _ => "TealBrush",
        });
        HomeTagList.ItemsSource = profile.Tags.Count == 0 ? new[] { "暂无标签" } : profile.Tags;

        HomeCoverTitleText.Text = title;
        HomeCoverTitleText.FontSize = title.Length switch { > 14 => 21, > 9 => 25, _ => 30 };
        HomeCoverGenreText.Text = string.IsNullOrWhiteSpace(profile.Genre) ? descriptor.Label : profile.Genre;
        HomeCoverAuthorText.Text = string.IsNullOrWhiteSpace(profile.Author) ? "作者未署名" : profile.Author;
        var palette = NovelCoverImage.Palette(profile.Genre, title);
        HomeCoverFrame.Background = new SolidColorBrush(palette.Background);
        HomeCoverAccent.Background = new SolidColorBrush(palette.Accent);
        var cover = NovelCoverImage.Decode(profile.CoverImageData);
        HomeCoverImage.Source = cover;
        HomeCoverImage.Visibility = cover is null ? Visibility.Collapsed : Visibility.Visible;
        HomeGeneratedCover.Visibility = cover is null ? Visibility.Visible : Visibility.Collapsed;

        HomeUnitCountLabel.Text = descriptor.UnitLabelPlural;
        HomeContainerCountLabel.Text = $"{descriptor.ContainerLabel}数";
        HomeCompletedLabel.Text = $"{descriptor.UnitLabelPlural}完成";
        HomeRecentHeading.Text = descriptor.HomeRecentLabel;

        var chapters = GetOrderedChapters();
        var recent = chapters
            .Select((chapter, index) => new { Chapter = chapter, Index = index })
            .Reverse()
            .Take(5)
            .Select(item =>
            {
                var volume = _project.Volumes.FirstOrDefault(entry => entry.Id == item.Chapter.VolumeId);
                return new HomeRecentChapterItem
                {
                    Id = item.Chapter.Id,
                    Title = string.IsNullOrWhiteSpace(item.Chapter.Title) ? $"第 {item.Index + 1} 章" : item.Chapter.Title,
                    Meta = $"{volume?.Title ?? "未分卷"} · {ProofreadingService.CountWords(item.Chapter.Content):N0} 字 · {StatusLabel(item.Chapter.Status)}",
                };
            })
            .ToList();
        HomeRecentChapterList.ItemsSource = recent;
        HomeRecentCountText.Text = $"共 {_project.Chapters.Count} {descriptor.UnitLabelPlural}";
        var totalWords = _project.Chapters.Sum(chapter => ProofreadingService.CountWords(chapter.Content));
        var completed = _project.Chapters.Count(chapter => chapter.Status == ChapterStatus.Done);
        RefreshHomeStatistics(totalWords, completed);
    }

    private void RefreshHomeStatistics(int totalWords, int completed)
    {
        if (HomeWordCountText is null) return;
        HomeWordCountText.Text = totalWords.ToString("N0");
        HomeChapterCountText.Text = _project.Chapters.Count.ToString("N0");
        HomeVolumeCountText.Text = _project.Volumes.Count.ToString("N0");
        var completion = _project.Chapters.Count == 0 ? 0 : (int)Math.Round(completed * 100d / _project.Chapters.Count);
        HomeCompletionText.Text = $"{completion}%";

        var target = _project.Profile?.TargetWordCount ?? 0;
        if (target > 0)
        {
            var progress = Math.Min(100, (int)Math.Round(totalWords * 100d / target));
            HomeProgressBar.Maximum = Math.Max(1, target);
            HomeProgressBar.Value = Math.Min(totalWords, target);
            HomeProgressText.Text = $"{totalWords:N0} / {target:N0} 字 · {progress}%";
        }
        else
        {
            HomeProgressBar.Maximum = Math.Max(1, _project.Chapters.Count);
            HomeProgressBar.Value = completed;
            HomeProgressText.Text = $"{completed}/{_project.Chapters.Count} 章完成";
        }
    }

    private void RefreshWritingProgress(bool animate = false)
    {
        _displayedWritingDate = DateOnly.FromDateTime(DateTime.Now);
        var summary = WritingStatisticsService.GetSummary(_library.WritingStatistics, _displayedWritingDate);
        var previousValue = DailyGoalProgressBar.Value;
        DailyGoalProgressBar.BeginAnimation(ProgressBar.ValueProperty, null);
        DailyGoalProgressBar.Maximum = Math.Max(1, summary.DailyGoal);
        var targetValue = Math.Min(summary.TodayWords, summary.DailyGoal);
        if (animate && targetValue > previousValue)
        {
            DailyGoalProgressBar.BeginAnimation(ProgressBar.ValueProperty, new DoubleAnimation(
                Math.Min(previousValue, summary.DailyGoal),
                targetValue,
                TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
                FillBehavior = FillBehavior.Stop,
            });
        }
        DailyGoalProgressBar.Value = targetValue;

        TodayWritingText.Text = $"今日 {summary.TodayWords:N0} / {summary.DailyGoal:N0}";
        var activeSprint = WritingStatisticsService.GetActiveSprint(_library.WritingStatistics, _project.Id);
        var sprintSummary = activeSprint is null
            ? null
            : WritingStatisticsService.SummarizeSprint(activeSprint, DateTimeOffset.Now);
        WritingStreakText.Text = sprintSummary is null
            ? summary.CurrentStreak > 0 ? $"连续 {summary.CurrentStreak} 天" : "今天开始"
            : $"{sprintSummary.Remaining:mm\\:ss} · {sprintSummary.WordsPerHour:N0}/时";
        WritingGoalGlyph.Text = summary.GoalCompleted ? "\uE73E" : "\uE9D2";
        CollapsedTodayWritingText.Text = CompactNumber(summary.TodayWords);
        var tooltip = sprintSummary is null
            ? $"今日写作 {summary.TodayWords:N0} / {summary.DailyGoal:N0} 字 · 连续 {summary.CurrentStreak} 天"
            : $"写作冲刺剩余 {sprintSummary.Remaining:mm\\:ss} · {sprintSummary.WordsWritten:N0} 字 · {sprintSummary.WordsPerHour:N0} 字/小时";
        WritingStatsButton.ToolTip = tooltip;
        CollapsedWritingStatsButton.ToolTip = tooltip;
    }

    private void WritingDateTimer_Tick(object? sender, EventArgs e)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var completed = WritingStatisticsService.CompleteExpiredSprint(_library.WritingStatistics, DateTimeOffset.Now);
        if (completed)
        {
            ScheduleSave();
            SetStatus("写作冲刺已完成", "TealBrush");
        }
        if (today != _displayedWritingDate
            || completed
            || WritingStatisticsService.GetActiveSprint(_library.WritingStatistics, _project.Id) is not null)
            RefreshWritingProgress();
    }

    private void OpenWritingGoal_Click(object sender, RoutedEventArgs e)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var dialog = new WritingDashboardWindow(_library.WritingStatistics, _project, today, DateTimeOffset.Now) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        _library.WritingStatistics.DailyGoal = dialog.ResultDailyGoal;
        _project.Profile.TargetWordCount = dialog.ResultTargetWordCount;
        _project.Profile.Deadline = dialog.ResultDeadline;
        if (dialog.SprintCommand == WritingSprintCommand.Start)
        {
            WritingStatisticsService.StartSprint(
                _library.WritingStatistics,
                _project.Id,
                _project.ActiveChapter.Id,
                dialog.SprintMinutes,
                dialog.SprintTargetWords,
                DateTimeOffset.Now);
        }
        else if (dialog.SprintCommand == WritingSprintCommand.Stop
                 && WritingStatisticsService.GetActiveSprint(_library.WritingStatistics, _project.Id) is { } sprint)
        {
            WritingStatisticsService.FinishSprint(sprint, WritingSprintStatus.Cancelled, DateTimeOffset.Now);
        }
        RefreshWritingProgress(animate: true);
        RefreshHome();
        ScheduleSave();
        SetStatus(dialog.SprintCommand == WritingSprintCommand.Start
            ? $"写作冲刺已开始 · {dialog.SprintMinutes} 分钟"
            : dialog.SprintCommand == WritingSprintCommand.Stop
                ? "写作冲刺已结束"
                : "写作目标已更新", "TealBrush");
    }

    private static string CompactNumber(int value) => value >= 10000 ? $"{value / 1000d:0.#}k" : value.ToString("N0");

    private void RefreshOutline()
    {
        var items = _project.Outline.Select(item => new OutlineCardItem(item, _project)).ToList();
        SetupList.ItemsSource = items.Where(item => item.Stage == OutlineStage.Setup).ToList();
        RisingList.ItemsSource = items.Where(item => item.Stage == OutlineStage.Rising).ToList();
        ClimaxList.ItemsSource = items.Where(item => item.Stage == OutlineStage.Climax).ToList();
        EndingList.ItemsSource = items.Where(item => item.Stage == OutlineStage.Ending).ToList();

        var summary = OutlinePlanningService.Summarize(_project);
        OutlineSummaryText.Text = summary.Total == 0
            ? "还没有情节点 · 从故事核心开始规划"
            : $"{summary.Total} 个情节点 · {summary.Writing} 个写作中 · 完成度 {summary.CompletionPercent}%";
        OutlineProgressBar.Value = summary.CompletionPercent;
        SetupOutlineCountText.Text = StageCount(summary, OutlineStage.Setup);
        RisingOutlineCountText.Text = StageCount(summary, OutlineStage.Rising);
        ClimaxOutlineCountText.Text = StageCount(summary, OutlineStage.Climax);
        EndingOutlineCountText.Text = StageCount(summary, OutlineStage.Ending);
        RefreshChapterOutlineList();
        RefreshOutlineForeshadowing();
        ApplyOutlineCenterMode();
    }

    private static string StageCount(OutlineSummary summary, OutlineStage stage)
    {
        var item = summary.Stages.First(entry => entry.Stage == stage);
        return item.Done == 0 ? item.Total.ToString() : $"{item.Done}/{item.Total}";
    }

    private string SelectedOutlineCenterMode() => OutlineChapterTab.IsChecked == true
        ? "Chapter"
        : OutlineForeshadowingTab.IsChecked == true ? "Foreshadowing" : "Master";

    private void OutlineTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyOutlineCenterMode();
        RefreshOutlineHeader();
        var active = SelectedOutlineCenterMode() switch
        {
            "Chapter" => ChapterOutlineView,
            "Foreshadowing" => OutlineForeshadowingView,
            _ => MasterOutlineView,
        };
        AnimateEntrance(active, 7);
    }

    private void ApplyOutlineCenterMode()
    {
        var mode = SelectedOutlineCenterMode();
        MasterOutlineView.Visibility = mode == "Master" ? Visibility.Visible : Visibility.Collapsed;
        ChapterOutlineView.Visibility = mode == "Chapter" ? Visibility.Visible : Visibility.Collapsed;
        OutlineForeshadowingView.Visibility = mode == "Foreshadowing" ? Visibility.Visible : Visibility.Collapsed;
        GenerateOutlineButton.Visibility = mode == "Master" ? Visibility.Visible : Visibility.Collapsed;
        (OutlinePrimaryActionText.Text, OutlinePrimaryActionGlyph.Text) = mode switch
        {
            "Chapter" => ("打开正文", "\uE70F"),
            "Foreshadowing" => ("添加伏笔", "\uE710"),
            _ => ("添加情节点", "\uE710"),
        };
        RefreshOutlineHeader();
    }

    private void RefreshOutlineHeader()
    {
        var mode = SelectedOutlineCenterMode();
        if (mode == "Chapter")
        {
            var chapterSummaries = _project.Chapters
                .Select(chapter => OutlinePlanningService.SummarizeChapter(chapter.DetailedOutline))
                .ToList();
            var filled = chapterSummaries.Count(item => item.HasContent);
            var progress = chapterSummaries.Count == 0 ? 0 : (int)Math.Round(chapterSummaries.Average(item => item.CompletionPercent));
            OutlineSummaryText.Text = $"{filled}/{chapterSummaries.Count} 章已填写细纲 · 平均完整度 {progress}%";
            OutlineProgressBar.Value = progress;
            return;
        }
        if (mode == "Foreshadowing")
        {
            var total = _project.CreativePlan.Foreshadowing.Count;
            var completed = _project.CreativePlan.Foreshadowing.Count(item => item.Status == PlanningItemStatus.Completed);
            var active = total - completed;
            OutlineSummaryText.Text = $"{total} 条伏笔 · {active} 条待回收";
            OutlineProgressBar.Value = total == 0 ? 0 : completed * 100d / total;
            return;
        }

        var summary = OutlinePlanningService.Summarize(_project);
        OutlineSummaryText.Text = summary.Total == 0
            ? "还没有情节点 · 从故事核心开始规划"
            : $"{summary.Total} 个情节点 · {summary.Writing} 个写作中 · 完成度 {summary.CompletionPercent}%";
        OutlineProgressBar.Value = summary.CompletionPercent;
    }

    private void RefreshChapterOutlineList()
    {
        if (!IsLoaded) return;
        var items = _project.Chapters.Select(chapter => new ChapterOutlineListItem(chapter, _project)).ToList();
        var wasLoading = _isLoading;
        _isLoading = true;
        ChapterOutlineList.ItemsSource = items;
        ChapterOutlineList.SelectedItem = items.FirstOrDefault(item => item.Id == _project.ActiveChapterId) ?? items.FirstOrDefault();
        _isLoading = wasLoading;
        var filled = items.Count(item => item.CompletionPercent > 0);
        ChapterOutlineCountText.Text = $"{filled}/{items.Count} 章已填写";
        RefreshChapterOutlineEditor();
    }

    private void RefreshChapterOutlineEditor()
    {
        if (_project.Chapters.Count == 0) return;
        var chapter = _project.ActiveChapter;
        chapter.DetailedOutline ??= new ChapterOutline();
        var outline = chapter.DetailedOutline;
        var volume = _project.Volumes.FirstOrDefault(item => item.Id == chapter.VolumeId)?.Title ?? "未分卷";
        var wasLoading = _isLoading;
        _isLoading = true;
        ChapterOutlineHeading.Text = chapter.Title;
        ChapterOutlineMetaText.Text = $"{volume} · 结构化{WorkTypeCatalog.Get(_project.WorkType).UnitLabelPlural}细纲 · 自动保存";
        ChapterOutlineStatusCombo.SelectedIndex = (int)outline.Status;
        ChapterOutlinePurposeBox.Text = outline.Purpose;
        ChapterOutlineSummaryBox.Text = outline.Summary;
        ChapterOutlinePovBox.Text = outline.PovCharacter;
        ChapterOutlineTimeBox.Text = outline.StoryTime;
        ChapterOutlineOpeningBox.Text = outline.Opening;
        ChapterOutlineDevelopmentBox.Text = outline.Development;
        ChapterOutlineTurningBox.Text = outline.TurningPoint;
        ChapterOutlineEndingBox.Text = outline.EndingHook;
        _isLoading = wasLoading;
        UpdateChapterOutlineProgress(outline);
    }

    private void ChapterOutlineList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || ChapterOutlineList.SelectedItem is not ChapterOutlineListItem item) return;
        var chapter = _project.Chapters.FirstOrDefault(entry => entry.Id == item.Id);
        if (chapter is null) return;
        _project.ActiveChapterId = chapter.Id;
        _project.ActiveVolumeId = chapter.VolumeId;
        RefreshChapterOutlineEditor();
        ScheduleSave();
    }

    private void ChapterOutlineField_TextChanged(object sender, TextChangedEventArgs e) => SaveChapterOutlineFields();

    private void ChapterOutlineStatus_SelectionChanged(object sender, SelectionChangedEventArgs e) => SaveChapterOutlineFields();

    private void SaveChapterOutlineFields()
    {
        if (_isLoading || _project.Chapters.Count == 0) return;
        var outline = _project.ActiveChapter.DetailedOutline ??= new ChapterOutline();
        outline.Purpose = ChapterOutlinePurposeBox.Text;
        outline.Summary = ChapterOutlineSummaryBox.Text;
        outline.PovCharacter = ChapterOutlinePovBox.Text;
        outline.StoryTime = ChapterOutlineTimeBox.Text;
        outline.Opening = ChapterOutlineOpeningBox.Text;
        outline.Development = ChapterOutlineDevelopmentBox.Text;
        outline.TurningPoint = ChapterOutlineTurningBox.Text;
        outline.EndingHook = ChapterOutlineEndingBox.Text;
        var statusText = (ChapterOutlineStatusCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        outline.Status = Enum.TryParse<PlanningItemStatus>(statusText, out var status) ? status : PlanningItemStatus.Planned;
        UpdateChapterOutlineProgress(outline);
        RefreshOutlineHeader();
        ScheduleSave();
    }

    private void UpdateChapterOutlineProgress(ChapterOutline outline)
    {
        var summary = OutlinePlanningService.SummarizeChapter(outline);
        ChapterOutlineProgressText.Text = $"已填写 {summary.FilledFields}/{summary.TotalFields} 项 · 完整度 {summary.CompletionPercent}%";
        ChapterOutlineProgressBar.Value = summary.CompletionPercent;
    }

    private void RefreshOutlineForeshadowing()
    {
        if (!IsLoaded) return;
        var items = _project.CreativePlan.Foreshadowing.Select(item => new ForeshadowingListItem(item, _project)).ToList();
        OutlineForeshadowingList.ItemsSource = items;
        OutlineForeshadowingEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OutlinePrimaryAction_Click(object sender, RoutedEventArgs e)
    {
        switch (SelectedOutlineCenterMode())
        {
            case "Chapter": OpenChapterOutlineWriting(); break;
            case "Foreshadowing": AddOutlineForeshadowing(); break;
            default: AddOutline_Click(sender, e); break;
        }
    }

    private void OpenChapterOutlineWriting()
    {
        RefreshWritingWorkspace();
        ShowWriteView();
    }

    private void AddOutlineForeshadowing()
    {
        var dialog = new PlanningItemWindow(PlanningEditorMode.Foreshadowing, _project) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.ForeshadowingResult is null) return;
        _project.CreativePlan.Foreshadowing.Add(dialog.ForeshadowingResult);
        RefreshOutlineForeshadowing();
        RefreshOutlineHeader();
        RefreshPlanning();
        ScheduleSave();
        SetStatus("伏笔设计已添加", "TealBrush");
    }

    private void EditOutlineForeshadowing_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var source = _project.CreativePlan.Foreshadowing.FirstOrDefault(item => item.Id == id);
        if (source is null) return;
        var dialog = new PlanningItemWindow(PlanningEditorMode.Foreshadowing, _project, source) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.ForeshadowingResult is null) return;
        CopyForeshadowing(dialog.ForeshadowingResult, source);
        RefreshOutlineForeshadowing();
        RefreshOutlineHeader();
        RefreshPlanning();
        ScheduleSave();
        SetStatus("伏笔设计已更新", "TealBrush");
    }

    private void DeleteOutlineForeshadowing_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var item = _project.CreativePlan.Foreshadowing.FirstOrDefault(entry => entry.Id == id);
        if (item is null) return;
        if (MessageBox.Show(this, $"删除伏笔“{item.Title}”吗？", "删除伏笔", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _project.CreativePlan.Foreshadowing.Remove(item);
        RefreshOutlineForeshadowing();
        RefreshOutlineHeader();
        RefreshPlanning();
        ScheduleSave();
        SetStatus("伏笔设计已删除", "AmberBrush");
    }

    private void RefreshReview()
    {
        var chapter = _project.ActiveChapter;
        var hasReview = _project.ReviewByChapter.TryGetValue(chapter.Id, out var storedIssues);
        var allIssues = storedIssues ?? [];
        var issues = allIssues.Where(issue => issue.Decision == ReviewIssueDecision.Pending).ToList();
        var applicableIds = issues
            .Where(issue => ReviewBatchReplacementService.CanReplaceTypo(chapter.Content, issue))
            .Select(issue => issue.Id)
            .ToHashSet(StringComparer.Ordinal);
        _selectedReviewIssueIds.IntersectWith(applicableIds);
        _reviewItems = issues
            .Select(issue => new ReviewIssueItem(
                issue,
                applicableIds.Contains(issue.Id),
                _selectedReviewIssueIds.Contains(issue.Id)))
            .ToList();
        InspectorIssueList.ItemsSource = _reviewItems;
        InspectorEmpty.Visibility = _reviewItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InspectorResultsHeader.Visibility = _reviewItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        InspectorIssueCountText.Text = _reviewItems.Count.ToString();
        CollapsedInspectorIssueCountText.Text = _reviewItems.Count.ToString();
        ReviewChapterText.Text = $"当前{WorkTypeCatalog.Get(_project.WorkType).UnitLabel} · {chapter.Title}";

        var filter = (ReviewFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var filteredItems = _reviewItems.Where(item => filter switch
        {
            "Typo" => item.Issue.Type == ReviewIssueType.Typo,
            "Punctuation" => item.Issue.Type == ReviewIssueType.Punctuation,
            "Style" => item.Issue.Type == ReviewIssueType.Style,
            "AI" => item.Issue.Source == "ai",
            _ => true,
        }).ToList();
        FullReviewList.ItemsSource = filteredItems;
        ReviewEmptyPanel.Visibility = filteredItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ReviewEmptyText.Text = !hasReview
            ? "还没有审校结果"
            : allIssues.Count > 0 && issues.Count == 0
                ? "所有审校建议已处理"
                : issues.Count == 0
                ? "本次检查未发现明显问题"
                : "当前筛选下没有问题";

        var typoCount = issues.Count(issue => issue.Type == ReviewIssueType.Typo);
        var punctuationCount = issues.Count(issue => issue.Type == ReviewIssueType.Punctuation);
        var styleCount = issues.Count(issue => issue.Type == ReviewIssueType.Style);
        TypoCountText.Text = typoCount.ToString();
        PunctuationCountText.Text = punctuationCount.ToString();
        StyleCountText.Text = styleCount.ToString();
        InspectorTypoCountText.Text = typoCount.ToString();
        CollapsedInspectorTypoCountText.Text = typoCount.ToString();
        InspectorPunctuationCountText.Text = punctuationCount.ToString();
        InspectorStyleCountText.Text = styleCount.ToString();
        UpdateTypoReplacementButtons(applicableIds.Count);
        CollapsedInspectorStatusDot.Fill = (Brush)FindResource(!hasReview
            ? "LineStrongBrush"
            : issues.Count == 0 ? "TealBrush" : "AccentBrush");
        CollapsedInspectorStatusDot.ToolTip = !hasReview
            ? "本章尚未审校"
            : issues.Count == 0
                ? allIssues.Count > 0 ? "本章建议已全部处理" : "本章未发现明显问题"
                : $"本章有 {_reviewItems.Count} 项审校建议";

        if (!hasReview)
        {
            QualityScoreText.Text = "--";
            ReviewSummaryTitle.Text = "等待审校";
            ReviewSummaryText.Text = "运行一次审校，查看当前章节的文本问题。";
            return;
        }

        if (issues.Count == 0)
        {
            QualityScoreText.Text = "100";
            ReviewSummaryTitle.Text = allIssues.Count > 0 ? "建议已全部处理" : "未发现明显问题";
            ReviewSummaryText.Text = allIssues.Count > 0
                ? $"本章的 {allIssues.Count} 条审校建议均已接受或忽略。"
                : "本次检查没有发现需要处理的错字、标点或表达问题。";
            return;
        }

        var score = Math.Max(55, 100 - typoCount * 5 - punctuationCount * 3 - styleCount * 2);
        QualityScoreText.Text = score.ToString();
        ReviewSummaryTitle.Text = score >= 90 ? "文本状态很好" : score >= 75 ? "有少量问题需要确认" : "建议进行一轮修订";
        ReviewSummaryText.Text = $"当前章节发现 {issues.Count} 个可能的问题，请结合上下文判断。";
    }

    private void ReviewFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        RefreshReview();
    }

    private void ScheduleSave()
    {
        if (_isLoading) return;
        SetStatus("保存中", "AmberBrush");
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private async Task SaveLibraryNowAsync()
    {
        if (_isLoading || _isManualSaveInProgress || _isRestoringLibrary) return;
        _isManualSaveInProgress = true;
        _saveTimer.Stop();
        try
        {
            await _storage.SaveLibraryAsync(_library);
            SetStatus(_saveTimer.IsEnabled ? "保存中" : "已保存", _saveTimer.IsEnabled ? "AmberBrush" : "TealBrush");
        }
        catch (Exception error)
        {
            SetStatus("保存失败", "AccentBrush");
            MessageBox.Show(this, $"保存项目失败：{error.Message}", "砚台", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isManualSaveInProgress = false;
        }
    }

    private async void SaveTimer_Tick(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
        try
        {
            await _storage.SaveLibraryAsync(_library);
            SetStatus(_saveTimer.IsEnabled ? "保存中" : "已保存", _saveTimer.IsEnabled ? "AmberBrush" : "TealBrush");
            try
            {
                var backup = await _backupService.CreateAsync(_library, "auto");
                _cloudBackupCoordinator.QueueUpload(backup);
            }
            catch (Exception backupError) { SetStatus($"正文已保存 · 自动备份暂不可用：{backupError.Message}", "AmberBrush"); }
        }
        catch (Exception error)
        {
            SetStatus("保存失败", "AccentBrush");
            MessageBox.Show(this, $"保存项目失败：{error.Message}", "砚台", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task<bool> CreateSafetyBackupAsync(string reason)
    {
        _saveTimer.Stop();
        try
        {
            await _storage.SaveLibraryAsync(_library);
            var backup = await _backupService.CreateAsync(_library, reason, force: true);
            _cloudBackupCoordinator.QueueUpload(backup);
            RefreshBackupList();
            return true;
        }
        catch (Exception error)
        {
            SetStatus("安全版本创建失败", "AccentBrush");
            MessageBox.Show(this, $"无法创建操作前的安全版本：{error.Message}", "砚台", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private bool EnsureActiveProject(LibraryDocument library, ProjectDocument project, string action)
    {
        if (ReferenceEquals(_library, library) && ReferenceEquals(_project, project)) return true;
        SetStatus($"作品或书库已切换，已取消{action}。", "AmberBrush");
        return false;
    }

    private void SetStatus(string text, string brushResource)
    {
        SaveStateText.Text = text;
        SaveStateDot.Fill = (Brush)FindResource(brushResource);
    }

    private void CloudBackupCoordinator_StatusChanged(object? sender, CloudBackupStatus status)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(() =>
        {
            var message = status.FileName.Length == 0
                ? status.Message
                : $"{status.Message} · {status.FileName}";
            SetStatus(message, status.IsError ? "AmberBrush" : "TealBrush");
        });
    }

    private void ProjectTitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        _project.Title = ProjectTitleBox.Text;
        ProjectSwitcher.Items.Refresh();
        RefreshHome();
        ScheduleSave();
    }

    private void EditableTextBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox editor) return;
        UndoButton.CommandTarget = editor;
        RedoButton.CommandTarget = editor;
    }

    private static void ResetUndoHistory(TextBox editor)
    {
        var wasEnabled = editor.IsUndoEnabled;
        editor.IsUndoEnabled = false;
        editor.IsUndoEnabled = wasEnabled;
    }

    private void RememberReviewState(ProjectDocument project, Chapter chapter)
    {
        var hasReview = project.ReviewByChapter.TryGetValue(chapter.Id, out var issues);
        _reviewUndoHistory.Remember(project.Id, chapter.Id, chapter.Content, hasReview, issues ?? []);
    }

    private bool TryRestoreReviewState(ProjectDocument project, Chapter chapter)
    {
        if (!_reviewUndoHistory.TryRestore(project.Id, chapter.Id, chapter.Content, out var hasReview, out var issues))
            return false;

        if (hasReview)
            project.ReviewByChapter[chapter.Id] = issues;
        else
            project.ReviewByChapter.Remove(chapter.Id);
        return true;
    }

    private void ProjectSwitcher_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || ProjectSwitcher.SelectedItem is not ProjectDocument selected || selected.Id == _project.Id) return;
        _saveTimer.Stop();
        var wasPublishingCenterOpen = _isPublishingCenterOpen;
        ClosePublishingCenterPanel();
        _library.ActiveProjectId = selected.Id;
        _project = selected;
        if (wasPublishingCenterOpen) HomeNav.IsChecked = true;
        ClearReviewStatus();
        RefreshAll();
        ScheduleSave();
    }

    private void ProjectMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu is not null)
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }
    }

    private void OpenSeriesLibrary_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SeriesLibraryWindow(_library, _project) { Owner = this };
        dialog.Changed += (_, _) => ScheduleSave();
        dialog.ShowDialog();
        RefreshAll();
        ScheduleSave();
    }

    private void OpenPublishingCenter_Click(object sender, RoutedEventArgs e)
    {
        if (PublishingNav.IsChecked != true)
        {
            PublishingNav.IsChecked = true;
            return;
        }

        OpenPublishingCenterPanel();
    }

    private void OpenPublishingCenterPanel()
    {
        if (_isPublishingCenterOpen) return;

        try
        {
            if (!_preservePublishingReturnView)
                _publishingReturnView = HomePanel.Visibility == Visibility.Visible ? "Home"
                    : OutlinePanel.Visibility == Visibility.Visible ? "Outline"
                    : ReviewPanel.Visibility == Visibility.Visible ? "Review"
                    : PlanningPanel.Visibility == Visibility.Visible ? "Planning"
                    : "Write";
            _preservePublishingReturnView = false;
            _isPublishingCenterOpen = true;
            UpdatePublishingButtonVisibility();
            if (_isToolsDrawerOpen) CloseWorkspaceTools(animated: false);
            if (_isInspirationDrawerOpen) CloseInspirationDrawer(animated: false);
            CloseNewProjectPanel();

            HomePanel.Visibility = Visibility.Collapsed;
            WritePanel.Visibility = Visibility.Collapsed;
            OutlinePanel.Visibility = Visibility.Collapsed;
            ReviewPanel.Visibility = Visibility.Collapsed;
            PlanningPanel.Visibility = Visibility.Collapsed;
            SidebarHost.Visibility = Visibility.Collapsed;
            InspectorHost.Visibility = Visibility.Collapsed;

            var view = new PublishingCenterView(_project, _publishingStateStore);
            view.BackRequested += PublishingCenterView_BackRequested;
            PublishingCenterHost.Content = view;
            PublishingCenterPanel.Visibility = Visibility.Visible;
            ApplySidebarState();
            ApplyInspectorState();
            AnimateEntrance(PublishingCenterPanel, 8);
        }
        catch (Exception error)
        {
            _isPublishingCenterOpen = false;
            PublishingCenterHost.Content = null;
            PublishingCenterPanel.Visibility = Visibility.Collapsed;
            UpdatePublishingButtonVisibility();
            SetStatus($"无法打开发布中心：{error.Message}", "AccentBrush");
        }
    }

    private void PublishingCenterView_BackRequested(object? sender, EventArgs e)
    {
        var returnView = _publishingReturnView;
        ClosePublishingCenterPanel();
        switch (returnView)
        {
            case "Outline": OutlineNav.IsChecked = true; break;
            case "Review": ReviewNav.IsChecked = true; break;
            case "Planning": PlanningNav.IsChecked = true; break;
            case "Write": WriteNav.IsChecked = true; break;
            default: HomeNav.IsChecked = true; break;
        }
    }

    private void ClosePublishingCenterPanel()
    {
        if (!_isPublishingCenterOpen)
        {
            UpdatePublishingButtonVisibility();
            return;
        }
        if (PublishingCenterHost.Content is PublishingCenterView view)
        {
            view.BackRequested -= PublishingCenterView_BackRequested;
            view.CancelBackgroundWork();
        }
        PublishingCenterHost.Content = null;
        PublishingCenterPanel.Visibility = Visibility.Collapsed;
        _isPublishingCenterOpen = false;
        UpdatePublishingButtonVisibility();
    }

    private void UpdatePublishingButtonVisibility() =>
        PublishingButton.Visibility = _project.WorkType == WorkType.Novel && !_isPublishingCenterOpen
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void VolumeMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu is not null)
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }
    }

    private void VolumeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || VolumeCombo.SelectedItem is not VolumeListItem selected || selected.Id == _project.ActiveVolumeId) return;
        var firstChapter = GetOrderedChapters().FirstOrDefault(chapter => chapter.VolumeId == selected.Id);
        if (firstChapter is null) return;

        _project.ActiveVolumeId = selected.Id;
        _project.ActiveChapterId = firstChapter.Id;
        RefreshWritingWorkspace();
        ScheduleSave();
    }

    private void NewVolume_Click(object sender, RoutedEventArgs e)
    {
        var descriptor = WorkTypeCatalog.Get(_project.WorkType);
        var suggestedName = WorkTypeCatalog.IsScriptLike(_project.WorkType)
            ? $"第{ToChineseNumber(_project.Volumes.Count + 1)}幕"
            : $"第{ToChineseNumber(_project.Volumes.Count + 1)}{descriptor.ContainerLabel}";
        var dialog = new VolumeNameWindow($"新建{descriptor.ContainerLabel}", $"创建{descriptor.ContainerLabel}", suggestedName) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        var volume = new Volume { Title = dialog.ResultName };
        var chapter = new Chapter
        {
            Title = WorkTypeCatalog.NewUnitTitle(_project.WorkType, _project.Chapters.Count + 1),
            Content = _project.WorkType == WorkType.Screenplay ? "INT. 【地点】 - DAY\r\n\r\n" : string.Empty,
            VolumeId = volume.Id,
        };
        _project.Volumes.Add(volume);
        _project.Chapters.Add(chapter);
        _project.ActiveVolumeId = volume.Id;
        _project.ActiveChapterId = chapter.Id;
        RefreshWritingWorkspace();
        ShowWriteView();
        ChapterTitleBox.Focus();
        ChapterTitleBox.SelectAll();
        SetStatus($"已创建{descriptor.ContainerLabel}", "TealBrush");
        ScheduleSave();
    }

    private void RenameVolume_Click(object sender, RoutedEventArgs e)
    {
        var volume = _project.ActiveVolume;
        var dialog = new VolumeNameWindow("重命名分卷", "保存名称", volume.Title) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.ResultName == volume.Title) return;

        volume.Title = dialog.ResultName;
        RefreshWritingWorkspace();
        SetStatus("分卷名称已更新", "TealBrush");
        ScheduleSave();
    }

    private async void DeleteVolume_Click(object sender, RoutedEventArgs e)
    {
        var library = _library;
        var project = _project;
        if (project.Volumes.Count <= 1)
        {
            SetStatus("作品至少需要保留一个分卷", "AccentBrush");
            return;
        }

        var volume = project.ActiveVolume;
        var volumeIndex = project.Volumes.IndexOf(volume);
        var targetVolume = volumeIndex > 0 ? project.Volumes[volumeIndex - 1] : project.Volumes[volumeIndex + 1];
        var chapters = GetOrderedChapters();
        var movedChapters = chapters.Where(chapter => chapter.VolumeId == volume.Id).ToList();
        var confirmedChapterIds = movedChapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        if (MessageBox.Show(this,
                $"删除“{volume.Title}”后，其中 {movedChapters.Count} 个章节将移入“{targetVolume.Title}”，正文和审校记录都会保留。是否继续？",
                "删除分卷", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!await CreateSafetyBackupAsync("before-delete-volume")) return;

        if (!EnsureActiveProject(library, project, "删除分卷")) return;
        if (project.Volumes.Count <= 1 || !project.Volumes.Contains(volume) || !project.Volumes.Contains(targetVolume))
        {
            SetStatus("分卷列表已变化，删除已取消，请重新操作。", "AmberBrush");
            return;
        }

        chapters = GetOrderedChapters();
        movedChapters = chapters.Where(chapter => chapter.VolumeId == volume.Id).ToList();
        var currentChapterIds = movedChapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        if (!confirmedChapterIds.SetEquals(currentChapterIds)
            && MessageBox.Show(this,
                $"安全备份期间分卷内容发生了变化。现在有 {movedChapters.Count} 个章节将移入“{targetVolume.Title}”，是否继续？",
                "确认删除分卷", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        foreach (var chapter in movedChapters) chapter.VolumeId = targetVolume.Id;
        project.Volumes.Remove(volume);
        project.Chapters = chapters;
        project.ActiveVolumeId = targetVolume.Id;
        RefreshWritingWorkspace();
        SetStatus($"章节已移入“{targetVolume.Title}”", "TealBrush");
        ScheduleSave();
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        OpenNewProjectPanel();
    }

    private void OpenNewProjectPanel()
    {
        if (_isNewProjectPanelOpen) return;

        _newProjectReturnView = _isPublishingCenterOpen ? "Publishing"
            : HomePanel.Visibility == Visibility.Visible ? "Home"
            : OutlinePanel.Visibility == Visibility.Visible ? "Outline"
            : ReviewPanel.Visibility == Visibility.Visible ? "Review"
            : PlanningPanel.Visibility == Visibility.Visible ? "Planning"
            : "Write";
        _isNewProjectPanelOpen = true;
        ClosePublishingCenterPanel();
        if (_isToolsDrawerOpen) CloseWorkspaceTools(animated: false);
        if (_isInspirationDrawerOpen) CloseInspirationDrawer(animated: false);

        HomePanel.Visibility = Visibility.Collapsed;
        WritePanel.Visibility = Visibility.Collapsed;
        OutlinePanel.Visibility = Visibility.Collapsed;
        ReviewPanel.Visibility = Visibility.Collapsed;
        PlanningPanel.Visibility = Visibility.Collapsed;
        SidebarHost.Visibility = Visibility.Collapsed;
        InspectorHost.Visibility = Visibility.Collapsed;
        NewProjectPanel.Visibility = Visibility.Visible;
        ApplySidebarState();
        ApplyInspectorState();
        InlineNewProjectForm.Prepare(_project.WorkType);
        AnimateEntrance(NewProjectPanel, 10);
    }

    private void CloseNewProjectPanel()
    {
        if (!_isNewProjectPanelOpen) return;
        _isNewProjectPanelOpen = false;
        NewProjectPanel.Visibility = Visibility.Collapsed;
    }

    private void CancelNewProjectPanel()
    {
        var returnView = _newProjectReturnView;
        CloseNewProjectPanel();
        switch (returnView)
        {
            case "Outline": ShowOutlineView(); break;
            case "Review": ShowReviewView(); break;
            case "Planning": ShowPlanningView(); break;
            case "Publishing":
                _preservePublishingReturnView = true;
                OpenPublishingCenterPanel();
                break;
            case "Write": ShowWriteView(); break;
            default: ShowHomeView(); break;
        }
    }

    private void InlineNewProjectForm_Cancelled(object? sender, EventArgs e) => CancelNewProjectPanel();

    private void InlineNewProjectForm_ProjectCreated(object? sender, ProjectDocument project)
    {
        _library.Projects.Add(project);
        _library.ActiveProjectId = project.Id;
        _project = project;
        ClearReviewStatus();
        CloseNewProjectPanel();
        _newProjectReturnView = "Home";
        _preservePublishingReturnView = false;
        RefreshAll();
        ShowWriteView();
        ScheduleSave();
        ProjectTitleBox.Focus();
    }

    private void ScreenplayFormatButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private void InsertScreenplayBlock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string text }) return;
        ChapterBodyBox.Focus();
        var start = ChapterBodyBox.SelectionStart;
        var length = ChapterBodyBox.SelectionLength;
        var before = ChapterBodyBox.Text;
        var prefix = start > 0 && before[start - 1] != '\n' ? Environment.NewLine : string.Empty;
        var insertion = prefix + text.Replace("\n", Environment.NewLine, StringComparison.Ordinal);
        ChapterBodyBox.BeginChange();
        try
        {
            ChapterBodyBox.Select(start, length);
            ChapterBodyBox.SelectedText = insertion;
            var caret = start + insertion.Length;
            if (text.StartsWith("人物名", StringComparison.Ordinal)) caret -= Environment.NewLine.Length;
            ChapterBodyBox.Select(Math.Clamp(caret, 0, ChapterBodyBox.Text.Length), 0);
        }
        finally
        {
            ChapterBodyBox.EndChange();
        }
        ScheduleSave();
    }

    private void ExportFountain_Click(object sender, RoutedEventArgs e)
    {
        if (!WorkTypeCatalog.IsScriptLike(_project.WorkType)) return;
        var dialog = new SaveFileDialog
        {
            Title = "导出 Fountain 剧本",
            FileName = SafeFileName(_project.Title),
            DefaultExt = ".fountain",
            Filter = "Fountain 剧本 (*.fountain)|*.fountain|纯文本文件 (*.txt)|*.txt",
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, FountainExportService.Build(_project), new System.Text.UTF8Encoding(false));
            SetStatus("Fountain 剧本已导出", "TealBrush");
        }
        catch (Exception error)
        {
            SetStatus($"导出失败：{error.Message}", "AccentBrush");
            MessageBox.Show(this, $"无法导出 Fountain 剧本：{error.Message}", "砚台", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void DeleteProject_Click(object sender, RoutedEventArgs e)
    {
        var library = _library;
        var project = _project;
        if (library.Projects.Count <= 1)
        {
            SetStatus("书库至少需要保留一部小说", "AccentBrush");
            return;
        }
        if (MessageBox.Show(this, $"确定删除《{project.Title}》吗？此操作无法撤销。", "删除小说", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!await CreateSafetyBackupAsync("before-delete-project")) return;

        if (!EnsureActiveProject(library, project, "删除作品")) return;
        if (library.Projects.Count <= 1 || !library.Projects.Contains(project))
        {
            SetStatus("书库内容已变化，删除已取消，请重新操作。", "AmberBrush");
            return;
        }

        var index = library.Projects.IndexOf(project);
        library.Projects.Remove(project);
        _project = library.Projects[Math.Min(index, library.Projects.Count - 1)];
        library.ActiveProjectId = _project.Id;
        ClearReviewStatus();
        RefreshAll();
        ShowWriteView();
        ScheduleSave();
    }

    private void ChapterTitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading || _project.Chapters.Count == 0) return;
        _project.ActiveChapter.Title = ChapterTitleBox.Text;
        if (HomePanel.Visibility == Visibility.Visible) RefreshHome();
        ScheduleSave();
    }

    private void ChapterBodyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading || _isApplyingTypoBatch || _project.Chapters.Count == 0) return;
        var chapter = _project.ActiveChapter;
        var previousContent = chapter.Content;
        var currentContent = ChapterBodyBox.Text;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var previousWritingSummary = WritingStatisticsService.GetSummary(_library.WritingStatistics, today);
        chapter.Content = currentContent;
        var wordsAdded = WritingStatisticsService.RecordEdit(
            _library.WritingStatistics,
            _project.Id,
            chapter.Id,
            previousContent,
            chapter.Content,
            today,
            DateTimeOffset.Now);
        WritingStatisticsService.RecordSprintWords(_library.WritingStatistics, _project.Id, wordsAdded);
        ChapterAnnotationService.RebaseAfterEdit(chapter, previousContent, chapter.Content);
        if (!TryRestoreReviewState(_project, chapter)
            && _project.ReviewByChapter.TryGetValue(chapter.Id, out var issues))
            ReviewIssueTracker.RebaseAfterEdit(issues, previousContent, chapter.Content);
        RememberReviewState(_project, chapter);
        RefreshWordStats();
        RefreshProjectMeta();
        RefreshWritingProgress(wordsAdded > 0);
        RefreshChapterAnnotationHighlights();
        RefreshReview();
        if (_isEditorFindOpen) RefreshEditorFindMatches();
        KeepCaretCentered();
        ScheduleSave();
        var currentWritingSummary = WritingStatisticsService.GetSummary(_library.WritingStatistics, today);
        if (!previousWritingSummary.GoalCompleted && currentWritingSummary.GoalCompleted)
        {
            SetStatus("今日写作目标已完成", "TealBrush");
            WritingStatsButton.BeginAnimation(OpacityProperty, new DoubleAnimation(0.62, 1, TimeSpan.FromMilliseconds(260))
            {
                AutoReverse = true,
                EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
            });
        }
    }

    private static int FindFirstUnindentedParagraphStart(string content)
    {
        var firstContentIndex = 0;
        while (firstContentIndex < content.Length && char.IsWhiteSpace(content[firstContentIndex]))
            firstContentIndex++;
        if (firstContentIndex >= content.Length) return -1;

        if (firstContentIndex == 0) return 0;
        var previousLineBreak = Math.Max(
            content.LastIndexOf('\n', firstContentIndex - 1),
            content.LastIndexOf('\r', firstContentIndex - 1));
        var lineStart = previousLineBreak + 1;
        return lineStart == firstContentIndex ? lineStart : -1;
    }

    private void ChapterBodyBox_ScrollChanged(object sender, ScrollChangedEventArgs e) =>
        _chapterAnnotationAdorner?.InvalidateVisual();

    private void ChapterBodyBox_SizeChanged(object sender, SizeChangedEventArgs e) =>
        _chapterAnnotationAdorner?.InvalidateVisual();

    private void RefreshChapterAnnotationHighlights()
    {
        if (_chapterAnnotationAdorner is null)
        {
            var layer = AdornerLayer.GetAdornerLayer(ChapterBodyBox);
            if (layer is null) return;
            _chapterAnnotationAdorner = new ChapterAnnotationAdorner(ChapterBodyBox);
            layer.Add(_chapterAnnotationAdorner);
        }

        _chapterAnnotationAdorner.UpdateAnnotations(_project.Chapters.Count == 0
            ? []
            : _project.ActiveChapter.Annotations);
    }

    private void ChapterNoteBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading || _project.Chapters.Count == 0) return;
        _project.ActiveChapter.Note = ChapterNoteBox.Text;
        ScheduleSave();
    }

    private void StoryPremiseBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        _project.Premise = StoryPremiseBox.Text;
        HomePremiseText.Text = string.IsNullOrWhiteSpace(_project.Premise)
            ? $"还没有填写{HomePremiseHeading.Text}。"
            : _project.Premise;
        ScheduleSave();
    }

    private void ChapterList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || ChapterList.SelectedItem is not ChapterListItem selected || selected.Id == _project.ActiveChapterId) return;
        _project.ActiveChapterId = selected.Id;
        _project.ActiveVolumeId = _project.ActiveChapter.VolumeId;
        RefreshActiveChapter();
        ScheduleSave();
    }

    private void PreviousChapter_Click(object sender, RoutedEventArgs e) => SwitchChapter(-1);

    private void NextChapter_Click(object sender, RoutedEventArgs e) => SwitchChapter(1);

    private void SwitchChapter(int offset)
    {
        if (_isLoading || _isBusy) return;
        var chapters = GetOrderedChapters();
        var currentIndex = chapters.IndexOf(_project.ActiveChapter);
        var targetIndex = currentIndex + offset;
        if (targetIndex < 0 || targetIndex >= chapters.Count) return;

        _project.ActiveChapterId = chapters[targetIndex].Id;
        _project.ActiveVolumeId = chapters[targetIndex].VolumeId;
        RefreshWritingWorkspace();
        ScheduleSave();
    }

    private void ChapterStatusCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || ChapterStatusCombo.SelectedItem is not ComboBoxItem item) return;
        if (!Enum.TryParse<ChapterStatus>(item.Tag?.ToString(), out var status)) return;
        _project.ActiveChapter.Status = status;
        RefreshProjectMeta();
        RefreshChapterList();
        UpdateChapterContext();
        ScheduleSave();
    }

    private void ChapterVolumeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || ChapterVolumeCombo.SelectedItem is not VolumeListItem selected) return;
        var chapter = _project.ActiveChapter;
        if (selected.Id == chapter.VolumeId) return;

        var sourceVolume = _project.Volumes.First(volume => volume.Id == chapter.VolumeId);
        if (_project.Chapters.Count(item => item.VolumeId == sourceVolume.Id) <= 1)
        {
            var wasLoading = _isLoading;
            _isLoading = true;
            ChapterVolumeCombo.SelectedItem = ChapterVolumeCombo.Items.OfType<VolumeListItem>().First(item => item.Id == sourceVolume.Id);
            _isLoading = wasLoading;
            SetStatus("每个分卷至少需要保留一个章节", "AccentBrush");
            return;
        }

        MoveChapterToVolume(chapter, selected.Id);
        _project.ActiveVolumeId = selected.Id;
        RefreshWritingWorkspace();
        SetStatus($"本章已移至“{selected.Title}”", "TealBrush");
        ScheduleSave();
    }

    private void MoveChapterToVolume(Chapter chapter, string volumeId)
    {
        _project.Chapters.Remove(chapter);
        var lastTargetIndex = _project.Chapters.FindLastIndex(item => item.VolumeId == volumeId);
        chapter.VolumeId = volumeId;
        if (lastTargetIndex >= 0)
            _project.Chapters.Insert(lastTargetIndex + 1, chapter);
        else
            _project.Chapters.Add(chapter);
    }

    private void AddChapter_Click(object sender, RoutedEventArgs e)
    {
        var descriptor = WorkTypeCatalog.Get(_project.WorkType);
        var chapter = new Chapter
        {
            Title = WorkTypeCatalog.NewUnitTitle(_project.WorkType, _project.Chapters.Count + 1),
            Content = _project.WorkType == WorkType.Screenplay ? "INT. 【地点】 - DAY\r\n\r\n" : string.Empty,
            VolumeId = _project.ActiveVolumeId,
        };
        var lastVolumeChapterIndex = _project.Chapters.FindLastIndex(item => item.VolumeId == _project.ActiveVolumeId);
        _project.Chapters.Insert(lastVolumeChapterIndex + 1, chapter);
        _project.ActiveChapterId = chapter.Id;
        RefreshWritingWorkspace();
        ShowWriteView();
        ChapterTitleBox.Focus();
        ChapterTitleBox.SelectAll();
        ScheduleSave();
    }

    private void AddScene_Click(object sender, RoutedEventArgs e)
    {
        var chapterId = (sender as Button)?.Tag?.ToString();
        var sourceChapter = _project.Chapters.FirstOrDefault(chapter => chapter.Id == chapterId);
        if (sourceChapter is null) return;

        var dialog = new SceneEditorWindow(_project, sourceChapter) { Owner = this };
        dialog.SceneTitleBox.Text = $"场景 {sourceChapter.Scenes.Count + 1}";
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        var targetChapter = _project.Chapters.First(chapter => chapter.Id == dialog.ResultChapterId);
        if (!ScenePlanningService.Add(_project, targetChapter.Id, dialog.Result)) return;
        _project.ActiveChapterId = targetChapter.Id;
        _project.ActiveVolumeId = targetChapter.VolumeId;
        RefreshWritingWorkspace();
        SetStatus(targetChapter == sourceChapter ? "已添加场景" : $"场景已添加到“{targetChapter.Title}”", "TealBrush");
        ScheduleSave();
    }

    private void OpenScene_Click(object sender, RoutedEventArgs e)
    {
        var sceneId = (sender as Button)?.Tag?.ToString();
        var found = ScenePlanningService.Find(_project, sceneId);
        if (found is null) return;
        var sourceChapter = found.Value.Chapter;
        var sourceScene = found.Value.Scene;
        var dialog = new SceneEditorWindow(_project, sourceChapter, sourceScene) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        if (dialog.DeleteRequested)
        {
            ScenePlanningService.Delete(_project, sourceScene.Id);
            RefreshChapterList();
            SetStatus("场景已删除", "AmberBrush");
            ScheduleSave();
            return;
        }
        if (dialog.Result is null) return;

        var targetChapter = _project.Chapters.First(chapter => chapter.Id == dialog.ResultChapterId);
        if (!ScenePlanningService.Replace(_project, sourceScene.Id, targetChapter.Id, dialog.Result)) return;
        _project.ActiveChapterId = targetChapter.Id;
        _project.ActiveVolumeId = targetChapter.VolumeId;
        RefreshWritingWorkspace();
        SetStatus(targetChapter == sourceChapter ? "场景已更新" : $"场景已移至“{targetChapter.Title}”", "TealBrush");
        ScheduleSave();
    }

    private void MoveSceneUp_Click(object sender, RoutedEventArgs e) => MoveScene((sender as FrameworkElement)?.Tag?.ToString(), -1);

    private void MoveSceneDown_Click(object sender, RoutedEventArgs e) => MoveScene((sender as FrameworkElement)?.Tag?.ToString(), 1);

    private void DuplicateScene_Click(object sender, RoutedEventArgs e)
    {
        if (ScenePlanningService.Duplicate(_project, (sender as FrameworkElement)?.Tag?.ToString() ?? string.Empty) is null) return;
        RefreshChapterList();
        SetStatus("场景副本已创建", "TealBrush");
        ScheduleSave();
    }

    private void SceneMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.DataContext = button.DataContext;
        menu.IsOpen = true;
    }

    private void SplitScene_Click(object sender, RoutedEventArgs e)
    {
        var sceneId = (sender as MenuItem)?.Tag?.ToString();
        var source = ScenePlanningService.Find(_project, sceneId);
        if (source is null) return;

        var dialog = new SceneEditorWindow(_project, source.Value.Chapter, source.Value.Scene, createContinuation: true) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        var targetChapter = _project.Chapters.FirstOrDefault(chapter => chapter.Id == dialog.ResultChapterId);
        if (targetChapter is null || !ScenePlanningService.Split(_project, source.Value.Scene.Id, targetChapter.Id, dialog.Result)) return;
        _project.ActiveChapterId = targetChapter.Id;
        _project.ActiveVolumeId = targetChapter.VolumeId;
        RefreshWritingWorkspace();
        SetStatus(targetChapter == source.Value.Chapter ? "场景已拆分" : $"后半场景已放入“{targetChapter.Title}”", "TealBrush");
        ScheduleSave();
    }

    private async void MergeSceneWithNext_Click(object sender, RoutedEventArgs e)
    {
        var library = _library;
        var project = _project;
        var sceneId = (sender as MenuItem)?.Tag?.ToString();
        var source = ScenePlanningService.Find(project, sceneId);
        if (source is null || source.Value.Index >= source.Value.Chapter.Scenes.Count - 1) return;
        var next = source.Value.Chapter.Scenes[source.Value.Index + 1];
        var confirmedNextSceneId = next.Id;
        if (MessageBox.Show(this,
                $"将“{next.Title}”合并到“{source.Value.Scene.Title}”吗？第二个场景会移除，其资料会合入前一个场景。",
                "合并场景", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!await CreateSafetyBackupAsync("before-merge-scenes")) return;
        if (!EnsureActiveProject(library, project, "合并场景")) return;
        var currentSource = ScenePlanningService.Find(project, source.Value.Scene.Id);
        if (currentSource is null || currentSource.Value.Index >= currentSource.Value.Chapter.Scenes.Count - 1) return;
        var currentNext = currentSource.Value.Chapter.Scenes[currentSource.Value.Index + 1];
        if (!string.Equals(currentNext.Id, confirmedNextSceneId, StringComparison.Ordinal)
            && MessageBox.Show(this,
                $"安全备份期间场景顺序发生了变化。现在将把“{currentNext.Title}”合并到“{currentSource.Value.Scene.Title}”，是否继续？",
                "确认合并场景", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        if (ScenePlanningService.MergeWithNext(project, source.Value.Scene.Id) is null) return;
        RefreshChapterList();
        SetStatus("两个场景已合并，操作前版本已保留", "TealBrush");
        ScheduleSave();
    }

    private void SceneDragStart_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _sceneDragStart = e.GetPosition(this);
        _draggedSceneId = (sender as FrameworkElement)?.Tag?.ToString() ?? string.Empty;
    }

    private void SceneDrag_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedSceneId.Length == 0) return;
        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _sceneDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _sceneDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var data = new DataObject("Inkstone.SceneId", _draggedSceneId);
        DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);
        _draggedSceneId = string.Empty;
    }

    private void SceneDrop(object sender, DragEventArgs e)
    {
        var sourceId = e.Data.GetData("Inkstone.SceneId")?.ToString();
        var targetId = (sender as FrameworkElement)?.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(targetId) || sourceId == targetId) return;
        var target = ScenePlanningService.Find(_project, targetId);
        if (target is null || !ScenePlanningService.MoveBefore(_project, sourceId, targetId)) return;
        CompleteSceneDrop(target.Value.Chapter, "场景顺序已更新");
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void ChapterSceneDrop(object sender, DragEventArgs e)
    {
        if (e.Handled) return;
        var sourceId = e.Data.GetData("Inkstone.SceneId")?.ToString();
        var targetChapterId = (sender as FrameworkElement)?.Tag?.ToString();
        var source = ScenePlanningService.Find(_project, sourceId);
        var targetChapter = _project.Chapters.FirstOrDefault(chapter => chapter.Id == targetChapterId);
        if (source is null || targetChapter is null || !ScenePlanningService.MoveToEnd(_project, source.Value.Scene.Id, targetChapter.Id)) return;
        CompleteSceneDrop(targetChapter, source.Value.Chapter == targetChapter ? "场景已移至末尾" : $"场景已移至“{targetChapter.Title}”");
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void CompleteSceneDrop(Chapter targetChapter, string status)
    {
        _project.ActiveChapterId = targetChapter.Id;
        _project.ActiveVolumeId = targetChapter.VolumeId;
        RefreshWritingWorkspace();
        SetStatus(status, "TealBrush");
        ScheduleSave();
    }

    private void MoveScene(string? sceneId, int offset)
    {
        if (string.IsNullOrWhiteSpace(sceneId) || !ScenePlanningService.MoveBy(_project, sceneId, offset)) return;
        RefreshChapterList();
        SetStatus(offset < 0 ? "场景已上移" : "场景已下移", "TealBrush");
        ScheduleSave();
    }

    private async void DeleteChapter_Click(object sender, RoutedEventArgs e)
    {
        var library = _library;
        var project = _project;
        var chapter = project.ActiveChapter;
        if (project.Chapters.Count <= 1)
        {
            SetStatus("作品至少需要保留一个章节", "AccentBrush");
            return;
        }
        if (MessageBox.Show(this, $"将“{chapter.Title}”移入回收站吗？之后可以恢复。", "删除章节", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!await CreateSafetyBackupAsync("before-delete-chapter")) return;

        if (!EnsureActiveProject(library, project, "删除章节")) return;
        if (project.Chapters.Count <= 1 || !project.Chapters.Contains(chapter))
        {
            SetStatus("章节列表已变化，删除已取消，请重新操作。", "AmberBrush");
            return;
        }

        RecycleBinService.MoveChapter(project, chapter.Id);
        _reviewUndoHistory.Forget(project.Id, chapter.Id);
        RefreshWritingWorkspace();
        RefreshRecycleList();
        SetStatus("章节已移入回收站", "TealBrush");
        ScheduleSave();
    }

    private void ViewButton_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton button) return;
        switch (button.Tag?.ToString())
        {
            case "Home": ShowHomeView(); break;
            case "Outline": ShowOutlineView(); break;
            case "Review": ShowReviewView(); break;
            case "Planning": ShowPlanningView(); break;
            case "Publishing": OpenPublishingCenterPanel(); break;
            default: ShowWriteView(); break;
        }
    }

    private void ShowHomeView()
    {
        if (HomeNav.IsChecked != true)
        {
            HomeNav.IsChecked = true;
            return;
        }

        ClosePublishingCenterPanel();
        CloseNewProjectPanel();
        var shouldAnimate = HomePanel.Visibility != Visibility.Visible;
        HomePanel.Visibility = Visibility.Visible;
        WritePanel.Visibility = Visibility.Collapsed;
        OutlinePanel.Visibility = Visibility.Collapsed;
        ReviewPanel.Visibility = Visibility.Collapsed;
        PlanningPanel.Visibility = Visibility.Collapsed;
        ApplySidebarState();
        ApplyInspectorState();
        RefreshHome();
        if (shouldAnimate) AnimateEntrance(HomePanel, 10);
    }

    private void ShowWriteView()
    {
        if (WriteNav.IsChecked != true)
        {
            WriteNav.IsChecked = true;
            return;
        }

        ClosePublishingCenterPanel();
        CloseNewProjectPanel();
        var shouldAnimate = WritePanel.Visibility != Visibility.Visible;
        HomePanel.Visibility = Visibility.Collapsed;
        WritePanel.Visibility = Visibility.Visible;
        ApplySidebarState();
        ApplyInspectorState();
        OutlinePanel.Visibility = Visibility.Collapsed;
        ReviewPanel.Visibility = Visibility.Collapsed;
        PlanningPanel.Visibility = Visibility.Collapsed;
        if (shouldAnimate)
        {
            AnimateEntrance(WritePanel, 10);
            if (!_isFocusMode && !_isInspectorCollapsed) AnimateEntrance(InspectorPanel, 6);
        }
    }

    private void ShowOutlineView()
    {
        ClosePublishingCenterPanel();
        CloseNewProjectPanel();
        var shouldAnimate = OutlinePanel.Visibility != Visibility.Visible;
        HomePanel.Visibility = Visibility.Collapsed;
        WritePanel.Visibility = Visibility.Collapsed;
        ApplySidebarState();
        InspectorHost.Visibility = Visibility.Collapsed;
        OutlinePanel.Visibility = Visibility.Visible;
        ReviewPanel.Visibility = Visibility.Collapsed;
        PlanningPanel.Visibility = Visibility.Collapsed;
        RefreshOutline();
        if (shouldAnimate) AnimateEntrance(OutlinePanel, 10);
    }

    private void ShowReviewView()
    {
        ClosePublishingCenterPanel();
        CloseNewProjectPanel();
        var shouldAnimate = ReviewPanel.Visibility != Visibility.Visible;
        HomePanel.Visibility = Visibility.Collapsed;
        WritePanel.Visibility = Visibility.Collapsed;
        ApplySidebarState();
        InspectorHost.Visibility = Visibility.Collapsed;
        OutlinePanel.Visibility = Visibility.Collapsed;
        ReviewPanel.Visibility = Visibility.Visible;
        PlanningPanel.Visibility = Visibility.Collapsed;
        RefreshReview();
        if (shouldAnimate) AnimateEntrance(ReviewPanel, 10);
    }

    private void ShowPlanningView()
    {
        ClosePublishingCenterPanel();
        CloseNewProjectPanel();
        var shouldAnimate = PlanningPanel.Visibility != Visibility.Visible;
        HomePanel.Visibility = Visibility.Collapsed;
        WritePanel.Visibility = Visibility.Collapsed;
        ApplySidebarState();
        InspectorHost.Visibility = Visibility.Collapsed;
        OutlinePanel.Visibility = Visibility.Collapsed;
        ReviewPanel.Visibility = Visibility.Collapsed;
        PlanningPanel.Visibility = Visibility.Visible;
        RefreshPlanning();
        if (shouldAnimate) AnimateEntrance(PlanningPanel, 10);
    }

    private void ContinueWriting_Click(object sender, RoutedEventArgs e)
    {
        ShowWriteView();
        Dispatcher.BeginInvoke(() =>
        {
            ChapterBodyBox.Focus();
            ChapterBodyBox.CaretIndex = ChapterBodyBox.Text.Length;
        }, DispatcherPriority.Input);
    }

    private void HomeAllChapters_Click(object sender, RoutedEventArgs e)
    {
        ShowWriteView();
        Dispatcher.BeginInvoke(() =>
        {
            ChapterList.Focus();
            if (ChapterList.SelectedItem is not null)
                ChapterList.ScrollIntoView(ChapterList.SelectedItem);
        }, DispatcherPriority.Input);
    }

    private void OpenOutlineFromHome_Click(object sender, RoutedEventArgs e)
    {
        if (OutlineNav.IsChecked != true)
            OutlineNav.IsChecked = true;
        else
            ShowOutlineView();
    }

    private void HomeRecentChapter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string chapterId }
            || _project.Chapters.All(chapter => chapter.Id != chapterId)) return;
        _project.ActiveChapterId = chapterId;
        _project.ActiveVolumeId = _project.ActiveChapter.VolumeId;
        RefreshWritingWorkspace();
        ShowWriteView();
        ScheduleSave();
    }

    private void EditNovelProfile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new NovelProfileWindow(_project, WorkTypeCatalog.Get(_project.WorkType)) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.ResultProfile is null) return;
        _project.Title = dialog.ResultTitle;
        _project.Profile = dialog.ResultProfile;
        var wasLoading = _isLoading;
        _isLoading = true;
        ProjectTitleBox.Text = _project.Title;
        ResetUndoHistory(ProjectTitleBox);
        _isLoading = wasLoading;
        ProjectSwitcher.Items.Refresh();
        RefreshHome();
        ScheduleSave();
        SetStatus("作品资料已保存", "TealBrush");
    }

    private PlanningEditorMode SelectedPlanningMode()
    {
        var selected = PlanningTimelineTab.Parent is Panel panel
            ? panel.Children.OfType<RadioButton>().FirstOrDefault(button => button.IsChecked == true)
            : PlanningTimelineTab;
        return Enum.TryParse<PlanningEditorMode>(selected?.Tag?.ToString(), out var mode)
            ? mode
            : PlanningEditorMode.Timeline;
    }

    private void PlanningTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        RefreshPlanning();
    }

    private void RefreshPlanning()
    {
        if (!IsLoaded) return;
        var mode = SelectedPlanningMode();
        List<PlanningListItem> items = mode switch
        {
            PlanningEditorMode.Foreshadowing => _project.CreativePlan.Foreshadowing.Select(item => new PlanningListItem(item, _project)).ToList(),
            PlanningEditorMode.CharacterArc => _project.CreativePlan.CharacterArcs.Select(item => new PlanningListItem(item, _project)).ToList(),
            _ => _project.CreativePlan.Timeline.OrderBy(item => item.SortOrder).Select(item => new PlanningListItem(item, _project)).ToList(),
        };
        PlanningList.ItemsSource = items;
        PlanningActiveCountText.Text = $"{items.Count} 项";
        PlanningSummaryText.Text = $"时间线 {_project.CreativePlan.Timeline.Count} · 角色弧 {_project.CreativePlan.CharacterArcs.Count} · 伏笔在大纲中心";
        PlanningEmptyPanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        (PlanningEmptyText.Text, AddPlanningText.Text) = mode switch
        {
            PlanningEditorMode.Foreshadowing => ("还没有伏笔记录", "添加伏笔"),
            PlanningEditorMode.CharacterArc => ("还没有角色弧", "添加角色弧"),
            _ => ("还没有时间线事件", "添加事件"),
        };
    }

    private void AddPlanning_Click(object sender, RoutedEventArgs e)
    {
        var mode = SelectedPlanningMode();
        var dialog = new PlanningItemWindow(mode, _project) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        switch (mode)
        {
            case PlanningEditorMode.Foreshadowing when dialog.ForeshadowingResult is not null:
                _project.CreativePlan.Foreshadowing.Add(dialog.ForeshadowingResult); break;
            case PlanningEditorMode.CharacterArc when dialog.CharacterArcResult is not null:
                _project.CreativePlan.CharacterArcs.Add(dialog.CharacterArcResult); break;
            case PlanningEditorMode.Timeline when dialog.TimelineResult is not null:
                dialog.TimelineResult.SortOrder = _project.CreativePlan.Timeline.Count == 0 ? 0 : _project.CreativePlan.Timeline.Max(item => item.SortOrder) + 1;
                _project.CreativePlan.Timeline.Add(dialog.TimelineResult); break;
        }
        RefreshPlanning();
        ScheduleSave();
        SetStatus("创作规划已更新", "TealBrush");
    }

    private void EditPlanning_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var mode = SelectedPlanningMode();
        object? source = mode switch
        {
            PlanningEditorMode.Foreshadowing => _project.CreativePlan.Foreshadowing.FirstOrDefault(item => item.Id == id),
            PlanningEditorMode.CharacterArc => _project.CreativePlan.CharacterArcs.FirstOrDefault(item => item.Id == id),
            _ => _project.CreativePlan.Timeline.FirstOrDefault(item => item.Id == id),
        };
        if (source is null) return;
        var dialog = new PlanningItemWindow(mode, _project, source) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        if (source is TimelineEvent timeline && dialog.TimelineResult is not null)
        {
            var order = timeline.SortOrder;
            CopyTimeline(dialog.TimelineResult, timeline);
            timeline.SortOrder = order;
        }
        else if (source is ForeshadowingItem foreshadowing && dialog.ForeshadowingResult is not null)
            CopyForeshadowing(dialog.ForeshadowingResult, foreshadowing);
        else if (source is CharacterArc arc && dialog.CharacterArcResult is not null)
            CopyCharacterArc(dialog.CharacterArcResult, arc);
        RefreshPlanning();
        ScheduleSave();
        SetStatus("创作规划已更新", "TealBrush");
    }

    private void DeletePlanning_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var removed = _project.CreativePlan.Timeline.RemoveAll(item => item.Id == id)
            + _project.CreativePlan.Foreshadowing.RemoveAll(item => item.Id == id)
            + _project.CreativePlan.CharacterArcs.RemoveAll(item => item.Id == id);
        if (removed == 0) return;
        RefreshPlanning();
        ScheduleSave();
        SetStatus("规划条目已删除", "AmberBrush");
    }

    private static void CopyTimeline(TimelineEvent source, TimelineEvent target)
    { target.Title = source.Title; target.TimeLabel = source.TimeLabel; target.Description = source.Description; target.ChapterId = source.ChapterId; target.Status = source.Status; }
    private static void CopyForeshadowing(ForeshadowingItem source, ForeshadowingItem target)
    { target.Title = source.Title; target.Purpose = source.Purpose; target.Setup = source.Setup; target.ReaderClue = source.ReaderClue; target.Payoff = source.Payoff; target.Notes = source.Notes; target.SetupChapterId = source.SetupChapterId; target.PayoffChapterId = source.PayoffChapterId; target.Status = source.Status; }
    private static void CopyCharacterArc(CharacterArc source, CharacterArc target)
    { target.CharacterName = source.CharacterName; target.StartState = source.StartState; target.TurningPoint = source.TurningPoint; target.EndState = source.EndState; target.Status = source.Status; target.RelatedChapterIds = source.RelatedChapterIds; }

    private static void AnimateEntrance(FrameworkElement element, double offset)
    {
        element.Opacity = 1;
        var transform = new TranslateTransform();
        element.RenderTransform = transform;
        if (!SystemParameters.ClientAreaAnimation) return;

        var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = easing,
        });
        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = easing,
        });
    }

    private void OpenInspiration_Click(object sender, RoutedEventArgs e)
    {
        if (_isInspirationDrawerOpen)
        {
            CloseInspirationDrawer();
            return;
        }
        OpenInspirationDrawer();
    }

    private void OpenInspirationDrawer()
    {
        if (_isToolsDrawerOpen) CloseWorkspaceTools(animated: false);
        _isInspirationDrawerOpen = true;
        InspirationDrawer.Visibility = Visibility.Visible;
        InspirationDrawer.IsHitTestVisible = true;
        EnsureInspirationPrompt();
        RefreshInspirationDrawer();

        var transform = InspirationDrawer.RenderTransform as TranslateTransform ?? new TranslateTransform();
        InspirationDrawer.RenderTransform = transform;
        InspirationDrawer.BeginAnimation(OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        InspirationDrawer.Opacity = 1;
        transform.X = 0;
        if (!SystemParameters.ClientAreaAnimation) return;

        var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var slide = new DoubleAnimation(48, 0, TimeSpan.FromMilliseconds(230))
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop,
        };
        slide.Completed += (_, _) =>
        {
            InspirationDrawer.BeginAnimation(OpacityProperty, null);
            transform.BeginAnimation(TranslateTransform.XProperty, null);
            InspirationDrawer.Opacity = 1;
            transform.X = 0;
        };
        InspirationDrawer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop,
        });
        transform.BeginAnimation(TranslateTransform.XProperty, slide);
        Dispatcher.BeginInvoke(() => InspirationPromptBox.Focus(), DispatcherPriority.Input);
    }

    private void CloseInspiration_Click(object sender, RoutedEventArgs e) => CloseInspirationDrawer();

    private void CloseInspirationDrawer(bool animated = true)
    {
        if (!_isInspirationDrawerOpen && InspirationDrawer.Visibility != Visibility.Visible) return;
        _isInspirationDrawerOpen = false;
        InspirationDrawer.IsHitTestVisible = false;
        var transform = InspirationDrawer.RenderTransform as TranslateTransform ?? new TranslateTransform();
        InspirationDrawer.RenderTransform = transform;
        if (!animated || !SystemParameters.ClientAreaAnimation)
        {
            InspirationDrawer.Visibility = Visibility.Collapsed;
            InspirationDrawer.Opacity = 0;
            transform.X = 470;
            return;
        }

        var easing = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var slide = new DoubleAnimation(transform.X, 48, TimeSpan.FromMilliseconds(185))
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop,
        };
        slide.Completed += (_, _) =>
        {
            if (_isInspirationDrawerOpen) return;
            InspirationDrawer.BeginAnimation(OpacityProperty, null);
            transform.BeginAnimation(TranslateTransform.XProperty, null);
            InspirationDrawer.Visibility = Visibility.Collapsed;
            InspirationDrawer.Opacity = 0;
            transform.X = 476;
        };
        InspirationDrawer.BeginAnimation(OpacityProperty, new DoubleAnimation(InspirationDrawer.Opacity, 0, TimeSpan.FromMilliseconds(145))
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop,
        });
        transform.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private InspirationMode SelectedInspirationMode()
    {
        var tag = (InspirationModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        return Enum.TryParse<InspirationMode>(tag, out var mode) ? mode : InspirationMode.Plot;
    }

    private InspirationGenerationRequest CurrentInspirationRequest() => new(
        SelectedInspirationMode(),
        InspirationPromptBox.Text.Trim(),
        IncludePreviousChapterCheckBox.IsChecked == true,
        IncludeOutlineCheckBox.IsChecked == true,
        IncludeKnowledgeCheckBox.IsChecked == true);

    private void EnsureInspirationPrompt()
    {
        var defaultPrompt = InspirationContextBuilder.DefaultPrompt(SelectedInspirationMode());
        if (string.IsNullOrWhiteSpace(InspirationPromptBox.Text)
            || string.Equals(InspirationPromptBox.Text.Trim(), _lastInspirationDefaultPrompt, StringComparison.Ordinal))
            InspirationPromptBox.Text = defaultPrompt;
        _lastInspirationDefaultPrompt = defaultPrompt;
    }

    private void InspirationMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        EnsureInspirationPrompt();
        RefreshInspirationContextSummary();
    }

    private void InspirationPrompt_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || _inspirationCancellation is not null) return;
        GenerateInspirationButton.IsEnabled = !string.IsNullOrWhiteSpace(InspirationPromptBox.Text);
    }

    private void InspirationContextOption_Click(object sender, RoutedEventArgs e) => RefreshInspirationContextSummary();

    private void InspirationFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || !_isInspirationDrawerOpen) return;
        RefreshInspirationList();
    }

    private void RefreshInspirationDrawer()
    {
        if (_project.Chapters.Count == 0) return;
        InspirationChapterText.Text = $"{_project.Title} · {_project.ActiveChapter.Title}";
        RefreshInspirationContextSummary();
        RefreshInspirationList();
        RefreshInspirationBadge();
    }

    private void RefreshInspirationContextSummary()
    {
        if (_project.Chapters.Count == 0) return;
        var knowledge = SeriesLibraryService.GetCombinedKnowledge(_library, _project);
        var context = InspirationContextBuilder.Build(_project, _project.ActiveChapter, CurrentInspirationRequest(), knowledge);
        var sections = 2
            + (IncludePreviousChapterCheckBox.IsChecked == true ? 1 : 0)
            + (IncludeOutlineCheckBox.IsChecked == true && _project.Outline.Count > 0 ? 1 : 0)
            + (IncludeKnowledgeCheckBox.IsChecked == true && knowledge.Count > 0 ? 1 : 0);
        InspirationContextText.Text = $"约 {context.Text.Length:N0} 字符 · {sections} 组上下文";
        IncludePreviousChapterCheckBox.IsEnabled = _project.Chapters.FindIndex(chapter => chapter.Id == _project.ActiveChapterId) > 0
            && _inspirationCancellation is null;
        IncludeOutlineCheckBox.IsEnabled = _project.Outline.Count > 0 && _inspirationCancellation is null;
        IncludeKnowledgeCheckBox.IsEnabled = knowledge.Count > 0 && _inspirationCancellation is null;
    }

    private void RefreshInspirationList()
    {
        var available = _project.Inspirations
            .Where(item => item.Status != InspirationStatus.Archived)
            .OrderByDescending(item => item.CreatedAt)
            .ToList();
        var currentChapterIdeas = available
            .Where(item => item.ChapterId == _project.ActiveChapterId)
            .ToList();
        if (string.IsNullOrWhiteSpace(_activeInspirationGenerationId)
            || currentChapterIdeas.All(item => item.GenerationId != _activeInspirationGenerationId))
            _activeInspirationGenerationId = currentChapterIdeas.FirstOrDefault()?.GenerationId ?? string.Empty;

        var filter = InspirationFavoriteFilter.IsChecked == true
            ? "Favorite"
            : InspirationAllFilter.IsChecked == true ? "All" : "Current";
        var filtered = available.Where(item => filter switch
        {
            "Favorite" => item.IsFavorite,
            "All" => true,
            _ => item.ChapterId == _project.ActiveChapterId
                 && !string.IsNullOrWhiteSpace(_activeInspirationGenerationId)
                 && item.GenerationId == _activeInspirationGenerationId,
        }).Select(item => new InspirationListItem(item, _project)).ToList();
        InspirationList.ItemsSource = filtered;
        InspirationEmptyPanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InspirationEmptyText.Text = filter switch
        {
            "Favorite" => "还没有收藏的灵感",
            "All" => "这个作品还没有保存灵感",
            _ => "当前章节暂无灵感",
        };
    }

    private void RefreshInspirationBadge()
    {
        var draftCount = _project.Inspirations.Count(item => item.Status == InspirationStatus.Draft);
        InspirationBadgeText.Text = draftCount > 99 ? "99+" : draftCount.ToString();
        InspirationBadgeBorder.Visibility = draftCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        InspirationButton.ToolTip = draftCount > 0 ? $"AI 灵感 · {draftCount} 条待整理" : "AI 灵感";
    }

    private async void GenerateInspiration_Click(object sender, RoutedEventArgs e) => await GenerateInspirationAsync();

    private async Task GenerateInspirationAsync()
    {
        if (_inspirationCancellation is not null) return;
        if (_isBusy)
        {
            SetInspirationStatus("另一项 AI 任务正在运行，请稍后再试。", "AmberBrush", "AmberSoftBrush");
            return;
        }
        if (!_aiConfig.IsComplete)
        {
            SetInspirationStatus("请先完成 AI 设置并通过连接测试。", "AccentBrush", "AccentSoftBrush");
            OpenSettings();
            return;
        }
        var request = CurrentInspirationRequest();
        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            SetInspirationStatus("请先写下想解决的问题。", "AmberBrush", "AmberSoftBrush");
            InspirationPromptBox.Focus();
            return;
        }

        var sourceProject = _project;
        var sourceChapter = _project.ActiveChapter;
        var task = StartAiTask(
            AiTaskType.Inspiration,
            $"灵感 · {sourceChapter.Title}",
            sourceProject,
            sourceChapter.Id,
            new Dictionary<string, string>
            {
                ["mode"] = request.Mode.ToString(),
                ["prompt"] = request.Prompt,
                ["previous"] = request.IncludePreviousChapter.ToString(),
                ["outline"] = request.IncludeOutline.ToString(),
                ["knowledge"] = request.IncludeKnowledge.ToString(),
            });
        var cancellation = new CancellationTokenSource();
        _inspirationCancellation = cancellation;
        SetInspirationBusy(true);
        SetInspirationStatus($"DeepSeek 正在为《{sourceChapter.Title}》推演三个方向…", "AmberBrush", "AmberSoftBrush");
        try
        {
            var generated = await _aiService.GenerateInspirationAsync(
                _aiConfig,
                sourceProject,
                sourceChapter,
                request,
                SeriesLibraryService.GetCombinedKnowledge(_library, sourceProject),
                cancellation.Token);
            if (generated.Count == 0) throw new InvalidDataException("AI 没有返回可用的灵感方案。");
            sourceProject.Inspirations.InsertRange(0, generated);
            AiTaskCenterService.Complete(task, $"已生成 {generated.Count} 个灵感方向");
            _activeInspirationGenerationId = generated[0].GenerationId;
            if (ReferenceEquals(_project, sourceProject))
            {
                InspirationCurrentFilter.IsChecked = true;
                RefreshInspirationDrawer();
                SetInspirationStatus($"已生成 {generated.Count} 个方向，结果已保存到当前作品。", "TealBrush", "TealSoftBrush");
            }
            else
            {
                RefreshInspirationBadge();
                SetStatus($"AI 灵感已保存到《{sourceProject.Title}》", "TealBrush");
            }
            ScheduleSave();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            AiTaskCenterService.Cancel(task);
            SetInspirationStatus("本次灵感生成已取消。", "AmberBrush", "AmberSoftBrush");
        }
        catch (Exception error)
        {
            AiTaskCenterService.Fail(task, error);
            SetInspirationStatus($"生成失败：{FriendlyAiError(error)}", "AccentBrush", "AccentSoftBrush");
        }
        finally
        {
            if (ReferenceEquals(_inspirationCancellation, cancellation)) _inspirationCancellation = null;
            cancellation.Dispose();
            SetInspirationBusy(false);
            FinishAiTaskUpdate(task);
        }
    }

    private void CancelInspiration_Click(object sender, RoutedEventArgs e)
    {
        if (_inspirationCancellation is null) return;
        _inspirationCancellation.Cancel();
        SetInspirationStatus("正在取消灵感生成…", "AmberBrush", "AmberSoftBrush");
    }

    private void SetInspirationBusy(bool busy)
    {
        GenerateInspirationButton.IsEnabled = !busy && !string.IsNullOrWhiteSpace(InspirationPromptBox.Text);
        CancelInspirationButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        InspirationModeCombo.IsEnabled = !busy;
        InspirationPromptBox.IsEnabled = !busy;
        RefreshInspirationContextSummary();
    }

    private void SetInspirationStatus(string message, string accentResource, string backgroundResource)
    {
        var shouldAnimate = InspirationStatusBorder.Visibility != Visibility.Visible;
        var accent = (Brush)FindResource(accentResource);
        InspirationStatusText.Text = message;
        InspirationStatusDot.Fill = accent;
        InspirationStatusBorder.BorderBrush = accent;
        InspirationStatusBorder.Background = (Brush)FindResource(backgroundResource);
        InspirationStatusBorder.Visibility = Visibility.Visible;
        if (shouldAnimate) AnimateEntrance(InspirationStatusBorder, 5);
    }

    private InspirationItem? FindInspiration(object sender) =>
        sender is Button { Tag: string id }
            ? _project.Inspirations.FirstOrDefault(item => item.Id == id)
            : null;

    private void ToggleInspirationFavorite_Click(object sender, RoutedEventArgs e)
    {
        var item = FindInspiration(sender);
        if (item is null) return;
        item.IsFavorite = !item.IsFavorite;
        if (item.Status != InspirationStatus.Applied)
            item.Status = item.IsFavorite ? InspirationStatus.Saved : InspirationStatus.Draft;
        RefreshInspirationList();
        RefreshInspirationBadge();
        ScheduleSave();
        SetInspirationStatus(item.IsFavorite ? "已收藏到当前作品的灵感库。" : "已取消收藏。", "TealBrush", "TealSoftBrush");
    }

    private void ApplyInspirationToNote_Click(object sender, RoutedEventArgs e)
    {
        var item = FindInspiration(sender);
        if (item is null) return;
        var chapter = _project.Chapters.FirstOrDefault(entry => entry.Id == item.ChapterId) ?? _project.ActiveChapter;
        var addition = $"- {item.Title}：{item.Content}";
        if (!chapter.Note.Contains(addition, StringComparison.Ordinal))
            chapter.Note = string.IsNullOrWhiteSpace(chapter.Note) ? addition : chapter.Note.TrimEnd() + Environment.NewLine + addition;
        item.Status = InspirationStatus.Applied;
        if (chapter.Id == _project.ActiveChapterId)
        {
            var wasLoading = _isLoading;
            _isLoading = true;
            ChapterNoteBox.Text = chapter.Note;
            _isLoading = wasLoading;
        }
        RefreshInspirationList();
        RefreshInspirationBadge();
        ScheduleSave();
        SetInspirationStatus($"已加入《{chapter.Title}》的章节意图。", "TealBrush", "TealSoftBrush");
    }

    private void ConvertInspirationToOutline_Click(object sender, RoutedEventArgs e)
    {
        var item = FindInspiration(sender);
        if (item is null) return;
        var existing = _project.Outline.FirstOrDefault(entry => entry.Id == item.OutlineItemId);
        var outlineId = existing?.Id ?? Guid.NewGuid().ToString("N");
        var draft = existing ?? new OutlineBeat(outlineId, GuessOutlineStage(item.ChapterId), item.Title, item.Content);
        var dialog = new OutlineItemWindow(_project.Chapters, draft) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        if (existing is null)
        {
            OutlinePlanningService.Add(_project, dialog.Result);
        }
        else
        {
            OutlinePlanningService.Replace(_project, existing.Id, dialog.Result);
        }
        item.OutlineItemId = dialog.Result.Id;
        item.Status = InspirationStatus.Applied;
        RefreshOutline();
        RefreshInspirationList();
        RefreshInspirationBadge();
        ScheduleSave();
        SetInspirationStatus("已转为大纲情节点。", "TealBrush", "TealSoftBrush");
    }

    private OutlineStage GuessOutlineStage(string chapterId)
    {
        var index = Math.Max(0, _project.Chapters.FindIndex(chapter => chapter.Id == chapterId));
        var ratio = (index + 1d) / Math.Max(1, _project.Chapters.Count);
        return ratio switch
        {
            <= 0.25 => OutlineStage.Setup,
            <= 0.68 => OutlineStage.Rising,
            <= 0.88 => OutlineStage.Climax,
            _ => OutlineStage.Ending,
        };
    }

    private void ContinueInspiration_Click(object sender, RoutedEventArgs e)
    {
        var item = FindInspiration(sender);
        if (item is null) return;
        foreach (var option in InspirationModeCombo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(option.Tag?.ToString(), item.Mode.ToString(), StringComparison.Ordinal))
            {
                InspirationModeCombo.SelectedItem = option;
                break;
            }
        }
        InspirationPromptBox.Text = $"基于方案「{item.Title}」继续发散，但提供不同的推进与代价：\n{item.Content}";
        InspirationPromptBox.Focus();
        InspirationPromptBox.CaretIndex = InspirationPromptBox.Text.Length;
        SetInspirationStatus("已把该方案放入问题框，可继续补充要求。", "TealBrush", "TealSoftBrush");
    }

    private void CopyInspiration_Click(object sender, RoutedEventArgs e)
    {
        var item = FindInspiration(sender);
        if (item is null) return;
        try
        {
            Clipboard.SetText($"{item.Title}{Environment.NewLine}{item.Content}");
            SetInspirationStatus("方案已复制。", "TealBrush", "TealSoftBrush");
        }
        catch (Exception error)
        {
            SetInspirationStatus($"复制失败：{error.Message}", "AccentBrush", "AccentSoftBrush");
        }
    }

    private void ArchiveInspiration_Click(object sender, RoutedEventArgs e)
    {
        var item = FindInspiration(sender);
        if (item is null) return;
        item.Status = InspirationStatus.Archived;
        RefreshInspirationList();
        RefreshInspirationBadge();
        ScheduleSave();
        SetInspirationStatus("灵感已归档。", "TealBrush", "TealSoftBrush");
    }

    private void WorkspaceToolsButton_Click(object sender, RoutedEventArgs e)
    {
        var isSearchOpen = _isToolsDrawerOpen && SearchToolTab.IsChecked == true;
        if (isSearchOpen)
        {
            CloseWorkspaceTools();
            return;
        }

        SearchToolTab.IsChecked = true;
        if (!_isToolsDrawerOpen)
            OpenWorkspaceTools();

        Dispatcher.BeginInvoke(() =>
        {
            SearchQueryBox.Focus();
            SearchQueryBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OpenKnowledge_Click(object sender, RoutedEventArgs e)
    {
        KnowledgeToolTab.IsChecked = true;
        if (!_isToolsDrawerOpen) OpenWorkspaceTools();
        RefreshKnowledgeList();
    }

    private void OpenAiTasks_Click(object sender, RoutedEventArgs e)
    {
        if (_isToolsDrawerOpen && AiTasksToolTab.IsChecked == true)
        {
            CloseWorkspaceTools();
            return;
        }

        AiTasksToolTab.IsChecked = true;
        if (!_isToolsDrawerOpen) OpenWorkspaceTools();
        RefreshAiTasks();
    }

    private void OpenWorkspaceTools()
    {
        if (_isInspirationDrawerOpen) CloseInspirationDrawer(animated: false);
        _isToolsDrawerOpen = true;
        WorkspaceToolsDrawer.Visibility = Visibility.Visible;
        WorkspaceToolsDrawer.IsHitTestVisible = true;
        RefreshToolData();

        var transform = WorkspaceToolsDrawer.RenderTransform as TranslateTransform ?? new TranslateTransform();
        WorkspaceToolsDrawer.RenderTransform = transform;
        WorkspaceToolsDrawer.BeginAnimation(OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        WorkspaceToolsDrawer.Opacity = 1;
        transform.X = 0;
        if (!SystemParameters.ClientAreaAnimation)
        {
            return;
        }

        var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var slide = new DoubleAnimation(42, 0, TimeSpan.FromMilliseconds(230)) { EasingFunction = easing, FillBehavior = FillBehavior.Stop };
        slide.Completed += (_, _) =>
        {
            WorkspaceToolsDrawer.BeginAnimation(OpacityProperty, null);
            transform.BeginAnimation(TranslateTransform.XProperty, null);
            WorkspaceToolsDrawer.Opacity = 1;
            transform.X = 0;
        };
        WorkspaceToolsDrawer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
        transform.BeginAnimation(TranslateTransform.XProperty, slide);
        if (SearchToolTab.IsChecked == true)
            Dispatcher.BeginInvoke(() => SearchQueryBox.Focus(), DispatcherPriority.Input);
    }

    private void CloseWorkspaceTools_Click(object sender, RoutedEventArgs e) => CloseWorkspaceTools();

    private void CloseWorkspaceTools(bool animated = true)
    {
        if (!_isToolsDrawerOpen && WorkspaceToolsDrawer.Visibility != Visibility.Visible) return;
        _isToolsDrawerOpen = false;
        var transform = WorkspaceToolsDrawer.RenderTransform as TranslateTransform ?? new TranslateTransform();
        WorkspaceToolsDrawer.RenderTransform = transform;
        WorkspaceToolsDrawer.IsHitTestVisible = false;
        if (!animated || !SystemParameters.ClientAreaAnimation)
        {
            WorkspaceToolsDrawer.Visibility = Visibility.Collapsed;
            WorkspaceToolsDrawer.Opacity = 0;
            transform.X = 430;
            return;
        }

        var easing = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var slide = new DoubleAnimation(transform.X, 42, TimeSpan.FromMilliseconds(190)) { EasingFunction = easing, FillBehavior = FillBehavior.Stop };
        slide.Completed += (_, _) =>
        {
            if (_isToolsDrawerOpen) return;
            WorkspaceToolsDrawer.BeginAnimation(OpacityProperty, null);
            transform.BeginAnimation(TranslateTransform.XProperty, null);
            WorkspaceToolsDrawer.Visibility = Visibility.Collapsed;
            WorkspaceToolsDrawer.Opacity = 0;
            transform.X = 460;
        };
        WorkspaceToolsDrawer.BeginAnimation(OpacityProperty, new DoubleAnimation(WorkspaceToolsDrawer.Opacity, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
        transform.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void ToolTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton button) return;
        var tag = button.Tag?.ToString() ?? "Search";
        SearchToolPanel.Visibility = tag == "Search" ? Visibility.Visible : Visibility.Collapsed;
        BackupsToolPanel.Visibility = tag == "Backups" ? Visibility.Visible : Visibility.Collapsed;
        RecycleToolPanel.Visibility = tag == "Recycle" ? Visibility.Visible : Visibility.Collapsed;
        KnowledgeToolPanel.Visibility = tag == "Knowledge" ? Visibility.Visible : Visibility.Collapsed;
        AiTasksToolPanel.Visibility = tag == "AiTasks" ? Visibility.Visible : Visibility.Collapsed;
        ToolsDrawerTitleText.Text = tag switch
        {
            "Knowledge" => "人物与世界",
            "AiTasks" => "AI 任务中心",
            _ => "检索与版本",
        };

        FrameworkElement panel = tag switch
        {
            "Backups" => BackupsToolPanel,
            "Recycle" => RecycleToolPanel,
            "Knowledge" => KnowledgeToolPanel,
            "AiTasks" => AiTasksToolPanel,
            _ => SearchToolPanel,
        };
        if (tag == "Backups") RefreshBackupList();
        if (tag == "Recycle") RefreshRecycleList();
        if (tag == "Knowledge") RefreshKnowledgeList();
        if (tag == "AiTasks") RefreshAiTasks();
        AnimateEntrance(panel, 7);
    }

    private void RefreshToolData()
    {
        RefreshBackupList();
        RefreshRecycleList();
        RefreshKnowledgeList();
        RefreshConsistencyPanel();
        RefreshAiTasks();
    }

    private void RefreshAiTasks()
    {
        if (!IsLoaded) return;
        var filter = (AiTaskFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var tasks = _library.AiTasks
            .Where(task => filter switch
            {
                "Running" => task.Status is AiTaskStatus.Running or AiTaskStatus.Queued,
                "Retryable" => task.Status is AiTaskStatus.Failed or AiTaskStatus.Interrupted or AiTaskStatus.Cancelled,
                "Completed" => task.Status == AiTaskStatus.Completed,
                _ => true,
            })
            .OrderByDescending(task => task.CreatedAt)
            .Select(task => new AiTaskListItem(task, _library))
            .ToList();
        AiTaskList.ItemsSource = tasks;
        AiTaskCountText.Text = $"{tasks.Count} 个任务";
        AiTaskEmptyPanel.Visibility = tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshAiTaskChrome();
    }

    private void RefreshAiTaskChrome()
    {
        if (!IsLoaded) return;
        var activeTasks = _library.AiTasks
            .Where(task => task.Status is AiTaskStatus.Running or AiTaskStatus.Queued)
            .OrderByDescending(task => task.StartedAt ?? task.CreatedAt)
            .ToList();
        var retryableCount = _library.AiTasks.Count(task =>
            task.Status is AiTaskStatus.Failed or AiTaskStatus.Interrupted);
        var badgeCount = activeTasks.Count > 0 ? activeTasks.Count : retryableCount;
        AiTaskBadgeBorder.Visibility = badgeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        AiTaskBadgeText.Text = badgeCount > 99 ? "99+" : badgeCount.ToString();
        AiTaskBadgeBorder.Background = (Brush)FindResource(activeTasks.Count > 0 ? "TealBrush" : "AmberBrush");
        AiTasksButton.ToolTip = activeTasks.Count > 0
            ? $"AI 任务中心 · {activeTasks.Count} 项进行中"
            : retryableCount > 0
                ? $"AI 任务中心 · {retryableCount} 项需要处理"
                : "AI 任务中心";

        var activeTask = activeTasks.FirstOrDefault();
        var showActivity = activeTask is not null && ActualWidth >= 1180 && !_isFocusMode;
        var wasVisible = AiTaskActivityButton.Visibility == Visibility.Visible;
        AiTaskActivityButton.Visibility = showActivity ? Visibility.Visible : Visibility.Collapsed;
        if (activeTask is null) return;

        AiTaskActivityTitleText.Text = activeTask.Title;
        AiTaskActivityMessageText.Text = string.IsNullOrWhiteSpace(activeTask.Message) ? "正在准备" : activeTask.Message;
        AiTaskActivityCountText.Text = activeTasks.Count > 1 ? $"+{activeTasks.Count - 1}" : string.Empty;
        AiTaskActivityProgressBar.IsIndeterminate = activeTask.ProgressTotal <= 0;
        AiTaskActivityProgressBar.Maximum = Math.Max(1, activeTask.ProgressTotal);
        AiTaskActivityProgressBar.Value = Math.Clamp(activeTask.ProgressCurrent, 0, Math.Max(1, activeTask.ProgressTotal));
        AiTaskActivityButton.ToolTip = $"{activeTask.Title} · 点击打开任务中心";
        if (showActivity && !wasVisible) AnimateEntrance(AiTaskActivityButton, 4);
    }

    private AiTaskRecord StartAiTask(
        AiTaskType type,
        string title,
        ProjectDocument project,
        string chapterId = "",
        Dictionary<string, string>? parameters = null)
    {
        var task = AiTaskCenterService.Start(
            _library.AiTasks,
            type,
            title,
            project.Id,
            chapterId,
            _aiConfig,
            parameters);
        RefreshAiTasksIfVisible();
        ScheduleSave();
        return task;
    }

    private void RefreshAiTasksIfVisible()
    {
        RefreshAiTaskChrome();
        if (_isToolsDrawerOpen && AiTasksToolTab.IsChecked == true) RefreshAiTasks();
    }

    private void FinishAiTaskUpdate(AiTaskRecord task)
    {
        RefreshAiTaskChrome();
        RefreshAiTasksIfVisible();
        AnnounceAiTaskOutcome(task);
        ScheduleSave();
    }

    private void AnnounceAiTaskOutcome(AiTaskRecord task)
    {
        var brush = task.Status switch
        {
            AiTaskStatus.Completed => "TealBrush",
            AiTaskStatus.Failed => "AccentBrush",
            _ => "AmberBrush",
        };
        var message = string.IsNullOrWhiteSpace(task.Message) ? task.Status.ToString() : task.Message;
        SetStatus($"{task.Title} · {message}", brush);
        if (!SystemParameters.ClientAreaAnimation) return;
        AiTasksButton.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(240))
        {
            AutoReverse = true,
            EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
        });
    }

    private void AiTaskFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) RefreshAiTasks();
    }

    private void ClearCompletedAiTasks_Click(object sender, RoutedEventArgs e)
    {
        var removed = _library.AiTasks.RemoveAll(task => task.Status is AiTaskStatus.Completed or AiTaskStatus.Cancelled);
        RefreshAiTasks();
        if (removed == 0)
            SetToolsStatus("当前没有可清理的已完成任务。", "AmberBrush");
        else
        {
            ScheduleSave();
            SetToolsStatus($"已清理 {removed} 条任务记录。", "TealBrush");
        }
    }

    private void CancelAiTask_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var task = _library.AiTasks.FirstOrDefault(item => item.Id == id);
        if (task is null || task.Status != AiTaskStatus.Running) return;
        switch (task.Type)
        {
            case AiTaskType.Review: _reviewCancellation?.Cancel(); break;
            case AiTaskType.Consistency: _consistencyCancellation?.Cancel(); break;
            case AiTaskType.Inspiration: _inspirationCancellation?.Cancel(); break;
            case AiTaskType.Outline: _outlineCancellation?.Cancel(); break;
        }
        task.Message = "正在取消";
        RefreshAiTasks();
    }

    private void AiTaskCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: string id }) return;
        var task = _library.AiTasks.FirstOrDefault(item => item.Id == id);
        if (task is null) return;
        OpenAiTaskLocation(task);
        e.Handled = true;
    }

    private void OpenAiTaskLocation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var task = _library.AiTasks.FirstOrDefault(item => item.Id == id);
        if (task is not null) OpenAiTaskLocation(task);
        e.Handled = true;
    }

    private void OpenAiTaskLocation(AiTaskRecord task)
    {
        var project = _library.Projects.FirstOrDefault(item => item.Id == task.ProjectId);
        if (project is null)
        {
            SetToolsStatus("原作品已不存在，无法打开任务位置。", "AccentBrush");
            return;
        }

        _library.ActiveProjectId = project.Id;
        _project = project;
        if (project.Chapters.Any(chapter => chapter.Id == task.ChapterId))
            project.ActiveChapterId = task.ChapterId;
        RefreshAll();
        ScheduleSave();

        switch (task.Type)
        {
            case AiTaskType.Review:
                CloseWorkspaceTools();
                ReviewNav.IsChecked = true;
                ShowReviewView();
                break;
            case AiTaskType.Outline:
                CloseWorkspaceTools();
                OutlineNav.IsChecked = true;
                ShowOutlineView();
                break;
            case AiTaskType.Inspiration:
                CloseWorkspaceTools();
                ShowWriteView();
                OpenInspirationDrawer();
                break;
            case AiTaskType.Consistency:
                KnowledgeToolTab.IsChecked = true;
                RefreshKnowledgeList();
                RefreshConsistencyPanel();
                KnowledgeEditorPanel.Visibility = Visibility.Collapsed;
                KnowledgeListPanel.Visibility = Visibility.Collapsed;
                ConsistencyPanel.Visibility = Visibility.Visible;
                ConsistencyPanel.Opacity = 1;
                break;
        }

        SetStatus($"已打开任务位置 · {task.Title}", "TealBrush");
    }

    private async void RetryAiTask_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button { Tag: string id }) return;
        var task = _library.AiTasks.FirstOrDefault(item => item.Id == id);
        if (task is null) return;
        var project = _library.Projects.FirstOrDefault(item => item.Id == task.ProjectId);
        if (project is null)
        {
            SetToolsStatus("原作品已不存在，无法重试这项任务。", "AccentBrush");
            return;
        }
        _library.ActiveProjectId = project.Id;
        _project = project;
        if (project.Chapters.Any(chapter => chapter.Id == task.ChapterId)) project.ActiveChapterId = task.ChapterId;
        RefreshAll();
        CloseWorkspaceTools();
        switch (task.Type)
        {
            case AiTaskType.Review:
                ShowReviewView();
                await RunAiReviewAsync(automatic: false);
                break;
            case AiTaskType.Outline:
                await RunOutlineGenerationAsync(
                    task.Parameters.GetValueOrDefault("genre", string.Empty),
                    task.Parameters.GetValueOrDefault("constraints", string.Empty),
                    string.Equals(task.Parameters.GetValueOrDefault("mode"), "replace", StringComparison.OrdinalIgnoreCase));
                break;
            case AiTaskType.Inspiration:
                if (Enum.TryParse<InspirationMode>(task.Parameters.GetValueOrDefault("mode"), out var mode))
                    InspirationModeCombo.SelectedIndex = (int)mode;
                InspirationPromptBox.Text = task.Parameters.GetValueOrDefault("prompt", InspirationContextBuilder.DefaultPrompt(SelectedInspirationMode()));
                IncludePreviousChapterCheckBox.IsChecked = bool.TryParse(task.Parameters.GetValueOrDefault("previous"), out var previous) && previous;
                IncludeOutlineCheckBox.IsChecked = !bool.TryParse(task.Parameters.GetValueOrDefault("outline"), out var outline) || outline;
                IncludeKnowledgeCheckBox.IsChecked = !bool.TryParse(task.Parameters.GetValueOrDefault("knowledge"), out var knowledge) || knowledge;
                OpenInspirationDrawer();
                await GenerateInspirationAsync();
                break;
            case AiTaskType.Consistency:
                await RunConsistencyCheckAsync();
                break;
        }
    }

    private void RefreshKnowledgeList()
    {
        if (!IsLoaded) return;
        var filter = (KnowledgeFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var entries = _project.KnowledgeEntries
            .Where(entry => filter == "All" || string.Equals(entry.Type.ToString(), filter, StringComparison.Ordinal))
            .OrderBy(entry => entry.Type)
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(entry => new KnowledgeListItem(entry))
            .ToList();
        KnowledgeList.ItemsSource = entries;
        KnowledgeCountText.Text = $"{entries.Count} 条资料";
        KnowledgeEmptyPanel.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void KnowledgeFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        RefreshKnowledgeList();
    }

    private void KnowledgeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (KnowledgeList.SelectedItem is not KnowledgeListItem item) return;
        KnowledgeList.SelectedItem = null;
        OpenKnowledgeEditor(item.Entry, isNew: false);
    }

    private void NewKnowledge_Click(object sender, RoutedEventArgs e) =>
        OpenKnowledgeEditor(new KnowledgeEntry(), isNew: true);

    private void OpenKnowledgeEditor(KnowledgeEntry entry, bool isNew)
    {
        _editingKnowledgeEntry = entry;
        _isNewKnowledgeEntry = isNew;
        _knowledgeDeleteArmed = false;
        DeleteKnowledgeButton.Content = "删除";
        DeleteKnowledgeButton.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        KnowledgeEditorHeading.Text = isNew ? "新建资料" : $"编辑 · {entry.Name}";
        KnowledgeTypeCombo.SelectedIndex = entry.Type switch
        {
            KnowledgeEntryType.Location => 1,
            KnowledgeEntryType.Faction => 2,
            KnowledgeEntryType.WorldRule => 3,
            _ => 0,
        };
        KnowledgeNameBox.Text = entry.Name;
        KnowledgeSummaryBox.Text = entry.Summary;
        KnowledgeAliasesBox.Text = string.Join("，", entry.Aliases);
        KnowledgeNotesBox.Text = entry.Notes;
        SwitchKnowledgeSurface(showEditor: true);
        Dispatcher.BeginInvoke(() => KnowledgeNameBox.Focus(), DispatcherPriority.Input);
    }

    private void CloseKnowledgeEditor_Click(object sender, RoutedEventArgs e) => CloseKnowledgeEditor();

    private void CloseKnowledgeEditor()
    {
        _editingKnowledgeEntry = null;
        _isNewKnowledgeEntry = false;
        _knowledgeDeleteArmed = false;
        RefreshKnowledgeList();
        SwitchKnowledgeSurface(showEditor: false);
    }

    private void SwitchKnowledgeSurface(bool showEditor)
    {
        var incoming = showEditor ? KnowledgeEditorPanel : KnowledgeListPanel;
        var outgoing = showEditor ? KnowledgeListPanel : KnowledgeEditorPanel;
        var direction = showEditor ? 1d : -1d;
        SwitchKnowledgeSurface(incoming, outgoing, direction);
    }

    private static void SwitchKnowledgeSurface(FrameworkElement incoming, FrameworkElement outgoing, double direction)
    {
        var incomingTransform = incoming.RenderTransform as TranslateTransform ?? new TranslateTransform();
        var outgoingTransform = outgoing.RenderTransform as TranslateTransform ?? new TranslateTransform();
        incoming.RenderTransform = incomingTransform;
        outgoing.RenderTransform = outgoingTransform;
        incoming.Visibility = Visibility.Visible;

        if (!SystemParameters.ClientAreaAnimation)
        {
            outgoing.Visibility = Visibility.Collapsed;
            outgoing.Opacity = 1;
            outgoingTransform.X = 0;
            incoming.Opacity = 1;
            incomingTransform.X = 0;
            return;
        }

        var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        incoming.Opacity = 0;
        incomingTransform.X = direction * 22;
        var outgoingFade = new DoubleAnimation(outgoing.Opacity, 0, TimeSpan.FromMilliseconds(135))
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop,
        };
        outgoingFade.Completed += (_, _) =>
        {
            outgoing.BeginAnimation(OpacityProperty, null);
            outgoingTransform.BeginAnimation(TranslateTransform.XProperty, null);
            outgoing.Visibility = Visibility.Collapsed;
            outgoing.Opacity = 1;
            outgoingTransform.X = 0;
        };
        outgoing.BeginAnimation(OpacityProperty, outgoingFade);
        outgoingTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, direction * -12, TimeSpan.FromMilliseconds(145))
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop,
        });
        incoming.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(185))
        {
            BeginTime = TimeSpan.FromMilliseconds(45),
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop,
        });
        var slide = new DoubleAnimation(direction * 22, 0, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop,
        };
        slide.Completed += (_, _) =>
        {
            incoming.BeginAnimation(OpacityProperty, null);
            incomingTransform.BeginAnimation(TranslateTransform.XProperty, null);
            incoming.Opacity = 1;
            incomingTransform.X = 0;
        };
        incomingTransform.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void SaveKnowledge_Click(object sender, RoutedEventArgs e)
    {
        if (_editingKnowledgeEntry is null) return;
        var name = KnowledgeNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetToolsStatus("请先填写资料名称。", "AccentBrush");
            KnowledgeNameBox.Focus();
            return;
        }

        var entry = _editingKnowledgeEntry;
        entry.Type = Enum.TryParse<KnowledgeEntryType>(
            (KnowledgeTypeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var type)
                ? type
                : KnowledgeEntryType.Character;
        entry.Name = name;
        entry.Summary = KnowledgeSummaryBox.Text.Trim();
        entry.Aliases = KnowledgeAliasesBox.Text
            .Split([',', '，', ';', '；', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        entry.Notes = KnowledgeNotesBox.Text.Trim();
        entry.UpdatedAt = DateTimeOffset.Now;
        if (_isNewKnowledgeEntry) _project.KnowledgeEntries.Add(entry);

        ScheduleSave();
        SetToolsStatus($"“{entry.Name}”已保存到资料库。", "TealBrush");
        CloseKnowledgeEditor();
    }

    private void OpenConsistency_Click(object sender, RoutedEventArgs e)
    {
        RefreshConsistencyPanel();
        SwitchKnowledgeSurface(ConsistencyPanel, KnowledgeListPanel, 1);
    }

    private void CloseConsistency_Click(object sender, RoutedEventArgs e) =>
        SwitchKnowledgeSurface(KnowledgeListPanel, ConsistencyPanel, -1);

    private void RefreshConsistencyPanel()
    {
        if (!IsLoaded) return;
        var report = _project.LastConsistencyReport;
        var items = report?.Issues.Select(issue => new ConsistencyIssueListItem(issue, _project)).ToList() ?? [];
        ConsistencyIssueList.ItemsSource = items;
        var critical = report?.Issues.Count(issue => issue.Severity == ConsistencySeverity.Critical) ?? 0;
        var warning = report?.Issues.Count(issue => issue.Severity == ConsistencySeverity.Warning) ?? 0;
        var info = report?.Issues.Count(issue => issue.Severity == ConsistencySeverity.Info) ?? 0;
        ConsistencyCriticalCountText.Text = critical.ToString();
        ConsistencyWarningCountText.Text = warning.ToString();
        ConsistencyInfoCountText.Text = info.ToString();
        ConsistencyEmptyPanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ConsistencyEmptyText.Text = report is null
            ? "运行检查后在这里查看结果"
            : items.Count == 0 ? "未发现明确的连续性矛盾" : string.Empty;

        if (report is null)
        {
            ConsistencyLastRunText.Text = "尚未检查";
            if (_consistencyCancellation is null) ConsistencyStatusBorder.Visibility = Visibility.Collapsed;
            return;
        }

        var stale = ProjectConsistencyService.IsStale(
            _project, SeriesLibraryService.GetCombinedKnowledge(_library, _project));
        ConsistencyLastRunText.Text = $"{report.CreatedAt:MM月dd日 HH:mm} · {report.Model}"
            + (stale ? " · 内容已变化" : string.Empty);
        if (stale && _consistencyCancellation is null)
            SetConsistencyStatus("正文或资料库已变化，当前结果基于上次检查版本。", "AmberBrush", "AmberSoftBrush");
        else if (_consistencyCancellation is null)
            ConsistencyStatusBorder.Visibility = Visibility.Collapsed;
    }

    private async void RunConsistencyCheck_Click(object sender, RoutedEventArgs e) => await RunConsistencyCheckAsync();

    private async Task RunConsistencyCheckAsync()
    {
        if (_consistencyCancellation is not null) return;
        if (!_aiConfig.IsComplete)
        {
            SetConsistencyStatus("请先在 AI 设置中填写可用的 API 配置。", "AccentBrush", "AccentSoftBrush");
            OpenSettings();
            return;
        }
        if (_project.Chapters.All(chapter => string.IsNullOrWhiteSpace(chapter.Content)))
        {
            SetConsistencyStatus("当前作品还没有可检查的正文。", "AmberBrush", "AmberSoftBrush");
            return;
        }

        var sourceProject = CloneProject(_project);
        var sourceProjectId = sourceProject.Id;
        var task = StartAiTask(AiTaskType.Consistency, $"全书一致性 · {sourceProject.Title}", sourceProject);
        var cancellation = new CancellationTokenSource();
        _consistencyCancellation = cancellation;
        RunConsistencyButton.IsEnabled = false;
        CancelConsistencyButton.Visibility = Visibility.Visible;
        SetConsistencyStatus($"正在准备《{sourceProject.Title}》的全书事实…", "AmberBrush", "AmberSoftBrush", canCancel: true);
        var progress = new Progress<AiConsistencyProgress>(state =>
        {
            var message = $"{state.Stage} · {state.Current}/{state.Total}，可继续编辑正文。";
            AiTaskCenterService.ReportProgress(task, state.Current, state.Total, message);
            RefreshAiTasksIfVisible();
            SetConsistencyStatus(message, "AmberBrush", "AmberSoftBrush", canCancel: true);
        });

        try
        {
            var report = await _aiService.AnalyzeConsistencyAsync(
                _aiConfig,
                sourceProject,
                SeriesLibraryService.GetCombinedKnowledge(_library, sourceProject),
                progress,
                cancellation.Token);
            var target = _library.Projects.FirstOrDefault(project => project.Id == sourceProjectId);
            if (target is null)
            {
                AiTaskCenterService.Interrupt(task, "原作品已被删除，结果未保存");
                SetConsistencyStatus("作品已被删除，本次结果未保存。", "AmberBrush", "AmberSoftBrush");
                return;
            }
            target.LastConsistencyReport = report;
            AiTaskCenterService.Complete(task, $"检查完成 · {report.Issues.Count} 项需确认");
            ScheduleSave();
            if (_project.Id == sourceProjectId)
            {
                RefreshConsistencyPanel();
                var stale = ProjectConsistencyService.IsStale(
                    target, SeriesLibraryService.GetCombinedKnowledge(_library, target));
                var message = report.Issues.Count == 0
                    ? "检查完成，未发现明确的连续性矛盾。"
                    : $"检查完成，共发现 {report.Issues.Count} 项需要确认的内容。";
                if (stale) message += " 检查期间正文有变化，结果已标记为旧版本。";
                SetConsistencyStatus(message, stale ? "AmberBrush" : "TealBrush", stale ? "AmberSoftBrush" : "TealSoftBrush");
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            AiTaskCenterService.Cancel(task);
            SetConsistencyStatus("全书检查已取消，原有结果保持不变。", "AmberBrush", "AmberSoftBrush");
        }
        catch (Exception error)
        {
            AiTaskCenterService.Fail(task, error);
            SetConsistencyStatus($"全书检查失败：{FriendlyAiError(error)}", "AccentBrush", "AccentSoftBrush");
        }
        finally
        {
            if (ReferenceEquals(_consistencyCancellation, cancellation)) _consistencyCancellation = null;
            cancellation.Dispose();
            RunConsistencyButton.IsEnabled = true;
            CancelConsistencyButton.Visibility = Visibility.Collapsed;
            FinishAiTaskUpdate(task);
        }
    }

    private void CancelConsistency_Click(object sender, RoutedEventArgs e)
    {
        _consistencyCancellation?.Cancel();
        SetConsistencyStatus("正在取消全书检查…", "AmberBrush", "AmberSoftBrush", canCancel: true);
    }

    private void SetConsistencyStatus(
        string message,
        string accentResource,
        string backgroundResource,
        bool canCancel = false)
    {
        var shouldAnimate = ConsistencyStatusBorder.Visibility != Visibility.Visible;
        ConsistencyStatusText.Text = message;
        ConsistencyStatusDot.Fill = (Brush)FindResource(accentResource);
        ConsistencyStatusBorder.Background = (Brush)FindResource(backgroundResource);
        CancelConsistencyButton.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
        ConsistencyStatusBorder.Visibility = Visibility.Visible;
        if (shouldAnimate) AnimateEntrance(ConsistencyStatusBorder, 5);
    }

    private void ConsistencyIssueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ConsistencyIssueList.SelectedItem is not ConsistencyIssueListItem item) return;
        ConsistencyIssueList.SelectedItem = null;
        if (string.IsNullOrWhiteSpace(item.Issue.ChapterId)) return;
        var chapter = _project.Chapters.FirstOrDefault(entry => entry.Id == item.Issue.ChapterId);
        if (chapter is null) return;

        _project.ActiveChapterId = chapter.Id;
        _project.ActiveVolumeId = chapter.VolumeId;
        RefreshWritingWorkspace();
        ShowWriteView();
        ScheduleSave();
        SetConsistencyStatus($"已定位到《{chapter.Title}》，结果面板保持打开。", "TealBrush", "TealSoftBrush");
    }

    private static ProjectDocument CloneProject(ProjectDocument project) =>
        JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(project))
        ?? throw new InvalidDataException("无法创建一致性检查快照。");

    private async void DeleteKnowledge_Click(object sender, RoutedEventArgs e)
    {
        if (_editingKnowledgeEntry is null || _isNewKnowledgeEntry) return;
        if (!_knowledgeDeleteArmed)
        {
            _knowledgeDeleteArmed = true;
            DeleteKnowledgeButton.Content = "再次点击确认";
            SetToolsStatus("再次点击删除按钮可移除这条资料。", "AmberBrush");
            var entryId = _editingKnowledgeEntry.Id;
            await Task.Delay(3500);
            if (_editingKnowledgeEntry?.Id == entryId && _knowledgeDeleteArmed)
            {
                _knowledgeDeleteArmed = false;
                DeleteKnowledgeButton.Content = "删除";
            }
            return;
        }

        var name = _editingKnowledgeEntry.Name;
        _project.KnowledgeEntries.Remove(_editingKnowledgeEntry);
        ScheduleSave();
        SetToolsStatus($"“{name}”已从资料库删除。", "AmberBrush");
        CloseKnowledgeEditor();
    }

    private void SetToolsStatus(string text, string brushResource = "TealBrush")
    {
        var shouldAnimate = ToolsStatusBorder.Visibility != Visibility.Visible;
        ToolsStatusText.Text = text;
        ToolsStatusDot.Fill = (Brush)FindResource(brushResource);
        ToolsStatusBorder.Visibility = Visibility.Visible;
        if (shouldAnimate) AnimateEntrance(ToolsStatusBorder, 5);
    }

    private void RunProjectSearch_Click(object sender, RoutedEventArgs e) => RunProjectSearch();

    private void SearchQueryBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        RunProjectSearch();
    }

    private void SearchOption_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(SearchQueryBox.Text)) RunProjectSearch();
    }

    private void RunProjectSearch()
    {
        var query = SearchQueryBox.Text;
        if (string.IsNullOrEmpty(query))
        {
            SearchResultsList.ItemsSource = null;
            SearchResultCountText.Text = "输入关键词开始搜索";
            SearchEmptyText.Text = "检索结果会显示在这里";
            SearchEmptyPanel.Visibility = Visibility.Visible;
            return;
        }

        var matches = ProjectSearchService.Search(_project, query, CaseSensitiveCheckBox.IsChecked == true);
        SearchResultsList.ItemsSource = matches;
        SearchResultCountText.Text = matches.Count >= 500 ? "显示前 500 处" : $"找到 {matches.Count} 处";
        SearchEmptyText.Text = matches.Count == 0 ? "当前作品中没有匹配内容" : string.Empty;
        SearchEmptyPanel.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SearchResultsList.SelectedItem is not ProjectSearchMatch match) return;
        SearchResultsList.SelectedItem = null;
        var chapter = _project.Chapters.FirstOrDefault(item => item.Id == match.ChapterId);
        if (chapter is null) return;

        _project.ActiveChapterId = chapter.Id;
        _project.ActiveVolumeId = chapter.VolumeId;
        RefreshWritingWorkspace();
        ShowWriteView();
        Dispatcher.BeginInvoke(() => HighlightSearchMatch(match), DispatcherPriority.Input);
    }

    private void HighlightSearchMatch(ProjectSearchMatch match)
    {
        var editor = match.Field switch
        {
            ProjectSearchField.ChapterTitle => ChapterTitleBox,
            ProjectSearchField.ChapterNote => ChapterNoteBox,
            _ => ChapterBodyBox,
        };
        var start = Math.Clamp(match.Index, 0, editor.Text.Length);
        var length = Math.Clamp(match.Length, 0, editor.Text.Length - start);
        editor.Focus();
        editor.Select(start, length);
    }

    private async void ReplaceAll_Click(object sender, RoutedEventArgs e)
    {
        var library = _library;
        var project = _project;
        var query = SearchQueryBox.Text;
        var replacement = ReplaceTextBox.Text;
        var caseSensitive = CaseSensitiveCheckBox.IsChecked == true;
        if (string.IsNullOrEmpty(query))
        {
            SetToolsStatus("请先输入要替换的内容。", "AccentBrush");
            return;
        }

        var matches = ProjectSearchService.Search(project, query, caseSensitive);
        if (matches.Count == 0)
        {
            SetToolsStatus("当前作品中没有可替换的内容。", "AmberBrush");
            return;
        }
        if (MessageBox.Show(this, $"将在当前作品的标题、正文和章节意图中替换 {matches.Count} 处内容。继续吗？\n\n操作前会自动创建安全版本。",
                "全书替换", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!await CreateSafetyBackupAsync("before-replace")) return;

        if (!EnsureActiveProject(library, project, "全书替换")) return;
        var currentMatchCount = ProjectSearchService.Search(project, query, caseSensitive).Count;
        if (currentMatchCount != matches.Count
            && MessageBox.Show(this,
                $"安全备份期间作品内容发生了变化。现在有 {currentMatchCount} 处匹配“{query}”，是否按当前内容继续替换？",
                "确认全书替换", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var result = ProjectSearchService.ReplaceAll(project, query, replacement, caseSensitive);
        _reviewUndoHistory.Clear();
        RefreshAll();
        await _storage.SaveLibraryAsync(library);
        RunProjectSearch();
        SetStatus("全书替换已保存", "TealBrush");
        SetToolsStatus($"已替换 {result.ReplacementCount} 处，受影响章节的旧审校定位已清除。", "TealBrush");
    }

    private async void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _storage.SaveLibraryAsync(_library);
            var backup = await _backupService.CreateAsync(_library, "manual", force: true);
            _cloudBackupCoordinator.QueueUpload(backup);
            RefreshBackupList();
            SetToolsStatus("已创建一个可恢复的完整书库版本。", "TealBrush");
        }
        catch (Exception error)
        {
            SetToolsStatus($"创建版本失败：{error.Message}", "AccentBrush");
        }
    }

    private LibraryBackupService CreateBackupService(BackupSettings settings) => new(
        _storage,
        settings.RetentionCount,
        LibraryBackupService.DefaultMinimumInterval,
        BackupSettingsStore.ResolveDirectory(_storage, settings));

    private async void OpenBackupSettings_Click(object sender, RoutedEventArgs e)
    {
        var oldService = _backupService;
        var defaultDirectory = Path.Combine(_storage.DataDirectory, "Backups");
        var dialog = new BackupSettingsWindow(
            _backupSettings,
            defaultDirectory,
            _cloudBackupCoordinator,
            RestoreCloudBackupAsync) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        try
        {
            var nextSettings = BackupSettings.Normalize(dialog.Result).Copy();
            var nextService = CreateBackupService(nextSettings);
            if (dialog.CopyExistingBackups
                && !string.Equals(
                    Path.GetFullPath(oldService.BackupDirectory).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(nextService.BackupDirectory).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(nextService.BackupDirectory);
                foreach (var backup in oldService.ListBackups())
                {
                    var target = Path.Combine(nextService.BackupDirectory, Path.GetFileName(backup.Path));
                    if (!File.Exists(target)) File.Copy(backup.Path, target);
                }
            }

            await _backupSettingsStore.SaveAsync(nextSettings);
            _backupSettings = nextSettings;
            _backupService = nextService;
            _cloudBackupCoordinator.SetLocalBackupDirectory(_backupService.BackupDirectory);
            var locationBackup = await _backupService.CreateAsync(_library, "location-change", force: true);
            _cloudBackupCoordinator.QueueUpload(locationBackup);
            RefreshBackupList();
            var backupLocation = nextSettings.ConnectionMode == BackupConnectionMode.SyncedFolder
                ? CloudSyncFolderDiscoveryService.GetProviderName(nextSettings.ProviderId)
                : "本机文件夹";
            SetStatus($"自动备份已连接到{backupLocation}", "TealBrush");
        }
        catch (Exception error)
        {
            SetStatus($"备份位置更新失败：{error.Message}", "AccentBrush");
        }
    }

    private void RefreshBackupList()
    {
        if (!IsInitialized) return;
        var items = _backupService.ListBackups().Select(info => new BackupListItem(info)).ToList();
        BackupList.ItemsSource = items;
        BackupCountText.Text = $"{items.Count} 个版本";
        RestoreBackupButton.IsEnabled = false;
    }

    private void BackupList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RestoreBackupButton.IsEnabled = BackupList.SelectedItem is BackupListItem;

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupList.SelectedItem is not BackupListItem selected) return;
        if (_isBusy)
        {
            MessageBox.Show(this, "请等待当前 AI 任务结束后再恢复书库版本。", "恢复书库版本", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show(this, $"恢复到 {selected.Title} 吗？\n\n当前书库会先保存为新的安全版本。",
                "恢复书库版本", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        var restartAutoReview = _autoReviewTimer.IsEnabled;
        var restartWritingDate = _writingDateTimer.IsEnabled;
        _saveTimer.Stop();
        _autoReviewTimer.Stop();
        _writingDateTimer.Stop();
        _isRestoringLibrary = true;
        SetStatus("正在恢复历史版本…", "AmberBrush");
        Mouse.OverrideCursor = Cursors.Wait;
        IsEnabled = false;
        try
        {
            await _storage.SaveLibraryAsync(_library);
            _library = await _backupService.RestoreWithSafetyBackupAsync(
                selected.Info,
                _library);
            _cloudBackupCoordinator.QueueUpload(_backupService.ListBackups().FirstOrDefault());
            _project = _library.ActiveProject;
            _reviewUndoHistory.Clear();
            RefreshAll();
            RefreshToolData();
            SetStatus("已恢复历史版本", "TealBrush");
            SetToolsStatus($"已恢复到 {selected.Title}。", "TealBrush");
        }
        catch (Exception error)
        {
            SetToolsStatus($"恢复失败：{error.Message}", "AccentBrush");
        }
        finally
        {
            _isRestoringLibrary = false;
            IsEnabled = true;
            Mouse.OverrideCursor = null;
            if (restartAutoReview) ConfigureAutoReviewTimer();
            if (restartWritingDate) _writingDateTimer.Start();
        }
    }

    private async Task RestoreCloudBackupAsync(CloudBackupItem item)
    {
        if (_isBusy) throw new InvalidOperationException("请等待当前 AI 任务结束后再恢复书库版本。");
        var downloaded = await _cloudBackupCoordinator.DownloadAsync(
            item, _backupService.BackupDirectory);
        if (!downloaded.IsSuccess || string.IsNullOrWhiteSpace(downloaded.Value))
            throw new InvalidOperationException(downloaded.Message);

        var downloadedPath = Path.GetFullPath(downloaded.Value);
        var backup = _backupService.ListBackups().FirstOrDefault(candidate =>
            string.Equals(
                Path.GetFullPath(candidate.Path),
                downloadedPath,
                StringComparison.OrdinalIgnoreCase));
        if (backup is null) throw new InvalidDataException("下载的云端文件不是可识别的书库版本。");

        _saveTimer.Stop();
        await _storage.SaveLibraryAsync(_library);
        _library = await _backupService.RestoreWithSafetyBackupAsync(backup, _library);
        _project = _library.ActiveProject;
        _reviewUndoHistory.Clear();
        RefreshAll();
        RefreshToolData();
        RefreshBackupList();
        _cloudBackupCoordinator.QueueUpload(_backupService.ListBackups().FirstOrDefault());
        SetStatus("已恢复云端版本", "TealBrush");
    }

    private void RefreshRecycleList()
    {
        if (!IsInitialized) return;
        var items = _project.DeletedChapters.Select(entry => new DeletedChapterListItem(entry)).ToList();
        RecycleList.ItemsSource = items;
        RecycleCountText.Text = $"{items.Count} 个章节";
        RecycleEmptyPanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RestoreChapterButton.IsEnabled = false;
        DeleteForeverButton.IsEnabled = false;
        EmptyRecycleButton.IsEnabled = items.Count > 0;
    }

    private void RecycleList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var hasSelection = RecycleList.SelectedItem is DeletedChapterListItem;
        RestoreChapterButton.IsEnabled = hasSelection;
        DeleteForeverButton.IsEnabled = hasSelection;
    }

    private async void RestoreChapter_Click(object sender, RoutedEventArgs e)
    {
        if (RecycleList.SelectedItem is not DeletedChapterListItem selected) return;
        var library = _library;
        var project = _project;
        if (!await CreateSafetyBackupAsync("before-restore-chapter")) return;
        if (!EnsureActiveProject(library, project, "恢复章节")) return;
        if (!project.DeletedChapters.Contains(selected.Entry))
        {
            SetToolsStatus("回收站内容已变化，恢复已取消，请重新选择。", "AmberBrush");
            return;
        }

        var chapter = RecycleBinService.RestoreChapter(project, selected.Entry.Id);
        RefreshWritingWorkspace();
        RefreshRecycleList();
        await _storage.SaveLibraryAsync(library);
        if (ReferenceEquals(_library, library) && ReferenceEquals(_project, project)) ShowWriteView();
        SetStatus("章节已恢复", "TealBrush");
        SetToolsStatus($"“{chapter.Title}”已恢复到作品中。", "TealBrush");
    }

    private async void DeleteForever_Click(object sender, RoutedEventArgs e)
    {
        if (RecycleList.SelectedItem is not DeletedChapterListItem selected) return;
        var library = _library;
        var project = _project;
        if (MessageBox.Show(this, $"永久删除“{selected.Title}”吗？此操作只能通过历史版本恢复。",
                "永久删除章节", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!await CreateSafetyBackupAsync("before-purge-chapter")) return;
        if (!EnsureActiveProject(library, project, "永久删除章节")) return;
        if (!project.DeletedChapters.Contains(selected.Entry))
        {
            SetToolsStatus("回收站内容已变化，永久删除已取消，请重新选择。", "AmberBrush");
            return;
        }

        RecycleBinService.DeletePermanently(project, selected.Entry.Id);
        await _storage.SaveLibraryAsync(library);
        if (ReferenceEquals(_library, library) && ReferenceEquals(_project, project)) RefreshRecycleList();
        SetToolsStatus("章节已永久删除，操作前版本仍可用于恢复。", "AmberBrush");
    }

    private async void EmptyRecycle_Click(object sender, RoutedEventArgs e)
    {
        var library = _library;
        var project = _project;
        if (project.DeletedChapters.Count == 0) return;
        var confirmedEntryIds = project.DeletedChapters.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        if (MessageBox.Show(this, $"永久删除回收站中的 {project.DeletedChapters.Count} 个章节吗？\n\n操作前会创建安全版本。",
                "清空回收站", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!await CreateSafetyBackupAsync("before-empty-recycle")) return;
        if (!EnsureActiveProject(library, project, "清空回收站")) return;
        var currentEntryIds = project.DeletedChapters.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        if (!confirmedEntryIds.SetEquals(currentEntryIds)
            && MessageBox.Show(this,
                $"安全备份期间回收站内容发生了变化。现在有 {project.DeletedChapters.Count} 个章节将被永久删除，是否继续？",
                "确认清空回收站", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var count = RecycleBinService.Empty(project);
        await _storage.SaveLibraryAsync(library);
        if (ReferenceEquals(_library, library) && ReferenceEquals(_project, project)) RefreshRecycleList();
        SetToolsStatus($"已清空 {count} 个章节，仍可从历史版本恢复。", "AmberBrush");
    }

    private void SidebarCollapse_Click(object sender, RoutedEventArgs e)
    {
        _isSidebarAutoCollapsed = false;
        _isSidebarManuallyExpanded = false;
        SetSidebarCollapsed(true);
    }

    private void SidebarExpand_Click(object sender, RoutedEventArgs e)
    {
        _isSidebarAutoCollapsed = false;
        _isSidebarManuallyExpanded = ActualWidth < SidebarCollapseThreshold;
        SetSidebarCollapsed(false);
    }

    private void SetSidebarCollapsed(bool collapsed)
    {
        if (_isSidebarAnimating || collapsed == _isSidebarCollapsed) return;
        _isSidebarCollapsed = collapsed;
        if (_isFocusMode || HomePanel.Visibility == Visibility.Visible || !SystemParameters.ClientAreaAnimation)
        {
            ApplySidebarState();
            return;
        }

        _isSidebarAnimating = true;
        SidebarCollapseButton.IsEnabled = false;
        SidebarExpandButton.IsEnabled = false;
        SidebarHost.Visibility = Visibility.Visible;
        var chapterTransform = new TranslateTransform();
        var railTransform = new TranslateTransform();
        ChapterSidebar.RenderTransform = chapterTransform;
        SidebarCollapsedRail.RenderTransform = railTransform;
        var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(230);

        if (collapsed)
        {
            SidebarCollapsedRail.Visibility = Visibility.Visible;
            SidebarHost.Width = SidebarCollapsedWidth;
            ChapterSidebar.Opacity = 0;
            chapterTransform.X = -18;
            SidebarCollapsedRail.Opacity = 1;
            railTransform.X = 0;
            var widthAnimation = new DoubleAnimation(SidebarExpandedWidth, SidebarCollapsedWidth, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop };
            widthAnimation.Completed += (_, _) =>
            {
                SidebarHost.BeginAnimation(WidthProperty, null);
                ChapterSidebar.BeginAnimation(OpacityProperty, null);
                chapterTransform.BeginAnimation(TranslateTransform.XProperty, null);
                SidebarCollapsedRail.BeginAnimation(OpacityProperty, null);
                railTransform.BeginAnimation(TranslateTransform.XProperty, null);
                ChapterSidebar.Visibility = Visibility.Collapsed;
                ChapterSidebar.Opacity = 1;
                SidebarCollapsedRail.Opacity = 1;
                SidebarCollapseButton.IsEnabled = true;
                SidebarExpandButton.IsEnabled = true;
                _isSidebarAnimating = false;
            };
            SidebarHost.BeginAnimation(WidthProperty, widthAnimation);
            ChapterSidebar.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
            chapterTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -18, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
            SidebarCollapsedRail.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = easing, FillBehavior = FillBehavior.Stop });
            railTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-6, 0, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
            return;
        }

        ChapterSidebar.Visibility = Visibility.Visible;
        SidebarCollapsedRail.Visibility = Visibility.Visible;
        SidebarHost.Width = SidebarExpandedWidth;
        ChapterSidebar.Opacity = 1;
        chapterTransform.X = 0;
        SidebarCollapsedRail.Opacity = 0;
        railTransform.X = -6;
        var expandAnimation = new DoubleAnimation(SidebarCollapsedWidth, SidebarExpandedWidth, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop };
        expandAnimation.Completed += (_, _) =>
        {
            SidebarHost.BeginAnimation(WidthProperty, null);
            ChapterSidebar.BeginAnimation(OpacityProperty, null);
            chapterTransform.BeginAnimation(TranslateTransform.XProperty, null);
            SidebarCollapsedRail.BeginAnimation(OpacityProperty, null);
            railTransform.BeginAnimation(TranslateTransform.XProperty, null);
            SidebarCollapsedRail.Visibility = Visibility.Collapsed;
            SidebarCollapsedRail.Opacity = 1;
            SidebarCollapseButton.IsEnabled = true;
            SidebarExpandButton.IsEnabled = true;
            _isSidebarAnimating = false;
        };
        SidebarHost.BeginAnimation(WidthProperty, expandAnimation);
        ChapterSidebar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { BeginTime = TimeSpan.FromMilliseconds(55), EasingFunction = easing, FillBehavior = FillBehavior.Stop });
        chapterTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-18, 0, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
        SidebarCollapsedRail.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120)) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
        railTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -6, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
    }

    private void ApplySidebarState()
    {
        var shouldHide = _isFocusMode || _isNewProjectPanelOpen || _isPublishingCenterOpen || HomePanel.Visibility == Visibility.Visible;
        SidebarHost.BeginAnimation(WidthProperty, null);
        SidebarHost.Width = shouldHide ? 0 : _isSidebarCollapsed ? SidebarCollapsedWidth : SidebarExpandedWidth;
        SidebarHost.Visibility = shouldHide ? Visibility.Collapsed : Visibility.Visible;
        ChapterSidebar.Visibility = _isSidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ChapterSidebar.Opacity = 1;
        SidebarCollapsedRail.Visibility = _isSidebarCollapsed ? Visibility.Visible : Visibility.Collapsed;
        SidebarCollapsedRail.Opacity = 1;
        SidebarCollapseButton.IsEnabled = true;
        SidebarExpandButton.IsEnabled = true;
        _isSidebarAnimating = false;
    }

    private void InspectorCollapse_Click(object sender, RoutedEventArgs e)
    {
        _isInspectorAutoCollapsed = false;
        _isInspectorManuallyExpanded = false;
        SetInspectorCollapsed(true);
    }

    private void InspectorExpand_Click(object sender, RoutedEventArgs e)
    {
        _isInspectorAutoCollapsed = false;
        _isInspectorManuallyExpanded = ActualWidth < InspectorCollapseThreshold;
        SetInspectorCollapsed(false);
    }

    private void SetInspectorCollapsed(bool collapsed)
    {
        if (_isInspectorAnimating || collapsed == _isInspectorCollapsed) return;
        _isInspectorCollapsed = collapsed;
        if (_isFocusMode || WritePanel.Visibility != Visibility.Visible)
        {
            ApplyInspectorState();
            return;
        }

        if (!SystemParameters.ClientAreaAnimation)
        {
            ApplyInspectorState();
            return;
        }

        _isInspectorAnimating = true;
        InspectorCollapseButton.IsEnabled = false;
        InspectorExpandButton.IsEnabled = false;
        var panelTransform = new TranslateTransform();
        var railTransform = new TranslateTransform();
        InspectorPanel.RenderTransform = panelTransform;
        InspectorCollapsedRail.RenderTransform = railTransform;
        var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(230);

        if (collapsed)
        {
            InspectorHost.Visibility = Visibility.Visible;
            InspectorPanel.Visibility = Visibility.Visible;
            InspectorCollapsedRail.Visibility = Visibility.Visible;
            var startWidth = Math.Max(InspectorHost.ActualWidth, InspectorHostExpandedWidth);
            InspectorHost.Width = InspectorHostCollapsedWidth;
            InspectorPanel.Width = InspectorPanelWidth;
            InspectorPanel.Opacity = 0;
            panelTransform.X = 22;
            InspectorCollapsedRail.Opacity = 1;
            railTransform.X = 0;
            var widthAnimation = new DoubleAnimation(startWidth, InspectorHostCollapsedWidth, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop };
            widthAnimation.Completed += (_, _) =>
            {
                InspectorHost.BeginAnimation(WidthProperty, null);
                InspectorPanel.BeginAnimation(OpacityProperty, null);
                panelTransform.BeginAnimation(TranslateTransform.XProperty, null);
                InspectorCollapsedRail.BeginAnimation(OpacityProperty, null);
                railTransform.BeginAnimation(TranslateTransform.XProperty, null);
                InspectorPanel.Visibility = Visibility.Collapsed;
                InspectorPanel.Opacity = 1;
                panelTransform.X = 0;
                InspectorCollapsedRail.Opacity = 1;
                railTransform.X = 0;
                InspectorExpandButton.IsEnabled = true;
                InspectorCollapseButton.IsEnabled = true;
                _isInspectorAnimating = false;
            };
            InspectorHost.BeginAnimation(WidthProperty, widthAnimation);
            InspectorPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
            panelTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 22, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
            InspectorCollapsedRail.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(145)) { BeginTime = TimeSpan.FromMilliseconds(70), EasingFunction = easing, FillBehavior = FillBehavior.Stop });
            railTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(8, 0, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
            return;
        }

        InspectorHost.Visibility = Visibility.Visible;
        InspectorPanel.Visibility = Visibility.Visible;
        InspectorCollapsedRail.Visibility = Visibility.Visible;
        InspectorHost.Width = InspectorHostExpandedWidth;
        InspectorPanel.Width = InspectorPanelWidth;
        InspectorPanel.Opacity = 1;
        panelTransform.X = 0;
        InspectorCollapsedRail.Opacity = 0;
        railTransform.X = 8;
        var expandAnimation = new DoubleAnimation(InspectorHostCollapsedWidth, InspectorHostExpandedWidth, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop };
        expandAnimation.Completed += (_, _) =>
        {
            InspectorHost.BeginAnimation(WidthProperty, null);
            InspectorPanel.BeginAnimation(OpacityProperty, null);
            panelTransform.BeginAnimation(TranslateTransform.XProperty, null);
            InspectorCollapsedRail.BeginAnimation(OpacityProperty, null);
            railTransform.BeginAnimation(TranslateTransform.XProperty, null);
            InspectorCollapsedRail.Visibility = Visibility.Collapsed;
            InspectorCollapsedRail.Opacity = 1;
            InspectorCollapseButton.IsEnabled = true;
            InspectorExpandButton.IsEnabled = true;
            _isInspectorAnimating = false;
        };
        InspectorHost.BeginAnimation(WidthProperty, expandAnimation);
        InspectorPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(175)) { BeginTime = TimeSpan.FromMilliseconds(45), EasingFunction = easing, FillBehavior = FillBehavior.Stop });
        panelTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(22, 0, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
        InspectorCollapsedRail.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(125)) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
        railTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 8, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
    }

    private void ApplyInspectorState()
    {
        InspectorHost.BeginAnimation(WidthProperty, null);
        InspectorPanel.BeginAnimation(OpacityProperty, null);
        InspectorCollapsedRail.BeginAnimation(OpacityProperty, null);
        InspectorPanel.RenderTransform = Transform.Identity;
        InspectorCollapsedRail.RenderTransform = Transform.Identity;
        InspectorHost.Width = _isFocusMode ? 0 : _isInspectorCollapsed ? InspectorHostCollapsedWidth : InspectorHostExpandedWidth;
        InspectorPanel.Width = InspectorPanelWidth;
        InspectorPanel.Opacity = 1;
        InspectorCollapsedRail.Opacity = 1;
        InspectorPanel.Visibility = _isInspectorCollapsed ? Visibility.Collapsed : Visibility.Visible;
        InspectorCollapsedRail.Visibility = _isInspectorCollapsed ? Visibility.Visible : Visibility.Collapsed;
        var isWriteView = WritePanel.Visibility == Visibility.Visible;
        InspectorHost.Visibility = !_isFocusMode && isWriteView ? Visibility.Visible : Visibility.Collapsed;
        InspectorCollapseButton.IsEnabled = true;
        InspectorExpandButton.IsEnabled = true;
        _isInspectorAnimating = false;
    }

    private void FocusButton_Click(object sender, RoutedEventArgs e)
    {
        _isFocusMode = !_isFocusMode;
        if (_isFocusMode) CloseWorkspaceTools(animated: false);
        TopBar.Visibility = _isFocusMode ? Visibility.Collapsed : Visibility.Visible;
        ApplySidebarState();
        ApplyInspectorState();
        Grid.SetColumn(WritePanel, _isFocusMode ? 0 : 1);
        Grid.SetColumnSpan(WritePanel, _isFocusMode ? 3 : 1);
        FocusGlyph.Text = _isFocusMode ? "\uE711" : "\uE740";
        FocusButton.ToolTip = _isFocusMode ? "退出专注模式" : "专注模式";
        if (!_isFocusMode) ApplyResponsiveLayout();
    }

    private void RunLocalReview_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_project.ActiveChapter.Content))
        {
            SetReviewStatus("当前章节还没有正文，写入内容后再运行检查。", "AccentBrush", "AccentSoftBrush");
            return;
        }
        _project.ReviewByChapter[_project.ActiveChapter.Id] = _proofreader.Review(
            _project.ActiveChapter.Content,
            _project.ProofreadingSettings).ToList();
        RememberReviewState(_project, _project.ActiveChapter);
        RefreshReview();
        ScheduleSave();
        var count = _project.ReviewByChapter[_project.ActiveChapter.Id].Count;
        SetReviewStatus(count == 0 ? "本地检查完成，未发现明显问题。" : $"本地检查完成，共发现 {count} 项建议。", "TealBrush", "TealSoftBrush");
    }

    private void OpenReviewSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ReviewSettingsWindow(_project.ProofreadingSettings) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        _project.ProofreadingSettings = dialog.Result;
        ScheduleSave();
        SetReviewStatus("审校规则与词库已保存，将在下次审校时生效。", "TealBrush", "TealSoftBrush");
    }

    private void OpenRevisionCenter_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _project.Chapters.Count == 0) return;
        var chapter = _project.ActiveChapter;
        var dialog = new RevisionCenterWindow(chapter, ChapterBodyBox.SelectionStart, ChapterBodyBox.SelectionLength)
        {
            Owner = this,
        };
        dialog.Changed += (_, _) => ApplyRevisionCenterChanges(chapter);
        dialog.ShowDialog();
        ApplyRevisionCenterChanges(chapter);

        if (!dialog.HasLocateRequest || chapter.Id != _project.ActiveChapter.Id) return;
        ShowWriteView();
        ChapterBodyBox.Focus();
        var start = Math.Clamp(dialog.LocateStart, 0, ChapterBodyBox.Text.Length);
        var length = Math.Clamp(dialog.LocateLength, 0, ChapterBodyBox.Text.Length - start);
        ChapterBodyBox.Select(start, length);
        if (length > 0) ChapterBodyBox.ScrollToLine(ChapterBodyBox.GetLineIndexFromCharacterIndex(start));
    }

    private void ApplyRevisionCenterChanges(Chapter chapter)
    {
        if (chapter.Id != _project.ActiveChapter.Id) return;
        var previousContent = ChapterBodyBox.Text;
        var contentChanged = !string.Equals(previousContent, chapter.Content, StringComparison.Ordinal);
        if (contentChanged && _project.ReviewByChapter.TryGetValue(chapter.Id, out var issues))
        {
            ReviewIssueTracker.RebaseAfterEdit(issues, previousContent, chapter.Content);
            RememberReviewState(_project, chapter);
        }

        var wasLoading = _isLoading;
        _isLoading = true;
        if (!string.Equals(ChapterTitleBox.Text, chapter.Title, StringComparison.Ordinal))
            ChapterTitleBox.Text = chapter.Title;
        if (contentChanged)
        {
            ChapterBodyBox.Text = chapter.Content;
            ResetUndoHistory(ChapterBodyBox);
        }
        _isLoading = wasLoading;

        RefreshChapterList();
        UpdateChapterContext();
        RefreshWordStats();
        RefreshProjectMeta();
        RefreshHome();
        RefreshChapterAnnotationHighlights();
        RefreshReview();
        ScheduleSave();
        SetStatus("修订内容已保存", "TealBrush");
    }

    private void ReplaceSingleTypo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string issueId) return;
        ReplaceTypos([issueId]);
        e.Handled = true;
    }

    private void ReplaceSelectedTypos_Click(object sender, RoutedEventArgs e) =>
        ReplaceTypos(_selectedReviewIssueIds);

    private void ReplaceTypos(IEnumerable<string> issueIds)
    {
        if (_isBusy || !_project.ReviewByChapter.TryGetValue(_project.ActiveChapter.Id, out var issues)) return;

        var chapter = _project.ActiveChapter;
        var previousContent = chapter.Content;
        var requestedIds = issueIds.ToHashSet(StringComparer.Ordinal);
        var result = ReviewBatchReplacementService.ReplaceTypos(previousContent, issues, requestedIds);
        if (result.Replacements.Count == 0)
        {
            SetReviewStatus("所选建议已失效或不能安全替换，请重新审校后确认。", "AmberBrush", "AmberSoftBrush");
            return;
        }

        RememberReviewState(_project, chapter);
        _reviewUndoHistory.Remember(
            _project.Id,
            chapter.Id,
            result.Content,
            hasReview: true,
            result.RemainingIssues);

        var caretIndex = RebaseCaretAfterReplacements(ChapterBodyBox.CaretIndex, result.Replacements);
        _isApplyingTypoBatch = true;
        ChapterBodyBox.BeginChange();
        try
        {
            foreach (var replacement in result.Replacements)
            {
                ChapterBodyBox.Select(replacement.Index, replacement.Length);
                ChapterBodyBox.SelectedText = replacement.Replacement;
            }
        }
        finally
        {
            ChapterBodyBox.EndChange();
            _isApplyingTypoBatch = false;
        }

        chapter.Content = result.Content;
        ChapterAnnotationService.RebaseAfterEdit(chapter, previousContent, result.Content);
        _project.ReviewByChapter[chapter.Id] = result.RemainingIssues.Concat(result.AcceptedIssues).ToList();
        _selectedReviewIssueIds.ExceptWith(result.Replacements.Select(replacement => replacement.IssueId));
        RememberReviewState(_project, chapter);
        ChapterBodyBox.CaretIndex = Math.Min(caretIndex, ChapterBodyBox.Text.Length);
        RefreshWordStats();
        RefreshProjectMeta();
        RefreshChapterAnnotationHighlights();
        RefreshReview();
        ScheduleSave();
        SetReviewStatus($"已替换 {result.Replacements.Count} 处错字，可使用撤销恢复。", "TealBrush", "TealSoftBrush");
    }

    private void AcceptReviewIssue_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string issueId) return;
        if (_project.ReviewByChapter.TryGetValue(_project.ActiveChapter.Id, out var issues)
            && ReviewDecisionService.AcceptAsTask(_project.ActiveChapter, issues, issueId))
        {
            _selectedReviewIssueIds.Remove(issueId);
            RefreshReview();
            ScheduleSave();
            SetReviewStatus("建议已保留为修订任务。", "TealBrush", "TealSoftBrush");
        }
        e.Handled = true;
    }

    private void RejectReviewIssue_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string issueId) return;
        if (_project.ReviewByChapter.TryGetValue(_project.ActiveChapter.Id, out var issues)
            && ReviewDecisionService.Reject(issues, issueId))
        {
            _selectedReviewIssueIds.Remove(issueId);
            RefreshReview();
            ScheduleSave();
            SetReviewStatus("已忽略这条审校建议。", "InkFaintBrush", "PaperSoftBrush");
        }
        e.Handled = true;
    }

    private void ReviewIssueCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox || checkBox.DataContext is not ReviewIssueItem item) return;
        if (checkBox.IsChecked == true)
            _selectedReviewIssueIds.Add(item.Issue.Id);
        else
            _selectedReviewIssueIds.Remove(item.Issue.Id);
        UpdateTypoReplacementButtons();
        e.Handled = true;
    }

    private void SelectAllTypos_Click(object sender, RoutedEventArgs e)
    {
        var selectAll = ReviewSelectAllTyposCheckBox.IsChecked == true;
        _selectedReviewIssueIds.Clear();
        foreach (var item in _reviewItems.Where(item => item.CanReplace))
        {
            item.IsSelectedForReplacement = selectAll;
            if (selectAll) _selectedReviewIssueIds.Add(item.Issue.Id);
        }
        UpdateTypoReplacementButtons();
        e.Handled = true;
    }

    private static int RebaseCaretAfterReplacements(int caretIndex, IEnumerable<ReviewTextReplacement> replacements)
    {
        foreach (var replacement in replacements.OrderBy(item => item.Index))
        {
            if (caretIndex <= replacement.Index) continue;
            if (caretIndex <= replacement.Index + replacement.Length)
                caretIndex = replacement.Index + replacement.Replacement.Length;
            else
                caretIndex += replacement.Replacement.Length - replacement.Length;
        }

        return Math.Max(0, caretIndex);
    }

    private async void RunAiReview_Click(object sender, RoutedEventArgs e)
    {
        await RunAiReviewAsync(automatic: false);
        ConfigureAutoReviewTimer();
    }

    private async Task RunAiReviewAsync(bool automatic)
    {
        if (_isBusy) return;
        if (!_aiConfig.IsComplete)
        {
            if (automatic)
                SetReviewStatus("自动 AI 审校未运行：请先完善 AI 设置。", "AccentBrush", "AccentSoftBrush");
            else
                OpenSettings();
            return;
        }
        if (string.IsNullOrWhiteSpace(_project.ActiveChapter.Content))
        {
            SetReviewStatus(automatic
                ? "自动 AI 审校已跳过：当前章节没有正文。"
                : "当前章节还没有正文，写入内容后再运行 AI 审校。", "AccentBrush", "AccentSoftBrush");
            return;
        }

        var reviewProject = _project;
        var reviewChapter = _project.ActiveChapter;
        var reviewSnapshot = new Chapter
        {
            Id = reviewChapter.Id,
            Title = reviewChapter.Title,
            Content = reviewChapter.Content,
        };
        var task = StartAiTask(
            AiTaskType.Review,
            $"{(automatic ? "自动审校" : "AI 审校")} · {reviewChapter.Title}",
            reviewProject,
            reviewChapter.Id,
            new Dictionary<string, string> { ["automatic"] = automatic.ToString() });
        var cancellation = new CancellationTokenSource();
        _reviewCancellation = cancellation;
        var reviewName = automatic ? "自动 AI 审校" : "AI 审校";
        var completedSegments = 0;
        var totalSegments = AiService.GetReviewStepCount(reviewSnapshot.Content);
        var visibleIssueCount = 0;
        var reviewInvalidated = false;
        var progress = new Progress<AiReviewProgress>(state =>
        {
            totalSegments = state.TotalSegments;
            var stageProgress = state.StageTotal > 1
                ? $"{state.Stage} {state.StageCurrent}/{state.StageTotal} 批"
                : state.Stage;
            var message = $"{reviewName} · {stageProgress}（总进度 {state.CurrentSegment}/{state.TotalSegments}）…";
            AiTaskCenterService.ReportProgress(task, state.CurrentSegment, state.TotalSegments, message);
            RefreshAiTasksIfVisible();
            SetReviewStatus(message, "AmberBrush", "AmberSoftBrush", canCancel: true);
        });
        SetReviewStatus($"{reviewName}正在准备全文…", "AmberBrush", "AmberSoftBrush", canCancel: true);
        SetBusy(true, $"{reviewName}进行中", showWaitCursor: false);
        try
        {
            var settings = reviewProject.ProofreadingSettings;
            var localIssues = _proofreader.Review(reviewSnapshot.Content, settings);
            var streamedAiIssues = new List<ReviewIssue>();
            List<ReviewIssue> BuildVisibleIssues() => _proofreader.FilterIssues(
                    reviewSnapshot.Content,
                    localIssues.Concat(streamedAiIssues),
                    settings)
                .GroupBy(issue => (issue.Title, issue.Index))
                .Select(group => group.First())
                .ToList();

            void PublishVisibleIssues()
            {
                var combined = BuildVisibleIssues();
                visibleIssueCount = combined.Count;
                reviewProject.ReviewByChapter[reviewChapter.Id] = combined;
                RememberReviewState(reviewProject, reviewChapter);
                if (ReferenceEquals(_project, reviewProject)
                    && string.Equals(_project.ActiveChapter.Id, reviewChapter.Id, StringComparison.Ordinal))
                    RefreshReview();
                ScheduleSave();
            }

            PublishVisibleIssues();
            SetReviewStatus(
                $"本地检查已完成 · {visibleIssueCount} 项建议，AI 错别字检查正在逐句分析…",
                "AmberBrush",
                "AmberSoftBrush",
                canCancel: true);

            Task OnSegmentCompleted(AiReviewSegmentResult result)
            {
                if (!string.Equals(reviewChapter.Content, reviewSnapshot.Content, StringComparison.Ordinal))
                {
                    reviewInvalidated = true;
                    cancellation.Cancel();
                    return Task.CompletedTask;
                }

                completedSegments = result.CompletedSegments;
                totalSegments = result.TotalSegments;
                streamedAiIssues.AddRange(result.Issues);
                PublishVisibleIssues();
                var stageProgress = result.StageTotal > 1
                    ? $"{result.Stage} {result.StageCompleted}/{result.StageTotal} 批完成"
                    : $"{result.Stage}完成";
                var message = $"{stageProgress} · 总进度 {completedSegments}/{totalSegments} · 当前 {visibleIssueCount} 项建议";
                AiTaskCenterService.ReportProgress(task, completedSegments, totalSegments, message);
                RefreshAiTasksIfVisible();
                SetReviewStatus($"{reviewName}{message}", "AmberBrush", "AmberSoftBrush", canCancel: true);
                return Task.CompletedTask;
            }

            _ = await _aiService.ReviewAsync(
                _aiConfig,
                reviewSnapshot,
                progress,
                OnSegmentCompleted,
                cancellation.Token);
            if (reviewInvalidated
                || !string.Equals(reviewChapter.Content, reviewSnapshot.Content, StringComparison.Ordinal))
            {
                AiTaskCenterService.Interrupt(task, "正文发生修改，已停止后续审校并保留已完成结果");
                SetReviewStatus(
                    $"正文已修改，AI 审校已停止；已保留 {completedSegments}/{totalSegments} 步的 {visibleIssueCount} 项建议。",
                    "AmberBrush",
                    "AmberSoftBrush");
                return;
            }

            AiTaskCenterService.Complete(task, $"审校完成 · {visibleIssueCount} 项建议");
            ScheduleSave();
            SetReviewStatus(visibleIssueCount == 0
                ? $"{reviewName}完成，未发现明显问题。"
                : $"{reviewName}完成，共发现 {visibleIssueCount} 项建议。", "TealBrush", "TealSoftBrush");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (reviewInvalidated)
            {
                AiTaskCenterService.Interrupt(task, "正文发生修改，已停止后续审校并保留已完成结果");
                SetReviewStatus(
                    $"正文已修改，AI 审校已停止；已保留 {completedSegments}/{totalSegments} 步的 {visibleIssueCount} 项建议。",
                    "AmberBrush",
                    "AmberSoftBrush");
            }
            else
            {
                AiTaskCenterService.Cancel(task);
                SetReviewStatus(
                    $"{reviewName}已取消，已保留 {completedSegments}/{totalSegments} 步的 {visibleIssueCount} 项建议。",
                    "AmberBrush",
                    "AmberSoftBrush");
            }
        }
        catch (Exception error)
        {
            AiTaskCenterService.Fail(task, error);
            SetReviewStatus(
                $"{reviewName}失败：{FriendlyAiError(error)}；已保留 {completedSegments}/{totalSegments} 步的 {visibleIssueCount} 项建议。",
                "AccentBrush",
                "AccentSoftBrush");
        }
        finally
        {
            if (ReferenceEquals(_reviewCancellation, cancellation)) _reviewCancellation = null;
            cancellation.Dispose();
            SetBusy(false, "已保存");
            FinishAiTaskUpdate(task);
        }
    }

    private void CancelReview_Click(object sender, RoutedEventArgs e)
    {
        if (_reviewCancellation is null) return;
        SetReviewStatus("正在取消审校…", "AmberBrush", "AmberSoftBrush");
        _reviewCancellation.Cancel();
    }

    private void SetReviewStatus(string message, string accentResource, string backgroundResource, bool canCancel = false)
    {
        var accent = (Brush)FindResource(accentResource);
        var background = (Brush)FindResource(backgroundResource);
        SetReviewStatusSurface(ReviewStatusBorder, ReviewStatusDot, ReviewStatusText, CancelReviewButton, message, accent, background, canCancel);
        SetReviewStatusSurface(InspectorReviewStatusBorder, InspectorReviewStatusDot, InspectorReviewStatusText, InspectorCancelReviewButton, message, accent, background, canCancel);
        CollapsedInspectorStatusDot.Fill = accent;
        CollapsedInspectorStatusDot.ToolTip = message;
    }

    private static void SetReviewStatusSurface(
        Border border,
        System.Windows.Shapes.Ellipse dot,
        TextBlock text,
        Button cancelButton,
        string message,
        Brush accent,
        Brush background,
        bool canCancel)
    {
        var shouldAnimate = border.Visibility != Visibility.Visible;
        text.Text = message;
        dot.Fill = accent;
        border.BorderBrush = accent;
        border.Background = background;
        border.Visibility = Visibility.Visible;
        cancelButton.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
        cancelButton.IsEnabled = canCancel;
        if (shouldAnimate) AnimateEntrance(border, 6);
    }

    private void ClearReviewStatus()
    {
        ReviewStatusBorder.Visibility = Visibility.Collapsed;
        InspectorReviewStatusBorder.Visibility = Visibility.Collapsed;
        CollapsedInspectorAiReviewButton.ToolTip = "运行 AI 审校";
    }

    private void ReviewCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { DataContext: ReviewIssueItem item }) return;
        ShowWriteView();
        if (item.Issue.Index >= 0)
        {
            ChapterBodyBox.Focus();
            var selectionLength = Math.Min(Math.Max(1, item.Issue.Excerpt.Length), ChapterBodyBox.Text.Length - item.Issue.Index);
            if (selectionLength > 0) ChapterBodyBox.Select(item.Issue.Index, selectionLength);
        }
        e.Handled = true;
    }

    private void AddOutline_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OutlineItemWindow(_project.Chapters) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        OutlinePlanningService.Add(_project, dialog.Result);
        RefreshOutline();
        ScheduleSave();
    }

    private void EditOutline_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        var item = _project.Outline.FirstOrDefault(entry => entry.Id == element.Tag?.ToString());
        if (item is null) return;
        var dialog = new OutlineItemWindow(_project.Chapters, item) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        OutlinePlanningService.Replace(_project, item.Id, dialog.Result);
        RefreshOutline();
        ScheduleSave();
    }

    private void DeleteOutline_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        var item = OutlinePlanningService.Find(_project, element.Tag?.ToString());
        if (item is null) return;
        if (MessageBox.Show(this, $"删除情节点“{item.Title}”吗？", "删除情节点", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        OutlinePlanningService.Delete(_project, item.Id);
        RefreshOutline();
        ScheduleSave();
    }

    private void OpenOutlineMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: not null } button) return;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.IsOpen = true;
    }

    private void OpenOutlineChapter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        var item = OutlinePlanningService.Find(_project, element.Tag?.ToString());
        if (item is null || _project.Chapters.All(chapter => chapter.Id != item.ChapterId)) return;
        _project.ActiveChapterId = item.ChapterId;
        _project.ActiveVolumeId = _project.ActiveChapter.VolumeId;
        RefreshWritingWorkspace();
        ShowWriteView();
        ScheduleSave();
    }

    private void MoveOutlineUp_Click(object sender, RoutedEventArgs e) => MoveOutlineWithinStage(sender, -1);

    private void MoveOutlineDown_Click(object sender, RoutedEventArgs e) => MoveOutlineWithinStage(sender, 1);

    private void MoveOutlinePreviousStage_Click(object sender, RoutedEventArgs e) => MoveOutlineAcrossStage(sender, -1);

    private void MoveOutlineNextStage_Click(object sender, RoutedEventArgs e) => MoveOutlineAcrossStage(sender, 1);

    private void MoveOutlineWithinStage(object sender, int offset)
    {
        if (sender is not FrameworkElement element) return;
        if (!OutlinePlanningService.MoveBy(_project, element.Tag?.ToString() ?? string.Empty, offset))
        {
            SetStatus(offset < 0 ? "已经是本幕第一个情节点" : "已经是本幕最后一个情节点", "AmberBrush");
            return;
        }
        RefreshOutline();
        ScheduleSave();
    }

    private void MoveOutlineAcrossStage(object sender, int offset)
    {
        if (sender is not FrameworkElement element) return;
        if (!OutlinePlanningService.MoveToAdjacentStage(_project, element.Tag?.ToString() ?? string.Empty, offset))
        {
            SetStatus(offset < 0 ? "已经位于开端" : "已经位于结局", "AmberBrush");
            return;
        }
        RefreshOutline();
        ScheduleSave();
    }

    private async void GenerateOutline_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (!_aiConfig.IsComplete)
        {
            OpenSettings();
            return;
        }
        if (string.IsNullOrWhiteSpace(_project.Premise))
        {
            MessageBox.Show(this, "请先填写故事核心。", "砚台", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var prompt = new OutlinePromptWindow { Owner = this };
        if (prompt.ShowDialog() != true) return;

        await RunOutlineGenerationAsync(prompt.Genre, prompt.Constraints, prompt.ReplaceExisting);
    }

    private async Task RunOutlineGenerationAsync(string genre, string constraints, bool replaceExisting = false)
    {
        if (_isBusy || _outlineCancellation is not null) return;
        var sourceLibrary = _library;
        var sourceProject = _project;
        if (replaceExisting && sourceProject.Outline.Count > 0)
        {
            var confirmedOutlineIds = sourceProject.Outline.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var confirmed = MessageBox.Show(this,
                $"替换会移除《{sourceProject.Title}》当前的 {sourceProject.Outline.Count} 个情节点。程序会先创建安全版本，是否继续？",
                "替换现有大纲", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirmed != MessageBoxResult.Yes || !await CreateSafetyBackupAsync("before-replace-outline")) return;
            if (!EnsureActiveProject(sourceLibrary, sourceProject, "替换大纲")) return;
            var currentOutlineIds = sourceProject.Outline.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            if (!confirmedOutlineIds.SetEquals(currentOutlineIds)
                && MessageBox.Show(this,
                    $"安全备份期间大纲发生了变化。现在有 {sourceProject.Outline.Count} 个情节点将被替换，是否继续？",
                    "确认替换大纲", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }
        var task = StartAiTask(
            AiTaskType.Outline,
            $"大纲规划 · {sourceProject.Title}",
            sourceProject,
            parameters: new Dictionary<string, string>
            {
                ["genre"] = genre,
                ["constraints"] = constraints,
                ["mode"] = replaceExisting ? "replace" : "append",
            });
        var cancellation = new CancellationTokenSource();
        _outlineCancellation = cancellation;
        SetBusy(true, "AI 正在规划大纲");
        try
        {
            var generated = await _aiService.GenerateOutlineAsync(_aiConfig, sourceProject.Premise, genre, constraints, cancellation.Token);
            if (generated.Count == 0) throw new InvalidDataException("AI 没有返回可用的情节点。");
            if (replaceExisting) sourceProject.Outline.Clear();
            foreach (var item in generated) OutlinePlanningService.Add(sourceProject, item);
            var action = replaceExisting ? "替换" : "添加";
            AiTaskCenterService.Complete(task, $"已{action} {generated.Count} 个情节点");
            if (ReferenceEquals(_project, sourceProject)) RefreshOutline();
            ScheduleSave();
            SetStatus($"已{action} {generated.Count} 个情节点", "TealBrush");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            AiTaskCenterService.Cancel(task);
            SetStatus("大纲规划已取消", "AmberBrush");
        }
        catch (Exception error)
        {
            AiTaskCenterService.Fail(task, error);
            SetStatus($"大纲生成失败：{FriendlyAiError(error)}", "AccentBrush");
        }
        finally
        {
            if (ReferenceEquals(_outlineCancellation, cancellation)) _outlineCancellation = null;
            cancellation.Dispose();
            SetBusy(false, "已保存");
            FinishAiTaskUpdate(task);
        }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void OpenSettings()
    {
        _autoReviewTimer.Stop();
        try
        {
            var dialog = new SettingsWindow(_aiConfig, _aiService, _aiConfigStore, _library.AiUsageStatistics) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Result is not null) _aiConfig = dialog.Result;
        }
        finally
        {
            ConfigureAutoReviewTimer();
        }
    }

    private void AiService_TokenUsageReported(object? sender, AiTokenUsageReportedEventArgs usage)
    {
        void RecordUsage()
        {
            AiUsageStatisticsService.Record(_library.AiUsageStatistics, usage);
            if (!_isLoading) ScheduleSave();
        }

        if (Dispatcher.CheckAccess())
            RecordUsage();
        else
            Dispatcher.BeginInvoke(RecordUsage, DispatcherPriority.Background);
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu is not null)
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }
    }

    private void SystemMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu is not null)
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }
    }

    private void OpenDeviceSync_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            MessageBox.Show(this, "请等待当前 AI 任务结束后再进行设备同步。", "设备同步", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _autoReviewTimer.Stop();
        _writingDateTimer.Stop();
        try
        {
            var dialog = new DeviceSyncWindow(
                _workspaceSyncService,
                FlushPendingSaveForDeviceSyncAsync,
                CreateSafetyBackupAsync)
            {
                Owner = this,
            };
            if (dialog.ShowDialog() != true || dialog.AppliedResult is not { } result) return;

            _saveTimer.Stop();
            _library = result.Library;
            _project = _library.ActiveProject;
            _reviewUndoHistory.Clear();
            RefreshAll();

            var summary = DescribeDeviceSyncResult(result);
            var needsAttention = result.Outcome == WorkspaceSyncOutcome.ConflictsPreserved;
            SetStatus(
                needsAttention ? "设备同步完成 · 已保留冲突副本" : "设备同步完成",
                needsAttention ? "AmberBrush" : "TealBrush");
            MessageBox.Show(
                this,
                summary,
                "设备同步结果",
                MessageBoxButton.OK,
                needsAttention ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        finally
        {
            ConfigureAutoReviewTimer();
            _writingDateTimer.Start();
        }
    }

    private async Task FlushPendingSaveForDeviceSyncAsync()
    {
        _saveTimer.Stop();
        await _storage.SaveLibraryAsync(_library);
        SetStatus("已保存 · 可进行设备同步", "TealBrush");
    }

    private static string DescribeDeviceSyncResult(WorkspaceSyncResult result)
    {
        var lines = new List<string>
        {
            result.Outcome switch
            {
                WorkspaceSyncOutcome.NoChange => "两端内容一致，没有写入数据。",
                WorkspaceSyncOutcome.FastForward => $"已更新到同步包版本，当前书库包含 {result.Library.Projects.Count} 部作品。",
                WorkspaceSyncOutcome.LocalAhead => "本机版本更新，已保留本机内容，没有回退数据。",
                WorkspaceSyncOutcome.WorkspaceAdopted => $"已接管同步包书库，共载入 {result.Library.Projects.Count} 部作品、{result.Library.Series.Count} 个系列。",
                WorkspaceSyncOutcome.ConflictsPreserved => "两端独立修改已合并，无法自动统一的内容已保存为同步冲突副本。",
                _ => "设备同步已完成。",
            },
        };

        if (result.Outcome == WorkspaceSyncOutcome.ConflictsPreserved)
        {
            lines.Add($"新增作品：{result.ImportedProjects}；作品冲突副本：{result.ConflictCopies}。");
            lines.Add($"新增系列：{result.ImportedSeries}；系列冲突副本：{result.SeriesConflictCopies}。");
        }
        if (result.InterruptedTasks > 0)
            lines.Add($"已将 {result.InterruptedTasks} 个无法在本机继续执行的 AI 任务标记为“已中断”。");
        lines.Add("本地身份、AI 密钥、编辑偏好、更新设置和备份目录保持不变。");
        return string.Join(Environment.NewLine, lines);
    }

    private async void ExportText_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "导出作品", FileName = SafeFileName(_project.Title), DefaultExt = ".txt", Filter = "文本文件 (*.txt)|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        await ProjectStorage.ExportPlainTextAsync(_project, dialog.FileName);
        SetStatus("导出完成", "TealBrush");
    }

    private async void AdvancedExport_Click(object sender, RoutedEventArgs e)
    {
        var optionsDialog = new AdvancedExportWindow(_project) { Owner = this };
        if (optionsDialog.ShowDialog() != true || optionsDialog.Result is null) return;
        var options = optionsDialog.Result;
        if (options.Format == AdvancedExportFormat.Pdf)
        {
            var preview = new PublicationPreviewWindow(_project, options) { Owner = this };
            preview.ShowDialog();
            return;
        }
        var (extension, filter, label) = options.Format switch
        {
            AdvancedExportFormat.PlainText => (".txt", "文本文件 (*.txt)|*.txt", "纯文本"),
            AdvancedExportFormat.Markdown => (".md", "Markdown 文件 (*.md)|*.md", "Markdown"),
            AdvancedExportFormat.Epub => (".epub", "EPUB 电子书 (*.epub)|*.epub", "EPUB"),
            AdvancedExportFormat.Fountain => (".fountain", "Fountain 剧本 (*.fountain)|*.fountain", "Fountain 剧本"),
            _ => (".docx", "Word 文档 (*.docx)|*.docx", "Word"),
        };
        var saveDialog = new SaveFileDialog
        {
            Title = $"导出{label}",
            FileName = SafeFileName(_project.Title),
            DefaultExt = extension,
            Filter = filter,
            AddExtension = true,
        };
        if (saveDialog.ShowDialog(this) != true) return;
        try
        {
            var result = await AdvancedExportService.ExportAsync(_project, saveDialog.FileName, options);
            SetStatus($"已导出 {result.ChapterCount} {WorkTypeCatalog.UnitCountLabel(_project.WorkType)} · {result.WordCount:N0} 字", "TealBrush");
        }
        catch (Exception error)
        {
            SetStatus($"导出失败：{error.Message}", "AccentBrush");
        }
    }

    private async void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "导出项目备份", FileName = SafeFileName(_project.Title) + "-砚台备份", DefaultExt = ".json", Filter = "砚台项目备份 (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        await _storage.ExportBackupAsync(_project, dialog.FileName);
        SetStatus("备份完成", "TealBrush");
    }

    private async void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "导入项目备份", Filter = "砚台项目备份 (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        var library = _library;
        var project = _project;
        try
        {
            var imported = await _storage.ImportBackupAsync(dialog.FileName);
            if (!ReferenceEquals(_library, library) || !ReferenceEquals(_project, project))
            {
                SetStatus("作品或书库已切换，导入已取消，请重新选择文件。", "AmberBrush");
                return;
            }
            imported.Id = Guid.NewGuid().ToString("N");
            library.Projects.Add(imported);
            library.ActiveProjectId = imported.Id;
            _project = imported;
            RefreshAll();
            ShowWriteView();
            await _storage.SaveLibraryAsync(library);
            SetStatus("已作为新小说导入", "TealBrush");
        }
        catch (Exception error)
        {
            MessageBox.Show(this, $"导入失败：{error.Message}", "砚台", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ImportManuscript_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要导入的稿件",
            Filter = "支持的稿件|*.txt;*.md;*.markdown;*.docx|纯文本|*.txt|Markdown|*.md;*.markdown|Word 文档|*.docx",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            SetStatus("正在解析稿件…", "AmberBrush");
            var imported = await ManuscriptImportService.ImportAsync(dialog.FileName);
            var preview = new ManuscriptImportWindow(imported, _project) { Owner = this };
            if (preview.ShowDialog() != true || preview.Result is null)
            {
                SetStatus("已取消导入", "InkFaintBrush");
                return;
            }
            var plan = preview.Result;
            var library = _library;
            var targetProject = _project;
            if (plan.Destination == ManuscriptImportDestination.CurrentChapter
                && plan.ChapterWriteMode == ManuscriptChapterWriteMode.Replace)
            {
                var targetChapter = _project.Chapters.FirstOrDefault(chapter => chapter.Id == plan.TargetChapterId);
                if (targetChapter is null) throw new InvalidOperationException("目标章节已不存在，请重新导入。");
                if (MessageBox.Show(this,
                        $"将用稿件正文覆盖“{targetChapter.Title}”当前的 {ProofreadingService.CountWords(targetChapter.Content):N0} 字。\n\n程序会先创建安全版本，是否继续？",
                        "覆盖当前章节", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    SetStatus("已取消导入", "InkFaintBrush");
                    return;
                }
            }
            if (!await CreateSafetyBackupAsync("before-import-manuscript")) return;
            if (!EnsureActiveProject(library, targetProject, "导入稿件")) return;

            var applied = ManuscriptImportApplicationService.Apply(imported, targetProject, plan);
            if (applied.Destination == ManuscriptImportDestination.NewProject)
            {
                library.Projects.Add(applied.Project);
                library.ActiveProjectId = applied.Project.Id;
            }
            _project = applied.Project;
            ClearReviewStatus();
            RefreshAll();
            ShowWriteView();
            await _storage.SaveLibraryAsync(library);
            var status = applied.Destination switch
            {
                ManuscriptImportDestination.NewProject => $"已导入《{_project.Title}》 · {applied.ImportedChapterCount} 章",
                ManuscriptImportDestination.CurrentChapter when applied.ReplacedChapterContent => $"已覆盖当前章节 · {applied.ImportedWordCount:N0} 字",
                ManuscriptImportDestination.CurrentChapter => $"已追加到当前章节 · {applied.ImportedWordCount:N0} 字",
                _ => $"已加入当前小说 · {applied.ImportedChapterCount} 章",
            };
            SetStatus(status, "TealBrush");
        }
        catch (Exception error)
        {
            SetStatus($"导入失败：{error.Message}", "AccentBrush");
        }
    }

    private void SetBusy(bool busy, string status, bool showWaitCursor = true)
    {
        _isBusy = busy;
        Mouse.OverrideCursor = busy && showWaitCursor ? Cursors.Wait : null;
        GenerateOutlineButton.IsEnabled = !busy;
        InspectorLocalReviewButton.IsEnabled = !busy;
        InspectorAiReviewButton.IsEnabled = !busy;
        CollapsedInspectorAiReviewButton.IsEnabled = !busy;
        ReviewLocalButton.IsEnabled = !busy;
        ReviewAiReviewButton.IsEnabled = !busy;
        RevisionCenterButton.IsEnabled = !busy;
        UpdateTypoReplacementButtons();
        ProjectSwitcher.IsEnabled = !busy;
        ProjectMenuButton.IsEnabled = !busy;
        ChapterVolumeCombo.IsEnabled = !busy;
        SidebarHost.IsEnabled = !busy;
        SetStatus(status, busy ? "AmberBrush" : "TealBrush");
    }

    private void UpdateTypoReplacementButtons(int? knownCount = null)
    {
        var applicableCount = knownCount ?? (_project.Chapters.Count > 0
            && _project.ReviewByChapter.TryGetValue(_project.ActiveChapter.Id, out var issues)
                ? ReviewBatchReplacementService.CountApplicableTypos(_project.ActiveChapter.Content, issues)
                : 0);
        var selectedCount = _selectedReviewIssueIds.Count;
        var enabled = !_isBusy && selectedCount > 0;
        var toolTip = selectedCount > 0
            ? $"替换已选的 {selectedCount} 处错字"
            : applicableCount > 0 ? $"请先勾选要替换的错字，本章有 {applicableCount} 处可选" : "当前没有可直接替换的错字";
        InspectorReplaceTyposButton.IsEnabled = enabled;
        InspectorReplaceTyposButton.ToolTip = toolTip;
        ReviewReplaceTyposButton.IsEnabled = enabled;
        ReviewReplaceTyposButton.ToolTip = toolTip;
        InspectorReplaceSelectedText.Text = selectedCount > 0 ? $"替换 {selectedCount}" : "替换已选";
        ReviewReplaceSelectedText.Text = selectedCount > 0 ? $"替换已选 ({selectedCount})" : "替换已选";
        ReviewSelectAllTyposCheckBox.IsEnabled = !_isBusy && applicableCount > 0;
        ReviewSelectAllTyposCheckBox.IsChecked = applicableCount == 0 || selectedCount == 0
            ? false
            : selectedCount >= applicableCount ? true : null;
    }

    private Brush StatusBrush(ChapterStatus status) => (Brush)FindResource(status switch
    {
        ChapterStatus.Revising => "AmberBrush",
        ChapterStatus.Done => "TealBrush",
        _ => "LineStrongBrush",
    });

    private Brush SceneStatusBrush(SceneStatus status) => (Brush)FindResource(status switch
    {
        SceneStatus.Revising => "AmberBrush",
        SceneStatus.Done => "TealBrush",
        SceneStatus.Draft => "InkFaintBrush",
        _ => "LineStrongBrush",
    });

    private static string StatusLabel(ChapterStatus status) => status switch
    {
        ChapterStatus.Revising => "修订中",
        ChapterStatus.Done => "已完成",
        _ => "草稿",
    };

    private static string ToChineseNumber(int number)
    {
        const string digits = "零一二三四五六七八九";
        if (number < 10) return digits[number].ToString();
        if (number < 20) return "十" + (number % 10 == 0 ? string.Empty : digits[number % 10]);
        if (number < 100) return digits[number / 10] + "十" + (number % 10 == 0 ? string.Empty : digits[number % 10]);
        return number.ToString();
    }

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string((string.IsNullOrWhiteSpace(value) ? "未命名作品" : value).Select(character => invalid.Contains(character) ? '_' : character).ToArray());
    }

    private static string FriendlyAiError(Exception error) => error is TaskCanceledException
        ? "请求已取消。"
        : error.Message;
}

public sealed class ChapterListItem
{
    public string Id { get; init; } = string.Empty;
    public string Number { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Meta { get; init; } = string.Empty;
    public Brush StatusBrush { get; init; } = Brushes.Gray;
    public Visibility PlanningSceneActionVisibility { get; init; } = Visibility.Visible;
    public List<SceneListItem> Scenes { get; init; } = [];
}

public sealed class SceneListItem
{
    public SceneListItem(Scene scene, string chapterId, Brush statusBrush, bool canMergeWithNext = false)
    {
        SceneId = scene.Id;
        ChapterId = chapterId;
        Title = string.IsNullOrWhiteSpace(scene.Title) ? "未命名场景" : scene.Title;
        StatusBrush = statusBrush;
        CanMergeWithNext = canMergeWithNext;
        var details = new[] { scene.PovCharacter, scene.Location, scene.StoryTime }
            .Where(value => !string.IsNullOrWhiteSpace(value));
        Meta = string.Join(" · ", details);
        if (Meta.Length == 0) Meta = "打开场景资料";
    }

    public string SceneId { get; }
    public string ChapterId { get; }
    public string Title { get; }
    public string Meta { get; }
    public Brush StatusBrush { get; }
    public bool CanMergeWithNext { get; }
}

public sealed class HomeRecentChapterItem
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Meta { get; init; } = string.Empty;
}

public sealed class VolumeListItem
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string DisplayText { get; init; } = string.Empty;
}

public sealed class BackupListItem
{
    public BackupListItem(LibraryBackupInfo info)
    {
        Info = info;
        Title = info.CreatedAt.ToString("MM月dd日 HH:mm:ss");
        Meta = info.Size >= 1024 * 1024
            ? $"{info.Size / 1024d / 1024d:0.0} MB · 完整书库"
            : $"{Math.Max(1, info.Size / 1024d):0} KB · 完整书库";
        Reason = info.Reason switch
        {
            "manual" => "手动",
            "startup" => "启动",
            "auto" => "自动",
            "before-replace" => "替换前",
            "before-restore" => "恢复前",
            _ when info.Reason.StartsWith("before-delete", StringComparison.Ordinal) => "删除前",
            _ when info.Reason.StartsWith("before-", StringComparison.Ordinal) => "操作前",
            _ => "版本",
        };
    }

    public LibraryBackupInfo Info { get; }
    public string Title { get; }
    public string Meta { get; }
    public string Reason { get; }
}

public sealed class DeletedChapterListItem
{
    public DeletedChapterListItem(DeletedChapter entry)
    {
        Entry = entry;
        Title = string.IsNullOrWhiteSpace(entry.Chapter.Title) ? "未命名章节" : entry.Chapter.Title;
        var words = ProofreadingService.CountWords(entry.Chapter.Content);
        Meta = $"{entry.DeletedAt:MM月dd日 HH:mm} 删除 · {words:N0} 字 · 原位置 {entry.OriginalIndex + 1}";
    }

    public DeletedChapter Entry { get; }
    public string Title { get; }
    public string Meta { get; }
}

public sealed class KnowledgeListItem
{
    public KnowledgeListItem(KnowledgeEntry entry)
    {
        Entry = entry;
        Name = string.IsNullOrWhiteSpace(entry.Name) ? "未命名资料" : entry.Name;
        Summary = string.IsNullOrWhiteSpace(entry.Summary)
            ? string.IsNullOrWhiteSpace(entry.Notes) ? "尚未填写摘要" : entry.Notes
            : entry.Summary;
        (TypeLabel, Glyph, AccentBrush, SoftBrush) = entry.Type switch
        {
            KnowledgeEntryType.Location => (
                "地点", "\uE707",
                new SolidColorBrush(Color.FromRgb(161, 107, 34)),
                new SolidColorBrush(Color.FromRgb(249, 241, 223))),
            KnowledgeEntryType.Faction => (
                "势力", "\uE902",
                new SolidColorBrush(Color.FromRgb(184, 67, 57)),
                new SolidColorBrush(Color.FromRgb(251, 240, 238))),
            KnowledgeEntryType.WorldRule => (
                "世界规则", "\uE7BE",
                new SolidColorBrush(Color.FromRgb(94, 88, 80)),
                new SolidColorBrush(Color.FromRgb(239, 234, 224))),
            _ => (
                "人物", "\uE77B",
                new SolidColorBrush(Color.FromRgb(45, 99, 93)),
                new SolidColorBrush(Color.FromRgb(233, 241, 239))),
        };
    }

    public KnowledgeEntry Entry { get; }
    public string Name { get; }
    public string Summary { get; }
    public string TypeLabel { get; }
    public string Glyph { get; }
    public Brush AccentBrush { get; }
    public Brush SoftBrush { get; }
}

public sealed class ConsistencyIssueListItem
{
    public ConsistencyIssueListItem(ConsistencyIssue issue, ProjectDocument project)
    {
        Issue = issue;
        TypeLabel = issue.Type switch
        {
            ConsistencyIssueType.Character => "人物",
            ConsistencyIssueType.Timeline => "时间线",
            ConsistencyIssueType.Location => "地点",
            ConsistencyIssueType.WorldRule => "世界规则",
            _ => "连续性",
        };
        (SeverityLabel, AccentBrush) = issue.Severity switch
        {
            ConsistencySeverity.Critical => ("严重冲突", new SolidColorBrush(Color.FromRgb(184, 67, 57))),
            ConsistencySeverity.Info => ("编辑提示", new SolidColorBrush(Color.FromRgb(45, 99, 93))),
            _ => ("需要确认", new SolidColorBrush(Color.FromRgb(161, 107, 34))),
        };
        Title = string.IsNullOrWhiteSpace(issue.Title) ? "连续性提示" : issue.Title;
        Message = issue.Message;
        Suggestion = string.IsNullOrWhiteSpace(issue.Suggestion) ? string.Empty : $"建议：{issue.Suggestion}";
        var chapter = project.Chapters.FirstOrDefault(entry => entry.Id == issue.ChapterId);
        var related = project.Chapters.FirstOrDefault(entry => entry.Id == issue.RelatedChapterId);
        Location = chapter is null
            ? "全书范围"
            : related is null ? chapter.Title : $"{chapter.Title}  ↔  {related.Title}";
    }

    public ConsistencyIssue Issue { get; }
    public string TypeLabel { get; }
    public string SeverityLabel { get; }
    public string Title { get; }
    public string Message { get; }
    public string Suggestion { get; }
    public string Location { get; }
    public Brush AccentBrush { get; }
    public Visibility SuggestionVisibility => string.IsNullOrWhiteSpace(Suggestion) ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class ReviewIssueItem : INotifyPropertyChanged
{
    private bool _isSelectedForReplacement;

    public ReviewIssueItem(ReviewIssue issue, bool canReplace = false, bool isSelectedForReplacement = false)
    {
        Issue = issue;
        CanReplace = canReplace;
        _isSelectedForReplacement = canReplace && isSelectedForReplacement;
        TypeLabel = issue.Type switch
        {
            ReviewIssueType.Typo => "疑似错字",
            ReviewIssueType.Punctuation => "标点问题",
            _ => "表达建议",
        } + (issue.Source == "ai" ? " · AI" : string.Empty);
        BorderBrush = issue.Type switch
        {
            ReviewIssueType.Typo => new SolidColorBrush(Color.FromRgb(184, 67, 57)),
            ReviewIssueType.Punctuation => new SolidColorBrush(Color.FromRgb(161, 107, 34)),
            _ => new SolidColorBrush(Color.FromRgb(45, 99, 93)),
        };
    }

    public ReviewIssue Issue { get; }
    public bool CanReplace { get; }
    public string Title => Issue.Title;
    public string Message => Issue.Message;
    public string TypeLabel { get; }
    public Brush BorderBrush { get; }
    public Visibility SuggestionVisibility => string.IsNullOrWhiteSpace(Issue.Suggestion) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ReplaceActionVisibility => CanReplace ? Visibility.Visible : Visibility.Collapsed;
    public string SuggestionText => $"建议：{Issue.Suggestion}";
    public bool IsSelectedForReplacement
    {
        get => _isSelectedForReplacement;
        set
        {
            if (_isSelectedForReplacement == value) return;
            _isSelectedForReplacement = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelectedForReplacement)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class InspirationListItem
{
    public InspirationListItem(InspirationItem item, ProjectDocument project)
    {
        Item = item;
        var chapter = project.Chapters.FirstOrDefault(entry => entry.Id == item.ChapterId);
        ModeLabel = InspirationContextBuilder.ModeLabel(item.Mode);
        ReasonText = string.IsNullOrWhiteSpace(item.Reason) ? string.Empty : $"适用：{item.Reason}";
        RiskText = string.IsNullOrWhiteSpace(item.Risk) ? string.Empty : $"注意：{item.Risk}";
        var status = item.Status switch
        {
            InspirationStatus.Applied => "已采用",
            InspirationStatus.Saved => "已收藏",
            _ => "待整理",
        };
        Meta = $"{chapter?.Title ?? "原章节"} · {status} · {item.CreatedAt:MM-dd HH:mm}";
    }

    public InspirationItem Item { get; }
    public string Id => Item.Id;
    public string Title => Item.Title;
    public string Content => Item.Content;
    public string ModeLabel { get; }
    public string ReasonText { get; }
    public string RiskText { get; }
    public string Meta { get; }
    public string FavoriteGlyph => Item.IsFavorite ? "★" : "☆";
    public string FavoriteToolTip => Item.IsFavorite ? "取消收藏" : "收藏到灵感库";
    public Visibility ReasonVisibility => string.IsNullOrWhiteSpace(ReasonText) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RiskVisibility => string.IsNullOrWhiteSpace(RiskText) ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class OutlineCardItem
{
    public OutlineCardItem(OutlineBeat item, ProjectDocument project)
    {
        Item = item;
        ChapterLabel = project.Chapters.FirstOrDefault(chapter => chapter.Id == item.ChapterId)?.Title ?? "未关联章节";
        (StatusLabel, AccentBrush, SoftBrush) = item.Status switch
        {
            OutlineBeatStatus.Done => ("已完成", new SolidColorBrush(Color.FromRgb(45, 99, 93)), new SolidColorBrush(Color.FromRgb(233, 241, 239))),
            OutlineBeatStatus.Writing => ("写作中", new SolidColorBrush(Color.FromRgb(161, 107, 34)), new SolidColorBrush(Color.FromRgb(249, 241, 223))),
            _ => ("规划中", new SolidColorBrush(Color.FromRgb(108, 101, 91)), new SolidColorBrush(Color.FromRgb(239, 234, 224))),
        };
    }

    public OutlineBeat Item { get; }
    public string Id => Item.Id;
    public OutlineStage Stage => Item.Stage;
    public string Title => Item.Title;
    public string Description => Item.Description;
    public string ChapterLabel { get; }
    public bool HasChapter => !string.IsNullOrWhiteSpace(Item.ChapterId);
    public string StatusLabel { get; }
    public Brush AccentBrush { get; }
    public Brush SoftBrush { get; }
}

public sealed class ChapterOutlineListItem
{
    public ChapterOutlineListItem(Chapter chapter, ProjectDocument project)
    {
        Id = chapter.Id;
        Title = chapter.Title;
        var volume = project.Volumes.FirstOrDefault(item => item.Id == chapter.VolumeId)?.Title ?? "未分卷";
        var summary = OutlinePlanningService.SummarizeChapter(chapter.DetailedOutline);
        CompletionPercent = summary.CompletionPercent;
        CompletionText = summary.HasContent ? $"{summary.CompletionPercent}%" : "未填写";
        var status = chapter.DetailedOutline.Status switch
        {
            PlanningItemStatus.Completed => "已完成",
            PlanningItemStatus.InProgress => "进行中",
            _ => "待规划",
        };
        Meta = $"{volume} · {status}";
        AccentBrush = chapter.DetailedOutline.Status == PlanningItemStatus.Completed
            ? new SolidColorBrush(Color.FromRgb(45, 99, 93))
            : chapter.DetailedOutline.Status == PlanningItemStatus.InProgress
                ? new SolidColorBrush(Color.FromRgb(161, 107, 34))
                : new SolidColorBrush(Color.FromRgb(108, 101, 91));
    }

    public string Id { get; }
    public string Title { get; }
    public string Meta { get; }
    public string CompletionText { get; }
    public int CompletionPercent { get; }
    public Brush AccentBrush { get; }
}

public sealed class ForeshadowingListItem
{
    public ForeshadowingListItem(ForeshadowingItem item, ProjectDocument project)
    {
        Id = item.Id;
        Title = item.Title;
        PurposeText = string.IsNullOrWhiteSpace(item.Purpose) ? string.Empty : $"设计目的 · {item.Purpose}";
        SetupText = $"埋设 · {(string.IsNullOrWhiteSpace(item.Setup) ? "待补充" : item.Setup)}";
        PayoffText = $"回收 · {(string.IsNullOrWhiteSpace(item.Payoff) ? "待补充" : item.Payoff)}";
        ClueText = string.IsNullOrWhiteSpace(item.ReaderClue) ? string.Empty : $"读者线索 · {item.ReaderClue}";
        var setup = project.Chapters.FirstOrDefault(chapter => chapter.Id == item.SetupChapterId)?.Title ?? "待定";
        var payoff = project.Chapters.FirstOrDefault(chapter => chapter.Id == item.PayoffChapterId)?.Title ?? "待定";
        Meta = $"{setup} → {payoff}";
        (StatusLabel, AccentBrush, SoftBrush) = item.Status switch
        {
            PlanningItemStatus.Completed => ("已回收", new SolidColorBrush(Color.FromRgb(45, 99, 93)), new SolidColorBrush(Color.FromRgb(233, 241, 239))),
            PlanningItemStatus.InProgress => ("已埋设", new SolidColorBrush(Color.FromRgb(161, 107, 34)), new SolidColorBrush(Color.FromRgb(249, 241, 223))),
            _ => ("待设计", new SolidColorBrush(Color.FromRgb(108, 101, 91)), new SolidColorBrush(Color.FromRgb(239, 234, 224))),
        };
    }

    public string Id { get; }
    public string Title { get; }
    public string PurposeText { get; }
    public string SetupText { get; }
    public string PayoffText { get; }
    public string ClueText { get; }
    public string Meta { get; }
    public string StatusLabel { get; }
    public Brush AccentBrush { get; }
    public Brush SoftBrush { get; }
    public Visibility PurposeVisibility => string.IsNullOrWhiteSpace(PurposeText) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ClueVisibility => string.IsNullOrWhiteSpace(ClueText) ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class PlanningListItem
{
    public PlanningListItem(object item, ProjectDocument project)
    {
        switch (item)
        {
            case TimelineEvent timeline:
                Id = timeline.Id;
                Title = timeline.Title;
                Summary = timeline.Description;
                var chapter = project.Chapters.FirstOrDefault(entry => entry.Id == timeline.ChapterId);
                Meta = string.Join(" · ", new[] { timeline.TimeLabel, chapter?.Title }.Where(value => !string.IsNullOrWhiteSpace(value)));
                Status = timeline.Status;
                break;
            case ForeshadowingItem foreshadowing:
                Id = foreshadowing.Id;
                Title = foreshadowing.Title;
                Summary = $"埋设：{foreshadowing.Setup}\n回收：{foreshadowing.Payoff}";
                var setup = project.Chapters.FirstOrDefault(entry => entry.Id == foreshadowing.SetupChapterId)?.Title;
                var payoff = project.Chapters.FirstOrDefault(entry => entry.Id == foreshadowing.PayoffChapterId)?.Title;
                Meta = string.IsNullOrWhiteSpace(setup) && string.IsNullOrWhiteSpace(payoff) ? "尚未关联章节" : $"{setup ?? "待定"} → {payoff ?? "待定"}";
                Status = foreshadowing.Status;
                break;
            case CharacterArc arc:
                Id = arc.Id;
                Title = arc.CharacterName;
                Summary = $"{arc.StartState} → {arc.TurningPoint} → {arc.EndState}";
                Meta = arc.RelatedChapterIds.Count == 0 ? "角色成长路径" : $"关联 {arc.RelatedChapterIds.Count} 章";
                Status = arc.Status;
                break;
        }
        (StatusLabel, AccentBrush, SoftBrush) = Status switch
        {
            PlanningItemStatus.Completed => ("已完成", new SolidColorBrush(Color.FromRgb(45, 99, 93)), new SolidColorBrush(Color.FromRgb(233, 241, 239))),
            PlanningItemStatus.InProgress => ("进行中", new SolidColorBrush(Color.FromRgb(161, 107, 34)), new SolidColorBrush(Color.FromRgb(249, 241, 223))),
            _ => ("待规划", new SolidColorBrush(Color.FromRgb(108, 101, 91)), new SolidColorBrush(Color.FromRgb(239, 234, 224))),
        };
    }

    public string Id { get; } = string.Empty;
    public string Title { get; } = string.Empty;
    public string Summary { get; } = string.Empty;
    public string Meta { get; } = string.Empty;
    public PlanningItemStatus Status { get; }
    public string StatusLabel { get; }
    public Brush AccentBrush { get; }
    public Brush SoftBrush { get; }
}

public sealed class AiTaskListItem
{
    public AiTaskListItem(AiTaskRecord task, LibraryDocument library)
    {
        Id = task.Id;
        Title = task.Title;
        var projectTitle = library.Projects.FirstOrDefault(project => project.Id == task.ProjectId)?.Title ?? "原作品";
        Message = string.IsNullOrWhiteSpace(task.Error) ? task.Message : $"{task.Message}：{task.Error}";
        Meta = $"{projectTitle} · {task.Model} · {task.CreatedAt:MM-dd HH:mm}";
        ProgressMaximum = Math.Max(1, task.ProgressTotal);
        ProgressValue = task.ProgressCurrent;
        ProgressVisibility = task.Status == AiTaskStatus.Running && task.ProgressTotal > 0 ? Visibility.Visible : Visibility.Collapsed;
        CancelVisibility = task.Status == AiTaskStatus.Running ? Visibility.Visible : Visibility.Collapsed;
        RetryVisibility = task.Status is AiTaskStatus.Failed or AiTaskStatus.Interrupted or AiTaskStatus.Cancelled ? Visibility.Visible : Visibility.Collapsed;
        (StatusLabel, AccentBrush, SoftBrush) = task.Status switch
        {
            AiTaskStatus.Completed => ("已完成", new SolidColorBrush(Color.FromRgb(45, 99, 93)), new SolidColorBrush(Color.FromRgb(233, 241, 239))),
            AiTaskStatus.Failed => ("失败", new SolidColorBrush(Color.FromRgb(184, 67, 57)), new SolidColorBrush(Color.FromRgb(251, 240, 238))),
            AiTaskStatus.Cancelled => ("已取消", new SolidColorBrush(Color.FromRgb(108, 101, 91)), new SolidColorBrush(Color.FromRgb(239, 234, 224))),
            AiTaskStatus.Interrupted => ("已中断", new SolidColorBrush(Color.FromRgb(161, 107, 34)), new SolidColorBrush(Color.FromRgb(249, 241, 223))),
            AiTaskStatus.Queued => ("等待中", new SolidColorBrush(Color.FromRgb(161, 107, 34)), new SolidColorBrush(Color.FromRgb(249, 241, 223))),
            _ => ("进行中", new SolidColorBrush(Color.FromRgb(45, 99, 93)), new SolidColorBrush(Color.FromRgb(233, 241, 239))),
        };
    }

    public string Id { get; }
    public string Title { get; }
    public string Message { get; }
    public string Meta { get; }
    public string StatusLabel { get; }
    public Brush AccentBrush { get; }
    public Brush SoftBrush { get; }
    public double ProgressMaximum { get; }
    public double ProgressValue { get; }
    public Visibility ProgressVisibility { get; }
    public Visibility CancelVisibility { get; }
    public Visibility RetryVisibility { get; }
}
