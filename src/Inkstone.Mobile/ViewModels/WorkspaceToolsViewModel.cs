using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Inkstone.Mobile.Services;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;

namespace Inkstone.Mobile.ViewModels;

public partial class WorkspaceToolsViewModel : ObservableObject
{
    private readonly WorkspaceViewModel _workspace;
    private readonly ProjectStorage _storage;
    private readonly LibraryBackupService _backupService;
    private readonly AiService _aiService;
    private readonly IAiConfigStore _configStore;
    private readonly IMobileDialogService _dialogs;
    private readonly WorkspaceOperationGate _operationGate;
    private CancellationTokenSource? _outlineCancellation;
    private CancellationTokenSource? _consistencyCancellation;
    private string? _outlineTaskId;
    private string? _consistencyTaskId;
    private OutlineBeat? _editingOutline;
    private KnowledgeEntry? _editingKnowledge;

    public WorkspaceToolsViewModel(
        WorkspaceViewModel workspace,
        ProjectStorage storage,
        LibraryBackupService backupService,
        AiService aiService,
        IAiConfigStore configStore,
        IMobileDialogService dialogs,
        WorkspaceOperationGate operationGate)
    {
        _workspace = workspace;
        _storage = storage;
        _backupService = backupService;
        _aiService = aiService;
        _configStore = configStore;
        _dialogs = dialogs;
        _operationGate = operationGate;
        _workspace.WorkspaceChanged += (_, _) => MainThread.BeginInvokeOnMainThread(RefreshAll);
        _workspace.AiTasksChanged += (_, _) => MainThread.BeginInvokeOnMainThread(RefreshTaskBadge);
    }

    public ObservableCollection<OutlineToolItem> OutlineItems { get; } = [];
    public ObservableCollection<OutlineChapterChoice> OutlineChapterChoices { get; } = [];
    public ObservableCollection<OutlineChapterChoice> OutlineDetailChapterChoices { get; } = [];
    public ObservableCollection<SearchToolItem> SearchResults { get; } = [];
    public ObservableCollection<KnowledgeToolItem> KnowledgeItems { get; } = [];
    public ObservableCollection<BackupToolItem> BackupItems { get; } = [];
    public ObservableCollection<DeletedChapterToolItem> RecycleItems { get; } = [];
    public ObservableCollection<VolumeToolItem> VolumeItems { get; } = [];
    public ObservableCollection<ConsistencyToolItem> ConsistencyItems { get; } = [];

    public IReadOnlyList<OutlineStageChoice> OutlineStageChoices { get; } =
    [
        new(OutlineStage.Setup, "开端"),
        new(OutlineStage.Rising, "发展"),
        new(OutlineStage.Climax, "高潮"),
        new(OutlineStage.Ending, "结局"),
    ];

    public IReadOnlyList<OutlineStatusChoice> OutlineStatusChoices { get; } =
    [
        new(OutlineBeatStatus.Planned, "规划中"),
        new(OutlineBeatStatus.Writing, "写作中"),
        new(OutlineBeatStatus.Done, "已完成"),
    ];

    public IReadOnlyList<OutlineWriteModeChoice> OutlineWriteModeChoices { get; } =
    [
        new(false, "追加到现有大纲"),
        new(true, "替换现有大纲"),
    ];

    public IReadOnlyList<ChapterOutlineStatusChoice> ChapterOutlineStatusChoices { get; } =
    [
        new(PlanningItemStatus.Planned, "待规划"),
        new(PlanningItemStatus.InProgress, "进行中"),
        new(PlanningItemStatus.Completed, "已完成"),
    ];

    public IReadOnlyList<KnowledgeTypeChoice> KnowledgeTypeChoices { get; } =
    [
        new(KnowledgeEntryType.Character, "人物"),
        new(KnowledgeEntryType.Location, "地点"),
        new(KnowledgeEntryType.Faction, "势力"),
        new(KnowledgeEntryType.WorldRule, "世界规则"),
    ];

    public IReadOnlyList<KnowledgeFilterChoice> KnowledgeFilterChoices { get; } =
    [
        new(null, "全部"),
        new(KnowledgeEntryType.Character, "人物"),
        new(KnowledgeEntryType.Location, "地点"),
        new(KnowledgeEntryType.Faction, "势力"),
        new(KnowledgeEntryType.WorldRule, "世界规则"),
    ];

    [ObservableProperty] private bool isInitialized;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool canRun = true;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private string currentProjectTitle = "当前作品";
    [ObservableProperty] private bool hasAiTaskBadge;
    [ObservableProperty] private bool hasRunningAiTasks;
    [ObservableProperty] private string aiTaskBadgeText = "0";

    [ObservableProperty] private bool isOutlineVisible = true;
    [ObservableProperty] private bool isMasterOutlineMode = true;
    [ObservableProperty] private bool isChapterOutlineMode;
    [ObservableProperty] private bool isSearchVisible;
    [ObservableProperty] private bool isKnowledgeVisible;
    [ObservableProperty] private bool isVersionsVisible;
    [ObservableProperty] private bool isManageVisible;

    [ObservableProperty] private bool isOutlineEditorVisible;
    [ObservableProperty] private string outlineEditorTitle = "新建情节点";
    [ObservableProperty] private string outlineTitle = string.Empty;
    [ObservableProperty] private string outlineDescription = string.Empty;
    [ObservableProperty] private OutlineStageChoice? selectedOutlineStage;
    [ObservableProperty] private OutlineStatusChoice? selectedOutlineStatus;
    [ObservableProperty] private OutlineChapterChoice? selectedOutlineChapter;
    [ObservableProperty] private OutlineWriteModeChoice? selectedOutlineWriteMode;
    [ObservableProperty] private string outlineSummary = "还没有情节点";
    [ObservableProperty] private OutlineChapterChoice? selectedOutlineDetailChapter;
    [ObservableProperty] private ChapterOutlineStatusChoice? selectedChapterOutlineStatus;
    [ObservableProperty] private string chapterOutlinePurpose = string.Empty;
    [ObservableProperty] private string chapterOutlineSummary = string.Empty;
    [ObservableProperty] private string chapterOutlinePov = string.Empty;
    [ObservableProperty] private string chapterOutlineTime = string.Empty;
    [ObservableProperty] private string chapterOutlineOpening = string.Empty;
    [ObservableProperty] private string chapterOutlineDevelopment = string.Empty;
    [ObservableProperty] private string chapterOutlineTurningPoint = string.Empty;
    [ObservableProperty] private string chapterOutlineEndingHook = string.Empty;
    [ObservableProperty] private string chapterOutlineProgress = "已填写 0/8 项";
    [ObservableProperty] private string outlineGenre = string.Empty;
    [ObservableProperty] private string outlineConstraints = string.Empty;

    [ObservableProperty] private string searchQuery = string.Empty;
    [ObservableProperty] private string replaceText = string.Empty;
    [ObservableProperty] private bool caseSensitive;
    [ObservableProperty] private string searchSummary = "输入关键词开始检索";
    [ObservableProperty] private bool hasSearchResults;

