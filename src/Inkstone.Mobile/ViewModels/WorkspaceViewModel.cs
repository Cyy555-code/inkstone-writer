using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Inkstone.Mobile.Services;

namespace Inkstone.Mobile.ViewModels;

public partial class WorkspaceViewModel(
    IProjectStorage storage,
    LibraryBackupService backupService,
    AiService aiService,
    EditorPreferencesStore editorPreferencesStore,
    IMobileDialogService dialogs) : ObservableObject
{
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _saveDelay;
    private LibraryDocument _library = LibraryDocument.CreateSample();
    private ProjectDocument? _activeProject;
    private Chapter? _activeChapter;
    private bool _suppressUpdates = true;
    private bool _isAiUsageSubscribed;
    private EditorPreferences _editorPreferences = new();
    private IReadOnlyList<int> _findMatches = [];
    private int _findMatchIndex = -1;
    private readonly List<ReviewHighlightRange> _reviewHighlightRanges = [];
    private readonly ReviewReplacementHistory _reviewReplacementHistory = new();

    public event EventHandler? EditorFocusRequested;
    public event EventHandler? EditorUnfocusRequested;
    public event EventHandler? FindFocusRequested;
    public event EventHandler? WorkspaceChanged;
    public event EventHandler? AiTasksChanged;

    public ObservableCollection<ProjectOption> Projects { get; } = [];
    public ObservableCollection<ChapterOption> Chapters { get; } = [];
    public ObservableCollection<ChapterOption> NavigationChapters { get; } = [];
    public ObservableCollection<WritingReviewIssueItem> ReviewSuggestions { get; } = [];
    public IReadOnlyList<ReviewHighlightRange> ReviewHighlightRanges => _reviewHighlightRanges;
    public LibraryDocument Library => _library;
    public ProjectDocument? ActiveProject => _activeProject;
    public Chapter? ActiveChapter => _activeChapter;
    public IReadOnlyList<ChapterStatusChoice> StatusChoices { get; } =
    [
        new(ChapterStatus.Draft, "草稿"),
        new(ChapterStatus.Revising, "修订中"),
        new(ChapterStatus.Done, "已完成"),
    ];

    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool isInitialized;
    [ObservableProperty] private bool isCompactLayout;
    [ObservableProperty] private bool isProjectInfoExpanded;
    [ObservableProperty] private bool isHeaderVisible = true;
    [ObservableProperty] private bool isProjectInfoVisible;
    [ObservableProperty] private bool isChromeVisible = true;
    [ObservableProperty] private bool isNavigatorButtonVisible = true;
    [ObservableProperty] private bool isFocusMode;
    [ObservableProperty] private bool isFindPanelVisible;
    [ObservableProperty] private bool findCaseSensitive;
    [ObservableProperty] private bool typewriterMode;
    [ObservableProperty] private bool isScriptToolsVisible;
    [ObservableProperty] private bool autoIndentNewParagraph;
    [ObservableProperty] private bool hasReviewIssues;
    [ObservableProperty] private bool hasReviewOverflow;
    [ObservableProperty] private bool isReviewSuggestionsVisible;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private string errorMessage = string.Empty;
    [ObservableProperty] private string projectTitle = string.Empty;
    [ObservableProperty] private string projectPremise = string.Empty;
    [ObservableProperty] private string chapterTitle = string.Empty;
    [ObservableProperty] private string chapterContent = string.Empty;
    [ObservableProperty] private string chapterNote = string.Empty;
    [ObservableProperty] private int editorCursorPosition;
    [ObservableProperty] private int editorSelectionLength;
    [ObservableProperty] private ChapterStatusChoice? selectedStatus;
    [ObservableProperty] private string wordCountText = "0 字";
    [ObservableProperty] private string projectMetaText = "0 章 · 0 字";
    [ObservableProperty] private string saveStatus = "准备就绪";
    [ObservableProperty] private string activeProjectTitle = "选择作品";
    [ObservableProperty] private string chapterSearchText = string.Empty;
    [ObservableProperty] private string navigationChapterCountText = "0 章";
    [ObservableProperty] private string unitLabel = "章";
    [ObservableProperty] private string unitPluralLabel = "章节";
    [ObservableProperty] private string unitTitlePlaceholder = "章节标题";
    [ObservableProperty] private string unitStatusLabel = "章节状态";
    [ObservableProperty] private string unitIntentPlaceholder = "本章意图";
    [ObservableProperty] private string navigatorTitleText = "作品与章节";
    [ObservableProperty] private string emptyNavigationText = "没有匹配的章节";
    [ObservableProperty] private string focusButtonText = "专注";
    [ObservableProperty] private string projectInfoButtonText = "作品信息";
    [ObservableProperty] private string typoCountText = "错字 0";
    [ObservableProperty] private string reviewIssueCountText = "建议 0";
    [ObservableProperty] private string reviewOverflowText = string.Empty;
    [ObservableProperty] private string findQuery = string.Empty;
    [ObservableProperty] private string findReplaceText = string.Empty;
    [ObservableProperty] private string findMatchText = "0 / 0";
    [ObservableProperty] private string todayWritingText = "今日 0 / 2,000";
    [ObservableProperty] private string writingStreakText = "今天开始";
    [ObservableProperty] private double writingGoalProgress;
    [ObservableProperty] private double editorFontSize = EditorPreferences.DefaultFontSize;
    [ObservableProperty] private double editorLineHeight = EditorPreferences.DefaultLineHeight;
    [ObservableProperty] private double editorContentWidth = EditorPreferences.DefaultContentWidth;
    [ObservableProperty] private int reviewHighlightVersion;
    [ObservableProperty] private bool hasAiTaskBadge;
    [ObservableProperty] private bool hasRunningAiTasks;
    [ObservableProperty] private string aiTaskBadgeText = "0";
    [ObservableProperty] private string aiTaskAccessibilityText = "AI 任务中心";

    public async Task InitializeAsync()
    {
        if (IsInitialized)
        {
            RefreshWritingSummary();
            RefreshAiTaskSummary();
            return;
        }
        if (IsBusy) return;

        IsBusy = true;
        HasError = false;
        try
        {
            _library = await storage.LoadLibraryAsync();
            var interruptedTasks = AiTaskCenterService.RecoverInterruptedTasks(_library.AiTasks);
            try
            {
                _editorPreferences = await editorPreferencesStore.LoadAsync();
            }
            catch (InvalidDataException)
            {
                _editorPreferences = new EditorPreferences();
            }
            ApplyEditorPreferences(_editorPreferences);
            EnsureAiUsageSubscription();
            LoadProject(_library.ActiveProject);
            RefreshWritingSummary();
            RefreshAiTaskSummary();
            await TryCreateAutomaticBackupAsync("startup");
            IsInitialized = true;
            if (interruptedTasks > 0) await SaveNowAsync();
            SaveStatus = "已载入";
        }
        catch (Exception error)
        {
            HasError = true;
            ErrorMessage = $"读取作品失败：{error.Message}";
            SaveStatus = "读取失败";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ApplyExternalChangesAsync(string statusMessage = "已更新")
    {
        if (_library.Projects.Count == 0) _library = LibraryDocument.CreateSample();
        var project = _library.Projects.FirstOrDefault(item => item.Id == _library.ActiveProjectId)
            ?? _library.Projects[0];
        _library.ActiveProjectId = project.Id;
        LoadProject(project);
        IsInitialized = true;
        await SaveNowAsync();
        SaveStatus = statusMessage;
    }

    public void NotifyAiTasksChanged()
    {
        RefreshAiTaskSummary();
        AiTasksChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task PersistAiTasksAsync()
    {
        NotifyAiTasksChanged();
        await SaveNowAsync();
    }

    private void RefreshAiTaskSummary()
    {
        var runningCount = _library.AiTasks.Count(task =>
            task.Status is AiTaskStatus.Running or AiTaskStatus.Queued);
        var retryableCount = _library.AiTasks.Count(task =>
            task.Status is AiTaskStatus.Failed or AiTaskStatus.Interrupted);
        var badgeCount = runningCount > 0 ? runningCount : retryableCount;
        HasRunningAiTasks = runningCount > 0;
        HasAiTaskBadge = badgeCount > 0;
        AiTaskBadgeText = badgeCount > 99 ? "99+" : badgeCount.ToString();
        AiTaskAccessibilityText = runningCount > 0
            ? $"AI 任务中心，{runningCount} 项进行中"
            : retryableCount > 0
                ? $"AI 任务中心，{retryableCount} 项需要处理"
                : "AI 任务中心";
    }

    public async Task ReplaceLibraryAsync(LibraryDocument library, string statusMessage)
    {
        _library = library.Projects.Count == 0 ? LibraryDocument.CreateSample() : library;
        await ApplyExternalChangesAsync(statusMessage);
    }

    public async Task CommitLibraryReplacementAsync(
        LibraryDocument library,
        string statusMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (library.Projects.Count == 0)
            throw new InvalidOperationException("不能保存空书库。");

        CancelPendingSave();
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            SaveStatus = "保存中";
            await storage.SaveLibraryAsync(library, cancellationToken);

            _library = library;
            var project = _library.Projects.FirstOrDefault(item => item.Id == _library.ActiveProjectId)
                ?? _library.Projects[0];
            _library.ActiveProjectId = project.Id;
            LoadProject(project);
            IsInitialized = true;
            SaveStatus = statusMessage;
            HasError = false;
            ErrorMessage = string.Empty;
        }
        catch (Exception error)
        {
            HasError = true;
            ErrorMessage = $"保存失败：{error.Message}";
            SaveStatus = "保存失败";
            throw;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public async Task FlushForSynchronizationAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync();
        if (!IsInitialized)
            throw new InvalidOperationException(ErrorMessage.Length == 0 ? "工作区尚未完成载入。" : ErrorMessage);

        CancelPendingSave();
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            SaveStatus = "正在准备同步";
            await storage.SaveLibraryAsync(_library, cancellationToken);
            SaveStatus = "同步数据已就绪";
            HasError = false;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public async Task<WorkspaceSyncResult> ApplySynchronizationAsync(
        WorkspaceSyncService syncService,
        WorkspaceSyncSnapshot snapshot,
        bool adoptDifferentWorkspace,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(syncService);
        ArgumentNullException.ThrowIfNull(snapshot);
        await InitializeAsync();
        if (!IsInitialized)
            throw new InvalidOperationException(ErrorMessage.Length == 0 ? "工作区尚未完成载入。" : ErrorMessage);

        CancelPendingSave();
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            SaveStatus = "正在创建同步前版本";
            await storage.SaveLibraryAsync(_library, cancellationToken);
            await backupService.CreateAsync(
                _library,
                "before-sync",
                force: true,
                cancellationToken: cancellationToken);

            SaveStatus = "正在同步";
            var result = await syncService.ApplySnapshotAsync(
                snapshot,
                adoptDifferentWorkspace,
                cancellationToken);

            _library = result.Library.Projects.Count == 0
                ? LibraryDocument.CreateSample()
                : result.Library;
            var project = _library.Projects.FirstOrDefault(item => item.Id == _library.ActiveProjectId)
                ?? _library.Projects[0];
            _library.ActiveProjectId = project.Id;
            LoadProject(project);
            RefreshWritingSummary();
            RefreshAiTaskSummary();
            IsInitialized = true;
            HasError = false;
            SaveStatus = "同步完成";
            WorkspaceChanged?.Invoke(this, EventArgs.Empty);
            AiTasksChanged?.Invoke(this, EventArgs.Empty);
            return result;
        }
        catch
        {
            SaveStatus = "同步失败";
            throw;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public async Task ActivateChapterAsync(string projectId, string chapterId, bool focusEditor = false)
    {
        var project = _library.Projects.FirstOrDefault(item => item.Id == projectId);
        var chapter = project?.Chapters.FirstOrDefault(item => item.Id == chapterId);
        if (project is null || chapter is null) return;

        _library.ActiveProjectId = project.Id;
        project.ActiveChapterId = chapter.Id;
        project.ActiveVolumeId = chapter.VolumeId;
        LoadProject(project);
        await SaveNowAsync();
        if (focusEditor) FocusEditorAt(0);
    }

    public ActiveChapterReviewContext? GetActiveChapterReviewContext()
    {
        if (_activeProject is null || _activeChapter is null) return null;
        var existingIssues = _activeProject.ReviewByChapter.TryGetValue(_activeChapter.Id, out var issues)
            ? issues.ToArray()
            : [];
        return new ActiveChapterReviewContext(
            _activeProject.Id,
            _activeChapter.Id,
            _activeProject.Title,
            _activeChapter.Title,
            _activeChapter.Content,
            existingIssues);
    }

    public bool TryReplaceReviewIssues(
        ActiveChapterReviewContext context,
        IReadOnlyList<ReviewIssue> issues)
    {
        var project = _library.Projects.FirstOrDefault(item => item.Id == context.ProjectId);
        var chapter = project?.Chapters.FirstOrDefault(item => item.Id == context.ChapterId);
        if (project is null
            || chapter is null
            || !string.Equals(chapter.Content, context.Content, StringComparison.Ordinal))
            return false;

        project.ReviewByChapter[chapter.Id] = issues.ToList();
        if (ReferenceEquals(project, _activeProject) && ReferenceEquals(chapter, _activeChapter))
            RefreshReviewPresentation(autoShow: true);
        ScheduleSave();
        return true;
    }

    public ReviewEditResult ApplyReviewReplacements(IEnumerable<string> issueIds)
    {
        if (_activeProject is null || _activeChapter is null)
            return ReviewEditResult.Failed("当前没有可修改的章节。");
        if (!_activeProject.ReviewByChapter.TryGetValue(_activeChapter.Id, out var issues))
            return ReviewEditResult.Failed("当前章节没有可应用的审校建议。");

        var result = ReviewBatchReplacementService.ReplaceTypos(
            _activeChapter.Content,
            issues,
            issueIds);
        if (result.Replacements.Count == 0)
            return ReviewEditResult.Failed("所选建议已失效或不能安全替换，请重新审校后确认。");

        _reviewReplacementHistory.Remember(
            _activeProject.Id,
            _activeChapter.Id,
            _activeChapter.Content,
            result.Content,
            issues);

        ApplyReviewState(_activeProject, _activeChapter, result.Content, result.RemainingIssues.Concat(result.AcceptedIssues));
        return ReviewEditResult.Succeeded(
            result.Replacements.Count,
            $"已修改 {result.Replacements.Count} 处错字，可使用撤销恢复。");
    }

    public bool DismissReviewIssue(string issueId)
    {
        if (_activeProject is null || _activeChapter is null
            || !_activeProject.ReviewByChapter.TryGetValue(_activeChapter.Id, out var issues))
            return false;

        if (!ReviewDecisionService.Reject(issues, issueId)) return false;
        RefreshReviewPresentation(autoShow: false);
        ScheduleSave();
        return true;
    }

    public bool CanUndoReviewReplacement()
    {
        if (_activeProject is null || _activeChapter is null) return false;
        return _reviewReplacementHistory.CanUndo(
            _activeProject.Id,
            _activeChapter.Id,
            _activeChapter.Content);
    }

    public ReviewEditResult UndoReviewReplacement()
    {
        if (_activeProject is null || _activeChapter is null)
            return ReviewEditResult.Failed("当前没有可撤销的审校修改。");

        if (!_reviewReplacementHistory.TryUndo(
                _activeProject.Id,
                _activeChapter.Id,
                _activeChapter.Content,
                out var restoredContent,
                out var restoredIssues))
            return ReviewEditResult.Failed("正文已发生其他修改，不能覆盖当前内容。");

        ApplyReviewState(_activeProject, _activeChapter, restoredContent, restoredIssues);
        return ReviewEditResult.Succeeded(1, "已撤销上一次审校修改。");
    }

    public async Task UpdateProofreadingSettingsAsync(ProofreadingSettings settings)
    {
        if (_activeProject is null) return;
        _activeProject.ProofreadingSettings = settings.Copy();
        await SaveNowAsync();
        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    public WritingSummary GetWritingSummary() => WritingStatisticsService.GetSummary(
        _library.WritingStatistics,
        DateOnly.FromDateTime(DateTime.Now));

    public AiUsageSummary GetAiUsageSummary() => AiUsageStatisticsService.GetSummary(
        _library.AiUsageStatistics,
        DateOnly.FromDateTime(DateTime.Now));

    public EditorPreferences GetEditorPreferences() => _editorPreferences.Copy();

    public async Task UpdateDailyGoalAsync(int dailyGoal)
    {
        _library.WritingStatistics.DailyGoal = WritingStatisticsService.NormalizeDailyGoal(dailyGoal);
        RefreshWritingSummary();
        await SaveNowAsync();
        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task UpdateEditorPreferencesAsync(EditorPreferences preferences)
    {
        _editorPreferences = EditorPreferences.Normalize(preferences.Copy());
        await editorPreferencesStore.SaveAsync(_editorPreferences);
        ApplyEditorPreferences(_editorPreferences);
        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FocusEditorAt(int index, int selectionLength = 0)
    {
        var target = Math.Clamp(index, 0, _activeChapter?.Content.Length ?? 0);
        EditorCursorPosition = target;
        EditorSelectionLength = Math.Clamp(
            selectionLength,
            0,
            Math.Max(0, (_activeChapter?.Content.Length ?? 0) - target));
        OnPropertyChanged(nameof(EditorCursorPosition));
        OnPropertyChanged(nameof(EditorSelectionLength));
        EditorFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void InsertScriptBlock(string? block)
    {
        if (_activeProject is null || !WorkTypeCatalog.IsScriptLike(_activeProject.WorkType) || string.IsNullOrEmpty(block)) return;

        var content = ChapterContent ?? string.Empty;
        var start = Math.Clamp(EditorCursorPosition, 0, content.Length);
        var selectionLength = Math.Clamp(EditorSelectionLength, 0, content.Length - start);
        ChapterContent = content.Remove(start, selectionLength).Insert(start, block);
        EditorCursorPosition = start + block.Length;
        EditorSelectionLength = 0;
        EditorFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    public void SetCompactLayout(bool compact)
    {
        if (IsCompactLayout == compact) return;
        IsCompactLayout = compact;
        RefreshReviewPresentation(autoShow: false);
        UpdateLayoutVisibility();
    }

    [RelayCommand]
    private void ShowReviewSuggestions()
    {
        if (ReviewSuggestions.Count > 0) IsReviewSuggestionsVisible = true;
    }

    [RelayCommand]
    private void DismissReviewSuggestions() => IsReviewSuggestionsVisible = false;

    [RelayCommand]
    private void OpenReviewSuggestion(WritingReviewIssueItem? item)
    {
        if (item is null || item.Index < 0) return;
        IsReviewSuggestionsVisible = false;
        FocusEditorAt(item.Index, item.HighlightLength);
    }

    [RelayCommand]
    private void ToggleProjectInfo()
    {
        IsProjectInfoExpanded = !IsProjectInfoExpanded;
        UpdateLayoutVisibility();
    }

    [RelayCommand]
    private void ToggleFocusMode()
    {
        IsFocusMode = !IsFocusMode;
        IsChromeVisible = !IsFocusMode;
        if (IsFocusMode) IsReviewSuggestionsVisible = false;
        UpdateLayoutVisibility();
        if (IsFocusMode)
            EditorFocusRequested?.Invoke(this, EventArgs.Empty);
        else
            EditorUnfocusRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ToggleFind()
    {
        IsFindPanelVisible = !IsFindPanelVisible;
        if (!IsFindPanelVisible) return;
        RefreshFindMatches(EditorCursorPosition);
        FindFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void CloseFind()
    {
        IsFindPanelVisible = false;
        EditorSelectionLength = 0;
    }

    [RelayCommand]
    private void FindPrevious() => MoveFind(-1);

    [RelayCommand]
    private void FindNext() => MoveFind(1);

    [RelayCommand]
    private void ReplaceCurrentFind()
    {
        if (string.IsNullOrEmpty(FindQuery)) return;
        if (_findMatches.Count == 0) RefreshFindMatches(EditorCursorPosition);
        if (_findMatches.Count == 0) return;

        var selectedIndex = Math.Clamp(_findMatchIndex, 0, _findMatches.Count - 1);
        var position = _findMatches[selectedIndex];
        if (position < 0 || position + FindQuery.Length > ChapterContent.Length) return;

        var replacement = FindReplaceText ?? string.Empty;
        ChapterContent = ChapterContent.Remove(position, FindQuery.Length).Insert(position, replacement);
        var nextPosition = position + replacement.Length;
        EditorCursorPosition = Math.Clamp(nextPosition, 0, ChapterContent.Length);
        RefreshFindMatches(nextPosition);
        if (_findMatches.Count > 0) SelectFindMatch();
        SaveStatus = "已替换当前匹配项";
    }

    [RelayCommand]
    private void ReplaceAllFind()
    {
        var result = ChapterTextEditingService.ReplaceAll(
            ChapterContent,
            FindQuery,
            FindReplaceText,
            FindCaseSensitive);
        if (result.ReplacementCount == 0) return;

        var cursor = EditorCursorPosition;
        ChapterContent = result.Text;
        EditorCursorPosition = Math.Min(cursor, ChapterContent.Length);
        EditorSelectionLength = 0;
        RefreshFindMatches(EditorCursorPosition);
        SaveStatus = $"已替换 {result.ReplacementCount} 处";
        EditorFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void SelectProject(ProjectOption? option)
    {
        if (option is null) return;
        if (option.Id == _library.ActiveProjectId) return;
        var project = _library.Projects.FirstOrDefault(item => item.Id == option.Id);
        if (project is null) return;

        _library.ActiveProjectId = project.Id;
        LoadProject(project);
        ScheduleSave();
    }

    [RelayCommand]
    private async Task AddProjectAsync()
    {
        var workTypes = WorkTypeCatalog.All;
        var selectedLabel = await dialogs.PickAsync("选择创作类型", "取消", workTypes.Select(item => item.Label).ToArray());
        if (string.IsNullOrWhiteSpace(selectedLabel)) return;
        var selectedType = workTypes.FirstOrDefault(item => item.Label == selectedLabel)?.Type ?? WorkType.Novel;
        var descriptor = WorkTypeCatalog.Get(selectedType);
        var title = await dialogs.PromptAsync($"新建{descriptor.Label}", "输入作品名称", $"新作品 {_library.Projects.Count + 1}", "作品名称");
        if (string.IsNullOrWhiteSpace(title)) return;
        var premiseLabel = selectedType switch
        {
            WorkType.Screenplay => "故事梗概 / Logline",
            WorkType.StagePlay => "戏剧梗概",
            WorkType.Essay => "主题 / 核心观点",
            _ => "故事核心",
        };
        var premise = await dialogs.PromptAsync(premiseLabel, "可先留空，之后继续完善", placeholder: premiseLabel);
        if (premise is null) return;
        var project = ProjectDocument.CreateBlank(title, premise, selectedType);
        _library.Projects.Add(project);
        _library.ActiveProjectId = project.Id;
        LoadProject(project);
        ScheduleSave();
    }

    [RelayCommand]
    private void SelectChapter(ChapterOption? option)
    {
        if (option is null || _activeProject is null || option.Id == _activeProject.ActiveChapterId) return;
        var chapter = _activeProject.Chapters.FirstOrDefault(item => item.Id == option.Id);
        if (chapter is null) return;

        _activeProject.ActiveChapterId = chapter.Id;
        LoadChapter(chapter);
        RefreshChapterOptions();
        ScheduleSave();
    }

    [RelayCommand]
    private void AddChapter()
    {
        if (_activeProject is null) return;
        var chapter = new Chapter
        {
            Title = WorkTypeCatalog.NewUnitTitle(_activeProject.WorkType, _activeProject.Chapters.Count + 1),
            Content = _activeProject.WorkType == WorkType.Screenplay ? "INT. 【地点】 - DAY\n\n" : string.Empty,
            VolumeId = _activeProject.ActiveVolumeId,
        };
        _activeProject.Chapters.Add(chapter);
        _activeProject.ActiveChapterId = chapter.Id;
        LoadChapter(chapter);
        RefreshChapterOptions();
        UpdateCounts();
        ScheduleSave();
    }

    [RelayCommand]
    public async Task SaveNowAsync()
    {
        try
        {
            await SaveNowOrThrowAsync();
        }
        catch
        {
            // The normal save command reports through HasError/ErrorMessage.
        }
    }

    public async Task SaveNowOrThrowAsync(CancellationToken cancellationToken = default)
    {
        if (!IsInitialized) throw new InvalidOperationException("作品尚未载入，无法保存。");

        CancelPendingSave();
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            SaveStatus = "保存中";
            await storage.SaveLibraryAsync(_library, cancellationToken);
            await TryCreateAutomaticBackupAsync("auto");
            SaveStatus = $"已保存 {DateTime.Now:HH:mm}";
            HasError = false;
            ErrorMessage = string.Empty;
        }
        catch (Exception error)
        {
            HasError = true;
            ErrorMessage = $"保存失败：{error.Message}";
            SaveStatus = "保存失败";
            throw;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    partial void OnProjectTitleChanged(string value)
    {
        if (_suppressUpdates || _activeProject is null) return;
        _activeProject.Title = value;
        ActiveProjectTitle = DisplayTitle(value);
        var option = Projects.FirstOrDefault(item => item.Id == _activeProject.Id);
        if (option is not null) option.Title = DisplayTitle(value);
        ScheduleSave();
    }

    partial void OnProjectPremiseChanged(string value)
    {
        if (_suppressUpdates || _activeProject is null) return;
        _activeProject.Premise = value;
        ScheduleSave();
    }

    partial void OnChapterTitleChanged(string value)
    {
        if (_suppressUpdates || _activeChapter is null) return;
        _activeChapter.Title = value;
        var option = Chapters.FirstOrDefault(item => item.Id == _activeChapter.Id);
        if (option is not null) option.Title = DisplayTitle(value);
        RefreshNavigationChapters();
        ScheduleSave();
    }

    partial void OnChapterContentChanged(string value)
    {
        if (_suppressUpdates || _activeChapter is null) return;
        var previousContent = _activeChapter.Content;
        var previousSummary = GetWritingSummary();
        _activeChapter.Content = value;
        WritingStatisticsService.RecordEdit(
            _library.WritingStatistics,
            _activeProject?.Id ?? string.Empty,
            _activeChapter.Id,
            previousContent,
            value,
            DateOnly.FromDateTime(DateTime.Now),
            DateTimeOffset.Now);
        if (_activeProject?.ReviewByChapter.TryGetValue(_activeChapter.Id, out var issues) == true)
        {
            ReviewIssueTracker.RebaseAfterEdit(issues, previousContent, value);
            if (issues.Count == 0) _activeProject.ReviewByChapter.Remove(_activeChapter.Id);
            RefreshReviewPresentation(autoShow: false);
        }
        if (_activeProject is not null)
        {
            if (!_reviewReplacementHistory.CanUndo(_activeProject.Id, _activeChapter.Id, value))
                _reviewReplacementHistory.Forget(_activeProject.Id, _activeChapter.Id);
        }
        var option = Chapters.FirstOrDefault(item => item.Id == _activeChapter.Id);
        if (option is not null) option.WordCountLabel = $"{CountWords(value):N0} 字";
        UpdateCounts();
        RefreshWritingSummary();
        RefreshFindMatches(EditorCursorPosition);
        ScheduleSave();
        if (!previousSummary.GoalCompleted && GetWritingSummary().GoalCompleted)
            SaveStatus = "今日写作目标已完成";
    }

    partial void OnChapterNoteChanged(string value)
    {
        if (_suppressUpdates || _activeChapter is null) return;
        _activeChapter.Note = value;
        ScheduleSave();
    }

    partial void OnSelectedStatusChanged(ChapterStatusChoice? value)
    {
        if (_suppressUpdates || _activeChapter is null || value is null) return;
        _activeChapter.Status = value.Value;
        var option = Chapters.FirstOrDefault(item => item.Id == _activeChapter.Id);
        if (option is not null) option.StatusLabel = value.Label;
        ScheduleSave();
    }

    partial void OnChapterSearchTextChanged(string value) => RefreshNavigationChapters();

    partial void OnFindQueryChanged(string value) => RefreshFindMatches(EditorCursorPosition);

    partial void OnFindCaseSensitiveChanged(bool value) => RefreshFindMatches(EditorCursorPosition);

    private void LoadProject(ProjectDocument project)
    {
        _activeProject = project;
        var descriptor = WorkTypeCatalog.Get(project.WorkType);
        IsScriptToolsVisible = WorkTypeCatalog.IsScriptLike(project.WorkType);
        UnitLabel = descriptor.UnitLabel;
        UnitPluralLabel = descriptor.UnitLabelPlural;
        UnitTitlePlaceholder = $"{descriptor.UnitLabel}标题";
        UnitStatusLabel = $"{descriptor.UnitLabel}状态";
        UnitIntentPlaceholder = $"本{descriptor.UnitLabel}意图";
        NavigatorTitleText = $"作品与{descriptor.UnitLabelPlural}";
        EmptyNavigationText = $"没有匹配的{descriptor.UnitLabelPlural}";
        _suppressUpdates = true;
        ProjectTitle = project.Title;
        ActiveProjectTitle = DisplayTitle(project.Title);
        ProjectPremise = project.Premise;
        ChapterSearchText = string.Empty;
        RefreshProjectOptions();
        RefreshChapterOptions();
        LoadChapter(project.ActiveChapter);
        UpdateCounts();
        RefreshWritingSummary();
        _suppressUpdates = false;
        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadChapter(Chapter chapter)
    {
        _activeChapter = chapter;
        _suppressUpdates = true;
        ChapterTitle = chapter.Title;
        ChapterContent = chapter.Content;
        ChapterNote = chapter.Note;
        EditorCursorPosition = 0;
        EditorSelectionLength = 0;
        SelectedStatus = StatusChoices.First(choice => choice.Value == chapter.Status);
        UpdateCounts();
        RefreshFindMatches(0);
        RefreshReviewPresentation(autoShow: true);
        _suppressUpdates = false;
    }

    private void RefreshProjectOptions()
    {
        Projects.Clear();
        foreach (var project in _library.Projects)
            Projects.Add(new ProjectOption(project.Id, DisplayTitle(project.Title), project.Id == _library.ActiveProjectId));
    }

    private void RefreshChapterOptions()
    {
        Chapters.Clear();
        if (_activeProject is null) return;
        for (var index = 0; index < _activeProject.Chapters.Count; index++)
        {
            var chapter = _activeProject.Chapters[index];
            Chapters.Add(new ChapterOption(
                chapter.Id,
                (index + 1).ToString("00"),
                DisplayTitle(chapter.Title),
                StatusChoices.First(choice => choice.Value == chapter.Status).Label,
                $"{CountWords(chapter.Content):N0} 字",
                chapter.Id == _activeProject.ActiveChapterId));
        }
        RefreshNavigationChapters();
    }

    private void RefreshNavigationChapters()
    {
        var query = ChapterSearchText.Trim();
        var label = WorkTypeCatalog.Get(_activeProject?.WorkType ?? WorkType.Novel).UnitLabelPlural;
        IEnumerable<ChapterOption> matches = string.IsNullOrEmpty(query)
            ? Chapters
            : Chapters.Where(item =>
                item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || item.Number.Contains(query, StringComparison.OrdinalIgnoreCase)
                || item.StatusLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase));

        NavigationChapters.Clear();
        foreach (var chapter in matches) NavigationChapters.Add(chapter);
        NavigationChapterCountText = string.IsNullOrEmpty(query)
            ? $"{NavigationChapters.Count} {label}"
            : $"找到 {NavigationChapters.Count} {label}";
    }

    private void UpdateCounts()
    {
        WordCountText = $"{CountWords(_activeChapter?.Content ?? string.Empty):N0} 字";
        if (_activeProject is null)
        {
            ProjectMetaText = $"0 {UnitPluralLabel} · 0 字";
            return;
        }

        var projectWords = _activeProject.Chapters.Sum(chapter => CountWords(chapter.Content));
        ProjectMetaText = $"{_activeProject.Chapters.Count} {UnitPluralLabel} · {projectWords:N0} 字";
    }

    private void RefreshWritingSummary()
    {
        var summary = GetWritingSummary();
        TodayWritingText = $"今日 {summary.TodayWords:N0} / {summary.DailyGoal:N0}";
        WritingStreakText = summary.CurrentStreak > 0
            ? $"连续 {summary.CurrentStreak} 天"
            : "今天开始";
        WritingGoalProgress = summary.Progress;
    }

    private void RefreshFindMatches(int preferredPosition)
    {
        if (!IsFindPanelVisible || string.IsNullOrEmpty(FindQuery))
        {
            _findMatches = [];
            _findMatchIndex = -1;
            FindMatchText = "0 / 0";
            return;
        }

        _findMatches = ChapterTextEditingService.FindAll(
            ChapterContent,
            FindQuery,
            FindCaseSensitive);
        if (_findMatches.Count == 0)
        {
            _findMatchIndex = -1;
            FindMatchText = "无结果";
            return;
        }

        _findMatchIndex = _findMatches
            .Select((position, index) => new { position, index })
            .FirstOrDefault(item => item.position >= preferredPosition)?.index ?? 0;
        FindMatchText = $"{_findMatchIndex + 1} / {_findMatches.Count}";
    }

    private void MoveFind(int direction)
    {
        if (_findMatches.Count == 0)
        {
            RefreshFindMatches(EditorCursorPosition);
            if (_findMatches.Count == 0) return;
        }

        _findMatchIndex = _findMatchIndex < 0
            ? direction >= 0 ? 0 : _findMatches.Count - 1
            : (_findMatchIndex + direction + _findMatches.Count) % _findMatches.Count;
        SelectFindMatch();
    }

    private void SelectFindMatch()
    {
        if (_findMatchIndex < 0 || _findMatchIndex >= _findMatches.Count) return;
        FindMatchText = $"{_findMatchIndex + 1} / {_findMatches.Count}";
        FocusEditorAt(_findMatches[_findMatchIndex], FindQuery.Length);
    }

    private void ApplyEditorPreferences(EditorPreferences preferences)
    {
        preferences = EditorPreferences.Normalize(preferences.Copy());
        EditorFontSize = preferences.FontSize;
        EditorLineHeight = preferences.LineHeight;
        EditorContentWidth = preferences.ContentWidth;
        TypewriterMode = preferences.TypewriterMode;
        AutoIndentNewParagraph = preferences.AutoIndentNewParagraph;
    }

    private void EnsureAiUsageSubscription()
    {
        if (_isAiUsageSubscribed) return;
        aiService.TokenUsageReported += OnAiTokenUsageReported;
        _isAiUsageSubscribed = true;
    }

    private void OnAiTokenUsageReported(object? sender, AiTokenUsageReportedEventArgs usage)
    {
        void RecordUsage()
        {
            AiUsageStatisticsService.Record(_library.AiUsageStatistics, usage);
            WorkspaceChanged?.Invoke(this, EventArgs.Empty);
            ScheduleSave();
        }

        if (Microsoft.Maui.ApplicationModel.MainThread.IsMainThread)
            RecordUsage();
        else
            Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(RecordUsage);
    }

    private void RefreshReviewPresentation(bool autoShow)
    {
        var keepVisible = autoShow || IsReviewSuggestionsVisible;
        var content = _activeChapter?.Content ?? string.Empty;
        var issues = _activeProject is not null
            && _activeChapter is not null
            && _activeProject.ReviewByChapter.TryGetValue(_activeChapter.Id, out var storedIssues)
                ? storedIssues.Where(issue => issue.Decision == ReviewIssueDecision.Pending).ToList()
                : [];

        foreach (var issue in issues) ReviewIssuePrecision.Normalize(issue);

        var typoCharacters = new HashSet<int>();
        var unpositionedTypos = 0;
        _reviewHighlightRanges.Clear();
        foreach (var issue in issues.Where(item => item.Type == ReviewIssueType.Typo))
        {
            var length = ResolveIssueLength(issue, content);
            if (issue.Index < 0 || length == 0)
            {
                unpositionedTypos++;
                continue;
            }

            _reviewHighlightRanges.Add(new ReviewHighlightRange(issue.Index, length));
            for (var index = issue.Index; index < issue.Index + length; index++)
                typoCharacters.Add(index);
        }

        var navigableIssues = issues
            .Where(issue => issue.Index >= 0 && issue.Index < content.Length)
            .OrderBy(issue => issue.Index)
            .ToArray();
        var visibleCount = Math.Min(IsCompactLayout ? 2 : 3, navigableIssues.Length);
        ReviewSuggestions.Clear();
        foreach (var issue in navigableIssues.Take(visibleCount))
            ReviewSuggestions.Add(new WritingReviewIssueItem(issue, ResolveIssueLength(issue, content)));

        var overflow = navigableIssues.Length - visibleCount;
        HasReviewIssues = issues.Count > 0;
        HasReviewOverflow = overflow > 0;
        IsReviewSuggestionsVisible = keepVisible && ReviewSuggestions.Count > 0;
        TypoCountText = $"错字 {typoCharacters.Count + unpositionedTypos}";
        ReviewIssueCountText = $"建议 {issues.Count}";
        ReviewOverflowText = overflow > 0 ? $"+{overflow}" : string.Empty;
        ReviewHighlightVersion++;
        OnPropertyChanged(nameof(ReviewHighlightRanges));
    }

    private static int ResolveIssueLength(ReviewIssue issue, string content)
    {
        if (issue.Index < 0 || issue.Index >= content.Length) return 0;
        if (!string.IsNullOrEmpty(issue.Excerpt)
            && issue.Index + issue.Excerpt.Length <= content.Length
            && content.AsSpan(issue.Index, issue.Excerpt.Length).SequenceEqual(issue.Excerpt))
            return issue.Excerpt.Length;
        return 1;
    }

    private void ApplyReviewState(
        ProjectDocument project,
        Chapter chapter,
        string content,
        IEnumerable<ReviewIssue> issues)
    {
        chapter.Content = content;
        project.ReviewByChapter[chapter.Id] = issues.Select(CloneReviewIssue).ToList();
        if (ReferenceEquals(project, _activeProject) && ReferenceEquals(chapter, _activeChapter))
        {
            _suppressUpdates = true;
            ChapterContent = content;
            _suppressUpdates = false;
            var option = Chapters.FirstOrDefault(item => item.Id == chapter.Id);
            if (option is not null) option.WordCountLabel = $"{CountWords(content):N0} 字";
            UpdateCounts();
            RefreshReviewPresentation(autoShow: false);
        }
        ScheduleSave();
    }

    private static ReviewIssue CloneReviewIssue(ReviewIssue issue) => new()
    {
        Id = issue.Id,
        Type = issue.Type,
        Title = issue.Title,
        Message = issue.Message,
        Suggestion = issue.Suggestion,
        Excerpt = issue.Excerpt,
        Index = issue.Index,
        Source = issue.Source,
    };

    private void ScheduleSave()
    {
        if (_suppressUpdates || !IsInitialized) return;

        SaveStatus = "待保存";
        _saveDelay?.Cancel();
        _saveDelay?.Dispose();
        _saveDelay = new CancellationTokenSource();
        _ = SaveAfterDelayAsync(_saveDelay.Token);
    }

    private void CancelPendingSave()
    {
        _saveDelay?.Cancel();
        _saveDelay?.Dispose();
        _saveDelay = null;
    }

    private void UpdateLayoutVisibility()
    {
        IsHeaderVisible = IsChromeVisible;
        IsProjectInfoVisible = IsChromeVisible && IsProjectInfoExpanded;
        IsNavigatorButtonVisible = IsChromeVisible;
        FocusButtonText = IsFocusMode ? "退出" : "专注";
        ProjectInfoButtonText = IsProjectInfoExpanded ? "收起信息" : "作品信息";
    }

    private async Task SaveAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(800, cancellationToken);
            await SaveNowAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TryCreateAutomaticBackupAsync(string reason)
    {
        try
        {
            await backupService.CreateAsync(_library, reason);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static int CountWords(string content) => ProofreadingService.CountWords(content);
    private static string DisplayTitle(string value) => string.IsNullOrWhiteSpace(value) ? "未命名" : value.Trim();
}

public sealed record ReviewEditResult(bool Success, int ReplacementCount, string Message)
{
    public static ReviewEditResult Failed(string message) => new(false, 0, message);
    public static ReviewEditResult Succeeded(int count, string message) => new(true, count, message);
}

public partial class ProjectOption(string id, string title, bool isActive) : ObservableObject
{
    public string Id { get; } = id;
    [ObservableProperty] private string title = title;
    [ObservableProperty] private bool isActive = isActive;
}

public partial class ChapterOption(
    string id,
    string number,
    string title,
    string statusLabel,
    string wordCountLabel,
    bool isActive) : ObservableObject
{
    public string Id { get; } = id;
    public string Number { get; } = number;
    [ObservableProperty] private string title = title;
    [ObservableProperty] private string statusLabel = statusLabel;
    [ObservableProperty] private string wordCountLabel = wordCountLabel;
    [ObservableProperty] private bool isActive = isActive;
}

public sealed record ChapterStatusChoice(ChapterStatus Value, string Label);

public sealed class WritingReviewIssueItem(ReviewIssue issue, int highlightLength)
{
    public string TypeKey => issue.Type.ToString();
    public string TypeLabel => issue.Type switch
    {
        ReviewIssueType.Typo => "疑似错字",
        ReviewIssueType.Punctuation => "标点",
        _ => "表达",
    };
    public string SourceLabel => issue.Source == "ai" ? "AI" : "本地";
    public string Title => issue.Type == ReviewIssueType.Typo
        && !string.IsNullOrWhiteSpace(issue.Excerpt)
        && !string.IsNullOrWhiteSpace(issue.Suggestion)
            ? $"“{issue.Excerpt}” → “{issue.Suggestion}”"
            : issue.Title;
    public string Suggestion => string.IsNullOrWhiteSpace(issue.Suggestion)
        ? issue.Message
        : issue.Suggestion;
    public int Index => issue.Index;
    public int HighlightLength { get; } = highlightLength;
}

public sealed record ReviewHighlightRange(int Start, int Length);

public sealed record ActiveChapterReviewContext(
    string ProjectId,
    string ChapterId,
    string ProjectTitle,
    string ChapterTitle,
    string Content,
    IReadOnlyList<ReviewIssue> ExistingIssues);
