using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Mobile.Services;

namespace Inkstone.Mobile.ViewModels;

public partial class ReviewSettingsViewModel(
    WorkspaceViewModel workspace,
    IMobileDialogService dialogs) : ObservableObject
{
    private ProofreadingSettings _workingCopy = new();
    private string _editingId = string.Empty;

    public ObservableCollection<MobileDictionaryItem> DictionaryItems { get; } = [];
    public IReadOnlyList<DictionaryTypeChoice> DictionaryTypeChoices { get; } =
    [
        new(CustomDictionaryEntryType.Replacement, "错词替换"),
        new(CustomDictionaryEntryType.ProtectedTerm, "专有名词"),
        new(CustomDictionaryEntryType.IgnoredTerm, "忽略词"),
    ];

    [ObservableProperty] private bool detectCommonTypos;
    [ObservableProperty] private bool detectPunctuation;
    [ObservableProperty] private bool detectRepeatedWords;
    [ObservableProperty] private bool detectExtraSpaces;
    [ObservableProperty] private bool detectDeDiUsage;
    [ObservableProperty] private bool detectLongSentences;
    [ObservableProperty] private string longSentenceThresholdText = ProofreadingSettings.DefaultLongSentenceThreshold.ToString();
    [ObservableProperty] private DictionaryTypeChoice? selectedDictionaryType;
    [ObservableProperty] private string dictionaryTerm = string.Empty;
    [ObservableProperty] private string dictionaryReplacement = string.Empty;
    [ObservableProperty] private string dictionaryNote = string.Empty;
    [ObservableProperty] private bool isReplacementType = true;
    [ObservableProperty] private bool isEditingEntry;
    [ObservableProperty] private bool hasDictionaryItems;
    [ObservableProperty] private bool hasNoDictionaryItems = true;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private string dictionaryCountText = "0 条词库";
    [ObservableProperty] private string dictionaryActionText = "添加词条";
    [ObservableProperty] private string statusMessage = string.Empty;

    public async Task LoadAsync()
    {
        await workspace.InitializeAsync();
        _workingCopy = workspace.ActiveProject?.ProofreadingSettings.Copy() ?? new ProofreadingSettings();
        DetectCommonTypos = _workingCopy.DetectCommonTypos;
        DetectPunctuation = _workingCopy.DetectPunctuation;
        DetectRepeatedWords = _workingCopy.DetectRepeatedWords;
        DetectExtraSpaces = _workingCopy.DetectExtraSpaces;
        DetectDeDiUsage = _workingCopy.DetectDeDiUsage;
        DetectLongSentences = _workingCopy.DetectLongSentences;
        LongSentenceThresholdText = _workingCopy.LongSentenceThreshold.ToString();
        SelectedDictionaryType = DictionaryTypeChoices[0];
        ClearEditor();
        RefreshDictionary();
        HasStatus = false;
    }

    partial void OnSelectedDictionaryTypeChanged(DictionaryTypeChoice? value)
    {
        IsReplacementType = value?.Value == CustomDictionaryEntryType.Replacement;
        if (!IsReplacementType) DictionaryReplacement = string.Empty;
    }

    [RelayCommand]
    private void SaveDictionary()
    {
        var term = DictionaryTerm.Trim();
        var replacement = DictionaryReplacement.Trim();
        var type = SelectedDictionaryType?.Value ?? CustomDictionaryEntryType.Replacement;
        if (term.Length == 0)
        {
            SetStatus("请填写词语或错误写法。", true);
            return;
        }
        if (type == CustomDictionaryEntryType.Replacement && replacement.Length == 0)
        {
            SetStatus("错词替换需要填写正确写法。", true);
            return;
        }
        if (_workingCopy.Dictionary.Any(item => item.Id != _editingId
            && item.Type == type
            && string.Equals(item.Term, term, StringComparison.Ordinal)))
        {
            SetStatus("相同类型中已经存在这个词条。", true);
            return;
        }

        var entry = _workingCopy.Dictionary.FirstOrDefault(item => item.Id == _editingId);
        if (entry is null)
        {
            entry = new CustomDictionaryEntry();
            _workingCopy.Dictionary.Add(entry);
        }
        entry.Type = type;
        entry.Term = term;
        entry.Replacement = type == CustomDictionaryEntryType.Replacement ? replacement : string.Empty;
        entry.Note = DictionaryNote.Trim();
        ClearEditor();
        RefreshDictionary();
        SetStatus("词条已加入当前设置，保存设置后生效。", false);
    }

    [RelayCommand]
    private void EditDictionary(MobileDictionaryItem? item)
    {
        if (item is null) return;
        var entry = _workingCopy.Dictionary.FirstOrDefault(candidate => candidate.Id == item.Id);
        if (entry is null) return;
        _editingId = entry.Id;
        SelectedDictionaryType = DictionaryTypeChoices.First(choice => choice.Value == entry.Type);
        DictionaryTerm = entry.Term;
        DictionaryReplacement = entry.Replacement;
        DictionaryNote = entry.Note;
        IsEditingEntry = true;
        DictionaryActionText = "保存词条";
    }

    [RelayCommand]
    private async Task DeleteDictionaryAsync(MobileDictionaryItem? item)
    {
        if (item is null) return;
        if (!await dialogs.ConfirmAsync("删除词条", $"删除“{item.DisplayText}”吗？", "删除")) return;
        _workingCopy.Dictionary.RemoveAll(entry => entry.Id == item.Id);
        if (_editingId == item.Id) ClearEditor();
        RefreshDictionary();
        SetStatus("词条已移除，保存设置后生效。", false);
    }

    [RelayCommand]
    private void CancelDictionaryEdit() => ClearEditor();

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        if (!int.TryParse(LongSentenceThresholdText.Trim(), out var threshold)
            || threshold is < ProofreadingSettings.MinLongSentenceThreshold
                or > ProofreadingSettings.MaxLongSentenceThreshold)
        {
            SetStatus(
                $"长句阈值需在 {ProofreadingSettings.MinLongSentenceThreshold} 到 {ProofreadingSettings.MaxLongSentenceThreshold} 之间。",
                true);
            return;
        }

        _workingCopy.DetectCommonTypos = DetectCommonTypos;
        _workingCopy.DetectPunctuation = DetectPunctuation;
        _workingCopy.DetectRepeatedWords = DetectRepeatedWords;
        _workingCopy.DetectExtraSpaces = DetectExtraSpaces;
        _workingCopy.DetectDeDiUsage = DetectDeDiUsage;
        _workingCopy.DetectLongSentences = DetectLongSentences;
        _workingCopy.LongSentenceThreshold = threshold;
        await workspace.UpdateProofreadingSettingsAsync(_workingCopy);
        SetStatus("审校规则与词库已保存，将在下次审校时生效。", false);
    }

    private void ClearEditor()
    {
        _editingId = string.Empty;
        DictionaryTerm = string.Empty;
        DictionaryReplacement = string.Empty;
        DictionaryNote = string.Empty;
        IsEditingEntry = false;
        DictionaryActionText = "添加词条";
    }

    private void RefreshDictionary()
    {
        DictionaryItems.Clear();
        foreach (var entry in _workingCopy.Dictionary.OrderBy(entry => entry.Type).ThenBy(entry => entry.Term))
            DictionaryItems.Add(new MobileDictionaryItem(entry));
        HasDictionaryItems = DictionaryItems.Count > 0;
        HasNoDictionaryItems = !HasDictionaryItems;
        DictionaryCountText = $"{DictionaryItems.Count} 条词库";
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        HasError = isError;
        HasStatus = true;
    }
}

public sealed record DictionaryTypeChoice(CustomDictionaryEntryType Value, string Label);

public sealed class MobileDictionaryItem
{
    public MobileDictionaryItem(CustomDictionaryEntry entry)
    {
        Id = entry.Id;
        TypeLabel = entry.Type switch
        {
            CustomDictionaryEntryType.ProtectedTerm => "专有名词",
            CustomDictionaryEntryType.IgnoredTerm => "忽略词",
            _ => "错词替换",
        };
        DisplayText = entry.Type == CustomDictionaryEntryType.Replacement
            ? $"{entry.Term} → {entry.Replacement}"
            : entry.Term;
        Note = string.IsNullOrWhiteSpace(entry.Note) ? "无备注" : entry.Note;
    }

    public string Id { get; }
    public string TypeLabel { get; }
    public string DisplayText { get; }
    public string Note { get; }
}
