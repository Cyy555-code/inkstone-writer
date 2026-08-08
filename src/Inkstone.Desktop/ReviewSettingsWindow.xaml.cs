using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Inkstone.Core.Models;

namespace Inkstone.Desktop;

public partial class ReviewSettingsWindow : Window
{
    private readonly ProofreadingSettings _workingCopy;
    private readonly ObservableCollection<DictionaryListItem> _items = [];
    private string _editingId = string.Empty;

    public ReviewSettingsWindow(ProofreadingSettings settings)
    {
        InitializeComponent();
        _workingCopy = settings.Copy();
        CommonTyposCheckBox.IsChecked = _workingCopy.DetectCommonTypos;
        PunctuationCheckBox.IsChecked = _workingCopy.DetectPunctuation;
        RepeatedWordsCheckBox.IsChecked = _workingCopy.DetectRepeatedWords;
        ExtraSpacesCheckBox.IsChecked = _workingCopy.DetectExtraSpaces;
        DeDiCheckBox.IsChecked = _workingCopy.DetectDeDiUsage;
        LongSentenceCheckBox.IsChecked = _workingCopy.DetectLongSentences;
        LongSentenceThresholdBox.Text = _workingCopy.LongSentenceThreshold.ToString();
        DictionaryList.ItemsSource = _items;
        RefreshDictionary();
        UpdateLongSentenceControls();
    }

    public ProofreadingSettings? Result { get; private set; }

    private void LongSentenceRule_Changed(object sender, RoutedEventArgs e) => UpdateLongSentenceControls();

    private void UpdateLongSentenceControls()
    {
        if (LongSentenceThresholdBox is not null)
            LongSentenceThresholdBox.IsEnabled = LongSentenceCheckBox.IsChecked == true;
    }

    private void DictionaryType_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DictionaryReplacementBox is null) return;
        var isReplacement = SelectedDictionaryType() == CustomDictionaryEntryType.Replacement;
        DictionaryReplacementBox.IsEnabled = isReplacement;
        DictionaryReplacementBox.ToolTip = isReplacement ? "正确写法" : "该类型无需填写替换内容";
        if (!isReplacement) DictionaryReplacementBox.Text = string.Empty;
    }

    private void SaveDictionary_Click(object sender, RoutedEventArgs e)
    {
        var term = DictionaryTermBox.Text.Trim();
        var replacement = DictionaryReplacementBox.Text.Trim();
        var type = SelectedDictionaryType();
        if (term.Length == 0)
        {
            SetStatus("请先填写词语或错误写法。");
            DictionaryTermBox.Focus();
            return;
        }
        if (type == CustomDictionaryEntryType.Replacement && replacement.Length == 0)
        {
            SetStatus("错词替换需要填写正确写法。");
            DictionaryReplacementBox.Focus();
            return;
        }
        if (_workingCopy.Dictionary.Any(item => item.Id != _editingId && item.Type == type && string.Equals(item.Term, term, StringComparison.Ordinal)))
        {
            SetStatus("相同类型中已经存在这个词条。");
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
        entry.Note = DictionaryNoteBox.Text.Trim();
        ClearDictionaryEditor();
        RefreshDictionary();
        StatusText.Text = string.Empty;
    }

    private void EditDictionary_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var entry = _workingCopy.Dictionary.FirstOrDefault(item => item.Id == button.Tag?.ToString());
        if (entry is null) return;
        _editingId = entry.Id;
        DictionaryTypeCombo.SelectedIndex = entry.Type switch
        {
            CustomDictionaryEntryType.ProtectedTerm => 1,
            CustomDictionaryEntryType.IgnoredTerm => 2,
            _ => 0,
        };
        DictionaryTermBox.Text = entry.Term;
        DictionaryReplacementBox.Text = entry.Replacement;
        DictionaryNoteBox.Text = entry.Note;
        SaveDictionaryText.Text = "保存";
        CancelDictionaryEditButton.Visibility = Visibility.Visible;
        DictionaryTermBox.Focus();
    }

    private void DeleteDictionary_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var entry = _workingCopy.Dictionary.FirstOrDefault(item => item.Id == button.Tag?.ToString());
        if (entry is null) return;
        _workingCopy.Dictionary.Remove(entry);
        if (_editingId == entry.Id) ClearDictionaryEditor();
        RefreshDictionary();
    }

    private void CancelDictionaryEdit_Click(object sender, RoutedEventArgs e) => ClearDictionaryEditor();

    private void ClearDictionaryEditor()
    {
        _editingId = string.Empty;
        DictionaryTermBox.Text = string.Empty;
        DictionaryReplacementBox.Text = string.Empty;
        DictionaryNoteBox.Text = string.Empty;
        SaveDictionaryText.Text = "添加";
        CancelDictionaryEditButton.Visibility = Visibility.Collapsed;
    }

    private void RefreshDictionary()
    {
        _items.Clear();
        foreach (var entry in _workingCopy.Dictionary.OrderBy(entry => entry.Type).ThenBy(entry => entry.Term))
            _items.Add(new DictionaryListItem(entry));
        DictionaryCountText.Text = $"{_items.Count} 条词库";
        DictionaryEmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private CustomDictionaryEntryType SelectedDictionaryType() =>
        Enum.TryParse<CustomDictionaryEntryType>((DictionaryTypeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var type)
            ? type
            : CustomDictionaryEntryType.Replacement;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(LongSentenceThresholdBox.Text.Trim(), out var threshold)
            || threshold is < ProofreadingSettings.MinLongSentenceThreshold or > ProofreadingSettings.MaxLongSentenceThreshold)
        {
            SetStatus($"长句阈值需在 {ProofreadingSettings.MinLongSentenceThreshold} 到 {ProofreadingSettings.MaxLongSentenceThreshold} 之间。");
            LongSentenceThresholdBox.Focus();
            return;
        }
        _workingCopy.DetectCommonTypos = CommonTyposCheckBox.IsChecked == true;
        _workingCopy.DetectPunctuation = PunctuationCheckBox.IsChecked == true;
        _workingCopy.DetectRepeatedWords = RepeatedWordsCheckBox.IsChecked == true;
        _workingCopy.DetectExtraSpaces = ExtraSpacesCheckBox.IsChecked == true;
        _workingCopy.DetectDeDiUsage = DeDiCheckBox.IsChecked == true;
        _workingCopy.DetectLongSentences = LongSentenceCheckBox.IsChecked == true;
        _workingCopy.LongSentenceThreshold = threshold;
        Result = _workingCopy;
        DialogResult = true;
    }

    private void SetStatus(string message) => StatusText.Text = message;
}

public sealed class DictionaryListItem
{
    public DictionaryListItem(CustomDictionaryEntry entry)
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
