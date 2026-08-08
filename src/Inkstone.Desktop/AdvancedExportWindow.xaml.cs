using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class AdvancedExportWindow : Window
{
    private readonly ProjectDocument _project;
    private readonly ObservableCollection<ExportSelectionItem> _selection = [];
    private bool _isLoaded;

    public AdvancedExportWindow(ProjectDocument project)
    {
        InitializeComponent();
        _project = project;
        CopyrightTextBox.Text = $"版权所有 © {DateTime.Now.Year} {(string.IsNullOrWhiteSpace(project.Profile.Author) ? project.Title : project.Profile.Author)}";
        SelectionList.ItemsSource = _selection;
        _isLoaded = true;
        RefreshSelection();
        RefreshSummary();
    }

    public AdvancedExportOptions? Result { get; private set; }

    private void Scope_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded) return;
        RefreshSelection();
        RefreshSummary();
    }

    private void Option_Changed(object sender, RoutedEventArgs e) { if (_isLoaded) RefreshSummary(); }
    private void Option_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded) return;
        RefreshPublishingOptions();
        RefreshSummary();
    }
    private void CopyrightTextBox_TextChanged(object sender, TextChangedEventArgs e) { if (_isLoaded) RefreshSummary(); }
    private void SelectionItem_Click(object sender, RoutedEventArgs e) => RefreshSummary();

    private void RefreshSelection()
    {
        _selection.Clear();
        var scope = SelectedScope();
        if (scope == AdvancedExportScope.SelectedVolumes)
        {
            foreach (var volume in _project.Volumes)
                _selection.Add(new ExportSelectionItem(volume.Id, volume.Title, true));
            SelectionTitleText.Text = "选择分卷";
            SelectionHintText.Text = "仅导出勾选分卷中的章节";
        }
        else
        {
            foreach (var chapter in _project.Chapters)
            {
                var volume = _project.Volumes.FirstOrDefault(item => item.Id == chapter.VolumeId);
                _selection.Add(new ExportSelectionItem(chapter.Id, $"{volume?.Title} · {chapter.Title}", true));
            }
            SelectionTitleText.Text = scope == AdvancedExportScope.EntireBook ? "稿件预览" : "选择章节";
            SelectionHintText.Text = scope == AdvancedExportScope.EntireBook ? "整本小说将按当前章节顺序导出" : "仅导出勾选章节";
        }
        SelectionList.IsEnabled = scope != AdvancedExportScope.EntireBook;
        ToggleAllButton.Visibility = scope == AdvancedExportScope.EntireBook ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ToggleAll_Click(object sender, RoutedEventArgs e)
    {
        var select = _selection.Any(item => !item.IsSelected);
        foreach (var item in _selection) item.IsSelected = select;
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        if (!_isLoaded) return;
        var options = BuildOptions();
        var chapters = AdvancedExportService.SelectChapters(_project, options);
        ExportSummaryText.Text = $"{chapters.Count} 章 · {chapters.Sum(chapter => ProofreadingService.CountWords(chapter.Content)):N0} 字";
        ToggleAllButton.Content = _selection.Any(item => !item.IsSelected) ? "全选" : "取消全选";
        RefreshPublishingOptions();
    }

    private void RefreshPublishingOptions()
    {
        if (!_isLoaded) return;
        var isPdf = Enum.TryParse<AdvancedExportFormat>((FormatCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var format)
            && format == AdvancedExportFormat.Pdf;
        PublishingOptionsPanel.Visibility = isPdf ? Visibility.Visible : Visibility.Collapsed;
        ContinueButton.Content = isPdf ? "打开出版预览" : "选择保存位置";
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        var options = BuildOptions();
        if (AdvancedExportService.SelectChapters(_project, options).Count == 0)
        {
            StatusText.Text = "当前范围没有可导出的章节，请调整选择或包含空白章节。";
            return;
        }
        Result = options;
        DialogResult = true;
    }

    private AdvancedExportOptions BuildOptions()
    {
        var scope = SelectedScope();
        return new AdvancedExportOptions
        {
            Format = Enum.TryParse<AdvancedExportFormat>((FormatCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var format) ? format : AdvancedExportFormat.Docx,
            Scope = scope,
            VolumeIds = scope == AdvancedExportScope.SelectedVolumes ? _selection.Where(item => item.IsSelected).Select(item => item.Id).ToList() : [],
            ChapterIds = scope == AdvancedExportScope.SelectedChapters ? _selection.Where(item => item.IsSelected).Select(item => item.Id).ToList() : [],
            IncludeTitle = IncludeTitleCheckBox.IsChecked == true,
            IncludePremise = IncludePremiseCheckBox.IsChecked == true,
            IncludeChapterNotes = IncludeNotesCheckBox.IsChecked == true,
            IncludeOutline = IncludeOutlineCheckBox.IsChecked == true,
            IncludeCreativePlan = IncludePlanningCheckBox.IsChecked == true,
            IncludeEmptyChapters = IncludeEmptyCheckBox.IsChecked == true,
            IncludeTitlePage = IncludeTitlePageCheckBox.IsChecked == true,
            IncludeCopyrightPage = IncludeCopyrightCheckBox.IsChecked == true,
            IncludeChapterTitleImages = IncludeChapterImagesCheckBox.IsChecked == true,
            CopyrightText = CopyrightTextBox.Text.Trim(),
        };
    }

    private AdvancedExportScope SelectedScope() =>
        Enum.TryParse<AdvancedExportScope>((ScopeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var scope)
            ? scope
            : AdvancedExportScope.EntireBook;
}

public sealed class ExportSelectionItem : INotifyPropertyChanged
{
    private bool _isSelected;
    public ExportSelectionItem(string id, string title, bool isSelected) { Id = id; Title = title; _isSelected = isSelected; }
    public string Id { get; }
    public string Title { get; }
    public bool IsSelected { get => _isSelected; set { if (_isSelected == value) return; _isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