    [ObservableProperty] private bool isKnowledgeEditorVisible;
    [ObservableProperty] private bool isConsistencyVisible;
    [ObservableProperty] private bool isKnowledgeListVisible = true;
    [ObservableProperty] private string knowledgeEditorTitle = "新建资料";
    [ObservableProperty] private KnowledgeTypeChoice? selectedKnowledgeType;
    [ObservableProperty] private KnowledgeFilterChoice? selectedKnowledgeFilter;
    [ObservableProperty] private string knowledgeName = string.Empty;
    [ObservableProperty] private string knowledgeSummary = string.Empty;
    [ObservableProperty] private string knowledgeAliases = string.Empty;
    [ObservableProperty] private string knowledgeNotes = string.Empty;
    [ObservableProperty] private bool canDeleteKnowledge;

    [ObservableProperty] private string consistencyMeta = "尚未检查";
    [ObservableProperty] private string consistencyCriticalCount = "0";
    [ObservableProperty] private string consistencyWarningCount = "0";
    [ObservableProperty] private string consistencyInfoCount = "0";
    [ObservableProperty] private bool canCancelConsistency;

    [ObservableProperty] private string backupSummary = "0 个版本";
    [ObservableProperty] private string recycleSummary = "0 个章节";

    [ObservableProperty] private string currentChapterTitle = "当前章节";
    [ObservableProperty] private string currentVolumeTitle = "当前分卷";
    [ObservableProperty] private string currentUnitHeading = "当前章节";
    [ObservableProperty] private string moveToContainerLabel = "移动到所选分卷";
    [ObservableProperty] private string recycleBinHeading = "章节回收站";
    [ObservableProperty] private string unitPluralLabel = "章节";
    [ObservableProperty] private string containerLabel = "分卷";
    [ObservableProperty] private string unitOutlineLabel = "章节细纲";
    [ObservableProperty] private string unitIntentLabel = "章节意图";
    [ObservableProperty] private string unitSelectionLabel = "选择章节";
    [ObservableProperty] private string unitPurposePlaceholder = "章节作用：本章要完成什么叙事任务";
    [ObservableProperty] private string unitSummaryPlaceholder = "本章概述";
    [ObservableProperty] private string unitOpeningPlaceholder = "开场与切入";
    [ObservableProperty] private string unitDevelopmentPlaceholder = "冲突推进";
    [ObservableProperty] private string unitTurningPlaceholder = "关键转折";
    [ObservableProperty] private string unitEndingPlaceholder = "章末结果与钩子";
    [ObservableProperty] private VolumeToolItem? selectedVolume;

    partial void OnIsBusyChanged(bool value) => CanRun = !value;
    partial void OnSelectedKnowledgeFilterChanged(KnowledgeFilterChoice? value) => RefreshKnowledge();
    partial void OnSelectedOutlineDetailChapterChanged(OutlineChapterChoice? value) => LoadChapterOutline(value);

    public async Task InitializeAsync()
    {
        if (IsBusy) return;
        await _workspace.InitializeAsync();
        SelectedOutlineStage ??= OutlineStageChoices[0];
        SelectedOutlineStatus ??= OutlineStatusChoices[0];
        SelectedOutlineWriteMode ??= OutlineWriteModeChoices[0];
        SelectedChapterOutlineStatus ??= ChapterOutlineStatusChoices[0];
        SelectedKnowledgeType ??= KnowledgeTypeChoices[0];
        SelectedKnowledgeFilter ??= KnowledgeFilterChoices[0];
        RefreshAll();
        IsInitialized = true;
    }

    public void ShowOutlineSection() => SelectSection("outline");

    [RelayCommand]
    private void SelectOutlineMode(string? mode)
    {
        IsChapterOutlineMode = string.Equals(mode, "chapter", StringComparison.Ordinal);
        IsMasterOutlineMode = !IsChapterOutlineMode;
        IsOutlineEditorVisible = false;
    }

    public void ShowConsistencySection()
    {
        SelectSection("knowledge");
        OpenConsistency();
    }

    [RelayCommand]
    private async Task OpenAiTasksAsync() =>
        await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("aitasks");

    [RelayCommand]
    private async Task OpenPlanningAsync() =>
        await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("planning");

    [RelayCommand]
    private async Task OpenAdvancedExportAsync() =>
        await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("advancedexport");

    [RelayCommand]
    private async Task OpenManuscriptImportAsync() =>
        await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("manuscriptimport");

    [RelayCommand]
    private void SelectSection(string? section)
    {
        IsOutlineVisible = section == "outline";
        IsSearchVisible = section == "search";
        IsKnowledgeVisible = section == "knowledge";
        IsVersionsVisible = section == "versions";
        IsManageVisible = section == "manage";
        if (IsKnowledgeVisible) RefreshKnowledge();
        if (IsVersionsVisible) RefreshVersions();
        if (IsManageVisible) RefreshManage();
    }

    [RelayCommand]
    private void NewOutline()
    {
        _editingOutline = null;
        OutlineEditorTitle = "新建情节点";
        OutlineTitle = string.Empty;
        OutlineDescription = string.Empty;
        SelectedOutlineStage = OutlineStageChoices[0];
        SelectedOutlineStatus = OutlineStatusChoices[0];
        SelectedOutlineChapter = OutlineChapterChoices.FirstOrDefault();
        IsOutlineEditorVisible = true;
    }

    [RelayCommand]
    private void EditOutline(OutlineToolItem? item)
    {
        if (item is null) return;
        _editingOutline = item.Entry;
        OutlineEditorTitle = $"编辑 · {item.Title}";
        OutlineTitle = item.Entry.Title;
        OutlineDescription = item.Entry.Description;
        SelectedOutlineStage = OutlineStageChoices.First(choice => choice.Value == item.Entry.Stage);
        SelectedOutlineStatus = OutlineStatusChoices.First(choice => choice.Value == item.Entry.Status);
        SelectedOutlineChapter = OutlineChapterChoices.FirstOrDefault(choice => choice.Id == item.Entry.ChapterId)
            ?? OutlineChapterChoices.FirstOrDefault();
        IsOutlineEditorVisible = true;
    }

    [RelayCommand]
    private async Task SaveOutlineAsync()
    {
        var project = ActiveProject();
        var title = OutlineTitle.Trim();
        if (title.Length == 0)
        {
            SetStatus("请填写情节点标题。", true);
            return;
        }

        var entry = new OutlineBeat(
            _editingOutline?.Id ?? Guid.NewGuid().ToString("N"),
            SelectedOutlineStage?.Value ?? OutlineStage.Setup,
            title,
            OutlineDescription.Trim())
        {
            Status = SelectedOutlineStatus?.Value ?? OutlineBeatStatus.Planned,
            ChapterId = SelectedOutlineChapter?.Id ?? string.Empty,
        };
        if (_editingOutline is null)
            OutlinePlanningService.Add(project, entry);
        else
            OutlinePlanningService.Replace(project, _editingOutline.Id, entry);
        IsOutlineEditorVisible = false;
        _editingOutline = null;
        await CommitAsync("大纲已保存");
        RefreshOutline();
        SetStatus("情节点已保存。", false);
    }

    [RelayCommand]
    private void CancelOutlineEdit()
    {
        _editingOutline = null;
        IsOutlineEditorVisible = false;
    }

    [RelayCommand]
    private async Task DeleteOutlineAsync(OutlineToolItem? item)
    {
        if (item is null) return;
        if (!await _dialogs.ConfirmAsync("删除情节点", $"删除“{item.Title}”吗？", "删除")) return;
        ActiveProject().Outline.Remove(item.Entry);
        await CommitAsync("情节点已删除");
        RefreshOutline();
        SetStatus("情节点已删除。", false);
    }

