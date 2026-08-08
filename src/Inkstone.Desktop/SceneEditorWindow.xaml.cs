using System.Windows;
using System.Windows.Controls;
using Inkstone.Core.Models;

namespace Inkstone.Desktop;

public partial class SceneEditorWindow : Window
{
    private readonly ProjectDocument _project;
    private readonly Chapter _sourceChapter;
    private readonly Scene? _source;

    public SceneEditorWindow(ProjectDocument project, Chapter sourceChapter, Scene? source = null, bool createContinuation = false)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _sourceChapter = sourceChapter ?? throw new ArgumentNullException(nameof(sourceChapter));
        _source = createContinuation ? null : source;
        InitializeComponent();
        SceneWindowTitleText.Text = createContinuation ? "拆分场景" : source is null ? "新建场景" : "编辑场景";
        SceneChapterCombo.ItemsSource = project.Chapters.Select(chapter => new SceneChapterListItem(chapter)).ToList();
        SceneChapterCombo.SelectedValue = sourceChapter.Id;
        if (source is not null)
        {
            DeleteSceneButton.Visibility = createContinuation ? Visibility.Collapsed : Visibility.Visible;
            SceneTitleBox.Text = createContinuation ? source.Title + "（续）" : source.Title;
            ScenePovBox.Text = source.PovCharacter;
            SceneLocationBox.Text = source.Location;
            SceneTimeBox.Text = source.StoryTime;
            SceneGoalBox.Text = createContinuation ? source.Outcome : source.Goal;
            SceneConflictBox.Text = createContinuation ? string.Empty : source.Conflict;
            SceneOutcomeBox.Text = createContinuation ? string.Empty : source.Outcome;
            SceneNotesBox.Text = createContinuation ? string.Empty : source.Notes;
            SelectStatus(source.Status);
            SceneChapterCombo.SelectedValue = project.Chapters.FirstOrDefault(chapter => chapter.Scenes.Any(item => item.Id == source.Id))?.Id ?? sourceChapter.Id;
        }
    }

    public Scene? Result { get; private set; }
    public string ResultChapterId { get; private set; } = string.Empty;
    public bool DeleteRequested { get; private set; }

    private void SelectStatus(SceneStatus status)
    {
        SceneStatusCombo.SelectedItem = SceneStatusCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag?.ToString(), status.ToString(), StringComparison.Ordinal));
        SceneStatusCombo.SelectedIndex = Math.Max(0, SceneStatusCombo.SelectedIndex);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var title = SceneTitleBox.Text.Trim();
        if (title.Length == 0)
        {
            SceneStatusText.Text = "请填写场景标题。";
            SceneTitleBox.Focus();
            return;
        }
        if (SceneChapterCombo.SelectedValue is not string chapterId || chapterId.Length == 0)
        {
            SceneStatusText.Text = "请选择所属章节。";
            return;
        }

        var status = Enum.TryParse<SceneStatus>((SceneStatusCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var parsed)
            ? parsed
            : SceneStatus.Planned;
        Result = new Scene
        {
            Id = _source?.Id ?? Guid.NewGuid().ToString("N"),
            Title = title,
            PovCharacter = ScenePovBox.Text.Trim(),
            Location = SceneLocationBox.Text.Trim(),
            StoryTime = SceneTimeBox.Text.Trim(),
            Goal = SceneGoalBox.Text.Trim(),
            Conflict = SceneConflictBox.Text.Trim(),
            Outcome = SceneOutcomeBox.Text.Trim(),
            Notes = SceneNotesBox.Text.Trim(),
            Status = status,
        };
        ResultChapterId = chapterId;
        DialogResult = true;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_source is null) return;
        if (MessageBox.Show(this, $"确定删除场景“{_source.Title}”吗？", "删除场景", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        DeleteRequested = true;
        DialogResult = true;
    }
}

public sealed class SceneChapterListItem
{
    public SceneChapterListItem(Chapter chapter)
    {
        Id = chapter.Id;
        DisplayText = chapter.Title;
    }

    public string Id { get; }
    public string DisplayText { get; }
    public override string ToString() => DisplayText;
}
