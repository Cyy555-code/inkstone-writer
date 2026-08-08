using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Mobile.Services;

namespace Inkstone.Mobile.ViewModels;

public partial class PlanningViewModel : ObservableObject
{
    private readonly WorkspaceViewModel _workspace;
    private readonly IMobileDialogService _dialogs;
    private object? _editingItem;

    public PlanningViewModel(WorkspaceViewModel workspace, IMobileDialogService dialogs)
    {
        _workspace = workspace;
        _dialogs = dialogs;
        _workspace.WorkspaceChanged += (_, _) => MainThread.BeginInvokeOnMainThread(RefreshAll);
    }

    public ObservableCollection<PlanningToolItem> Items { get; } = [];
    public ObservableCollection<PlanningChapterChoice> ChapterChoices { get; } = [];
    public ObservableCollection<PlanningChapterChoice> ArcChapterChoices { get; } = [];
    public IReadOnlyList<PlanningStatusChoice> StatusChoices { get; } =
    [
        new(PlanningItemStatus.Planned, "待规划"),
        new(PlanningItemStatus.InProgress, "进行中"),
        new(PlanningItemStatus.Completed, "已完成"),
    ];

    [ObservableProperty] private bool isTimelineMode = true;
    [ObservableProperty] private bool isForeshadowingMode;
    [ObservableProperty] private bool isCharacterArcMode;
    [ObservableProperty] private bool isEditorVisible;
    [ObservableProperty] private bool hasItems;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private string projectTitle = "当前作品";
    [ObservableProperty] private string summaryText = "时间线 0 · 伏笔 0 · 角色弧 0";
    [ObservableProperty] private string editorTitle = "新建时间线事件";
    [ObservableProperty] private string titleLabel = "事件标题";
    [ObservableProperty] private string itemTitle = string.Empty;
    [ObservableProperty] private string timeLabel = string.Empty;
    [ObservableProperty] private string description = string.Empty;
    [ObservableProperty] private string setup = string.Empty;
    [ObservableProperty] private string payoff = string.Empty;
    [ObservableProperty] private string foreshadowingPurpose = string.Empty;
    [ObservableProperty] private string readerClue = string.Empty;
    [ObservableProperty] private string foreshadowingNotes = string.Empty;
    [ObservableProperty] private string startState = string.Empty;
    [ObservableProperty] private string turningPoint = string.Empty;
    [ObservableProperty] private string endState = string.Empty;
    [ObservableProperty] private PlanningChapterChoice? selectedChapter;
    [ObservableProperty] private PlanningChapterChoice? selectedSetupChapter;
    [ObservableProperty] private PlanningChapterChoice? selectedPayoffChapter;
    [ObservableProperty] private PlanningStatusChoice? selectedStatus;

    public async Task InitializeAsync()
    {
        await _workspace.InitializeAsync();
        SelectedStatus ??= StatusChoices[0];
        RefreshAll();
    }

    [RelayCommand]
    private void SelectMode(string? mode)
    {
        IsTimelineMode = mode == "timeline";
        IsForeshadowingMode = mode == "foreshadowing";
        IsCharacterArcMode = mode == "character";
        IsEditorVisible = false;
        _editingItem = null;
        RefreshItems();
    }

    [RelayCommand]
    private void NewItem()
    {
        _editingItem = null;
        ItemTitle = string.Empty;
        TimeLabel = string.Empty;
        Description = string.Empty;
        Setup = string.Empty;
        Payoff = string.Empty;
        ForeshadowingPurpose = string.Empty;
        ReaderClue = string.Empty;
        ForeshadowingNotes = string.Empty;
        StartState = string.Empty;
        TurningPoint = string.Empty;
        EndState = string.Empty;
        SelectedChapter = ChapterChoices.FirstOrDefault();
        SelectedSetupChapter = ChapterChoices.FirstOrDefault();
        SelectedPayoffChapter = ChapterChoices.FirstOrDefault();
        foreach (var chapter in ArcChapterChoices) chapter.IsSelected = false;
        SelectedStatus = StatusChoices[0];
        ConfigureEditorTitle(isNew: true);
        IsEditorVisible = true;
    }