    [RelayCommand]
    private async Task MoveOutlineUpAsync(OutlineToolItem? item) => await MoveOutlineAsync(item, -1, false);

    [RelayCommand]
    private async Task MoveOutlineDownAsync(OutlineToolItem? item) => await MoveOutlineAsync(item, 1, false);

    [RelayCommand]
    private async Task MoveOutlinePreviousStageAsync(OutlineToolItem? item) => await MoveOutlineAsync(item, -1, true);

    [RelayCommand]
    private async Task MoveOutlineNextStageAsync(OutlineToolItem? item) => await MoveOutlineAsync(item, 1, true);

    private async Task MoveOutlineAsync(OutlineToolItem? item, int offset, bool acrossStage)
    {
        if (item is null) return;
        var moved = acrossStage
            ? OutlinePlanningService.MoveToAdjacentStage(ActiveProject(), item.Entry.Id, offset)
            : OutlinePlanningService.MoveBy(ActiveProject(), item.Entry.Id, offset);
        if (!moved)
        {
            SetStatus(acrossStage ? "已经位于最外侧幕。" : "已经位于本幕边缘。", false);
            return;
        }
        await CommitAsync("大纲顺序已更新");
        RefreshOutline();
        SetStatus(acrossStage ? "情节点已移到相邻幕。" : "情节点顺序已更新。", false);
    }

    [RelayCommand]
    private async Task SaveChapterOutlineAsync()
    {
        var project = ActiveProject();
        var chapter = project.Chapters.FirstOrDefault(item => item.Id == SelectedOutlineDetailChapter?.Id);
        if (chapter is null)
        {
            SetStatus("请选择要编辑的章节。", true);
            return;
        }
        chapter.DetailedOutline ??= new ChapterOutline();
        chapter.DetailedOutline.Purpose = ChapterOutlinePurpose.Trim();
        chapter.DetailedOutline.Summary = ChapterOutlineSummary.Trim();
        chapter.DetailedOutline.PovCharacter = ChapterOutlinePov.Trim();
        chapter.DetailedOutline.StoryTime = ChapterOutlineTime.Trim();
        chapter.DetailedOutline.Opening = ChapterOutlineOpening.Trim();
        chapter.DetailedOutline.Development = ChapterOutlineDevelopment.Trim();
        chapter.DetailedOutline.TurningPoint = ChapterOutlineTurningPoint.Trim();
        chapter.DetailedOutline.EndingHook = ChapterOutlineEndingHook.Trim();
        chapter.DetailedOutline.Status = SelectedChapterOutlineStatus?.Value ?? PlanningItemStatus.Planned;
        await CommitAsync($"{WorkTypeCatalog.Get(project.WorkType).UnitLabel}细纲已保存");
        RefreshOutline();
        SelectedOutlineDetailChapter = OutlineDetailChapterChoices.FirstOrDefault(item => item.Id == chapter.Id);
        SetStatus($"{WorkTypeCatalog.Get(project.WorkType).UnitLabel}细纲已保存。", false);
    }

    [RelayCommand]
    private async Task OpenChapterOutlineWritingAsync()
    {
        var chapterId = SelectedOutlineDetailChapter?.Id;
        if (string.IsNullOrWhiteSpace(chapterId)) return;
        await _workspace.ActivateChapterAsync(ActiveProject().Id, chapterId, focusEditor: true);
        await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/write");
    }

