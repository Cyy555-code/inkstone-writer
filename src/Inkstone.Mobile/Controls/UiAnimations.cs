namespace Inkstone.Mobile.Controls;

public static class UiAnimations
{
    private const int PageTransitionMilliseconds = 220;
    private static readonly SemaphoreSlim NavigationGate = new(1, 1);
    private static readonly string[] PrimaryRoutes = ["write", "review", "settings"];

    public static void Tap(VisualElement element)
    {
        element.AbortAnimation("tap-feedback");
        element.Scale = 1;

        var animation = new Animation();
        animation.Add(0, 0.35, new Animation(
            value => element.Scale = value,
            1,
            0.96,
            Easing.CubicOut));
        animation.Add(0.35, 1, new Animation(
            value => element.Scale = value,
            0.96,
            1,
            Easing.CubicOut));
        animation.Commit(
            element,
            "tap-feedback",
            16,
            120,
            Easing.Linear,
            (_, _) => element.Scale = 1);
    }

    public static void Reveal(VisualElement element, double offset = 10, uint duration = 260)
    {
        element.AbortAnimation("reveal");
        element.Opacity = 0;
        element.TranslationY = offset;

        var animation = new Animation();
        animation.Add(0, 1, new Animation(
            value => element.Opacity = value,
            0,
            1,
            Easing.CubicOut));
        animation.Add(0, 1, new Animation(
            value => element.TranslationY = value,
            offset,
            0,
            Easing.CubicOut));
        animation.Commit(
            element,
            "reveal",
            16,
            duration,
            Easing.Linear,
            (_, _) =>
            {
                element.Opacity = 1;
                element.TranslationY = 0;
            });
    }

    public static async Task NavigateAsync(
        Element context,
        string route,
        VisualElement? source = null,
        int direction = 0)
    {
        if (Shell.Current is not Shell shell)
            return;

        var page = FindContentPage(context) ?? shell.CurrentPage as ContentPage;
        if (page is null
            || page.Window is null
            || page.Handler is null)
            return;

        // Drop repeated taps instead of queueing navigation that is already stale.
        if (!NavigationGate.Wait(0)) return;

        try
        {
            if (source is not null) Tap(source);

            var destinationSegment = LastRouteSegment(route);
            if (Array.IndexOf(PrimaryRoutes, destinationSegment) >= 0)
            {
                var wasPrimaryPage = shell.CurrentPage is PrimaryWorkspacePage;
                if (!wasPrimaryPage)
                    await shell.GoToAsync("//main/write", false);

                if (shell.CurrentPage is PrimaryWorkspacePage primaryPage)
                    await primaryPage.SelectSectionAsync(
                        destinationSegment,
                        animate: wasPrimaryPage);
                return;
            }

            if (IsCurrentAbsoluteRoute(shell, route)) return;

            _ = direction;
            await shell.GoToAsync(route, true);
            if (IsShellSectionRoute(route))
                await Task.Delay(PageTransitionMilliseconds);
        }
        catch (ObjectDisposedException)
        {
            // Android can dispose the activity while a tap is still being dispatched.
        }
        catch (OperationCanceledException)
        {
            // Navigation can be cancelled while the app moves to the background.
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"Navigation to '{route}' was interrupted: {error.Message}");
        }
        finally
        {
            NavigationGate.Release();
        }
    }

    public static Task NavigateAsync(string route)
    {
        return Shell.Current is Shell shell
            && shell.CurrentPage is ContentPage page
            ? NavigateAsync(page, route)
            : Task.CompletedTask;
    }

    public static async Task<bool> WaitForNavigationSettledAsync(ContentPage page)
    {
        if (NavigationGate.CurrentCount == 0)
            await Task.Delay(PageTransitionMilliseconds);
        else
            await Task.Yield();

        return page.Window is not null
            && page.Handler is not null
            && ReferenceEquals(Shell.Current?.CurrentPage, page);
    }

    public static bool HandleMainRootBack(ContentPage page, string activeRoute)
    {
        var targetRoute = activeRoute == "account"
            ? "settings"
            : activeRoute == "write" || activeRoute == "profile"
                ? string.Empty
                : "write";
        if (targetRoute.Length == 0) return false;

        _ = NavigateAsync(page, $"//main/{targetRoute}", direction: -1);
        return true;
    }

    private static bool IsShellSectionRoute(string route) =>
        route.StartsWith("//main/", StringComparison.Ordinal);

    private static string LastRouteSegment(string? route)
    {
        if (string.IsNullOrWhiteSpace(route)) return string.Empty;
        var end = route.IndexOfAny(['?', '#']);
        var path = (end >= 0 ? route[..end] : route).TrimEnd('/');
        var separator = path.LastIndexOf('/');
        return separator >= 0 ? path[(separator + 1)..] : path;
    }

    private static bool IsCurrentAbsoluteRoute(Shell shell, string route)
    {
        if (!route.StartsWith("//", StringComparison.Ordinal)) return false;
        var current = shell.CurrentState?.Location.OriginalString;
        return string.Equals(
            current?.Trim('/'),
            route.Trim('/'),
            StringComparison.OrdinalIgnoreCase);
    }

    private static ContentPage? FindContentPage(Element context)
    {
        Element? current = context;
        while (current is not null && current is not ContentPage)
            current = current.Parent;
        return current as ContentPage;
    }

    public static void Rotate(VisualElement element, double target)
    {
        element.AbortAnimation("rotate");
        var start = element.Rotation;
        var delta = (target - start + 540) % 360 - 180;
        var end = start + delta;

        new Animation(
            value => element.Rotation = value,
            start,
            end,
            Easing.CubicInOut)
            .Commit(
                element,
                "rotate",
                16,
                220,
                Easing.Linear,
                (_, _) => element.Rotation = target);
    }

    public static void ShowSheet(VisualElement overlay, VisualElement backdrop, VisualElement sheet)
    {
        overlay.IsVisible = true;
        backdrop.AbortAnimation("sheet-backdrop");
        sheet.AbortAnimation("sheet-panel");
        backdrop.Opacity = 0;
        sheet.TranslationY = Math.Max(sheet.HeightRequest, 320);

        new Animation(value => backdrop.Opacity = value, 0, 1, Easing.CubicOut)
            .Commit(backdrop, "sheet-backdrop", 16, 220);
        new Animation(value => sheet.TranslationY = value, sheet.TranslationY, 0, Easing.CubicOut)
            .Commit(
                sheet,
                "sheet-panel",
                16,
                300,
                Easing.Linear,
                (_, wasCancelled) =>
                {
                    if (!wasCancelled) sheet.TranslationY = 0;
                });
    }

    public static void HideSheet(VisualElement overlay, VisualElement backdrop, VisualElement sheet)
    {
        backdrop.AbortAnimation("sheet-backdrop");
        sheet.AbortAnimation("sheet-panel");
        var target = Math.Max(sheet.HeightRequest, 320);

        new Animation(value => backdrop.Opacity = value, backdrop.Opacity, 0, Easing.CubicIn)
            .Commit(backdrop, "sheet-backdrop", 16, 180);
        new Animation(value => sheet.TranslationY = value, sheet.TranslationY, target, Easing.CubicIn)
            .Commit(
                sheet,
                "sheet-panel",
                16,
                240,
                Easing.Linear,
                (_, wasCancelled) =>
                {
                    if (wasCancelled) return;
                    overlay.IsVisible = false;
                    backdrop.Opacity = 1;
                    sheet.TranslationY = 0;
                });
    }
}