    [RelayCommand]
    private void EditItem(PlanningToolItem? item)
    {
        if (item is null) return;
        _editingItem = item.Source;
        switch (item.Source)
        {
            case TimelineEvent timeline:
                ItemTitle = timeline.Title;
                TimeLabel = timeline.TimeLabel;
                Description = timeline.Description;
                SelectedChapter = FindChapter(timeline.ChapterId);
                SelectedStatus = FindStatus(timeline.Status);
                break;
            case ForeshadowingItem foreshadowing:
                ItemTitle = foreshadowing.Title;
                ForeshadowingPurpose = foreshadowing.Purpose;
                Setup = foreshadowing.Setup;
                ReaderClue = foreshadowing.ReaderClue;
                Payoff = foreshadowing.Payoff;
                ForeshadowingNotes = foreshadowing.Notes;
                SelectedSetupChapter = FindChapter(foreshadowing.SetupChapterId);
                SelectedPayoffChapter = FindChapter(foreshadowing.PayoffChapterId);
                SelectedStatus = FindStatus(foreshadowing.Status);
                break;
            case CharacterArc arc:
                ItemTitle = arc.CharacterName;
                StartState = arc.StartState;
                TurningPoint = arc.TurningPoint;
                EndState = arc.EndState;
                foreach (var chapter in ArcChapterChoices)
                    chapter.IsSelected = arc.RelatedChapterIds.Contains(chapter.Id, StringComparer.Ordinal);
                SelectedStatus = FindStatus(arc.Status);
                break;
        }
        ConfigureEditorTitle(isNew: false);
        IsEditorVisible = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        _editingItem = null;
        IsEditorVisible = false;
    }

    [RelayCommand]
    private async Task SaveItemAsync()
    {
        var project = ActiveProject();
        var title = ItemTitle.Trim();
        if (title.Length == 0)
        {
            SetStatus(IsCharacterArcMode ? "请填写角色名称。" : "请填写标题。", true);
            return;
        }
        var status = SelectedStatus?.Value ?? PlanningItemStatus.Planned;
        if (IsTimelineMode)
        {
            var item = _editingItem as TimelineEvent ?? new TimelineEvent
            {
                SortOrder = project.CreativePlan.Timeline.Count == 0
                    ? 0
                    : project.CreativePlan.Timeline.Max(entry => entry.SortOrder) + 1,
            };
            item.Title = title;
            item.TimeLabel = TimeLabel.Trim();
            item.Description = Description.Trim();
            item.ChapterId = SelectedChapter?.Id ?? string.Empty;
            item.Status = status;
            if (_editingItem is null) project.CreativePlan.Timeline.Add(item);
        }
        else if (IsForeshadowingMode)
        {
            var item = _editingItem as ForeshadowingItem ?? new ForeshadowingItem();
            item.Title = title;
            item.Purpose = ForeshadowingPurpose.Trim();
            item.Setup = Setup.Trim();
            item.ReaderClue = ReaderClue.Trim();
            item.Payoff = Payoff.Trim();
            item.Notes = ForeshadowingNotes.Trim();
            item.SetupChapterId = SelectedSetupChapter?.Id ?? string.Empty;
            item.PayoffChapterId = SelectedPayoffChapter?.Id ?? string.Empty;
            item.Status = status;
            if (_editingItem is null) project.CreativePlan.Foreshadowing.Add(item);
        }
        else
        {
            var item = _editingItem as CharacterArc ?? new CharacterArc();
            item.CharacterName = title;
            item.StartState = StartState.Trim();
            item.TurningPoint = TurningPoint.Trim();
            item.EndState = EndState.Trim();
            item.RelatedChapterIds = ArcChapterChoices
                .Where(chapter => chapter.IsSelected)
                .Select(chapter => chapter.Id)
                .ToList();
            item.Status = status;
            if (_editingItem is null) project.CreativePlan.CharacterArcs.Add(item);
        }

        _editingItem = null;
        IsEditorVisible = false;
        await _workspace.ApplyExternalChangesAsync("创作规划已保存");
        RefreshAll();
        SetStatus("创作规划已保存。", false);
    }