    [RelayCommand]
    private async Task GenerateOutlineAsync()
    {
        if (IsBusy) return;
        using var operation = _operationGate.TryBeginAiOperation();
        if (operation is null)
        {
            SetStatus("设备同步正在进行，请等待同步完成后再生成大纲。", true);
            return;
        }

        var project = ActiveProject();
        if (string.IsNullOrWhiteSpace(project.Premise))
        {
            SetStatus("请先在写作页填写故事核心。", true);
            return;
        }

        var config = await _configStore.LoadAsync();
        if (!config.IsComplete)
        {
            SetStatus("请先在 AI 设置中完成服务配置。", true);
            return;
        }

        var replaceExisting = SelectedOutlineWriteMode?.ReplaceExisting == true;
        if (replaceExisting && project.Outline.Count > 0)
        {
            if (!await _dialogs.ConfirmAsync(
                    "替换现有大纲",
                    $"将移除当前 {project.Outline.Count} 个情节点，并在操作前创建安全版本。是否继续？",
                    "替换")) return;
            if (!await CreateSafetyBackupAsync("before-replace-outline")) return;
        }

        _outlineCancellation = new CancellationTokenSource();
        var task = AiTaskCenterService.Start(
            _workspace.Library.AiTasks,
            AiTaskType.Outline,
            $"AI 大纲 · {project.Title}",
            project.Id,
            project.ActiveChapterId,
            config,
            new Dictionary<string, string>
            {
                ["genre"] = OutlineGenre.Trim(),
                ["constraints"] = OutlineConstraints.Trim(),
                ["mode"] = replaceExisting ? "replace" : "append",
            });
        _outlineTaskId = task.Id;
        await _workspace.PersistAiTasksAsync();
        IsBusy = true;
        SetStatus("AI 正在规划四幕大纲…", false);
        try
        {
            var generated = await _aiService.GenerateOutlineAsync(
                config,
                project.Premise,
                OutlineGenre.Trim(),
                OutlineConstraints.Trim(),
                _outlineCancellation.Token);
            if (replaceExisting) project.Outline.Clear();
            foreach (var item in generated) OutlinePlanningService.Add(project, item);
            var action = replaceExisting ? "替换" : "添加";
            AiTaskCenterService.Complete(task, $"已{action} {generated.Count} 个情节点");
            await CommitAsync("AI 大纲已保存");
            _workspace.NotifyAiTasksChanged();
            RefreshOutline();
            SetStatus($"已{action} {generated.Count} 个情节点。", false);
        }
        catch (OperationCanceledException)
        {
            AiTaskCenterService.Cancel(task);
            await _workspace.PersistAiTasksAsync();
            SetStatus("AI 大纲生成已取消。", false);
        }
        catch (Exception error)
        {
            AiTaskCenterService.Fail(task, error);
            await _workspace.PersistAiTasksAsync();
            SetStatus($"大纲生成失败：{FriendlyError(error)}", true);
        }
        finally
        {
            _outlineCancellation?.Dispose();
            _outlineCancellation = null;
            if (_outlineTaskId == task.Id) _outlineTaskId = null;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelOutlineGeneration()
    {
        var task = _workspace.Library.AiTasks.FirstOrDefault(item => item.Id == _outlineTaskId);
        if (task is not null)
        {
            task.Message = "正在取消";
            _workspace.NotifyAiTasksChanged();
        }
        _outlineCancellation?.Cancel();
    }

    [RelayCommand]
    private void RunSearch()
    {
        SearchResults.Clear();
        var query = SearchQuery;
        if (string.IsNullOrEmpty(query))
        {
            SearchSummary = "输入关键词开始检索";
            HasSearchResults = false;
            return;
        }

        var matches = ProjectSearchService.Search(ActiveProject(), query, CaseSensitive);
        foreach (var match in matches) SearchResults.Add(new SearchToolItem(match));
        HasSearchResults = SearchResults.Count > 0;
        SearchSummary = matches.Count >= 500 ? "显示前 500 处" : $"找到 {matches.Count} 处";
    }

    [RelayCommand]
    private async Task OpenSearchResultAsync(SearchToolItem? item)
    {
        if (item is null) return;
        var project = ActiveProject();
        await _workspace.ActivateChapterAsync(project.Id, item.Match.ChapterId);
        await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/write");
        if (item.Match.Field == ProjectSearchField.ChapterContent)
        {
            await Task.Delay(120);
            _workspace.FocusEditorAt(item.Match.Index, item.Match.Length);
        }
    }

    [RelayCommand]
    private async Task ReplaceAllAsync()
    {
        var query = SearchQuery;
        if (string.IsNullOrEmpty(query))
        {
            SetStatus("请先输入要替换的内容。", true);
            return;
        }

        var project = ActiveProject();
        var matches = ProjectSearchService.Search(project, query, CaseSensitive);
        if (matches.Count == 0)
        {
            SetStatus("当前作品中没有可替换的内容。", true);
            return;
        }

        if (!await _dialogs.ConfirmAsync(
                "全书替换",
                $"将在标题、正文和章节意图中替换 {matches.Count} 处内容。操作前会创建安全版本。",
                "全部替换")) return;
        if (!await CreateSafetyBackupAsync("before-replace")) return;

        var result = ProjectSearchService.ReplaceAll(project, query, ReplaceText, CaseSensitive);
        await CommitAsync("全书替换已保存");
        RunSearch();
        SetStatus($"已替换 {result.ReplacementCount} 处，相关章节的旧审校定位已清除。", false);
    }

    [RelayCommand]
    private void NewKnowledge()
    {
        _editingKnowledge = null;
        KnowledgeEditorTitle = "新建资料";
        SelectedKnowledgeType = KnowledgeTypeChoices[0];
        KnowledgeName = string.Empty;
        KnowledgeSummary = string.Empty;
        KnowledgeAliases = string.Empty;
        KnowledgeNotes = string.Empty;
        CanDeleteKnowledge = false;
        IsConsistencyVisible = false;
        IsKnowledgeListVisible = false;
        IsKnowledgeEditorVisible = true;
    }

    [RelayCommand]
    private void EditKnowledge(KnowledgeToolItem? item)
    {
        if (item is null) return;
        _editingKnowledge = item.Entry;
        KnowledgeEditorTitle = $"编辑 · {item.Name}";
        SelectedKnowledgeType = KnowledgeTypeChoices.First(choice => choice.Value == item.Entry.Type);
        KnowledgeName = item.Entry.Name;
        KnowledgeSummary = item.Entry.Summary;
        KnowledgeAliases = string.Join("，", item.Entry.Aliases);
        KnowledgeNotes = item.Entry.Notes;
        CanDeleteKnowledge = true;
        IsConsistencyVisible = false;
        IsKnowledgeListVisible = false;
        IsKnowledgeEditorVisible = true;
    }

    [RelayCommand]
    private void CloseKnowledgeEditor()
    {
        _editingKnowledge = null;
        IsKnowledgeEditorVisible = false;
        IsKnowledgeListVisible = true;
    }

    [RelayCommand]
    private async Task SaveKnowledgeAsync()
    {
        var name = KnowledgeName.Trim();
        if (name.Length == 0)
        {
            SetStatus("请填写资料名称。", true);
            return;
        }

        var entry = _editingKnowledge ?? new KnowledgeEntry();
        entry.Type = SelectedKnowledgeType?.Value ?? KnowledgeEntryType.Character;
        entry.Name = name;
        entry.Summary = KnowledgeSummary.Trim();
        entry.Aliases = KnowledgeAliases
            .Split([',', '，', ';', '；', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        entry.Notes = KnowledgeNotes.Trim();
        entry.UpdatedAt = DateTimeOffset.Now;
        if (_editingKnowledge is null) ActiveProject().KnowledgeEntries.Add(entry);
        _editingKnowledge = null;
        IsKnowledgeEditorVisible = false;
        IsKnowledgeListVisible = true;
        await CommitAsync("资料库已保存");
        RefreshKnowledge();
        SetStatus($"“{entry.Name}”已保存到资料库。", false);
    }

    [RelayCommand]
    private async Task DeleteKnowledgeAsync()
    {
        if (_editingKnowledge is null) return;
        var entry = _editingKnowledge;
        if (!await _dialogs.ConfirmAsync("删除资料", $"从资料库删除“{entry.Name}”吗？", "删除")) return;
        ActiveProject().KnowledgeEntries.Remove(entry);
        _editingKnowledge = null;
        IsKnowledgeEditorVisible = false;
        IsKnowledgeListVisible = true;
        await CommitAsync("资料已删除");
        RefreshKnowledge();
        SetStatus("资料已删除。", false);
    }

    [RelayCommand]
    private void OpenConsistency()
    {
        IsKnowledgeEditorVisible = false;
        IsKnowledgeListVisible = false;
        IsConsistencyVisible = true;
        RefreshConsistency();
    }

    [RelayCommand]
    private void CloseConsistency()
    {
        IsConsistencyVisible = false;
        IsKnowledgeListVisible = true;
    }

    [RelayCommand]
    private async Task RunConsistencyAsync()
    {
        if (_consistencyCancellation is not null) return;
        using var operation = _operationGate.TryBeginAiOperation();
        if (operation is null)
        {
            SetStatus("设备同步正在进行，请等待同步完成后再运行一致性检查。", true);
            return;
        }

        var source = CloneProject(ActiveProject());
        if (source.Chapters.All(chapter => string.IsNullOrWhiteSpace(chapter.Content)))
        {
            SetStatus("当前作品还没有可检查的正文。", true);
            return;
        }

        var config = await _configStore.LoadAsync();
        if (!config.IsComplete)
        {
            SetStatus("请先在 AI 设置中完成服务配置。", true);
            return;
        }

        _consistencyCancellation = new CancellationTokenSource();
        var task = AiTaskCenterService.Start(
            _workspace.Library.AiTasks,
            AiTaskType.Consistency,
            $"全书一致性 · {source.Title}",
            source.Id,
            source.ActiveChapterId,
            config);
        _consistencyTaskId = task.Id;
        await _workspace.PersistAiTasksAsync();
        CanCancelConsistency = true;
        IsBusy = true;
        var progress = new Progress<AiConsistencyProgress>(state =>
        {
            var message = $"{state.Stage} · {state.Current}/{state.Total}";
            AiTaskCenterService.ReportProgress(task, state.Current, state.Total, message);
            _workspace.NotifyAiTasksChanged();
            SetStatus($"{message}，可继续编辑正文。", false);
        });
        try
        {
            var report = await _aiService.AnalyzeConsistencyAsync(
                config,
                source,
                SeriesLibraryService.GetCombinedKnowledge(_workspace.Library, source),
                progress,
                _consistencyCancellation.Token);
            var target = _workspace.Library.Projects.FirstOrDefault(project => project.Id == source.Id);
            if (target is null)
            {
                AiTaskCenterService.Interrupt(task, "原作品已删除，结果未保存");
                await _workspace.PersistAiTasksAsync();
                SetStatus("作品已被删除，本次结果未保存。", true);
                return;
            }

            target.LastConsistencyReport = report;
            AiTaskCenterService.Complete(task, $"检查完成 · {report.Issues.Count} 项需确认");
            await CommitAsync("一致性结果已保存");
            _workspace.NotifyAiTasksChanged();
            RefreshConsistency();
            var stale = ProjectConsistencyService.IsStale(
                target, SeriesLibraryService.GetCombinedKnowledge(_workspace.Library, target));
            SetStatus(report.Issues.Count == 0
                ? "检查完成，未发现明确的连续性矛盾。"
                : $"检查完成，共发现 {report.Issues.Count} 项需要确认的内容。"
                    + (stale ? " 检查期间正文有变化，结果已标记为旧版本。" : string.Empty), false);
        }
        catch (OperationCanceledException)
        {
            AiTaskCenterService.Cancel(task);
            await _workspace.PersistAiTasksAsync();
            SetStatus("全书检查已取消，原有结果保持不变。", false);
        }
        catch (Exception error)
        {
            AiTaskCenterService.Fail(task, error);
            await _workspace.PersistAiTasksAsync();
            SetStatus($"全书检查失败：{FriendlyError(error)}", true);
        }
        finally
        {
            _consistencyCancellation?.Dispose();
            _consistencyCancellation = null;
            if (_consistencyTaskId == task.Id) _consistencyTaskId = null;
            CanCancelConsistency = false;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelConsistency()
    {
        var task = _workspace.Library.AiTasks.FirstOrDefault(item => item.Id == _consistencyTaskId);
        if (task is not null)
        {
            task.Message = "正在取消";
            _workspace.NotifyAiTasksChanged();
        }
        _consistencyCancellation?.Cancel();
    }

    public bool CancelAiTask(string taskId)
    {
        if (_outlineTaskId == taskId && _outlineCancellation is not null)
        {
            CancelOutlineGeneration();
            return true;
        }
        if (_consistencyTaskId == taskId && _consistencyCancellation is not null)
        {
            CancelConsistency();
            return true;
        }
        return false;
    }

    public async Task RetryAiTaskAsync(AiTaskRecord task)
    {
        await _workspace.ActivateChapterAsync(task.ProjectId, task.ChapterId);
        RefreshAll();
        if (task.Type == AiTaskType.Outline)
        {
            OutlineGenre = task.Parameters.GetValueOrDefault("genre", string.Empty);
            OutlineConstraints = task.Parameters.GetValueOrDefault("constraints", string.Empty);
            SelectedOutlineWriteMode = string.Equals(task.Parameters.GetValueOrDefault("mode"), "replace", StringComparison.OrdinalIgnoreCase)
                ? OutlineWriteModeChoices[1]
                : OutlineWriteModeChoices[0];
            await GenerateOutlineAsync();
        }
        else if (task.Type == AiTaskType.Consistency)
        {
            OpenConsistency();
            await RunConsistencyAsync();
        }
    }

    [RelayCommand]
    private async Task OpenConsistencyIssueAsync(ConsistencyToolItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Issue.ChapterId)) return;
        var project = ActiveProject();
        await _workspace.ActivateChapterAsync(project.Id, item.Issue.ChapterId);
        await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/write");
    }

    [RelayCommand]
    private async Task CreateBackupAsync()
    {
        try
        {
            await _workspace.SaveNowAsync();
            await _backupService.CreateAsync(_workspace.Library, "manual", force: true);
            RefreshVersions();
            SetStatus("已创建一个可恢复的完整书库版本。", false);
        }
        catch (Exception error)
        {
            SetStatus($"创建版本失败：{error.Message}", true);
        }
    }

    [RelayCommand]
    private async Task RestoreBackupAsync(BackupToolItem? item)
    {
        if (item is null) return;
        if (!await _dialogs.ConfirmAsync(
                "恢复书库版本",
                $"恢复到 {item.Title} 吗？当前书库会先保存为新的安全版本。",
                "恢复")) return;

        using var operation = _operationGate.TryBeginSynchronization();
        if (operation is null)
        {
            SetStatus("AI 任务正在处理书库，请先等待任务完成或在任务中心取消后再恢复版本。", true);
            return;
        }

        try
        {
            await _workspace.SaveNowAsync();
            var library = await _backupService.RestoreWithSafetyBackupAsync(
                item.Info,
                _workspace.Library);
            await _workspace.ReplaceLibraryAsync(library, "已恢复历史版本");
            RefreshAll();
            SetStatus($"已恢复到 {item.Title}。", false);
        }
        catch (Exception error)
        {
            SetStatus($"恢复失败：{error.Message}", true);
        }
    }

    [RelayCommand]
    private async Task RestoreChapterAsync(DeletedChapterToolItem? item)
    {
        if (item is null || !await CreateSafetyBackupAsync("before-restore-chapter")) return;
        var chapter = RecycleBinService.RestoreChapter(ActiveProject(), item.Entry.Id);
        await CommitAsync("章节已恢复");
        RefreshVersions();
        SetStatus($"“{chapter.Title}”已恢复到作品中。", false);
    }

    [RelayCommand]
    private async Task DeleteChapterForeverAsync(DeletedChapterToolItem? item)
    {
        if (item is null) return;
        if (!await _dialogs.ConfirmAsync(
                "永久删除章节",
                $"永久删除“{item.Title}”吗？此操作只能通过历史版本恢复。",
                "永久删除")) return;
        if (!await CreateSafetyBackupAsync("before-purge-chapter")) return;
        RecycleBinService.DeletePermanently(ActiveProject(), item.Entry.Id);
        await CommitAsync("章节已永久删除");
        RefreshVersions();
        SetStatus("章节已永久删除，操作前版本仍可用于恢复。", false);
    }

    [RelayCommand]
    private async Task EmptyRecycleAsync()
    {
        var project = ActiveProject();
        if (project.DeletedChapters.Count == 0) return;
        if (!await _dialogs.ConfirmAsync(
                "清空回收站",
                $"永久删除回收站中的 {project.DeletedChapters.Count} 个章节吗？",
                "清空")) return;
        if (!await CreateSafetyBackupAsync("before-empty-recycle")) return;
        var count = RecycleBinService.Empty(project);
        await CommitAsync("回收站已清空");
        RefreshVersions();
        SetStatus($"已清空 {count} 个章节，仍可从历史版本恢复。", false);
    }

    [RelayCommand]
    private async Task NewProjectAsync()
    {
        var workTypes = WorkTypeCatalog.All;
        var selectedLabel = await _dialogs.PickAsync("选择创作类型", "取消", workTypes.Select(item => item.Label).ToArray());
        if (string.IsNullOrWhiteSpace(selectedLabel)) return;
        var workType = workTypes.FirstOrDefault(item => item.Label == selectedLabel)?.Type ?? WorkType.Novel;
        var descriptor = WorkTypeCatalog.Get(workType);
        var title = await _dialogs.PromptAsync($"新建{descriptor.Label}", "输入作品名称", $"新作品 {_workspace.Library.Projects.Count + 1}", "作品名称");
        if (string.IsNullOrWhiteSpace(title)) return;
        var premiseLabel = workType switch
        {
            WorkType.Screenplay => "故事梗概 / Logline",
            WorkType.StagePlay => "戏剧梗概",
            WorkType.Essay => "主题 / 核心观点",
            _ => "故事核心",
        };
        var premise = await _dialogs.PromptAsync(premiseLabel, "可先留空，之后在写作页继续完善", placeholder: premiseLabel);
        if (premise is null) return;
        var project = ProjectDocument.CreateBlank(title, premise, workType);
        _workspace.Library.Projects.Add(project);
        _workspace.Library.ActiveProjectId = project.Id;
        await CommitAsync("已创建新作品");
        RefreshAll();
        SetStatus($"已创建《{project.Title}》。", false);
    }

    [RelayCommand]
    private async Task DeleteProjectAsync()
    {
        var library = _workspace.Library;
        var project = ActiveProject();
        if (library.Projects.Count <= 1)
        {
            SetStatus("书库至少需要保留一部小说。", true);
            return;
        }
        if (!await _dialogs.ConfirmAsync("删除小说", $"确定删除《{project.Title}》吗？", "删除")) return;
        if (!await CreateSafetyBackupAsync("before-delete-project")) return;

        var index = library.Projects.IndexOf(project);
        library.Projects.Remove(project);
        library.ActiveProjectId = library.Projects[Math.Min(index, library.Projects.Count - 1)].Id;
        await CommitAsync("作品已删除");
        RefreshAll();
        SetStatus("作品已删除，操作前版本可用于恢复。", false);
    }

    [RelayCommand]
    private async Task NewVolumeAsync()
    {
        var project = ActiveProject();
        var descriptor = WorkTypeCatalog.Get(project.WorkType);
        var title = await _dialogs.PromptAsync(
            $"新建{descriptor.ContainerLabel}", "输入名称", $"第{project.Volumes.Count + 1}{descriptor.ContainerLabel}", "名称");
        if (string.IsNullOrWhiteSpace(title)) return;
        var volume = new Volume { Title = title.Trim() };
        var chapter = new Chapter { Title = WorkTypeCatalog.NewUnitTitle(project.WorkType, project.Chapters.Count + 1), VolumeId = volume.Id };
        project.Volumes.Add(volume);
        project.Chapters.Add(chapter);
        project.ActiveVolumeId = volume.Id;
        project.ActiveChapterId = chapter.Id;
        await CommitAsync($"已创建{descriptor.ContainerLabel}");
        RefreshAll();
        SetStatus($"已创建“{volume.Title}”。", false);
    }

    [RelayCommand]
    private async Task RenameVolumeAsync()
    {
        var project = ActiveProject();
        var containerLabel = WorkTypeCatalog.Get(project.WorkType).ContainerLabel;
        var volume = project.ActiveVolume;
        var title = await _dialogs.PromptAsync($"重命名{containerLabel}", "输入新的名称", volume.Title, "名称");
        if (string.IsNullOrWhiteSpace(title) || title.Trim() == volume.Title) return;
        volume.Title = title.Trim();
        await CommitAsync($"{containerLabel}名称已更新");
        RefreshManage();
        SetStatus($"{containerLabel}名称已更新。", false);
    }

    [RelayCommand]
    private async Task DeleteVolumeAsync()
    {
        var project = ActiveProject();
        if (project.Volumes.Count <= 1)
        {
            SetStatus("作品至少需要保留一个分卷。", true);
            return;
        }

        var volume = project.ActiveVolume;
        var index = project.Volumes.IndexOf(volume);
        var target = index > 0 ? project.Volumes[index - 1] : project.Volumes[index + 1];
        var moved = project.Chapters.Where(chapter => chapter.VolumeId == volume.Id).ToList();
        if (!await _dialogs.ConfirmAsync(
                "删除分卷",
                $"删除“{volume.Title}”后，其中 {moved.Count} 个章节将移入“{target.Title}”。",
                "删除")) return;
        if (!await CreateSafetyBackupAsync("before-delete-volume")) return;
        foreach (var chapter in moved) chapter.VolumeId = target.Id;
        project.Volumes.Remove(volume);
        project.ActiveVolumeId = target.Id;
        await CommitAsync("分卷已删除");
        RefreshAll();
        SetStatus($"章节已移入“{target.Title}”。", false);
    }

    [RelayCommand]
    private async Task MoveChapterAsync()
    {
        var project = ActiveProject();
        var chapter = project.ActiveChapter;
        if (SelectedVolume is null || SelectedVolume.Id == chapter.VolumeId) return;
        if (project.Chapters.Count(item => item.VolumeId == chapter.VolumeId) <= 1)
        {
            SetStatus("每个分卷至少需要保留一个章节。", true);
            RefreshManage();
            return;
        }

        project.Chapters.Remove(chapter);
        var targetIndex = project.Chapters.FindLastIndex(item => item.VolumeId == SelectedVolume.Id);
        chapter.VolumeId = SelectedVolume.Id;
        project.Chapters.Insert(targetIndex >= 0 ? targetIndex + 1 : project.Chapters.Count, chapter);
        project.ActiveVolumeId = chapter.VolumeId;
        await CommitAsync("章节所属分卷已更新");
        RefreshAll();
        SetStatus($"本章已移至“{SelectedVolume.Title}”。", false);
    }

    [RelayCommand]
    private async Task DeleteCurrentChapterAsync()
    {
        var project = ActiveProject();
        var chapter = project.ActiveChapter;
        if (project.Chapters.Count <= 1)
        {
            SetStatus("作品至少需要保留一个章节。", true);
            return;
        }
        if (!await _dialogs.ConfirmAsync("删除章节", $"将“{chapter.Title}”移入回收站吗？", "移入回收站")) return;
        if (!await CreateSafetyBackupAsync("before-delete-chapter")) return;
        RecycleBinService.MoveChapter(project, chapter.Id);
        await CommitAsync("章节已移入回收站");
        RefreshAll();
        SetStatus("章节已移入回收站。", false);
    }

    [RelayCommand]
    private async Task ExportTextAsync()
    {
        var project = ActiveProject();
        var path = CachePath(SafeFileName(project.Title), ".txt");
        try
        {
            await ProjectStorage.ExportPlainTextAsync(project, path);
            await Share.Default.RequestAsync(new ShareFileRequest("导出小说文本", new ShareFile(path)));
            SetStatus("文本已生成，请选择保存或分享位置。", false);
        }
        catch (Exception error)
        {
            SetStatus($"导出失败：{error.Message}", true);
        }
    }

    [RelayCommand]
    private async Task ExportProjectBackupAsync()
    {
        var project = ActiveProject();
        var path = CachePath(SafeFileName(project.Title) + "-砚台备份", ".json");
        try
        {
            await _storage.ExportBackupAsync(project, path);
            await Share.Default.RequestAsync(new ShareFileRequest("导出项目备份", new ShareFile(path)));
            SetStatus("项目备份已生成，请选择保存或分享位置。", false);
        }
        catch (Exception error)
        {
            SetStatus($"导出失败：{error.Message}", true);
        }
    }

    [RelayCommand]
    private async Task ImportProjectBackupAsync()
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择砚台项目备份" });
            if (result is null) return;
            var temporaryPath = CachePath("import-" + Guid.NewGuid().ToString("N"), ".json");
            await using (var source = await result.OpenReadAsync())
            await using (var target = File.Create(temporaryPath))
                await source.CopyToAsync(target);

            var imported = await _storage.ImportBackupAsync(temporaryPath);
            imported.Id = Guid.NewGuid().ToString("N");
            _workspace.Library.Projects.Add(imported);
            _workspace.Library.ActiveProjectId = imported.Id;
            await CommitAsync("已导入新作品");
            RefreshAll();
            SetStatus($"已作为新小说导入《{imported.Title}》。", false);
        }
        catch (Exception error)
        {
            SetStatus($"导入失败：{error.Message}", true);
        }
    }

    private ProjectDocument ActiveProject() => _workspace.ActiveProject
        ?? throw new InvalidOperationException("当前没有活动作品。");

    private async Task CommitAsync(string status) => await _workspace.ApplyExternalChangesAsync(status);

    private async Task<bool> CreateSafetyBackupAsync(string reason)
    {
        try
        {
            await _workspace.SaveNowAsync();
            await _backupService.CreateAsync(_workspace.Library, reason, force: true);
            return true;
        }
        catch (Exception error)
        {
            SetStatus($"无法创建安全版本：{error.Message}", true);
            return false;
        }
    }

    private void RefreshAll()
    {
        if (_workspace.ActiveProject is null) return;
        var descriptor = WorkTypeCatalog.Get(_workspace.ActiveProject.WorkType);
        CurrentProjectTitle = _workspace.ActiveProject.Title;
        UnitPluralLabel = descriptor.UnitLabelPlural;
        ContainerLabel = descriptor.ContainerLabel;
        RecycleBinHeading = $"{descriptor.UnitLabelPlural}回收站";
        CurrentUnitHeading = $"当前{descriptor.UnitLabelPlural}";
        MoveToContainerLabel = $"移动到所选{descriptor.ContainerLabel}";
        UnitOutlineLabel = WorkTypeCatalog.UnitOutlineLabel(_workspace.ActiveProject.WorkType);
        UnitIntentLabel = WorkTypeCatalog.UnitIntentLabel(_workspace.ActiveProject.WorkType);
        UnitSelectionLabel = WorkTypeCatalog.UnitSelectionLabel(_workspace.ActiveProject.WorkType);
        UnitPurposePlaceholder = WorkTypeCatalog.IsScriptLike(_workspace.ActiveProject.WorkType) ? "场次目的：本场要完成什么戏剧任务" : "章节作用：本章要完成什么叙事任务";
        UnitSummaryPlaceholder = WorkTypeCatalog.IsScriptLike(_workspace.ActiveProject.WorkType) ? "场次概述" : "本章概述";
        UnitOpeningPlaceholder = WorkTypeCatalog.IsScriptLike(_workspace.ActiveProject.WorkType) ? "开场与场景引入" : "开场与切入";
        UnitDevelopmentPlaceholder = WorkTypeCatalog.IsScriptLike(_workspace.ActiveProject.WorkType) ? "场面推进" : "冲突推进";
        UnitTurningPlaceholder = WorkTypeCatalog.IsScriptLike(_workspace.ActiveProject.WorkType) ? "关键场面变化" : "关键转折";
        UnitEndingPlaceholder = WorkTypeCatalog.IsScriptLike(_workspace.ActiveProject.WorkType) ? "场次结尾 / 悬念" : "章末结果与钩子";
        RefreshOutline();
        RefreshKnowledge();
        RefreshVersions();
        RefreshManage();
        RefreshConsistency();
        RefreshTaskBadge();
        if (!string.IsNullOrEmpty(SearchQuery)) RunSearch();
    }

    private void RefreshTaskBadge()
    {
        HasAiTaskBadge = _workspace.HasAiTaskBadge;
        HasRunningAiTasks = _workspace.HasRunningAiTasks;
        AiTaskBadgeText = _workspace.AiTaskBadgeText;
    }

    private void RefreshOutline()
    {
        var project = ActiveProject();
        var selectedChapterId = SelectedOutlineChapter?.Id ?? string.Empty;
        var selectedDetailChapterId = SelectedOutlineDetailChapter?.Id ?? project.ActiveChapterId;
        OutlineChapterChoices.Clear();
        OutlineChapterChoices.Add(new OutlineChapterChoice(string.Empty, "不关联章节"));
        OutlineDetailChapterChoices.Clear();
        foreach (var chapter in project.Chapters)
        {
            OutlineChapterChoices.Add(new OutlineChapterChoice(chapter.Id, chapter.Title));
            var volume = project.Volumes.FirstOrDefault(item => item.Id == chapter.VolumeId)?.Title ?? "未分卷";
            OutlineDetailChapterChoices.Add(new OutlineChapterChoice(chapter.Id, $"{volume} · {chapter.Title}"));
        }
        SelectedOutlineChapter = OutlineChapterChoices.FirstOrDefault(item => item.Id == selectedChapterId)
            ?? OutlineChapterChoices[0];
        SelectedOutlineDetailChapter = OutlineDetailChapterChoices.FirstOrDefault(item => item.Id == selectedDetailChapterId)
            ?? OutlineDetailChapterChoices.FirstOrDefault();

        OutlineItems.Clear();
        foreach (var entry in project.Outline
                     .OrderBy(entry => entry.Stage)
                     .ThenBy(entry => project.Outline.IndexOf(entry)))
            OutlineItems.Add(new OutlineToolItem(entry, project));
        var summary = OutlinePlanningService.Summarize(project);
        OutlineSummary = summary.Total == 0
            ? "还没有情节点"
            : $"{summary.Total} 个情节点 · {summary.Writing} 个写作中 · 完成度 {summary.CompletionPercent}%";
    }

    private void LoadChapterOutline(OutlineChapterChoice? choice)
    {
        if (_workspace.ActiveProject is null || choice is null) return;
        var chapter = ActiveProject().Chapters.FirstOrDefault(item => item.Id == choice.Id);
        if (chapter is null) return;
        chapter.DetailedOutline ??= new ChapterOutline();
        var outline = chapter.DetailedOutline;
        ChapterOutlinePurpose = outline.Purpose;
        ChapterOutlineSummary = outline.Summary;
        ChapterOutlinePov = outline.PovCharacter;
        ChapterOutlineTime = outline.StoryTime;
        ChapterOutlineOpening = outline.Opening;
        ChapterOutlineDevelopment = outline.Development;
        ChapterOutlineTurningPoint = outline.TurningPoint;
        ChapterOutlineEndingHook = outline.EndingHook;
        SelectedChapterOutlineStatus = ChapterOutlineStatusChoices.First(item => item.Value == outline.Status);
        var summary = OutlinePlanningService.SummarizeChapter(outline);
        ChapterOutlineProgress = $"已填写 {summary.FilledFields}/{summary.TotalFields} 项 · 完整度 {summary.CompletionPercent}%";
    }

    private void RefreshKnowledge()
    {
        if (_workspace.ActiveProject is null) return;
        var filter = SelectedKnowledgeFilter?.Value;
        KnowledgeItems.Clear();
        foreach (var entry in ActiveProject().KnowledgeEntries
                     .Where(entry => filter is null || entry.Type == filter)
                     .OrderBy(entry => entry.Type)
                     .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase))
            KnowledgeItems.Add(new KnowledgeToolItem(entry));
    }

    private void RefreshVersions()
    {
        BackupItems.Clear();
        foreach (var info in _backupService.ListBackups()) BackupItems.Add(new BackupToolItem(info));
        BackupSummary = $"{BackupItems.Count} 个版本";

        RecycleItems.Clear();
        if (_workspace.ActiveProject is not null)
            foreach (var entry in ActiveProject().DeletedChapters)
                RecycleItems.Add(new DeletedChapterToolItem(entry));
        RecycleSummary = $"{RecycleItems.Count} 个{WorkTypeCatalog.Get(ActiveProject().WorkType).UnitLabelPlural}";
    }

    private void RefreshManage()
    {
        if (_workspace.ActiveProject is null) return;
        var project = ActiveProject();
        CurrentProjectTitle = project.Title;
        CurrentChapterTitle = project.ActiveChapter.Title;
        CurrentVolumeTitle = project.ActiveVolume.Title;
        VolumeItems.Clear();
        foreach (var volume in project.Volumes)
            VolumeItems.Add(new VolumeToolItem(
                volume.Id,
                volume.Title,
                project.Chapters.Count(chapter => chapter.VolumeId == volume.Id),
                WorkTypeCatalog.UnitCountLabel(project.WorkType)));
        SelectedVolume = VolumeItems.FirstOrDefault(item => item.Id == project.ActiveChapter.VolumeId)
            ?? VolumeItems.FirstOrDefault();
    }

    private void RefreshConsistency()
    {
        if (_workspace.ActiveProject is null) return;
        var project = ActiveProject();
        var report = project.LastConsistencyReport;
        ConsistencyItems.Clear();
        if (report is not null)
            foreach (var issue in report.Issues) ConsistencyItems.Add(new ConsistencyToolItem(issue, project));
        ConsistencyCriticalCount = (report?.Issues.Count(issue => issue.Severity == ConsistencySeverity.Critical) ?? 0).ToString();
        ConsistencyWarningCount = (report?.Issues.Count(issue => issue.Severity == ConsistencySeverity.Warning) ?? 0).ToString();
        ConsistencyInfoCount = (report?.Issues.Count(issue => issue.Severity == ConsistencySeverity.Info) ?? 0).ToString();
        ConsistencyMeta = report is null
            ? "尚未检查"
            : $"{report.CreatedAt:MM月dd日 HH:mm} · {report.Model}"
              + (ProjectConsistencyService.IsStale(
                    project, SeriesLibraryService.GetCombinedKnowledge(_workspace.Library, project))
                    ? " · 内容已变化" : string.Empty);
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        HasError = isError;
        HasStatus = true;
    }

    private static ProjectDocument CloneProject(ProjectDocument project) =>
        JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(project))
        ?? throw new InvalidDataException("无法创建一致性检查快照。");

