using System.IO;
using System.Windows;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Microsoft.Win32;

namespace Inkstone.Desktop;

public partial class BackupSettingsWindow : Window
{
    private readonly string _defaultDirectory;

    public BackupSettingsWindow(BackupSettings settings, string defaultDirectory)
    {
        InitializeComponent();
        _defaultDirectory = Path.GetFullPath(defaultDirectory);
        DirectoryBox.Text = string.IsNullOrWhiteSpace(settings.DirectoryPath)
            ? _defaultDirectory
            : settings.DirectoryPath;
        RetentionBox.Text = settings.RetentionCount.ToString();
        DefaultDirectoryText.Text = $"默认位置：{_defaultDirectory}";
    }

    public BackupSettings? Result { get; private set; }
    public bool CopyExistingBackups => CopyExistingCheckBox.IsChecked == true;

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择砚台自动备份文件夹",
            Multiselect = false,
            InitialDirectory = Directory.Exists(DirectoryBox.Text.Trim()) ? DirectoryBox.Text.Trim() : _defaultDirectory,
        };
        if (dialog.ShowDialog(this) == true) DirectoryBox.Text = dialog.FolderName;
    }

    private void UseDefault_Click(object sender, RoutedEventArgs e) => DirectoryBox.Text = _defaultDirectory;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(RetentionBox.Text.Trim(), out var retention)
            || retention is < BackupSettings.MinimumRetentionCount or > BackupSettings.MaximumRetentionCount)
        {
            StatusText.Text = $"版本数量需要设置为 {BackupSettings.MinimumRetentionCount} 到 {BackupSettings.MaximumRetentionCount}。";
            RetentionBox.Focus();
            RetentionBox.SelectAll();
            return;
        }

        try
        {
            var directory = Path.GetFullPath(DirectoryBox.Text.Trim());
            BackupSettingsStore.ValidateDirectory(directory);
            Result = new BackupSettings
            {
                DirectoryPath = string.Equals(directory.TrimEnd(Path.DirectorySeparatorChar), _defaultDirectory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : directory,
                RetentionCount = retention,
            };
            DialogResult = true;
        }
        catch (Exception error)
        {
            StatusText.Text = $"该目录暂时不可用：{error.Message}";
        }
    }
}
