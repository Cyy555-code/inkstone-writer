using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;

namespace Inkstone.Mobile.ViewModels;

public partial class AdvancedExportViewModel(WorkspaceViewModel workspace) : ObservableObject
{
    public ObservableCollection<ExportSelectionItem> SelectionItems { get; } = [];
    public IReadOnlyList<ExportFormatChoice> FormatChoices { get; } =
    [
        new(AdvancedExportFormat.Markdown, "Markdown 文稿", ".md"),
        new(AdvancedExportFormat.Docx, "Word 文档", ".docx"),
        new(AdvancedExportFormat.Epub, "EPUB 电子书", ".epub"),
    ];
    public IReadOnlyList<ExportScopeChoice> ScopeChoices { get; } =
    [
        new(AdvancedExportScope.EntireBook, "整本小说"),
        new(AdvancedExportScope.SelectedVolumes, "指定分卷"),
        new(AdvancedExportScope.SelectedChapters, "指定章节"),
    ];

    [ObservableProperty] private ExportFormatChoice? selectedFormat;
    [ObservableProperty] private ExportScopeChoice? selectedScope;
    [ObservableProperty] private bool includeTitle = true;
    [ObservableProperty] private bool includePremise;
    [ObservableProperty] private bool includeChapterNotes;
    [ObservableProperty] private bool includeOutline;
    [ObservableProperty] private bool includeCreativePlan;
    [ObservableProperty] private bool includeEmptyChapters;
    [ObservableProperty] private bool isSelectionVisible;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool canExport = true;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private string projectTitle = "当前作品";
    [ObservableProperty] private string selectionTitle = "稿件预览";
    [ObservableProperty] private string selectionSummary = "";

    partial void OnSelectedScopeChanged(ExportScopeChoice? value) => RefreshSelection();
    partial void OnIncludeEmptyChaptersChanged(bool value) => UpdateSelectionSummary();
    partial void OnIsBusyChanged(bool value) => CanExport = !value;

    public async Task InitializeAsync()
    {
        await workspace.InitializeAsync();
        SelectedFormat ??= FormatChoices[0];
        SelectedScope ??= ScopeChoices[0];
        ProjectTitle = ActiveProject().Title;
        RefreshSelection();
    }

    [RelayCommand]
    private void ToggleAll()
    {
        var select = SelectionItems.Any(item => !item.IsSelected);
        foreach (var item in SelectionItems) item.IsSelected = select;
        UpdateSelectionSummary();
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (IsBusy || SelectedFormat is null || SelectedScope is null) return;
        var project = CloneProject(ActiveProject());
        var options = BuildOptions();
        if (AdvancedExportService.SelectChapters(project, options).Count == 0)
        {
            SetStatus("当前范围没有可导出的章节，请调整选择或包含空白章节。", true);
            return;
        }

        IsBusy = true;
        SetStatus("正在生成导出文件…", false);
        try
        {
            var path = Path.Combine(
                FileSystem.CacheDirectory,
                $"{SafeFileName(project.Title)}-{DateTime.Now:yyyyMMdd-HHmmss}{SelectedFormat.Extension}");
            var result = await AdvancedExportService.ExportAsync(project, path, options);
            await Share.Default.RequestAsync(new ShareFileRequest(
                $"分享 {SelectedFormat.Label}",
                new ShareFile(path)));
            SetStatus($"已生成 {result.ChapterCount} 章 · {result.WordCount:N0} 字，请选择保存或分享位置。", false);
        }
        catch (Exception error)
        {
            SetStatus($"导出失败：{error.Message}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RefreshSelection()
    {
        if (workspace.ActiveProject is null || SelectedScope is null) return;
        var project = ActiveProject();
        SelectionItems.Clear();
        IsSelectionVisible = SelectedScope.Value != AdvancedExportScope.EntireBook;
        if (SelectedScope.Value == AdvancedExportScope.SelectedVolumes)
        {
            SelectionTitle = "选择分卷";
            foreach (var volume in project.Volumes)
            {
                var count = project.Chapters.Count(chapter => chapter.VolumeId == volume.Id);
                SelectionItems.Add(new ExportSelectionItem(volume.Id, volume.Title, $"{count} 章", UpdateSelectionSummary));
            }
        }
        else if (SelectedScope.Value == AdvancedExportScope.SelectedChapters)
        {
            SelectionTitle = "选择章节";
            foreach (var chapter in project.Chapters)
            {
                var volume = project.Volumes.FirstOrDefault(item => item.Id == chapter.VolumeId)?.Title ?? "未分卷";
                SelectionItems.Add(new ExportSelectionItem(
                    chapter.Id,
                    chapter.Title,
                    $"{volume} · {ProofreadingService.CountWords(chapter.Content):N0} 字",
                    UpdateSelectionSummary));
            }
        }
        else
        {
            SelectionTitle = "稿件预览";
        }
        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        if (workspace.ActiveProject is null || SelectedScope is null) return;
        var options = BuildOptions();
        var chapters = AdvancedExportService.SelectChapters(ActiveProject(), options);
        SelectionSummary = $"{chapters.Count} 章 · {chapters.Sum(chapter => ProofreadingService.CountWords(chapter.Content)):N0} 字";
    }

    private AdvancedExportOptions BuildOptions() => new()
    {
        Format = SelectedFormat?.Value ?? AdvancedExportFormat.Markdown,
        Scope = SelectedScope?.Value ?? AdvancedExportScope.EntireBook,
        VolumeIds = SelectedScope?.Value == AdvancedExportScope.SelectedVolumes
            ? SelectionItems.Where(item => item.IsSelected).Select(item => item.Id).ToList()
            : [],
        ChapterIds = SelectedScope?.Value == AdvancedExportScope.SelectedChapters
            ? SelectionItems.Where(item => item.IsSelected).Select(item => item.Id).ToList()
            : [],
        IncludeTitle = IncludeTitle,
        IncludePremise = IncludePremise,
        IncludeChapterNotes = IncludeChapterNotes,
        IncludeOutline = IncludeOutline,
        IncludeCreativePlan = IncludeCreativePlan,
        IncludeEmptyChapters = IncludeEmptyChapters,
    };

    private ProjectDocument ActiveProject() => workspace.ActiveProject
        ?? throw new InvalidOperationException("当前没有活动作品。");

    private static ProjectDocument CloneProject(ProjectDocument project) =>
        JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(project))
        ?? throw new InvalidDataException("无法创建导出快照。");

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string((string.IsNullOrWhiteSpace(value) ? "未命名作品" : value)
            .Select(character => invalid.Contains(character) ? '_' : character)
            .ToArray());
    }

    private void SetStatus(string message, bool error)
    {
        StatusMessage = message;
        HasError = error;
        HasStatus = true;
    }
}

public partial class ExportSelectionItem(
    string id,
    string title,
    string meta,
    Action selectionChanged) : ObservableObject
{
    public string Id { get; } = id;
    public string Title { get; } = title;
    public string Meta { get; } = meta;
    [ObservableProperty] private bool isSelected = true;
    partial void OnIsSelectedChanged(bool value) => selectionChanged();
}

public sealed record ExportFormatChoice(AdvancedExportFormat Value, string Label, string Extension);
public sealed record ExportScopeChoice(AdvancedExportScope Value, string Label);
