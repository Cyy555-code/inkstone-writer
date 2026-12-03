using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Inkstone.Core.Models;

namespace Inkstone.Desktop;

internal readonly record struct NovelCoverPalette(Color Background, Color Accent);

internal static class NovelCoverImage
{
    private const long MaxSourceBytes = 15 * 1024 * 1024;
    private const int MaxPixelWidth = 1400;
    private const int MaxPixelHeight = 2100;

    public static (string Data, string MimeType, BitmapSource Preview) Import(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("找不到选择的封面图片。", path);
        if (info.Length > MaxSourceBytes) throw new InvalidDataException("封面原图不能超过 15 MB。");

        BitmapSource source;
        using (var input = File.OpenRead(path))
        {
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            source = decoder.Frames[0];
        }

        var scale = Math.Min(1d, Math.Min(MaxPixelWidth / (double)source.PixelWidth, MaxPixelHeight / (double)source.PixelHeight));
        if (scale < 1d)
        {
            source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            source.Freeze();
        }

        var extension = Path.GetExtension(path);
        BitmapEncoder encoder = string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase)
            ? new PngBitmapEncoder()
            : new JpegBitmapEncoder { QualityLevel = 90 };
        var bytes = Encode(encoder, source);
        var mimeType = encoder is PngBitmapEncoder ? "image/png" : "image/jpeg";
        if (Convert.ToBase64String(bytes).Length > NovelProfile.MaxCoverDataLength)
        {
            encoder = new JpegBitmapEncoder { QualityLevel = 84 };
            bytes = Encode(encoder, source);
            mimeType = "image/jpeg";
        }

        var data = Convert.ToBase64String(bytes);
        if (data.Length > NovelProfile.MaxCoverDataLength)
            throw new InvalidDataException("处理后的封面仍然过大，请选择尺寸更小的图片。");
        return (data, mimeType, Decode(data) ?? source);
    }

    public static BitmapSource? Decode(string? data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        try
        {
            var bytes = Convert.FromBase64String(data);
            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public static NovelCoverPalette Palette(string? genre, string? title)
    {
        var value = (genre ?? string.Empty).Trim();
        // Classic cloth-bound hardcover literary palettes
        if (value.Contains("悬疑", StringComparison.Ordinal) || value.Contains("推理", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(30, 42, 46), Color.FromRgb(212, 169, 98)); // Deep Pine Ink + Antique Brass
        if (value.Contains("言情", StringComparison.Ordinal) || value.Contains("爱情", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(94, 45, 52), Color.FromRgb(230, 193, 174)); // Bordeaux Cloth + Rose Gold
        if (value.Contains("玄幻", StringComparison.Ordinal) || value.Contains("奇幻", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(43, 47, 68), Color.FromRgb(210, 178, 108)); // Midnight Indigo + Gilt Gold
        if (value.Contains("科幻", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(32, 54, 62), Color.FromRgb(161, 199, 198)); // Deep Celadon Slate + Mist Silver
        if (value.Contains("历史", StringComparison.Ordinal) || value.Contains("古言", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(74, 52, 38), Color.FromRgb(214, 176, 114)); // Sandalwood Umber + Ochre Gold
        if (value.Contains("现实", StringComparison.Ordinal) || value.Contains("都市", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(44, 53, 49), Color.FromRgb(203, 173, 122)); // Moss Charcoal + Warm Linen Gold

        var palettes = new[]
        {
            new NovelCoverPalette(Color.FromRgb(36, 48, 46), Color.FromRgb(208, 171, 106)),
            new NovelCoverPalette(Color.FromRgb(56, 46, 54), Color.FromRgb(212, 177, 123)),
            new NovelCoverPalette(Color.FromRgb(46, 56, 62), Color.FromRgb(176, 197, 192)),
        };
        var hash = string.Concat(value, title).Aggregate(17, (current, character) => unchecked(current * 31 + character));
        return palettes[(hash & int.MaxValue) % palettes.Length];
    }

    private static byte[] Encode(BitmapEncoder encoder, BitmapSource source)
    {
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}
