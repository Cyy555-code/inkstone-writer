using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class ManuscriptImportWindow : Window
{
    private readonly ManuscriptImportResult _import;
    private readonly ObservableCollection<ImportChapterItem> _items = [];
    private bool _isLoaded;

    public ManuscriptImportWindow(ManuscriptImportResult import)
    {
        _import = import ?? throw new ArgumentNullException(nameof(import));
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
            : new[] { "已识别结构，导入前可取消不需要的章节。" };
        foreach (var item in import.Project.Chapters.Select(chapter =>
        {
            var volume = import.Project.Volumes.FirstOrDefault(item => item.Id == chapter.VolumeId);
            return new ImportChapterItem(chapter, volume?.Title ?? "未命名分卷");
        })) _items.Add(item);
    }

    public ProjectDocument? Result { get; private set; }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        UpdateSummary();
        ImportContentGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        if (ImportContentGrid.RenderTransform is System.Windows.Media.TranslateTransform translate)
            translate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220)));
    }

    private void ImportTitleBox_TextChanged(object sender, TextChangedEventArgs e)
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

    private void UpdateSummary()
    {
        var selected = _items.Count(item => item.IsSelected);
        var words = _items.Where(item => item.IsSelected).Sum(item => item.WordCount);
        ImportSummaryText.Text = $"{selected}/{_items.Count} 章  ·  {words:N0} 字";
        ImportPreviewHintText.Text = selected == _items.Count
            ? "已全选，取消勾选即可排除不需要的章节。"
            : $"将导入 {selected} 章，未勾选章节不会加入新作品。";
        ImportToggleAllButton.Content = _items.Any(item => !item.IsSelected) ? "全选" : "取消全选";
        ConfirmImportButton.IsEnabled = selected > 0 && !string.IsNullOrWhiteSpace(ImportTitleBox.Text);
    }

    private void ConfirmImport_Click(object sender, RoutedEventArgs e)
    {
        var selectedIds = _items.Where(item => item.IsSelected).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        if (selectedIds.Count == 0)
        {
            ImportStatusText.Text = "请至少保留一个章节。";
            return;
        }
        if (string.IsNullOrWhiteSpace(ImportTitleBox.Text))
        {
            ImportStatusText.Text = "请填写作品名称。";
            ImportTitleBox.Focus();
            return;
        }

        var project = _import.Project;
        project.Title = ImportTitleBox.Text.Trim();
        project.Chapters = project.Chapters.Where(chapter => selectedIds.Contains(chapter.Id)).ToList();
        var usedVolumeIds = project.Chapters.Select(chapter => chapter.VolumeId).ToHashSet(StringComparer.Ordinal);
        project.Volumes = project.Volumes.Where(volume => usedVolumeIds.Contains(volume.Id)).ToList();
        project.ActiveChapterId = project.Chapters[0].Id;
        project.ActiveVolumeId = project.Chapters[0].VolumeId;
        Result = project;
        DialogResult = true;
    }
}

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
