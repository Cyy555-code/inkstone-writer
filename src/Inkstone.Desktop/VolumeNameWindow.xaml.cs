using System.Windows;

namespace Inkstone.Desktop;

public partial class VolumeNameWindow : Window
{
    public VolumeNameWindow(string title, string actionText, string initialName = "")
    {
        InitializeComponent();
        Title = title;
        DialogTitle.Text = title;
        SubmitButton.Content = actionText;
        NameBox.Text = initialName;
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    public string ResultName { get; private set; } = string.Empty;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ValidationText.Text = "请填写分卷名称。";
            NameBox.Focus();
            return;
        }

        ResultName = name;
        DialogResult = true;
    }
}
