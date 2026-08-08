using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class EditorExperienceWindow : Window
{
    private readonly EditorPreferencesStore _store;
    private readonly Action<EditorPreferences> _previewChanged;
    private readonly EditorPreferences _original;
    private bool _ready;
    private bool _saved;

    public EditorExperienceWindow(
        EditorPreferences preferences,
        EditorPreferencesStore store,
        Action<EditorPreferences> previewChanged)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _previewChanged = previewChanged ?? throw new ArgumentNullException(nameof(previewChanged));
        _original = EditorPreferences.Normalize(preferences?.Copy()).Copy();
        InitializeComponent();

        var fonts = new List<EditorFontChoice>
        {
            new("宋体", "STSong, SimSun"),
            new("微软雅黑", "Microsoft YaHei UI"),
            new("楷体", "KaiTi"),
            new("仿宋", "FangSong"),
            new("等线", "DengXian"),
        };
        if (fonts.All(item => !string.Equals(item.Value, _original.FontFamily, StringComparison.OrdinalIgnoreCase)))
            fonts.Insert(0, new EditorFontChoice(_original.FontFamily, _original.FontFamily));
        FontFamilyCombo.ItemsSource = fonts;
        FontFamilyCombo.SelectedItem = fonts.First(item => string.Equals(item.Value, _original.FontFamily, StringComparison.OrdinalIgnoreCase));
        FontSizeSlider.Value = _original.FontSize;
        LineHeightSlider.Value = _original.LineHeight;
        ContentWidthSlider.Value = _original.ContentWidth;
        TypewriterModeCheckBox.IsChecked = _original.TypewriterMode;
        AutoIndentCheckBox.IsChecked = _original.AutoIndentNewParagraph;
        _ready = true;
        ApplyPreview(BuildPreferences(), notifyEditor: false);
    }

    public EditorPreferences? Result { get; private set; }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
        });
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_saved) _previewChanged(_original.Copy());
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (LineHeightSlider.Value < FontSizeSlider.Value + 6)
            LineHeightSlider.Value = Math.Ceiling(FontSizeSlider.Value + 6);
        ApplyPreview(BuildPreferences(), notifyEditor: true);
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        var defaults = new EditorPreferences();
        _ready = false;
        FontFamilyCombo.SelectedItem = FontFamilyCombo.Items.OfType<EditorFontChoice>()
            .First(item => item.Value == defaults.FontFamily);
        FontSizeSlider.Value = defaults.FontSize;
        LineHeightSlider.Value = defaults.LineHeight;
        ContentWidthSlider.Value = defaults.ContentWidth;
        TypewriterModeCheckBox.IsChecked = defaults.TypewriterMode;
        AutoIndentCheckBox.IsChecked = defaults.AutoIndentNewParagraph;
        _ready = true;
        ApplyPreview(defaults, notifyEditor: true);
        StatusText.Text = "已恢复默认预览，点击保存后生效。";
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        try
        {
            var preferences = BuildPreferences();
            await _store.SaveAsync(preferences);
            Result = preferences;
            _saved = true;
            DialogResult = true;
        }
        catch (Exception error)
        {
            StatusText.Text = $"保存失败：{error.Message}";
            SaveButton.IsEnabled = true;
        }
    }

    private EditorPreferences BuildPreferences() => EditorPreferences.Normalize(new EditorPreferences
    {
        FontFamily = (FontFamilyCombo.SelectedItem as EditorFontChoice)?.Value ?? _original.FontFamily,
        FontSize = FontSizeSlider.Value,
        LineHeight = LineHeightSlider.Value,
        ContentWidth = ContentWidthSlider.Value,
        TypewriterMode = TypewriterModeCheckBox.IsChecked == true,
        AutoIndentNewParagraph = AutoIndentCheckBox.IsChecked == true,
    });

    private void ApplyPreview(EditorPreferences preferences, bool notifyEditor)
    {
        var fontFamily = new FontFamily(preferences.FontFamily);
        PreviewTitleText.FontFamily = fontFamily;
        PreviewBodyText.FontFamily = fontFamily;
        PreviewBodyText.FontSize = preferences.FontSize;
        PreviewBodyText.LineHeight = preferences.LineHeight;
        PreviewContent.MaxWidth = Math.Min(350, preferences.ContentWidth * 0.46);
        FontSizeValueText.Text = $"{preferences.FontSize:0} px";
        LineHeightValueText.Text = $"{preferences.LineHeight:0} px";
        ContentWidthValueText.Text = $"{preferences.ContentWidth:0} px";
        PreviewMetaText.Text = $"{FontFamilyCombo.Text} · {preferences.FontSize:0} px · {preferences.LineHeight:0} px 行距 · {preferences.ContentWidth:0} px 正文宽度";
        if (notifyEditor) _previewChanged(preferences.Copy());
    }
}

public sealed record EditorFontChoice(string Name, string Value);
