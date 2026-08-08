using System.IO;
using PdfSharp.Fonts;

namespace Inkstone.Desktop;

internal sealed class WindowsChineseFontResolver : IFontResolver
{
    private const string RegularFace = "inkstone-cjk-regular";
    private const string BoldFace = "inkstone-cjk-bold";
    private readonly string _regularPath;
    private readonly string _boldPath;
    private readonly Lazy<byte[]> _regularData;
    private readonly Lazy<byte[]> _boldData;

    public WindowsChineseFontResolver()
    {
        var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var fontsDirectory = Path.Combine(windowsDirectory, "Fonts");
        _regularPath = FindFont(fontsDirectory, "Deng.ttf", "simhei.ttf", "STXIHEI.TTF")
            ?? throw new InvalidOperationException("Windows 中未找到可用于中文 PDF 的字体。");
        _boldPath = FindFont(fontsDirectory, "Dengb.ttf", "simhei.ttf", "STZHONGS.TTF") ?? _regularPath;
        _regularData = new Lazy<byte[]>(() => File.ReadAllBytes(_regularPath), true);
        _boldData = new Lazy<byte[]>(() => File.ReadAllBytes(_boldPath), true);
    }

    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
        new(
            isBold ? BoldFace : RegularFace,
            isBold && string.Equals(_boldPath, _regularPath, StringComparison.OrdinalIgnoreCase),
            isItalic);

    public byte[] GetFont(string faceName) => faceName switch
    {
        BoldFace => _boldData.Value,
        _ => _regularData.Value,
    };

    private static string? FindFont(string directory, params string[] fileNames) =>
        fileNames.Select(fileName => Path.Combine(directory, fileName)).FirstOrDefault(File.Exists);
}
