using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Inkstone.Desktop;

/// <summary>Applies refined Windows 11 native title bar colors and rounded corners matching Inkstone's warm Xuan-paper palette.</summary>
internal static class GlassWindowBackdrop
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmncrpRound = 2;

    // Windows COLORREF format is 0x00BBGGRR
    // Caption: #F5F1E9 (Warm Xuan Top Bar) -> R=F5, G=F1, B=E9
    private const int CaptionColorRef = 0x00E9F1F5;
    // Title text: #1F1D1A (Deep Pine Ink) -> R=1F, G=1D, B=1A
    private const int TextColorRef = 0x001A1D1F;
    // Window border: #DDD6C9 (Warm Stone Hairline) -> R=DD, G=D6, B=C9
    private const int BorderColorRef = 0x00C9D6DD;

    public static void Apply(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        if (PresentationSource.FromVisual(window) is not HwndSource { Handle: not 0 } source)
        {
            window.Dispatcher.BeginInvoke(
                DispatcherPriority.ApplicationIdle,
                new Action(() => Apply(window)));
            return;
        }

        var cornerPreference = DwmncrpRound;
        _ = DwmSetWindowAttribute(source.Handle, DwmwaWindowCornerPreference, ref cornerPreference, sizeof(int));

        var captionColor = CaptionColorRef;
        _ = DwmSetWindowAttribute(source.Handle, DwmwaCaptionColor, ref captionColor, sizeof(int));

        var textColor = TextColorRef;
        _ = DwmSetWindowAttribute(source.Handle, DwmwaTextColor, ref textColor, sizeof(int));

        var borderColor = BorderColorRef;
        _ = DwmSetWindowAttribute(source.Handle, DwmwaBorderColor, ref borderColor, sizeof(int));
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);
}
