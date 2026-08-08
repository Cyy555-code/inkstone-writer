using System.Windows;
using System.Windows.Controls;
using Inkstone.Core.Models;

namespace Inkstone.Desktop;

public partial class OutlineItemWindow : Window
{
    private readonly string _itemId;

    public OutlineItemWindow(OutlineBeat? item = null) : this([], item)
    {
    }

    public OutlineItemWindow(IReadOnlyList<Chapter> chapters, OutlineBeat? item = null)
    {
        InitializeComponent();
        _itemId = item?.Id ?? Guid.NewGuid().ToString("N");
        ChapterCombo.ItemsSource = new[] { new ChapterChoice(string.Empty, "不关联章节") }
            .Concat(chapters.Select(chapter => new ChapterChoice(chapter.Id, chapter.Title)))
            .ToList();
        ChapterCombo.SelectedIndex = 0;
        if (item is null) return;
        DialogTitle.Text = "编辑情节点";
        StageCombo.SelectedIndex = (int)item.Stage;
        StatusCombo.SelectedIndex = (int)item.Status;
        ChapterCombo.SelectedValue = item.ChapterId;
        if (ChapterCombo.SelectedIndex < 0) ChapterCombo.SelectedIndex = 0;
        TitleBox.Text = item.Title;
        DescriptionBox.Text = item.Description;
    }

    public OutlineBeat? Result { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        var description = DescriptionBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(description))
        {
            MessageBox.Show(this, "请填写情节点标题和说明。", "砚台", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var stageText = (StageCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        _ = Enum.TryParse(stageText, out OutlineStage stage);
        var statusText = (StatusCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        _ = Enum.TryParse(statusText, out OutlineBeatStatus status);
        Result = new OutlineBeat(_itemId, stage, title, description)
        {
            ChapterId = ChapterCombo.SelectedValue?.ToString() ?? string.Empty,
            Status = status,
        };
        DialogResult = true;
    }

    private sealed record ChapterChoice(string Id, string Label);
}
