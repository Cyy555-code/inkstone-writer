using System.Windows;
using Inkstone.Core.Models;

namespace Inkstone.Desktop;

public partial class AiTaskProfilesWindow : Window
{
    public AiTaskProfilesWindow(AiTaskProfiles profiles)
    {
        InitializeComponent();
        profiles = AiTaskProfiles.Normalize(profiles).Copy();
        ReviewModelBox.Text = profiles.Review.Model;
        ReviewPromptBox.Text = profiles.Review.CustomInstructions;
        ConsistencyModelBox.Text = profiles.Consistency.Model;
        ConsistencyPromptBox.Text = profiles.Consistency.CustomInstructions;
        OutlineModelBox.Text = profiles.Outline.Model;
        OutlinePromptBox.Text = profiles.Outline.CustomInstructions;
        InspirationModelBox.Text = profiles.Inspiration.Model;
        InspirationPromptBox.Text = profiles.Inspiration.CustomInstructions;
    }

    public AiTaskProfiles? Result { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Result = AiTaskProfiles.Normalize(new AiTaskProfiles
        {
            Review = new AiTaskProfile { Model = ReviewModelBox.Text, CustomInstructions = ReviewPromptBox.Text },
            Consistency = new AiTaskProfile { Model = ConsistencyModelBox.Text, CustomInstructions = ConsistencyPromptBox.Text },
            Outline = new AiTaskProfile { Model = OutlineModelBox.Text, CustomInstructions = OutlinePromptBox.Text },
            Inspiration = new AiTaskProfile { Model = InspirationModelBox.Text, CustomInstructions = InspirationPromptBox.Text },
        }).Copy();
        DialogResult = true;
    }
}
