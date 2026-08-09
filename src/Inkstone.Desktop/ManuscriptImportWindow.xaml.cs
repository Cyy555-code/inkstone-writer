using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class ManuscriptImportWindow : Window
{
    private readonly ManuscriptImportResult _import;
    private readonly ProjectDocument _currentProject;
    private readonly ObservableCollection<ImportChapterItem> _items = [];
    private bool _isLoaded;

    public ManuscriptImportWindow(ManuscriptImportResult import, ProjectDocument currentProject)
    {
        _import = import ?? throw new ArgumentNullException(nameof(import));
        _currentProject = currentProject ?? throw new ArgumentNullException(nameof(currentProject));
        InitializeComponent();
        ImportChapterList.ItemsSource = _items;
        ImportTitleBox.Text = import.Project.Title;
        ImportSourceText.Text = string.IsNullOrWhiteSpace(import.SourcePath)
            ? "文本内容"
            : Path.GetFileName(import.SourcePath);
        ImportFormatText.Text = $"{import.FormatLabel}  ·  {import.SourceCharacterCount:N0} 字符";
        ImportEncodingText.Text = import.EncodingLabel;
        ImportWarningsList.ItemsSource = import.Warnings.Count > 0
            ? import.Warnings
            : new[] { "已识别稿件结构，可取消不需要的章节。" };
        CurrentProjectTargetText.Text = $"目标小说：《{currentProject.Title}》";
        var activeVolume = currentProject.Volumes.FirstOrDefault(volume => volume.Id == currentProject.ActiveChapter.VolumeId);
        CurrentChapterTargetText.Text = $"目标章节：{activeVolume?.Title ?? "未分卷"} / {currentProject.ActiveChapter.Title}";
        TargetVolumeCombo.ItemsSource = currentProject.Volumes
            .Select(volume => new ImportVolumeOption(volume.Id, $"{volume.Title}  ·  {currentProject.Chapters.Count(chapter => chapter.VolumeId == volume.Id)} 章"))
            .ToList();
        TargetVolumeCombo.SelectedValuePath = nameof(ImportVolumeOption.Id);
        TargetVolumeCombo.SelectedValue = currentProject.ActiveChapter.VolumeId;

        foreach (var item in import.Project.Chapters.Select(chapter =>
        {
            var volume = import.Project.Volumes.FirstOrDefault(volume => volume.Id == chapter.VolumeId);
            return new ImportChapterItem(chapter, volume?.Title ?? "未命名分卷");
        })) _items.Add(item);
    }

    public ManuscriptImportPlan? Result { get; private set; }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        RefreshDestinationPanels(animate: false);
        UpdateSummary();
        ImportContentGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        if (ImportContentGrid.RenderTransform is TranslateTransform translate)
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
    }

    private void ImportTitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoaded) UpdateSummary();
    }

    private void Destination_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded) return;
        RefreshDestinationPanels(animate: true);
        UpdateSummary();
    }

    private void ImportOption_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded) return;
        TargetVolumeCombo.IsEnabled = SelectedVolumeRadio.IsChecked == true;
        UpdateSummary();
    }

    private void TargetVolumeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoaded) UpdateSummary();
    }

    private void ChapterSelection_Click(object sender, RoutedEventArgs e) => UpdateSummary();

    private void ToggleAll_Click(object sender, RoutedEventArgs e)
    {
        var shouldSelect = _items.Any(item => !item.IsSelected);
        foreach (var item in _items) item.IsSelected = shouldSelect;
        UpdateSummary();
    }

    private void RefreshDestinationPanels(bool animate)
    {
        ShowOptionsPanel(CurrentProjectOptionsPanel, CurrentProjectRadio.IsChecked == true, animate);
        ShowOptionsPanel(CurrentChapterOptionsPanel, CurrentChapterRadio.IsChecked == true, animate);
        ShowOptionsPanel(NewProjectOptionsPanel, NewProjectRadio.IsChecked == true, animate);
        TargetVolumeCombo.IsEnabled = CurrentProjectRadio.IsChecked == true && SelectedVolumeRadio.IsChecked == true;
    }

    private static void ShowOptionsPanel(FrameworkElement panel, bool visible, bool animate)
    {
        if (!visible)
        {
            panel.BeginAnimation(OpacityProperty, null);
            panel.Visibility = Visibility.Collapsed;
            return;
        }

        panel.Visibility = Visibility.Visible;
        if (!animate || !SystemParameters.ClientAreaAnimation)
        {
            panel.Opacity = 1;
            return;
        }
        panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
    }

    private void UpdateSummary()
    {
        var selected = _items.Count(item => item.IsSelected);
        var words = _items.Where(item => item.IsSelected).Sum(item => item.WordCount);
        var destination = SelectedDestination();
        ImportSummaryText.Text = $"{selected}/{_items.Count} 章  ·  {words:N0} 字";
        ImportToggleAllButton.Content = _items.Any(item => !item.IsSelected) ? "全选" : "取消全选";

        switch (destination)
        {
            case ManuscriptImportDestination.NewProject:
                ImportHeaderHintText.Text = "所选章节会作为独立小说加入书库，当前小说不会改变。";
                ImportPreviewHintText.Text = selected == _items.Count
                    ? "已全选，导入后会保留稿件中的分卷结构。"
                    : $"将用所选 {selected} 章创建新小说。";
                ImportReadyText.Text = "新小说会获得独立的章节和分卷，不与当前作品混用。";
                ConfirmImportButton.Content = "导入为新小说";
                break;
            case ManuscriptImportDestination.CurrentChapter:
                ImportHeaderHintText.Text = "所选正文会写入当前章节，覆盖模式需要再次确认。";
                ImportPreviewHintText.Text = ReplaceChapterRadio.IsChecked == true
                    ? $"将用所选 {selected} 章的正文覆盖当前章节。"
                    : $"将把所选 {selected} 章的正文追加到当前章节末尾。";
                ImportReadyText.Text = ReplaceChapterRadio.IsChecked == true
                    ? "覆盖前会再次确认，并自动创建安全版本。"
                    : "追加内容会用两个换行与现有正文分隔。";
                ConfirmImportButton.Content = ReplaceChapterRadio.IsChecked == true ? "覆盖当前正文" : "追加到当前章节";
                break;
            default:
                ImportHeaderHintText.Text = "所选章节会加入当前小说，原有章节和规划内容保持不变。";
                ImportPreviewHintText.Text = selected == _items.Count
                    ? "已全选，可保留源分卷或统一加入指定分卷。"
                    : $"将把所选 {selected} 章加入当前小说。";
                ImportReadyText.Text = PreserveVolumesRadio.IsChecked == true
                    ? "稿件分卷会保留；与当前小说同名的分卷会自动合并。"
                    : "所选章节会按原顺序加入指定分卷。";
                ConfirmImportButton.Content = "加入当前小说";
                break;
        }

        var titleValid = destination != ManuscriptImportDestination.NewProject
                         || !string.IsNullOrWhiteSpace(ImportTitleBox.Text);
        var volumeValid = destination != ManuscriptImportDestination.CurrentProject
                          || SelectedVolumeRadio.IsChecked != true
                          || TargetVolumeCombo.SelectedItem is ImportVolumeOption;
        ConfirmImportButton.IsEnabled = selected > 0 && titleValid && volumeValid;
    }

    private void ConfirmImport_Click(object sender, RoutedEventArgs e)
    {
        var selectedIds = _items.Where(item => item.IsSelected).Select(item => item.Id).ToList();
        if (selectedIds.Count == 0)
        {
            ImportStatusText.Text = "请至少选择一个章节。";
            return;
        }

        var destination = SelectedDestination();
        if (destination == ManuscriptImportDestination.NewProject && string.IsNullOrWhiteSpace(ImportTitleBox.Text))
        {
            ImportStatusText.Text = "请填写作品名称。";
            ImportTitleBox.Focus();
            return;
        }

        var targetVolumeId = (TargetVolumeCombo.SelectedItem as ImportVolumeOption)?.Id ?? string.Empty;
        if (destination == ManuscriptImportDestination.CurrentProject
            && SelectedVolumeRadio.IsChecked == true
            && targetVolumeId.Length == 0)
        {
            ImportStatusText.Text = "请选择目标分卷。";
            TargetVolumeCombo.Focus();
            return;
        }

        Result = new ManuscriptImportPlan
        {
            Destination = destination,
            VolumePlacement = SelectedVolumeRadio.IsChecked == true
                ? ManuscriptVolumePlacement.SelectedVolume
                : ManuscriptVolumePlacement.PreserveSourceVolumes,
            ChapterWriteMode = ReplaceChapterRadio.IsChecked == true
                ? ManuscriptChapterWriteMode.Replace
                : ManuscriptChapterWriteMode.Append,
            ProjectTitle = ImportTitleBox.Text.Trim(),
            TargetVolumeId = targetVolumeId,
            TargetChapterId = _currentProject.ActiveChapter.Id,
            SelectedChapterIds = selectedIds,
        };
        DialogResult = true;
    }

    private ManuscriptImportDestination SelectedDestination() =>
        NewProjectRadio.IsChecked == true
            ? ManuscriptImportDestination.NewProject
            : CurrentChapterRadio.IsChecked == true
                ? ManuscriptImportDestination.CurrentChapter
                : ManuscriptImportDestination.CurrentProject;
}

public sealed record ImportVolumeOption(string Id, string DisplayText);

public sealed class ImportChapterItem : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public ImportChapterItem(Chapter chapter, string volumeTitle)
    {
        Id = chapter.Id;
        DisplayTitle = chapter.Title;
        VolumeTitle = volumeTitle;
        WordCount = ProofreadingService.CountWords(chapter.Content);
    }

    public string Id { get; }
    public string DisplayTitle { get; }
    public string VolumeTitle { get; }
    public int WordCount { get; }
    public string WordCountText => $"{WordCount:N0} 字";
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
