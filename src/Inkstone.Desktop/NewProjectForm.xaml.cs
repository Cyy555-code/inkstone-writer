using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Inkstone.Core.Models;

namespace Inkstone.Desktop;

public partial class NewProjectForm : UserControl
{
    private bool _isUpdatingType;

    public NewProjectForm()
    {
        InitializeComponent();
        foreach (var choice in TypeChoices)
            choice.Checked += WorkTypeChoice_Checked;
        UpdateTypeLabels();
        UpdatePlaceholders();
    }

    public event EventHandler<ProjectDocument>? ProjectCreated;
    public event EventHandler? Cancelled;

    private IEnumerable<RadioButton> TypeChoices =>
        [NovelTypeChoice, ScreenplayTypeChoice, StagePlayTypeChoice, ShortStoryTypeChoice, EssayTypeChoice];

    private WorkType SelectedWorkType => TypeChoices.FirstOrDefault(choice => choice.IsChecked == true)?.Tag is { } tag
        && Enum.TryParse<WorkType>(tag.ToString(), out var parsedType)
            ? parsedType
            : WorkType.Novel;

    public void Prepare(WorkType initialWorkType)
    {
        _isUpdatingType = true;
        var initialChoice = TypeChoices.FirstOrDefault(choice =>
            Enum.TryParse<WorkType>(choice.Tag?.ToString(), out var type) && type == initialWorkType)
            ?? NovelTypeChoice;
        initialChoice.IsChecked = true;
        _isUpdatingType = false;
        TitleBox.Clear();
        PremiseBox.Clear();
        ValidationText.Text = string.Empty;
        UpdateTypeLabels();
        UpdatePlaceholders();
        Dispatcher.BeginInvoke(() =>
        {
            TitleBox.Focus();
            Keyboard.Focus(TitleBox);
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void WorkTypeChoice_Checked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingType) return;
        UpdateTypeLabels();
    }

    private void UpdateTypeLabels()
    {
        if (HeadingText is null) return;
        var workType = SelectedWorkType;
        var descriptor = WorkTypeCatalog.Get(workType);
        _isUpdatingType = true;
        HeadingText.Text = descriptor.Label;
        DescriptionText.Text = descriptor.Description;
        TitleLabel.Text = workType == WorkType.Novel ? "小说名称" : "作品名称";
        PremiseLabel.Text = descriptor.PremiseLabel + "（可选）";
        TitlePlaceholderText.Text = workType switch
        {
            WorkType.Screenplay => "例：雾港来信 · 第 1 集",
            WorkType.StagePlay => "例：雾港来信 · 舞台剧",
            WorkType.ShortStory => "例：雾港来信",
            WorkType.Essay => "例：关于雾港的三种记忆",
            _ => "例：雾港来信",
        };
        PremisePlaceholderText.Text = workType switch
        {
            WorkType.Screenplay => "一句话写下主角、目标和冲突……",
            WorkType.StagePlay => "先记下戏剧冲突、人物关系或舞台想象……",
            WorkType.Essay => "写下想讨论的主题、问题或核心观点……",
            _ => "用几句话记下这部作品的核心想法……",
        };
        PremiseTipText.Text = workType is WorkType.Screenplay or WorkType.StagePlay
            ? "可稍后补充 Logline 和场次资料"
            : "可稍后补充简介和创作资料";
        StructureBadgeText.Text = $"{descriptor.ContainerLabel} · {descriptor.UnitLabelPlural}";
        StructureSummaryText.Text = workType switch
        {
            WorkType.Screenplay => "创建后按“幕 → 场次”组织剧本，并可使用场景标题、人物名、对白和转场格式。",
            WorkType.StagePlay => "创建后按“幕 → 场次”组织，可整理戏剧冲突、人物对白与舞台 / 广播场次。",
            WorkType.ShortStory => "使用轻量篇章结构，适合短篇、微型小说及单篇叙事。",
            WorkType.Essay => "使用简洁文章结构，可组织随笔、评论、研究和非虚构内容。",
            _ => "创建后按“分卷 → 章节”组织，适合长篇与持续连载创作。",
        };
        CreateButton.Content = $"创建{descriptor.Label}";
        _isUpdatingType = false;
    }

    private void TitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TitleBox is null) return;
        TitleCounterText.Text = $"{TitleBox.Text.Length} / 60";
        CreateButton.IsEnabled = !string.IsNullOrWhiteSpace(TitleBox.Text);
        if (string.IsNullOrWhiteSpace(TitleBox.Text)) ValidationText.Text = string.Empty;
        UpdatePlaceholders();
    }

    private void PremiseBox_TextChanged(object sender, TextChangedEventArgs e) => UpdatePlaceholders();

    private void UpdatePlaceholders()
    {
        if (TitlePlaceholderText is not null) TitlePlaceholderText.Visibility = string.IsNullOrEmpty(TitleBox?.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (PremisePlaceholderText is not null) PremisePlaceholderText.Visibility = string.IsNullOrEmpty(PremiseBox?.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Cancelled?.Invoke(this, EventArgs.Empty);

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            ValidationText.Text = "先给作品起个名字。";
            TitleBox.Focus();
            return;
        }

        ProjectCreated?.Invoke(this, ProjectDocument.CreateBlank(title, PremiseBox.Text.Trim(), SelectedWorkType));
    }
}
