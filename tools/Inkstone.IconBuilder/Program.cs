using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

var outputDirectory = args.Length > 0
    ? Path.GetFullPath(args[0])
    : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Inkstone.Desktop", "Assets"));
Directory.CreateDirectory(outputDirectory);

var iconSizes = new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
var iconFrames = iconSizes.Select(RenderPng).ToList();
WriteIcon(Path.Combine(outputDirectory, "inkstone.ico"), iconSizes, iconFrames);
File.WriteAllBytes(Path.Combine(outputDirectory, "inkstone-icon.png"), RenderPng(1024));

Console.WriteLine($"Icon generated in {outputDirectory}");

static byte[] RenderPng(int size)
{
    var visual = new DrawingVisual();
    using (var drawing = visual.RenderOpen())
    {
        drawing.PushTransform(new ScaleTransform(size / 1024d, size / 1024d));
        DrawIcon(drawing);
        drawing.Pop();
    }

    var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
    bitmap.Render(visual);
    var encoder = new PngBitmapEncoder();
    encoder.Frames.Add(BitmapFrame.Create(bitmap));
    using var stream = new MemoryStream();
    encoder.Save(stream);
    return stream.ToArray();
}

static void DrawIcon(DrawingContext drawing)
{
    var ink = Brush("#202321");
    var paper = Brush("#F7F7F2");
    var fold = Brush("#D9DEDA");
    var teal = Brush("#3FA094");
    var tealLight = Brush("#BCE4DE");
    var red = Brush("#D6503F");
    var redLight = Brush("#FFF0ED");

    drawing.DrawRoundedRectangle(ink, null, new Rect(28, 28, 968, 968), 212, 212);
    drawing.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(31, 255, 255, 255)), 18), new Rect(62, 62, 900, 900), 180, 180);

    drawing.DrawGeometry(paper, null, Geometry.Parse("M176,386 C300,348 410,370 486,450 L486,794 C406,714 304,686 198,714 Z"));
    drawing.DrawGeometry(paper, null, Geometry.Parse("M538,450 C614,370 724,348 848,386 L826,714 C720,686 618,714 538,794 Z"));
    drawing.DrawGeometry(fold, null, Geometry.Parse("M486,450 L512,474 538,450 538,794 512,824 486,794 Z"));

    drawing.DrawGeometry(teal, null, Geometry.Parse("M512,176 C512,176 434,282 434,340 C434,392 468,426 512,426 C556,426 590,392 590,340 C590,282 512,176 512,176 Z"));
    var highlight = Geometry.Parse("M474,339 C474,308 492,278 512,250");
    drawing.DrawGeometry(null, new Pen(tealLight, 18) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, highlight);

    drawing.DrawRoundedRectangle(red, null, new Rect(704, 698, 128, 128), 18, 18);
    var sealPen = new Pen(redLight, 16) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
    drawing.DrawLine(sealPen, new Point(735, 744), new Point(801, 744));
    drawing.DrawLine(sealPen, new Point(735, 780), new Point(782, 780));
}

static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));

static void WriteIcon(string path, IReadOnlyList<int> sizes, IReadOnlyList<byte[]> frames)
{
    using var stream = File.Create(path);
    using var writer = new BinaryWriter(stream);
    writer.Write((ushort)0);
    writer.Write((ushort)1);
    writer.Write((ushort)frames.Count);

    var offset = 6 + frames.Count * 16;
    for (var index = 0; index < frames.Count; index++)
    {
        var size = sizes[index];
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(frames[index].Length);
        writer.Write(offset);
        offset += frames[index].Length;
    }

    foreach (var frame in frames) writer.Write(frame);
}
