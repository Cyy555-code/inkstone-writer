using System.Windows;

namespace Inkstone.Desktop;

public partial class App : Application
{
    public App()
    {
        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(Window_Loaded),
            handledEventsToo: true);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window) return;

        if (window is not PublicationPreviewWindow
            && window.TryFindResource("GlassWindowBrush") is System.Windows.Media.Brush surfaceBrush)
        {
            window.Background = surfaceBrush;
        }

        GlassWindowBackdrop.Apply(window);
    }
}
