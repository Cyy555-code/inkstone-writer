namespace Inkstone.Desktop;

public static class Program
{
    private const string WindowTitle = "砚台 · 小说写作工作台";
    private const string LoginWindowTitle = "砚台 · 本地身份";
    private const int RestoreWindow = 9;

    [STAThread]
    public static void Main()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WINDIR")))
        {
            var systemRoot = Environment.GetEnvironmentVariable("SystemRoot");
            Environment.SetEnvironmentVariable("WINDIR", string.IsNullOrWhiteSpace(systemRoot) ? @"C:\Windows" : systemRoot);
        }

        using var instanceMutex = new Mutex(true, @"Local\Inkstone.Desktop.Singleton", out var isFirstInstance);
        if (!isFirstInstance)
        {
            RestoreExistingWindow();
            return;
        }

        var application = new App();
        application.InitializeComponent();
        var storage = new Inkstone.Core.Services.ProjectStorage();
        var authService = new Inkstone.Core.Services.LocalAuthService(storage.DataDirectory);
        Inkstone.Core.Models.UserSession? session = null;
        try
        {
            session = authService.GetCurrentSessionAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // The identity page offers a non-destructive local profile rebuild path.
        }

        if (session is not null)
        {
            var mainWindow = new MainWindow(storage, authService, session);
            application.Run(mainWindow);
            return;
        }

        application.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        var workspaceOpened = false;
        var loginWindow = new LoginWindow(authService);
        loginWindow.LocalWorkspaceRequested += (_, _) =>
        {
            if (workspaceOpened) return;
            workspaceOpened = true;

            var mainWindow = new MainWindow(storage, authService, loginWindow.CurrentSession);
            application.MainWindow = mainWindow;
            application.ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
            mainWindow.Show();
            loginWindow.Close();
        };
        loginWindow.Closed += (_, _) =>
        {
            if (!workspaceOpened) application.Shutdown();
        };
        application.Run(loginWindow);
    }

    private static void RestoreExistingWindow()
    {
        var window = FindWindow(null, WindowTitle);
        if (window == IntPtr.Zero) window = FindWindow(null, LoginWindowTitle);
        if (window == IntPtr.Zero) return;
        ShowWindow(window, RestoreWindow);
        SetForegroundWindow(window);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string windowName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
}
