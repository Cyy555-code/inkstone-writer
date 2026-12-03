using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Inkstone.Mobile.Controls;
using Inkstone.Mobile.Services;
using Microsoft.Maui.Storage;

namespace Inkstone.Mobile.ViewModels;

public partial class ManuscriptImportViewModel : ObservableObject
{
    private static readonly HashSet<string> SupportedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".markdown", ".docx" };

    private static readonly FilePickerFileType SupportedFileTypes = new(
        new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            [DevicePlatform.Android] =
            [
                "text/plain",
                "text/markdown",
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ],
        });

    private readonly WorkspaceViewModel _workspace;
    private readonly LibraryBackupService _backupService;
    private readonly IMobileDialogService _dialogs;
    private readonly WorkspaceOperationGate _operationGate;
    private ManuscriptImportResult? _import;
    private ManuscriptImportDestination _destination = ManuscriptImportDestination.CurrentProject;
    private ManuscriptVolumePlacement _volumePlacement = ManuscriptVolumePlacement.PreserveSourceVolumes;
    private ManuscriptChapterWriteMode _chapterWriteMode = ManuscriptChapterWriteMode.Append;
    private bool _isUpdatingSelection;

    public ManuscriptImportViewModel(
        WorkspaceViewModel workspace,
        LibraryBackupService backupService,
        IMobileDialogService dialogs,
        WorkspaceOperationGate operationGate)
    {
        _workspace = workspace;
        _backupService = backupService;
        _dialogs = dialogs;
        _operationGate = operationGate;
    }

    public ObservableCollection<ManuscriptImportChapterItem> ChapterItems { get; } = [];
    public ObservableCollection<ManuscriptImportVolumeChoice> TargetVolumes { get; } = [];

    [ObservableProperty] private bool hasImport;
    [ObservableProperty] private bool hasSourceNotice;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool canSelectFile = true;
    [ObservableProperty] private bool canApply;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private bool isNewProjectDestination;
    [ObservableProperty] private bool isCurrentProjectDestination = true;
    [ObservableProperty] private bool isCurrentChapterDestination;
    [ObservableProperty] private bool isPreserveVolumes = true;
    [ObservableProperty] private bool isSelectedVolume;
    [ObservableProperty] private bool isTargetVolumePickerEnabled;
    [ObservableProperty] private bool isAppendMode = true;
    [ObservableProperty] private bool isReplaceMode;
    [ObservableProperty] private string pageContext = "当前作品";
    [ObservableProperty] private string sourceName = "尚未选择稿件";
    [ObservableProperty] private string sourceMeta = string.Empty;
    [ObservableProperty] private string sourceNotice = string.Empty;
    [ObservableProperty] private string fileButtonText = "选择文件";
    [ObservableProperty] private string projectTitle = string.Empty;
    [ObservableProperty] private string currentProjectTarget = string.Empty;
    [ObservableProperty] private string currentChapterTarget = string.Empty;
    [ObservableProperty] private string destinationHint = "所选章节会加入当前小说。";
    [ObservableProperty] private string selectionSummary = "尚未载入章节";
    [ObservableProperty] private string actionText = "加入当前小说";
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private ManuscriptImportVolumeChoice? selectedTargetVolume;

    partial void OnProjectTitleChanged(string value) => UpdateSummary();
    partial void OnSelectedTargetVolumeChanged(ManuscriptImportVolumeChoice? value) => UpdateSummary();
    partial void OnHasImportChanged(bool value) => UpdateSummary();

    partial void OnIsBusyChanged(bool value)
    {
        CanSelectFile = !value;
        UpdateSummary();
    }

    public async Task InitializeAsync()
    {
        await _workspace.InitializeAsync();
        if (_workspace.ActiveProject is null)
        {
            CanSelectFile = false;
            SetStatus(
                _workspace.HasError
                    ? _workspace.ErrorMessage
                    : "当前没有可用作品，请返回写作页后重试。",
                true);
            return;
        }

        CanSelectFile = !IsBusy;
        RefreshTargets();
        UpdateSummary();
    }

    [RelayCommand]
    private async Task SelectFileAsync()
    {
        if (IsBusy) return;

        IsBusy = true;
        HasStatus = false;
        try
        {
            var picked = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "选择 TXT、Markdown 或 Word 稿件",
                FileTypes = SupportedFileTypes,
            });
            if (picked is null) return;

            var extension = Path.GetExtension(picked.FileName);
            if (!SupportedExtensions.Contains(extension))
                throw new InvalidDataException("仅支持 TXT、Markdown 和 DOCX 稿件。");

            var temporaryDirectory = Path.Combine(
                FileSystem.CacheDirectory,
                $"manuscript-{Guid.NewGuid():N}");
            Directory.CreateDirectory(temporaryDirectory);
            var sourceFileName = Path.GetFileName(picked.FileName);
            if (string.IsNullOrWhiteSpace(sourceFileName))
                sourceFileName = $"稿件{extension.ToLowerInvariant()}";
            var temporaryPath = Path.Combine(temporaryDirectory, sourceFileName);
            try
            {
                await using (var source = await picked.OpenReadAsync())
                await using (var target = File.Create(temporaryPath))
                    await CopySourceAsync(source, target);

                var imported = await Task.Run(() =>
                    ManuscriptImportService.ImportAsync(temporaryPath));
                LoadImport(imported, sourceFileName);
            }
            finally
            {
                TryDeleteDirectory(temporaryDirectory);
            }
        }
        catch (Exception error)
        {
            SetStatus($"稿件解析失败：{error.Message}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SelectDestination(string? value)
    {
        _destination = value switch
        {
            "new" => ManuscriptImportDestination.NewProject,
            "chapter" => ManuscriptImportDestination.CurrentChapter,
            _ => ManuscriptImportDestination.CurrentProject,
        };
        IsNewProjectDestination = _destination == ManuscriptImportDestination.NewProject;
        IsCurrentProjectDestination = _destination == ManuscriptImportDestination.CurrentProject;
        IsCurrentChapterDestination = _destination == ManuscriptImportDestination.CurrentChapter;
        UpdateSummary();
    }

    [RelayCommand]
    private void SelectVolumePlacement(string? value)
    {
        _volumePlacement = value == "selected"
            ? ManuscriptVolumePlacement.SelectedVolume
            : ManuscriptVolumePlacement.PreserveSourceVolumes;
        IsPreserveVolumes = _volumePlacement == ManuscriptVolumePlacement.PreserveSourceVolumes;
        IsSelectedVolume = _volumePlacement == ManuscriptVolumePlacement.SelectedVolume;
        UpdateSummary();
    }

    [RelayCommand]
    private void SelectChapterWriteMode(string? value)
    {
        _chapterWriteMode = value == "replace"
            ? ManuscriptChapterWriteMode.Replace
            : ManuscriptChapterWriteMode.Append;
        IsAppendMode = _chapterWriteMode == ManuscriptChapterWriteMode.Append;
        IsReplaceMode = _chapterWriteMode == ManuscriptChapterWriteMode.Replace;
        UpdateSummary();
    }

    [RelayCommand]
    private void ToggleAll()
    {
        var shouldSelect = ChapterItems.Any(item => !item.IsSelected);
        _isUpdatingSelection = true;
        try
        {
            foreach (var item in ChapterItems) item.IsSelected = shouldSelect;
        }
        finally
        {
            _isUpdatingSelection = false;
        }
        UpdateSummary();
    }

    [RelayCommand]
    private async Task ApplyImportAsync()
    {
        if (IsBusy || !CanApply || _import is null) return;
        var expectedProject = ActiveProject();
        var expectedProjectId = expectedProject.Id;
        var expectedChapterId = expectedProject.ActiveChapter.Id;

        if (_destination == ManuscriptImportDestination.CurrentChapter
            && _chapterWriteMode == ManuscriptChapterWriteMode.Replace)
        {
            var currentWords = ProofreadingService.CountWords(expectedProject.ActiveChapter.Content);
            var confirmed = await _dialogs.ConfirmAsync(
                "覆盖当前章节",
                $"将用稿件正文覆盖“{expectedProject.ActiveChapter.Title}”当前的 {currentWords:N0} 字。程序会先创建安全版本。",
                "覆盖正文");
            if (!confirmed) return;
        }

        var operation = TryBeginImportOperation();
        if (operation is null)
            return;

        var shouldNavigate = false;
        IsBusy = true;
        try
        {
            var currentProject = ActiveProject();
            if (!string.Equals(currentProject.Id, expectedProjectId, StringComparison.Ordinal)
                || (_destination == ManuscriptImportDestination.CurrentChapter
                    && !string.Equals(currentProject.ActiveChapter.Id, expectedChapterId, StringComparison.Ordinal)))
            {
                RefreshTargets();
                SetStatus("导入目标已变化，请确认目标后重试。", true);
                return;
            }

            await _workspace.SaveNowOrThrowAsync();
            await _backupService.CreateAsync(
                _workspace.Library,
                "before-import-manuscript",
                force: true);

            var import = _import;
            var plan = BuildPlan(currentProject);
            var (candidateLibrary, applied) = await Task.Run(() =>
            {
                var candidate = CloneLibrary(_workspace.Library);
                var candidateProject = candidate.Projects
                    .FirstOrDefault(project => project.Id == expectedProjectId)
                    ?? throw new InvalidOperationException("导入目标已不存在，请返回写作页后重试。");
                var result = ManuscriptImportApplicationService.Apply(import, candidateProject, plan);
                if (result.Destination == ManuscriptImportDestination.NewProject)
                {
                    candidate.Projects.Add(result.Project);
                    candidate.ActiveProjectId = result.Project.Id;
                }
                return (candidate, result);
            });

            var status = applied.Destination switch
            {
                ManuscriptImportDestination.NewProject =>
                    $"已导入《{applied.Project.Title}》 · {applied.ImportedChapterCount} 章",
                ManuscriptImportDestination.CurrentChapter when applied.ReplacedChapterContent =>
                    $"已覆盖当前章节 · {applied.ImportedWordCount:N0} 字",
                ManuscriptImportDestination.CurrentChapter =>
                    $"已追加到当前章节 · {applied.ImportedWordCount:N0} 字",
                _ => $"已加入当前小说 · {applied.ImportedChapterCount} 章",
            };
            await _workspace.CommitLibraryReplacementAsync(candidateLibrary, status);
            ResetImport();
            shouldNavigate = true;
        }
        catch (Exception error)
        {
            SetStatus($"导入失败：{error.Message}", true);
        }
        finally
        {
            IsBusy = false;
            operation.Dispose();
        }

        if (shouldNavigate) await UiAnimations.NavigateAsync("//main/write");
    }

    private void LoadImport(ManuscriptImportResult imported, string sourceFileName)
    {
        _import = imported;
        SourceName = string.IsNullOrWhiteSpace(sourceFileName) ? "导入的稿件" : sourceFileName;
        SourceMeta = $"{imported.FormatLabel} · {imported.EncodingLabel} · "
            + $"{imported.Project.Chapters.Count} 章 · {imported.SourceCharacterCount:N0} 字符";
        SourceNotice = imported.Warnings.Count > 0
            ? string.Join("；", imported.Warnings)
            : "已识别稿件结构，可取消不需要的章节。";
        HasSourceNotice = true;
        ProjectTitle = imported.Project.Title;

        ChapterItems.Clear();
        foreach (var chapter in imported.Project.Chapters)
        {
            var volumeTitle = imported.Project.Volumes
                .FirstOrDefault(volume => volume.Id == chapter.VolumeId)?.Title ?? "未命名分卷";
            ChapterItems.Add(new ManuscriptImportChapterItem(
                chapter.Id,
                chapter.Title,
                volumeTitle,
                ProofreadingService.CountWords(chapter.Content),
                OnChapterSelectionChanged));
        }

        HasImport = true;
        FileButtonText = "重新选择";
        HasStatus = false;
        UpdateSummary();
    }

    private ManuscriptImportPlan BuildPlan(ProjectDocument currentProject) => new()
    {
        Destination = _destination,
        VolumePlacement = _volumePlacement,
        ChapterWriteMode = _chapterWriteMode,
        ProjectTitle = ProjectTitle.Trim(),
        TargetVolumeId = SelectedTargetVolume?.Id ?? string.Empty,
        TargetChapterId = currentProject.ActiveChapter.Id,
        SelectedChapterIds = ChapterItems
            .Where(item => item.IsSelected)
            .Select(item => item.Id)
            .ToList(),
    };

    private void RefreshTargets()
    {
        var project = ActiveProject();
        PageContext = project.Title;
        CurrentProjectTarget = $"目标小说：《{project.Title}》";
        var activeVolume = project.Volumes
            .FirstOrDefault(volume => volume.Id == project.ActiveChapter.VolumeId);
        CurrentChapterTarget = $"目标章节：{activeVolume?.Title ?? "未分卷"} / {project.ActiveChapter.Title}";

        var selectedId = SelectedTargetVolume?.Id ?? project.ActiveChapter.VolumeId;
        TargetVolumes.Clear();
        foreach (var volume in project.Volumes)
        {
            var chapterCount = project.Chapters.Count(chapter => chapter.VolumeId == volume.Id);
            TargetVolumes.Add(new ManuscriptImportVolumeChoice(
                volume.Id,
                $"{volume.Title} · {chapterCount} 章"));
        }
        SelectedTargetVolume = TargetVolumes.FirstOrDefault(volume => volume.Id == selectedId)
            ?? TargetVolumes.FirstOrDefault();
    }

    private void UpdateSummary()
    {
        var selectedItems = ChapterItems.Where(item => item.IsSelected).ToList();
        SelectionSummary = HasImport
            ? $"{selectedItems.Count}/{ChapterItems.Count} 章 · {selectedItems.Sum(item => item.WordCount):N0} 字"
            : "尚未载入章节";
        IsTargetVolumePickerEnabled = IsCurrentProjectDestination && IsSelectedVolume;

        switch (_destination)
        {
            case ManuscriptImportDestination.NewProject:
                DestinationHint = "所选章节会作为独立小说加入书库。";
                ActionText = "导入为新小说";
                break;
            case ManuscriptImportDestination.CurrentChapter:
                DestinationHint = IsReplaceMode
                    ? "覆盖前会再次确认并创建安全版本。"
                    : "所选正文会追加到当前章节末尾。";
                ActionText = IsReplaceMode ? "覆盖当前正文" : "追加到当前章节";
                break;
            default:
                DestinationHint = IsPreserveVolumes
                    ? "保留源分卷，并自动合并当前小说中的同名分卷。"
                    : "所选章节会按原顺序加入指定分卷。";
                ActionText = "加入当前小说";
                break;
        }

        CanApply = HasImport
            && !IsBusy
            && selectedItems.Count > 0
            && (_destination != ManuscriptImportDestination.NewProject
                || !string.IsNullOrWhiteSpace(ProjectTitle))
            && (_destination != ManuscriptImportDestination.CurrentProject
                || _volumePlacement != ManuscriptVolumePlacement.SelectedVolume
                || SelectedTargetVolume is not null);
    }

    private void ResetImport()
    {
        _import = null;
        ChapterItems.Clear();
        HasImport = false;
        HasSourceNotice = false;
        SourceName = "尚未选择稿件";
        SourceMeta = string.Empty;
        SourceNotice = string.Empty;
        FileButtonText = "选择文件";
        ProjectTitle = string.Empty;
        HasStatus = false;
        UpdateSummary();
    }

    private ProjectDocument ActiveProject() => _workspace.ActiveProject
        ?? throw new InvalidOperationException("当前没有活动作品。");

    private void SetStatus(string message, bool error)
    {
        StatusMessage = message;
        HasError = error;
        HasStatus = true;
    }

    private void OnChapterSelectionChanged()
    {
        if (!_isUpdatingSelection) UpdateSummary();
    }

    private IDisposable? TryBeginImportOperation()
    {
        var operation = _operationGate.TryBeginSynchronization();
        if (operation is null)
        {
            var activeCount = Math.Max(
                _operationGate.ActiveAiOperationCount,
                _workspace.Library.AiTasks.Count(task =>
                    task.Status is AiTaskStatus.Running or AiTaskStatus.Queued));
            SetStatus(activeCount > 0
                ? $"当前有 {activeCount} 个 AI 任务正在运行或排队，请先等待完成或取消任务。"
                : "另一项数据操作正在进行，请稍后重试。", true);
            return null;
        }

        var recordedActiveCount = _workspace.Library.AiTasks.Count(task =>
            task.Status is AiTaskStatus.Running or AiTaskStatus.Queued);
        if (recordedActiveCount == 0) return operation;

        operation.Dispose();
        SetStatus(
            $"当前有 {recordedActiveCount} 个 AI 任务正在运行或排队，请先等待完成或取消任务。",
            true);
        return null;
    }

    private static async Task CopySourceAsync(Stream source, Stream target)
    {
        var buffer = new byte[81920];
        long totalBytes = 0;
        int read;
        while ((read = await source.ReadAsync(buffer)) > 0)
        {
            totalBytes += read;
            if (totalBytes > ManuscriptImportService.MaxSourceFileSize)
                throw new InvalidDataException("稿件文件超过 100 MB，无法安全导入。");
            await target.WriteAsync(buffer.AsMemory(0, read));
        }
    }

    private static LibraryDocument CloneLibrary(LibraryDocument library) =>
        JsonSerializer.Deserialize<LibraryDocument>(JsonSerializer.Serialize(library))
        ?? throw new InvalidDataException("无法创建导入工作副本。");

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Android may still hold a transient content stream; cache cleanup can retry later.
        }
    }
}

public partial class ManuscriptImportChapterItem(
    string id,
    string title,
    string volumeTitle,
    int wordCount,
    Action selectionChanged) : ObservableObject
{
    public string Id { get; } = id;
    public string Title { get; } = string.IsNullOrWhiteSpace(title) ? "未命名章节" : title;
    public string Meta { get; } = $"{volumeTitle} · {wordCount:N0} 字";
    public int WordCount { get; } = wordCount;
    [ObservableProperty] private bool isSelected = true;
    partial void OnIsSelectedChanged(bool value) => selectionChanged();
}

public sealed record ManuscriptImportVolumeChoice(string Id, string DisplayText);
