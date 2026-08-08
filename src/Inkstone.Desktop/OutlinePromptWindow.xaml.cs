using System.Windows;

namespace Inkstone.Desktop;

public partial class OutlinePromptWindow : Window
{
    public OutlinePromptWindow() => InitializeComponent();

    public string Genre => string.IsNullOrWhiteSpace(GenreBox.Text) ? "未指定" : GenreBox.Text.Trim();
    public string Constraints => string.IsNullOrWhiteSpace(ConstraintsBox.Text) ? "无" : ConstraintsBox.Text.Trim();
    public bool ReplaceExisting => ReplaceModeRadio.IsChecked == true;

    private void Generate_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
