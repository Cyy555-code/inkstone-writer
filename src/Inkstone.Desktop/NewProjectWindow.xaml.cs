using System.Windows;
using Inkstone.Core.Models;

namespace Inkstone.Desktop;

public partial class NewProjectWindow : Window
{
    public NewProjectWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => TitleBox.Focus();
    }

    public ProjectDocument? Result { get; private set; }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            ValidationText.Text = "请填写小说名称。";
            TitleBox.Focus();
            return;
        }

        Result = ProjectDocument.CreateBlank(title, PremiseBox.Text);
        DialogResult = true;
    }
}