    private static string CachePath(string name, string extension) =>
        MobileCache.GetPath(
            MobileCache.Transfers,
            $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}{extension}");

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string((string.IsNullOrWhiteSpace(value) ? "未命名作品" : value)
            .Select(character => invalid.Contains(character) ? '_' : character)
            .ToArray());
    }

    private static string FriendlyError(Exception error) => error is OperationCanceledException
        ? "请求已取消。"
        : error.Message;
}

public sealed class OutlineToolItem
{
    public OutlineToolItem(OutlineBeat entry, ProjectDocument project)
    {
        Entry = entry;
        Title = string.IsNullOrWhiteSpace(entry.Title) ? "未命名情节点" : entry.Title;
        Description = entry.Description;
        StageLabel = entry.Stage switch
        {
            OutlineStage.Setup => "开端",
            OutlineStage.Rising => "发展",
            OutlineStage.Climax => "高潮",
            _ => "结局",
        };
        StatusLabel = entry.Status switch
        {
            OutlineBeatStatus.Done => "已完成",
            OutlineBeatStatus.Writing => "写作中",
            _ => "规划中",
        };
        ChapterLabel = project.Chapters.FirstOrDefault(chapter => chapter.Id == entry.ChapterId)?.Title ?? "未关联章节";
    }

    public OutlineBeat Entry { get; }
    public string Title { get; }
    public string Description { get; }
    public string StageLabel { get; }
    public string StatusLabel { get; }
    public string ChapterLabel { get; }
}

