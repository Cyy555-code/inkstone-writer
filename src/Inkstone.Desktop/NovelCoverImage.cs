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
        if (value.Contains("悬疑", StringComparison.Ordinal) || value.Contains("推理", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(31, 54, 50), Color.FromRgb(218, 176, 98));
        if (value.Contains("言情", StringComparison.Ordinal) || value.Contains("爱情", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(104, 52, 65), Color.FromRgb(235, 200, 188));
        if (value.Contains("玄幻", StringComparison.Ordinal) || value.Contains("奇幻", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(52, 61, 88), Color.FromRgb(210, 183, 107));
        if (value.Contains("科幻", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(35, 59, 78), Color.FromRgb(103, 190, 183));
        if (value.Contains("历史", StringComparison.Ordinal) || value.Contains("古言", StringComparison.Ordinal))
            return new NovelCoverPalette(Color.FromRgb(86, 66, 48), Color.FromRgb(213, 177, 111));

        var palettes = new[]
        {
            new NovelCoverPalette(Color.FromRgb(39, 61, 55), Color.FromRgb(193, 151, 84)),
            new NovelCoverPalette(Color.FromRgb(61, 55, 74), Color.FromRgb(200, 167, 111)),
            new NovelCoverPalette(Color.FromRgb(57, 68, 76), Color.FromRgb(150, 195, 181)),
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