    [RelayCommand]
    private async Task DeleteItemAsync(PlanningToolItem? item)
    {
        if (item is null) return;
        if (!await _dialogs.ConfirmAsync("删除规划", $"删除“{item.Title}”吗？", "删除")) return;
        var project = ActiveProject();
        var removed = item.Source switch
        {
            TimelineEvent timeline => project.CreativePlan.Timeline.Remove(timeline),
            ForeshadowingItem foreshadowing => project.CreativePlan.Foreshadowing.Remove(foreshadowing),
            CharacterArc arc => project.CreativePlan.CharacterArcs.Remove(arc),
            _ => false,
        };
        if (!removed) return;
        await _workspace.ApplyExternalChangesAsync("创作规划已删除");
        RefreshAll();
        SetStatus("规划条目已删除。", false);
    }

    [RelayCommand]
    private async Task OpenChapterAsync(PlanningToolItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.PrimaryChapterId)) return;
        await _workspace.ActivateChapterAsync(ActiveProject().Id, item.PrimaryChapterId, focusEditor: true);
        await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/write");
    }

    private void RefreshAll()
    {
        if (_workspace.ActiveProject is null) return;
        var project = ActiveProject();
        ProjectTitle = project.Title;
        RefreshChapterChoices(project);
        SummaryText = $"时间线 {project.CreativePlan.Timeline.Count} · 伏笔 {project.CreativePlan.Foreshadowing.Count} · 角色弧 {project.CreativePlan.CharacterArcs.Count}";
        RefreshItems();
    }

    private void RefreshItems()
    {
        if (_workspace.ActiveProject is null) return;
        var project = ActiveProject();
        IEnumerable<object> source = IsForeshadowingMode
            ? project.CreativePlan.Foreshadowing
            : IsCharacterArcMode
                ? project.CreativePlan.CharacterArcs
                : project.CreativePlan.Timeline.OrderBy(item => item.SortOrder);
        Items.Clear();
        foreach (var item in source) Items.Add(new PlanningToolItem(item, project));
        HasItems = Items.Count > 0;
    }

    private void RefreshChapterChoices(ProjectDocument project)
    {
        var selected = ArcChapterChoices.Where(item => item.IsSelected).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        ChapterChoices.Clear();
        ChapterChoices.Add(new PlanningChapterChoice(string.Empty, "不关联章节"));
        ArcChapterChoices.Clear();
        foreach (var chapter in project.Chapters)
        {
            var volume = project.Volumes.FirstOrDefault(item => item.Id == chapter.VolumeId)?.Title ?? "未分卷";
            var label = $"{volume} · {chapter.Title}";
            ChapterChoices.Add(new PlanningChapterChoice(chapter.Id, label));
            ArcChapterChoices.Add(new PlanningChapterChoice(chapter.Id, label) { IsSelected = selected.Contains(chapter.Id) });
        }
        SelectedChapter ??= ChapterChoices[0];
        SelectedSetupChapter ??= ChapterChoices[0];
        SelectedPayoffChapter ??= ChapterChoices[0];
    }

    private PlanningChapterChoice FindChapter(string id) =>
        ChapterChoices.FirstOrDefault(item => item.Id == id) ?? ChapterChoices[0];

    private PlanningStatusChoice FindStatus(PlanningItemStatus status) =>
        StatusChoices.First(item => item.Value == status);

    private void ConfigureEditorTitle(bool isNew)
    {
        if (IsForeshadowingMode)
        {
            EditorTitle = isNew ? "新建伏笔" : "编辑伏笔";
            TitleLabel = "伏笔名称";
        }
        else if (IsCharacterArcMode)
        {
            EditorTitle = isNew ? "新建角色弧" : "编辑角色弧";
            TitleLabel = "角色名称";
        }
        else
        {
            EditorTitle = isNew ? "新建时间线事件" : "编辑时间线事件";
            TitleLabel = "事件标题";
        }
    }

    private ProjectDocument ActiveProject() => _workspace.ActiveProject
        ?? throw new InvalidOperationException("当前没有活动作品。");

    private void SetStatus(string message, bool error)
    {
        StatusMessage = message;
        HasError = error;
        HasStatus = true;
    }
}