public sealed class SearchToolItem
{
    public SearchToolItem(ProjectSearchMatch match)
    {
        Match = match;
        Location = match.Location;
        Excerpt = match.Excerpt;
    }

    public ProjectSearchMatch Match { get; }
    public string Location { get; }
    public string Excerpt { get; }
}

public sealed class KnowledgeToolItem
{
    public KnowledgeToolItem(KnowledgeEntry entry)
    {
        Entry = entry;
        Name = string.IsNullOrWhiteSpace(entry.Name) ? "未命名资料" : entry.Name;
        Summary = string.IsNullOrWhiteSpace(entry.Summary)
            ? string.IsNullOrWhiteSpace(entry.Notes) ? "尚未填写摘要" : entry.Notes
            : entry.Summary;
        TypeLabel = entry.Type switch
        {
            KnowledgeEntryType.Location => "地点",
            KnowledgeEntryType.Faction => "势力",
            KnowledgeEntryType.WorldRule => "世界规则",
            _ => "人物",
        };
    }

    public KnowledgeEntry Entry { get; }
    public string Name { get; }
    public string Summary { get; }
    public string TypeLabel { get; }
}

public sealed class BackupToolItem
{
    public BackupToolItem(LibraryBackupInfo info)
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

public sealed class DeletedChapterToolItem
{
    public DeletedChapterToolItem(DeletedChapter entry)
    {
        Entry = entry;
        Title = string.IsNullOrWhiteSpace(entry.Chapter.Title) ? "未命名章节" : entry.Chapter.Title;
        Meta = $"{entry.DeletedAt:MM月dd日 HH:mm} 删除 · "
            + $"{ProofreadingService.CountWords(entry.Chapter.Content):N0} 字 · 原位置 {entry.OriginalIndex + 1}";
    }

