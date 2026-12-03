using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Inkstone.Core.Models;

namespace Inkstone.Desktop;

public partial class NewProjectWindow : Window
{
    private bool _isUpdatingType;

    public NewProjectWindow(WorkType initialWorkType = WorkType.Novel)
    {
        InitializeComponent();
        var initialChoice = TypeChoices.FirstOrDefault(choice =>
            Enum.TryParse<WorkType>(choice.Tag?.ToString(), out var type) && type == initialWorkType)
            ?? NovelTypeChoice;
        initialChoice.IsChecked = true;
        foreach (var choice in TypeChoices)
            choice.Checked += WorkTypeChoice_Checked;
        SizeChanged += Window_SizeChanged;
        Loaded += (_, _) =>
        {
            TitleBox.Focus();
            Keyboard.Focus(TitleBox);
            UpdateCompactLayout();
        };
        UpdateTypeLabels();
        UpdatePlaceholders();
    }

    public ProjectDocument? Result { get; private set; }

    private IEnumerable<RadioButton> TypeChoices =>
    [NovelTypeChoice, ScreenplayTypeChoice, StagePlayTypeChoice, ShortStoryTypeChoice, EssayTypeChoice];

    private WorkType SelectedWorkType => TypeChoices.FirstOrDefault(choice => choice.IsChecked == true)?.Tag is { } tag
        && Enum.TryParse<WorkType>(tag.ToString(), out var parsedType)
            ? parsedType
            : WorkType.Novel;

    private void WorkTypeChoice_Checked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingType) return;
        UpdateTypeLabels();
    }

    private void UpdateTypeLabels()
    {
        var workType = SelectedWorkType;
        var descriptor = WorkTypeCatalog.Get(workType);
        _isUpdatingType = true;
        DialogHeadingText.Text = descriptor.Label;
        DialogDescriptionText.Text = descriptor.Description;
        TitleLabel.Text = workType == WorkType.Novel ? "小说名称" : "作品名称";
        PremiseLabel.Text = workType switch
        {
            WorkType.Screenplay => "故事梗概 / Logline（可选）",
            WorkType.StagePlay => "戏剧梗概（可选）",
            WorkType.Essay => "主题 / 核心观点（可选）",
            _ => "故事核心（可选）",
        };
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
        TitleBox.ToolTip = workType == WorkType.Novel ? "给小说取一个工作名称，可稍后修改。" : "给作品取一个工作名称，可稍后修改。";
        PremiseBox.ToolTip = workType switch
        {
            WorkType.Screenplay => "可记下主角、目标、冲突或 Logline。",
            WorkType.StagePlay => "可简要描述戏剧冲突和主要人物。",
            WorkType.Essay => "可写下文章主题或希望回答的核心问题。",
            _ => "把作品的核心想法先记下来，之后可以再补充。",
        };
        CreateButton.Content = $"创建{descriptor.Label}";
        _isUpdatingType = false;
    }

    private void TitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TitleBox is null) return;
        TitleCounterText.Text = $"{TitleBox.Text.Length} / 60";
        CreateButton.IsEnabled = !string.IsNullOrWhiteSpace(TitleBox.Text);
        if (string.IsNullOrWhiteSpace(TitleBox.Text))
            ValidationText.Text = string.Empty;
        UpdatePlaceholders();
    }

    private void PremiseBox_TextChanged(object sender, TextChangedEventArgs e) => UpdatePlaceholders();

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateCompactLayout();

    private void UpdateCompactLayout()
    {
        if (!IsLoaded) return;
        var isCompact = ActualHeight <= 600;
        foreach (var choice in TypeChoices)
        {
            choice.Height = isCompact ? 56 : 64;
            choice.Margin = isCompact ? new Thickness(0, 0, 0, 3) : new Thickness(0, 0, 0, 5);
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject;
             element is not null;
             element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is ButtonBase) return;
        }

        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void UpdatePlaceholders()
    {
        if (TitlePlaceholderText is not null) TitlePlaceholderText.Visibility = string.IsNullOrEmpty(TitleBox?.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (PremisePlaceholderText is not null) PremisePlaceholderText.Visibility = string.IsNullOrEmpty(PremiseBox?.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            ValidationText.Text = "先给作品起个名字。";
            TitleBox.Focus();
            return;
        }

        Result = ProjectDocument.CreateBlank(title, PremiseBox.Text.Trim(), SelectedWorkType);
        DialogResult = true;
    }
}