public sealed class PlanningToolItem
{
    public PlanningToolItem(object source, ProjectDocument project)
    {
        Source = source;
        switch (source)
        {
            case TimelineEvent item:
                Title = string.IsNullOrWhiteSpace(item.Title) ? "未命名事件" : item.Title;
                TypeLabel = "时间线";
                Preview = string.IsNullOrWhiteSpace(item.Description) ? item.TimeLabel : $"{item.TimeLabel} · {item.Description}".Trim(' ', '·');
                PrimaryChapterId = item.ChapterId;
                RelatedText = ChapterTitle(project, item.ChapterId);
                Status = item.Status;
                break;
            case ForeshadowingItem item:
                Title = string.IsNullOrWhiteSpace(item.Title) ? "未命名伏笔" : item.Title;
                TypeLabel = "伏笔";
                Preview = string.Join("\n", new[]
                {
                    string.IsNullOrWhiteSpace(item.Purpose) ? null : $"目的：{item.Purpose}",
                    $"埋设：{item.Setup}",
                    string.IsNullOrWhiteSpace(item.ReaderClue) ? null : $"线索：{item.ReaderClue}",
                    $"回收：{item.Payoff}",
                }.Where(value => value is not null));
                PrimaryChapterId = string.IsNullOrWhiteSpace(item.SetupChapterId) ? item.PayoffChapterId : item.SetupChapterId;
                RelatedText = JoinChapters(project, item.SetupChapterId, item.PayoffChapterId);
                Status = item.Status;
                break;
            case CharacterArc item:
                Title = string.IsNullOrWhiteSpace(item.CharacterName) ? "未命名角色" : item.CharacterName;
                TypeLabel = "角色弧";
                Preview = $"{item.StartState} → {item.TurningPoint} → {item.EndState}";
                PrimaryChapterId = item.RelatedChapterIds.FirstOrDefault() ?? string.Empty;
                RelatedText = JoinChapters(project, item.RelatedChapterIds.ToArray());
                Status = item.Status;
                break;
        }
        StatusLabel = Status switch
        {
            PlanningItemStatus.Completed => "已完成",
            PlanningItemStatus.InProgress => "进行中",
            _ => "待规划",
        };
        HasRelatedChapter = !string.IsNullOrWhiteSpace(PrimaryChapterId);
    }

    public object Source { get; }
    public string Title { get; } = string.Empty;
    public string TypeLabel { get; } = string.Empty;
    public string Preview { get; } = string.Empty;
    public string RelatedText { get; } = string.Empty;
    public string PrimaryChapterId { get; } = string.Empty;
    public PlanningItemStatus Status { get; }
    public string StatusLabel { get; } = string.Empty;
    public string StatusKey => Status.ToString();
    public bool HasRelatedChapter { get; }

    private static string ChapterTitle(ProjectDocument project, string id) =>
        project.Chapters.FirstOrDefault(item => item.Id == id)?.Title ?? "未关联章节";

    private static string JoinChapters(ProjectDocument project, params string[] ids)
    {
        var titles = ids.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .Select(id => project.Chapters.FirstOrDefault(chapter => chapter.Id == id)?.Title)
            .Where(title => !string.IsNullOrWhiteSpace(title));
        var value = string.Join(" · ", titles!);
        return value.Length == 0 ? "未关联章节" : value;
    }
}

public partial class PlanningChapterChoice(string id, string label) : ObservableObject
{
    public string Id { get; } = id;
    public string Label { get; } = label;
    [ObservableProperty] private bool isSelected;
}

public sealed record PlanningStatusChoice(PlanningItemStatus Value, string Label);