    public DeletedChapter Entry { get; }
    public string Title { get; }
    public string Meta { get; }
}

public sealed class ConsistencyToolItem
{
    public ConsistencyToolItem(ConsistencyIssue issue, ProjectDocument project)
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
        SeverityLabel = issue.Severity switch
        {
            ConsistencySeverity.Critical => "严重冲突",
            ConsistencySeverity.Info => "编辑提示",
            _ => "需要确认",
        };
        SeverityKey = issue.Severity.ToString();
        Title = string.IsNullOrWhiteSpace(issue.Title) ? "连续性提示" : issue.Title;
        Message = issue.Message;
        Suggestion = string.IsNullOrWhiteSpace(issue.Suggestion) ? string.Empty : $"建议：{issue.Suggestion}";
        HasSuggestion = Suggestion.Length > 0;
        var chapter = project.Chapters.FirstOrDefault(entry => entry.Id == issue.ChapterId);
        var related = project.Chapters.FirstOrDefault(entry => entry.Id == issue.RelatedChapterId);
        Location = chapter is null ? "全书范围" : related is null ? chapter.Title : $"{chapter.Title} ↔ {related.Title}";
    }

    public ConsistencyIssue Issue { get; }
    public string TypeLabel { get; }
    public string SeverityLabel { get; }
    public string SeverityKey { get; }
    public string Title { get; }
    public string Message { get; }
    public string Suggestion { get; }
    public bool HasSuggestion { get; }
    public string Location { get; }
}

public sealed record OutlineStageChoice(OutlineStage Value, string Label);
public sealed record OutlineStatusChoice(OutlineBeatStatus Value, string Label);
public sealed record OutlineChapterChoice(string Id, string Label);
public sealed record OutlineWriteModeChoice(bool ReplaceExisting, string Label);
public sealed record ChapterOutlineStatusChoice(PlanningItemStatus Value, string Label);
public sealed record KnowledgeTypeChoice(KnowledgeEntryType Value, string Label);
public sealed record KnowledgeFilterChoice(KnowledgeEntryType? Value, string Label);
public sealed record VolumeToolItem(string Id, string Title, int ChapterCount, string UnitCountLabel = "章")
{
    public string DisplayText => $"{Title} · {ChapterCount}{UnitCountLabel}";
}
