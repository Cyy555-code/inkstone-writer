namespace Inkstone.Core.Models;

public sealed class EditorPreferences
{
    public const int CurrentSchemaVersion = 1;
    public const double DefaultFontSize = 17;
    public const double DefaultLineHeight = 34;
    public const double DefaultContentWidth = 760;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string FontFamily { get; set; } = "STSong, SimSun";
    public double FontSize { get; set; } = DefaultFontSize;
    public double LineHeight { get; set; } = DefaultLineHeight;
    public double ContentWidth { get; set; } = DefaultContentWidth;
    public bool TypewriterMode { get; set; }
    public bool AutoIndentNewParagraph { get; set; }

    public EditorPreferences Copy() => new()
    {
        SchemaVersion = SchemaVersion,
        FontFamily = FontFamily,
        FontSize = FontSize,
        LineHeight = LineHeight,
        ContentWidth = ContentWidth,
        TypewriterMode = TypewriterMode,
        AutoIndentNewParagraph = AutoIndentNewParagraph,
    };

    public static EditorPreferences Normalize(EditorPreferences? preferences)
    {
        preferences ??= new EditorPreferences();
        preferences.SchemaVersion = CurrentSchemaVersion;
        preferences.FontFamily = string.IsNullOrWhiteSpace(preferences.FontFamily)
            ? new EditorPreferences().FontFamily
            : preferences.FontFamily.Trim();
        preferences.FontSize = Math.Clamp(preferences.FontSize, 13, 26);
        preferences.LineHeight = Math.Clamp(preferences.LineHeight, Math.Max(22, preferences.FontSize + 6), 52);
        preferences.ContentWidth = Math.Clamp(preferences.ContentWidth, 560, 980);
        return preferences;
    }
}
