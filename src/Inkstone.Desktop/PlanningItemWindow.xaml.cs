using System.Windows;
using System.Windows.Controls;
using Inkstone.Core.Models;

namespace Inkstone.Desktop;

public enum PlanningEditorMode { Timeline, Foreshadowing, CharacterArc }

public partial class PlanningItemWindow : Window
{
    private readonly PlanningEditorMode _mode;
    private readonly object? _source;

    public PlanningItemWindow(PlanningEditorMode mode, ProjectDocument project, object? source = null)
    {
        InitializeComponent();
        _mode = mode;
        _source = source;
        var chapterOptions = new[] { new Chapter { Id = string.Empty, Title = "不关联章节" } }.Concat(project.Chapters).ToList();
        TimelineChapterCombo.ItemsSource = chapterOptions;
        SetupChapterCombo.ItemsSource = chapterOptions;
        PayoffChapterCombo.ItemsSource = chapterOptions;
        ConfigureMode();
        LoadSource();
    }

    public TimelineEvent? TimelineResult { get; private set; }
    public ForeshadowingItem? ForeshadowingResult { get; private set; }
    public CharacterArc? CharacterArcResult { get; private set; }

    private void ConfigureMode()
    {
        TimelinePanel.Visibility = _mode == PlanningEditorMode.Timeline ? Visibility.Visible : Visibility.Collapsed;
        ForeshadowingPanel.Visibility = _mode == PlanningEditorMode.Foreshadowing ? Visibility.Visible : Visibility.Collapsed;
        CharacterArcPanel.Visibility = _mode == PlanningEditorMode.CharacterArc ? Visibility.Visible : Visibility.Collapsed;
        (HeadingText.Text, SubtitleText.Text, TitleLabel.Text) = _mode switch
        {
            PlanningEditorMode.Foreshadowing => (_source is null ? "新建伏笔" : "编辑伏笔", "记录埋设内容、预期回收方式和对应章节。", "伏笔名称"),
            PlanningEditorMode.CharacterArc => (_source is null ? "新建角色弧" : "编辑角色弧", "描述人物从起点、转折到终点的核心变化。", "角色名称"),
            _ => (_source is null ? "新建时间线事件" : "编辑时间线事件", "固定故事内部时间与事件先后关系。", "事件标题"),
        };
    }

    private void LoadSource()
    {
        switch (_source)
        {
            case TimelineEvent item:
                TitleBox.Text = item.Title; TimelineTimeBox.Text = item.TimeLabel; TimelineDescriptionBox.Text = item.Description; TimelineChapterCombo.SelectedValue = item.ChapterId; SetStatus(item.Status); break;
            case ForeshadowingItem item:
                TitleBox.Text = item.Title; ForeshadowingPurposeBox.Text = item.Purpose; ForeshadowingSetupBox.Text = item.Setup; ForeshadowingClueBox.Text = item.ReaderClue; ForeshadowingPayoffBox.Text = item.Payoff; ForeshadowingNotesBox.Text = item.Notes; SetupChapterCombo.SelectedValue = item.SetupChapterId; PayoffChapterCombo.SelectedValue = item.PayoffChapterId; SetStatus(item.Status); break;
            case CharacterArc item:
                TitleBox.Text = item.CharacterName; ArcStartBox.Text = item.StartState; ArcTurningBox.Text = item.TurningPoint; ArcEndBox.Text = item.EndState; SetStatus(item.Status); break;
            default:
                TimelineChapterCombo.SelectedIndex = 0; SetupChapterCombo.SelectedIndex = 0; PayoffChapterCombo.SelectedIndex = 0; break;
        }
    }

    private void SetStatus(PlanningItemStatus status) => StatusCombo.SelectedIndex = status switch { PlanningItemStatus.InProgress => 1, PlanningItemStatus.Completed => 2, _ => 0 };
    private PlanningItemStatus SelectedStatus() => Enum.TryParse<PlanningItemStatus>((StatusCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var value) ? value : PlanningItemStatus.Planned;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        if (title.Length == 0) { StatusText.Text = _mode == PlanningEditorMode.CharacterArc ? "请填写角色名称。" : "请填写标题。"; TitleBox.Focus(); return; }
        if (_mode == PlanningEditorMode.Timeline)
        {
            TimelineResult = new TimelineEvent { Id = (_source as TimelineEvent)?.Id ?? Guid.NewGuid().ToString("N"), Title = title, TimeLabel = TimelineTimeBox.Text.Trim(), Description = TimelineDescriptionBox.Text.Trim(), ChapterId = TimelineChapterCombo.SelectedValue?.ToString() ?? string.Empty, SortOrder = (_source as TimelineEvent)?.SortOrder ?? 0, Status = SelectedStatus() };
        }
        else if (_mode == PlanningEditorMode.Foreshadowing)
        {
            ForeshadowingResult = new ForeshadowingItem { Id = (_source as ForeshadowingItem)?.Id ?? Guid.NewGuid().ToString("N"), Title = title, Purpose = ForeshadowingPurposeBox.Text.Trim(), Setup = ForeshadowingSetupBox.Text.Trim(), ReaderClue = ForeshadowingClueBox.Text.Trim(), Payoff = ForeshadowingPayoffBox.Text.Trim(), Notes = ForeshadowingNotesBox.Text.Trim(), SetupChapterId = SetupChapterCombo.SelectedValue?.ToString() ?? string.Empty, PayoffChapterId = PayoffChapterCombo.SelectedValue?.ToString() ?? string.Empty, Status = SelectedStatus() };
        }
        else
        {
            CharacterArcResult = new CharacterArc { Id = (_source as CharacterArc)?.Id ?? Guid.NewGuid().ToString("N"), CharacterName = title, StartState = ArcStartBox.Text.Trim(), TurningPoint = ArcTurningBox.Text.Trim(), EndState = ArcEndBox.Text.Trim(), RelatedChapterIds = (_source as CharacterArc)?.RelatedChapterIds.ToList() ?? [], Status = SelectedStatus() };
        }
        DialogResult = true;
    }
}
