using System.Windows;
using System.Windows.Controls;
using Inkstone.Core.Models;
using Microsoft.Win32;

namespace Inkstone.Desktop;

public partial class NovelProfileWindow : Window
{
    private string _coverData;
    private string _coverMimeType;
    private readonly WorkTypeDescriptor _workType;

    public NovelProfileWindow(ProjectDocument project)
        : this(project, WorkTypeCatalog.Get(project.WorkType))
    {
    }

    public NovelProfileWindow(ProjectDocument project, WorkTypeDescriptor workType)
    {
        InitializeComponent();
        _workType = workType;
        Title = $"编辑{workType.Label}资料";
        ProfileHeadingText.Text = $"编辑{workType.Label}资料";
        TitleLabel.Text = project.WorkType == WorkType.Novel ? "书名" : "作品名称";
        SynopsisLabel.Text = $"{workType.HomeDescriptionLabel} / 简介";
        TitleBox.Text = project.Title;
        AuthorBox.Text = project.Profile.Author;
        SelectGenre(project.Profile.Genre);
        TagsBox.Text = string.Join("、", project.Profile.Tags);
        SynopsisBox.Text = project.Profile.Synopsis;
        TargetWordCountBox.Text = project.Profile.TargetWordCount > 0 ? project.Profile.TargetWordCount.ToString() : string.Empty;
        DeadlinePicker.SelectedDate = project.Profile.Deadline is { } deadline
            ? deadline.ToDateTime(TimeOnly.MinValue)
            : null;
        SelectStatus(project.Profile.SerializationStatus);
        _coverData = project.Profile.CoverImageData;
        _coverMimeType = project.Profile.CoverImageMimeType;
        RefreshCoverPreview();
    }

    public string ResultTitle { get; private set; } = string.Empty;
    public NovelProfile? ResultProfile { get; private set; }

    private void SelectStatus(string status)
    {
        StatusCombo.SelectedItem = StatusCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Content?.ToString(), status, StringComparison.Ordinal));
        StatusCombo.SelectedIndex = Math.Max(0, StatusCombo.SelectedIndex);
    }

    private void SelectGenre(string genre)
    {
        var normalized = genre?.Trim() ?? string.Empty;
        var item = GenreCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(candidate => string.Equals(candidate.Content?.ToString(), normalized, StringComparison.Ordinal));
        if (item is null && normalized.Length > 0)
        {
            item = new ComboBoxItem { Content = normalized };
            GenreCombo.Items.Add(item);
        }

        GenreCombo.SelectedItem = item;
        GenreCombo.SelectedIndex = Math.Max(0, GenreCombo.SelectedIndex);
    }

    private string SelectedGenre =>
        (GenreCombo.SelectedItem as ComboBoxItem)?.Content?.ToString()?.Trim() ?? string.Empty;

    private void PreviewField_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        RefreshCoverPreview();
    }

    private void GenreCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        Dispatcher.BeginInvoke(() => RefreshCoverPreview());
    }

    private void ChooseCover_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择作品封面",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|所有文件|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var imported = NovelCoverImage.Import(dialog.FileName);
            _coverData = imported.Data;
            _coverMimeType = imported.MimeType;
            RefreshCoverPreview(imported.Preview);
            StatusText.Text = string.Empty;
        }
        catch (Exception error)
        {
            StatusText.Text = error.Message;
        }
    }

    private void ResetCover_Click(object sender, RoutedEventArgs e)
    {
        _coverData = string.Empty;
        _coverMimeType = string.Empty;
        RefreshCoverPreview();
        StatusText.Text = string.Empty;
    }

    private void RefreshCoverPreview(System.Windows.Media.Imaging.BitmapSource? decoded = null)
    {
        var title = TitleBox?.Text.Trim();
        var genre = SelectedGenre;
        var author = AuthorBox?.Text.Trim();
        CoverTitlePreviewText.Text = string.IsNullOrWhiteSpace(title) ? "未命名作品" : title;
        CoverGenrePreviewText.Text = string.IsNullOrWhiteSpace(genre) ? _workType.Label : genre;
        CoverAuthorPreviewText.Text = string.IsNullOrWhiteSpace(author) ? "作者未署名" : author;
        var palette = NovelCoverImage.Palette(genre, title);
        CoverPreviewFrame.Background = new System.Windows.Media.SolidColorBrush(palette.Background);

        decoded ??= NovelCoverImage.Decode(_coverData);
        CoverPreviewImage.Source = decoded;
        CoverPreviewImage.Visibility = decoded is null ? Visibility.Collapsed : Visibility.Visible;
        GeneratedCoverPreview.Visibility = decoded is null ? Visibility.Visible : Visibility.Collapsed;
        ResetCoverButton.IsEnabled = decoded is not null;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        if (title.Length == 0)
        {
            StatusText.Text = "请填写作品名称。";
            TitleBox.Focus();
            return;
        }

        var targetWords = 0;
        if (!string.IsNullOrWhiteSpace(TargetWordCountBox.Text)
            && (!int.TryParse(TargetWordCountBox.Text.Trim(), out targetWords)
                || targetWords < 0
                || targetWords > NovelProfile.MaxTargetWordCount))
        {
            StatusText.Text = $"目标字数应在 0 到 {NovelProfile.MaxTargetWordCount:N0} 之间。";
            TargetWordCountBox.Focus();
            return;
        }

        var tags = TagsBox.Text
            .Split([',', '，', '、', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => tag.Length <= 24)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
        ResultTitle = title;
        ResultProfile = new NovelProfile
        {
            Author = AuthorBox.Text.Trim(),
            Genre = SelectedGenre,
            SerializationStatus = (StatusCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "连载中",
            Synopsis = SynopsisBox.Text.Trim(),
            Tags = tags,
            TargetWordCount = targetWords,
            Deadline = DeadlinePicker.SelectedDate is { } deadline ? DateOnly.FromDateTime(deadline) : null,
            CoverImageData = _coverData,
            CoverImageMimeType = _coverMimeType,
        };
        DialogResult = true;
    }
}
