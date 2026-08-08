using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Microsoft.Win32;

namespace Inkstone.Desktop;

public partial class SeriesLibraryWindow : Window
{
    private readonly LibraryDocument _library;
    private readonly ProjectDocument _activeProject;
    private SeriesDocument? _selectedSeries;
    private KnowledgeEntry? _editingEntry;
    private bool _isNewEntry;
    private bool _refreshing;
    private string _avatarData = string.Empty;
    private string _avatarMimeType = string.Empty;

    public SeriesLibraryWindow(LibraryDocument library, ProjectDocument activeProject)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _activeProject = activeProject ?? throw new ArgumentNullException(nameof(activeProject));
        InitializeComponent();
        RefreshAll();
    }

    public event EventHandler? Changed;

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyResponsiveLayout();
        Opacity = 0;
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
        });
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

    private void ApplyResponsiveLayout()
    {
        if (SeriesColumn is null) return;
        var compactWidth = ActualWidth > 0 && ActualWidth < 950;
        var compactHeight = ActualHeight > 0 && ActualHeight < 680;
        SeriesColumn.Width = new GridLength(compactWidth ? 178 : 210);
        KnowledgeColumn.Width = new GridLength(compactWidth ? 242 : 300);
        DetailTitlePanel.Visibility = compactWidth ? Visibility.Collapsed : Visibility.Visible;
        SeriesListRow.Height = new GridLength(compactHeight ? 92 : 150);
        SeriesDescriptionBox.Height = compactHeight ? 44 : 58;
    }

    private void RefreshAll()
    {
        _refreshing = true;
        try
        {
            RefreshSeriesList();
            RefreshSeriesEditor();
            RefreshMembership();
            RefreshKnowledgeFilters();
            RefreshKnowledgeList();
            RefreshPrivateKnowledge();
            RefreshRelationships();
            RefreshHeader();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshSeriesList()
    {
        var selectedId = _selectedSeries?.Id ?? _library.ActiveSeriesId;
        var items = _library.Series
            .Select(series => new SeriesListItem(series))
            .ToList();
        SeriesList.ItemsSource = items;
        SeriesList.SelectedItem = items.FirstOrDefault(item => item.Series.Id == selectedId) ?? items.FirstOrDefault();
        _selectedSeries = (SeriesList.SelectedItem as SeriesListItem)?.Series;
        _library.ActiveSeriesId = _selectedSeries?.Id ?? string.Empty;
    }

    private void RefreshSeriesEditor()
    {
        var enabled = _selectedSeries is not null;
        SeriesEditorPanel.IsEnabled = enabled;
        SeriesNameBox.Text = _selectedSeries?.Name ?? string.Empty;
        SeriesDescriptionBox.Text = _selectedSeries?.Description ?? string.Empty;
    }

    private void RefreshMembership()
    {
        ProjectMembershipList.ItemsSource = _library.Projects
            .Select(project => new SeriesProjectListItem(
                project.Id,
                project.Title,
                _selectedSeries is not null && project.SeriesId == _selectedSeries.Id))
            .ToList();
        ProjectMembershipList.IsEnabled = _selectedSeries is not null;
    }

    private void RefreshKnowledgeFilters()
    {
        var selectedTag = KnowledgeTagFilter.SelectedItem?.ToString() ?? "全部标签";
        var tags = new[] { "全部标签" }
            .Concat((_selectedSeries?.KnowledgeEntries ?? [])
                .SelectMany(entry => entry.Tags)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(tag => tag, StringComparer.CurrentCultureIgnoreCase))
            .ToList();
        KnowledgeTagFilter.ItemsSource = tags;
        KnowledgeTagFilter.SelectedItem = tags.Contains(selectedTag, StringComparer.CurrentCultureIgnoreCase)
            ? tags.First(tag => string.Equals(tag, selectedTag, StringComparison.CurrentCultureIgnoreCase))
            : tags[0];
    }

    private void RefreshKnowledgeList()
    {
        var selectedId = _editingEntry?.Id;
        var typeTag = (KnowledgeTypeFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var type = Enum.TryParse<KnowledgeEntryType>(typeTag, out var parsedType) ? parsedType : (KnowledgeEntryType?)null;
        var tag = KnowledgeTagFilter.SelectedItem?.ToString();
        if (tag == "全部标签") tag = null;
        var entries = _selectedSeries is null
            ? []
            : SeriesLibraryService.Search(_selectedSeries, KnowledgeSearchBox.Text, type, tag)
                .Select(entry => new SeriesKnowledgeListItem(entry))
                .ToList();
        KnowledgeList.ItemsSource = entries;
        KnowledgeList.SelectedItem = entries.FirstOrDefault(item => item.Entry.Id == selectedId);
        KnowledgeEmptyPanel.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        KnowledgeHeadingText.Text = _selectedSeries is null
            ? "共享资料"
            : $"共享资料 · {_selectedSeries.KnowledgeEntries.Count}";
    }

    private void RefreshPrivateKnowledge()
    {
        var canPromote = _selectedSeries is not null && _activeProject.SeriesId == _selectedSeries.Id;
        PrivateKnowledgeCombo.ItemsSource = canPromote ? _activeProject.KnowledgeEntries : [];
        PrivateKnowledgeCombo.SelectedIndex = canPromote && _activeProject.KnowledgeEntries.Count > 0 ? 0 : -1;
        PrivateKnowledgeCombo.IsEnabled = canPromote && _activeProject.KnowledgeEntries.Count > 0;
    }

    private void RefreshRelationships()
    {
        var options = (_selectedSeries?.KnowledgeEntries ?? [])
            .Select(entry => new KnowledgeOption(entry.Id, entry.Name))
            .OrderBy(option => option.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var sourceId = (RelationshipSourceCombo.SelectedItem as KnowledgeOption)?.Id;
        var targetId = (RelationshipTargetCombo.SelectedItem as KnowledgeOption)?.Id;
        RelationshipSourceCombo.ItemsSource = options;
        RelationshipTargetCombo.ItemsSource = options;
        RelationshipSourceCombo.SelectedItem = options.FirstOrDefault(option => option.Id == sourceId) ?? options.FirstOrDefault();
        RelationshipTargetCombo.SelectedItem = options.FirstOrDefault(option => option.Id == targetId)
            ?? options.Skip(1).FirstOrDefault()
            ?? options.FirstOrDefault();
        RelationshipList.ItemsSource = (_selectedSeries?.Relationships ?? [])
            .Select(relationship => new RelationshipListItem(relationship, _selectedSeries?.KnowledgeEntries ?? []))
            .ToList();
        DrawRelationshipGraph();
        DrawFamilyTree();
    }

    private void RefreshHeader()
    {
        if (_selectedSeries is null)
        {
            HeaderMetaText.Text = "新建一个系列，将多部小说和共用设定组织在一起";
            DetailMetaText.Text = "选择或新建系列后开始整理";
            return;
        }
        HeaderMetaText.Text = $"{_selectedSeries.Name} · {_selectedSeries.ProjectIds.Count} 部作品 · {_selectedSeries.KnowledgeEntries.Count} 条共享资料";
        DetailMetaText.Text = _editingEntry is null
            ? $"{_selectedSeries.Relationships.Count} 条人物与世界关系"
            : $"{KnowledgeTypeLabel(_editingEntry.Type)} · 更新于 {_editingEntry.UpdatedAt:MM-dd HH:mm}";
    }

    private void SeriesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        _selectedSeries = (SeriesList.SelectedItem as SeriesListItem)?.Series;
        _library.ActiveSeriesId = _selectedSeries?.Id ?? string.Empty;
        ClearEntryEditor();
        RefreshAll();
    }

    private void NewSeries_Click(object sender, RoutedEventArgs e)
    {
        _selectedSeries = SeriesLibraryService.CreateSeries(_library, "新系列");
        NotifyChanged("已创建新系列，请补充名称和简介。", refreshAll: true);
        SeriesNameBox.Focus();
        SeriesNameBox.SelectAll();
    }

    private void SaveSeries_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSeries is null) return;
        if (SeriesNameBox.Text.Trim().Length == 0)
        {
            WindowStatusText.Text = "系列名称不能为空。";
            SeriesNameBox.Focus();
            return;
        }
        SeriesLibraryService.RenameSeries(_library, _selectedSeries.Id, SeriesNameBox.Text, SeriesDescriptionBox.Text);
        NotifyChanged("系列信息已保存。", refreshAll: true);
    }

    private void DeleteSeries_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSeries is null) return;
        var name = _selectedSeries.Name;
        if (MessageBox.Show(this,
                $"删除“{name}”会移除其共享资料和关系，但不会删除系列中的小说。是否继续？",
                "删除系列", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        SeriesLibraryService.DeleteSeries(_library, _selectedSeries.Id);
        _selectedSeries = null;
        ClearEntryEditor();
        NotifyChanged($"已删除“{name}”。", refreshAll: true);
    }

    private void ProjectMembership_Click(object sender, RoutedEventArgs e)
    {
        if (_refreshing || _selectedSeries is null || sender is not CheckBox checkBox) return;
        var projectId = checkBox.Tag?.ToString() ?? string.Empty;
        if (checkBox.IsChecked == true)
            SeriesLibraryService.AddProject(_library, _selectedSeries.Id, projectId);
        else
            SeriesLibraryService.RemoveProject(_library, _selectedSeries.Id, projectId);
        NotifyChanged("系列作品已更新。", refreshAll: true);
    }

    private void KnowledgeFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing || KnowledgeList is null) return;
        RefreshKnowledgeList();
    }

    private void KnowledgeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || KnowledgeList.SelectedItem is not SeriesKnowledgeListItem item) return;
        OpenEntryEditor(item.Entry, isNew: false);
    }

    private void NewEntry_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSeries is null)
        {
            WindowStatusText.Text = "请先新建或选择一个系列。";
            return;
        }
        OpenEntryEditor(new KnowledgeEntry(), isNew: true);
    }

    private void OpenEntryEditor(KnowledgeEntry entry, bool isNew)
    {
        _editingEntry = entry;
        _isNewEntry = isNew;
        _avatarData = entry.AvatarImageData;
        _avatarMimeType = entry.AvatarImageMimeType;
        EntryTypeCombo.SelectedIndex = entry.Type switch
        {
            KnowledgeEntryType.Location => 1,
            KnowledgeEntryType.Faction => 2,
            KnowledgeEntryType.WorldRule => 3,
            _ => 0,
        };
        EntryNameBox.Text = entry.Name;
        EntrySummaryBox.Text = entry.Summary;
        EntryAliasesBox.Text = string.Join("，", entry.Aliases);
        EntryTagsBox.Text = string.Join("，", entry.Tags);
        EntryCustomFieldsBox.Text = string.Join(Environment.NewLine, entry.CustomFields.Select(field => $"{field.Name}：{field.Value}"));
        EntryNotesBox.Text = entry.Notes;
        DeleteEntryButton.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        EntryStatusText.Text = isNew ? "填写后保存到系列共享资料库" : "修改不会影响作品私有资料";
        DetailHeadingText.Text = isNew ? "新建共享资料" : entry.Name;
        EntryEditorPanel.IsEnabled = true;
        UpdateAvatarPreview();
        RefreshHeader();
        DetailTab.IsChecked = true;
        AnimateSurface(DetailSurface);
        EntryNameBox.Focus();
    }

    private void ClearEntryEditor()
    {
        _editingEntry = null;
        _isNewEntry = false;
        _avatarData = string.Empty;
        _avatarMimeType = string.Empty;
        DetailHeadingText.Text = "资料详情";
        EntryNameBox.Clear();
        EntrySummaryBox.Clear();
        EntryAliasesBox.Clear();
        EntryTagsBox.Clear();
        EntryCustomFieldsBox.Clear();
        EntryNotesBox.Clear();
        EntryEditorPanel.IsEnabled = _selectedSeries is not null;
        DeleteEntryButton.Visibility = Visibility.Collapsed;
        EntryStatusText.Text = _selectedSeries is null ? "请先选择系列" : "新建或选择一条共享资料";
        UpdateAvatarPreview();
    }

    private void SaveEntry_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSeries is null || _editingEntry is null) return;
        var name = EntryNameBox.Text.Trim();
        if (name.Length == 0)
        {
            EntryStatusText.Text = "名称不能为空。";
            EntryNameBox.Focus();
            return;
        }

        var entry = _editingEntry;
        entry.Type = Enum.TryParse<KnowledgeEntryType>((EntryTypeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var type)
            ? type : KnowledgeEntryType.Character;
        entry.Name = name;
        entry.Summary = EntrySummaryBox.Text.Trim();
        entry.Aliases = SplitValues(EntryAliasesBox.Text);
        entry.Tags = SplitValues(EntryTagsBox.Text).Take(20).ToList();
        entry.CustomFields = ParseCustomFields(EntryCustomFieldsBox.Text);
        entry.Notes = EntryNotesBox.Text.Trim();
        entry.AvatarImageData = _avatarData;
        entry.AvatarImageMimeType = _avatarMimeType;
        entry.UpdatedAt = DateTimeOffset.Now;
        if (_isNewEntry) _selectedSeries.KnowledgeEntries.Add(entry);
        _isNewEntry = false;
        NotifyChanged($"“{entry.Name}”已保存。", refreshAll: true);
        OpenEntryEditor(entry, isNew: false);
    }

    private void DeleteEntry_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSeries is null || _editingEntry is null || _isNewEntry) return;
        var name = _editingEntry.Name;
        if (MessageBox.Show(this,
                $"删除“{name}”时，与它相连的关系也会一并删除。是否继续？",
                "删除共享资料", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        SeriesLibraryService.DeleteEntry(_library, _selectedSeries.Id, _editingEntry.Id);
        ClearEntryEditor();
        NotifyChanged($"已删除“{name}”。", refreshAll: true);
    }

    private void ChooseAvatar_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择资料头像",
            Filter = "图片文件|*.png;*.jpg;*.jpeg|PNG 图片|*.png|JPEG 图片|*.jpg;*.jpeg",
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true) return;
        var info = new FileInfo(dialog.FileName);
        if (info.Length > 3_000_000)
        {
            EntryStatusText.Text = "图片超过 3 MB，请先压缩后再选择。";
            return;
        }
        var extension = System.IO.Path.GetExtension(dialog.FileName).ToLowerInvariant();
        _avatarMimeType = extension == ".png" ? "image/png" : "image/jpeg";
        _avatarData = Convert.ToBase64String(File.ReadAllBytes(dialog.FileName));
        UpdateAvatarPreview();
        EntryStatusText.Text = "头像已选择，保存资料后生效。";
    }

    private void RemoveAvatar_Click(object sender, RoutedEventArgs e)
    {
        _avatarData = string.Empty;
        _avatarMimeType = string.Empty;
        UpdateAvatarPreview();
        EntryStatusText.Text = "头像将在保存后移除。";
    }

    private void UpdateAvatarPreview()
    {
        AvatarInitialText.Text = InitialFor(EntryNameBox?.Text, "人");
        AvatarImage.Source = DecodeImage(_avatarData);
        RemoveAvatarButton.IsEnabled = _avatarData.Length > 0;
    }

    private void PromoteEntry_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSeries is null || PrivateKnowledgeCombo.SelectedItem is not KnowledgeEntry entry) return;
        var promoted = SeriesLibraryService.PromoteProjectEntry(_library, _activeProject.Id, entry.Id);
        if (promoted is null)
        {
            WindowStatusText.Text = "当前作品需要先加入所选系列。";
            return;
        }
        _editingEntry = promoted;
        NotifyChanged($"“{promoted.Name}”已提升为系列共享资料。", refreshAll: true);
        OpenEntryEditor(promoted, isNew: false);
    }

    private void SurfaceTab_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton button || DetailSurface is null) return;
        var target = button.Tag?.ToString() switch
        {
            "Graph" => (FrameworkElement)GraphSurface,
            "Family" => FamilySurface,
            _ => DetailSurface,
        };
        DetailSurface.Visibility = target == DetailSurface ? Visibility.Visible : Visibility.Collapsed;
        GraphSurface.Visibility = target == GraphSurface ? Visibility.Visible : Visibility.Collapsed;
        FamilySurface.Visibility = target == FamilySurface ? Visibility.Visible : Visibility.Collapsed;
        if (target == GraphSurface) DrawRelationshipGraph();
        if (target == FamilySurface) DrawFamilyTree();
        AnimateSurface(target);
    }

    private void AddRelationship_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSeries is null
            || RelationshipSourceCombo.SelectedItem is not KnowledgeOption source
            || RelationshipTargetCombo.SelectedItem is not KnowledgeOption target) return;
        var type = Enum.TryParse<KnowledgeRelationshipType>(
            (RelationshipTypeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var parsed)
            ? parsed : KnowledgeRelationshipType.Other;
        try
        {
            SeriesLibraryService.AddRelationship(
                _library, _selectedSeries.Id, source.Id, target.Id, type, RelationshipLabelBox.Text);
            RelationshipLabelBox.Clear();
            RelationshipStatusText.Text = "关系已添加。";
            NotifyChanged("系列关系已更新。", refreshAll: false);
            RefreshRelationships();
            RefreshHeader();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            RelationshipStatusText.Text = error.Message;
        }
    }

    private void DeleteRelationship_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSeries is null || sender is not Button button) return;
        if (!SeriesLibraryService.RemoveRelationship(_library, _selectedSeries.Id, button.Tag?.ToString() ?? string.Empty)) return;
        NotifyChanged("关系已删除。", refreshAll: false);
        RefreshRelationships();
        RefreshHeader();
    }

    private void DrawRelationshipGraph()
    {
        if (RelationshipCanvas is null) return;
        RelationshipCanvas.Children.Clear();
        if (_selectedSeries is null || _selectedSeries.KnowledgeEntries.Count == 0)
        {
            AddEmptyCanvasMessage(RelationshipCanvas, "新建共享资料后，关系图会显示在这里。", 700, 430);
            return;
        }

        var entries = _selectedSeries.KnowledgeEntries;
        const double nodeWidth = 124;
        const double nodeHeight = 54;
        const double horizontalGap = 42;
        const double verticalGap = 50;
        var columns = Math.Max(2, (int)Math.Ceiling(Math.Sqrt(entries.Count)));
        var positions = new Dictionary<string, Point>(StringComparer.Ordinal);
        for (var index = 0; index < entries.Count; index++)
        {
            var row = index / columns;
            var column = index % columns;
            positions[entries[index].Id] = new Point(28 + column * (nodeWidth + horizontalGap), 28 + row * (nodeHeight + verticalGap));
        }
        RelationshipCanvas.Width = Math.Max(700, 56 + columns * (nodeWidth + horizontalGap));
        RelationshipCanvas.Height = Math.Max(430, 70 + Math.Ceiling(entries.Count / (double)columns) * (nodeHeight + verticalGap));

        foreach (var relationship in _selectedSeries.Relationships)
        {
            if (!positions.TryGetValue(relationship.SourceEntryId, out var source)
                || !positions.TryGetValue(relationship.TargetEntryId, out var target)) continue;
            DrawConnection(RelationshipCanvas, source, target, nodeWidth, nodeHeight, relationship.Type, RelationshipTypeLabel(relationship.Type, relationship.Label));
        }
        foreach (var entry in entries)
            AddGraphNode(RelationshipCanvas, entry, positions[entry.Id], nodeWidth, nodeHeight);
    }

    private void DrawFamilyTree()
    {
        if (FamilyCanvas is null) return;
        FamilyCanvas.Children.Clear();
        var characters = (_selectedSeries?.KnowledgeEntries ?? [])
            .Where(entry => entry.Type == KnowledgeEntryType.Character)
            .ToList();
        if (_selectedSeries is null || characters.Count == 0)
        {
            AddEmptyCanvasMessage(FamilyCanvas, "添加人物和家谱关系后，会自动生成分层家谱。", 700, 480);
            return;
        }

        var characterIds = characters.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        var parents = _selectedSeries.Relationships
            .Where(item => item.Type == KnowledgeRelationshipType.Parent
                && characterIds.Contains(item.SourceEntryId)
                && characterIds.Contains(item.TargetEntryId))
            .ToList();
        var levels = characters.ToDictionary(entry => entry.Id, _ => 0, StringComparer.Ordinal);
        for (var pass = 0; pass < characters.Count; pass++)
        {
            var changed = false;
            foreach (var relationship in parents)
            {
                var desired = Math.Min(characters.Count - 1, levels[relationship.SourceEntryId] + 1);
                if (levels[relationship.TargetEntryId] >= desired) continue;
                levels[relationship.TargetEntryId] = desired;
                changed = true;
            }
            if (!changed) break;
        }

        const double nodeWidth = 126;
        const double nodeHeight = 52;
        const double horizontalGap = 42;
        const double verticalGap = 72;
        var grouped = characters.GroupBy(entry => levels[entry.Id]).OrderBy(group => group.Key).ToList();
        var maximumColumns = Math.Max(1, grouped.Max(group => group.Count()));
        var canvasWidth = Math.Max(360, 70 + maximumColumns * (nodeWidth + horizontalGap));
        var positions = new Dictionary<string, Point>(StringComparer.Ordinal);
        foreach (var group in grouped)
        {
            var items = group.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var rowWidth = items.Count * nodeWidth + Math.Max(0, items.Count - 1) * horizontalGap;
            var startX = (canvasWidth - rowWidth) / 2;
            for (var index = 0; index < items.Count; index++)
                positions[items[index].Id] = new Point(startX + index * (nodeWidth + horizontalGap), 28 + group.Key * (nodeHeight + verticalGap));
        }
        FamilyCanvas.Width = canvasWidth;
        FamilyCanvas.Height = Math.Max(480, 80 + (grouped.Max(group => group.Key) + 1) * (nodeHeight + verticalGap));
        foreach (var relationship in _selectedSeries.Relationships.Where(item =>
                     item.Type is KnowledgeRelationshipType.Parent or KnowledgeRelationshipType.Spouse or KnowledgeRelationshipType.Sibling))
        {
            if (!positions.TryGetValue(relationship.SourceEntryId, out var source)
                || !positions.TryGetValue(relationship.TargetEntryId, out var target)) continue;
            DrawConnection(FamilyCanvas, source, target, nodeWidth, nodeHeight, relationship.Type, RelationshipTypeLabel(relationship.Type, relationship.Label));
        }
        foreach (var entry in characters)
            AddGraphNode(FamilyCanvas, entry, positions[entry.Id], nodeWidth, nodeHeight);
    }

    private void DrawConnection(
        Canvas canvas,
        Point source,
        Point target,
        double nodeWidth,
        double nodeHeight,
        KnowledgeRelationshipType type,
        string label)
    {
        var start = new Point(source.X + nodeWidth / 2, source.Y + nodeHeight / 2);
        var end = new Point(target.X + nodeWidth / 2, target.Y + nodeHeight / 2);
        var brush = RelationshipBrush(type);
        canvas.Children.Add(new Line
        {
            X1 = start.X,
            Y1 = start.Y,
            X2 = end.X,
            Y2 = end.Y,
            Stroke = brush,
            StrokeThickness = type == KnowledgeRelationshipType.Parent ? 2 : 1.4,
            StrokeDashArray = type is KnowledgeRelationshipType.Rival or KnowledgeRelationshipType.Other
                ? new DoubleCollection([4, 3]) : null,
        });
        if (label.Length == 0) return;
        var text = new TextBlock
        {
            Text = label,
            FontSize = 8,
            Foreground = brush,
            Background = (Brush)FindResource("PaperSoftBrush"),
            Padding = new Thickness(4, 2, 4, 2),
        };
        Canvas.SetLeft(text, (start.X + end.X) / 2 - 18);
        Canvas.SetTop(text, (start.Y + end.Y) / 2 - 10);
        canvas.Children.Add(text);
    }

    private void AddGraphNode(Canvas canvas, KnowledgeEntry entry, Point point, double width, double height)
    {
        var border = new Border
        {
            Width = width,
            Height = height,
            Padding = new Thickness(9, 7, 9, 7),
            Background = Brushes.White,
            BorderBrush = EntryAccentBrush(entry.Type),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        panel.Children.Add(new TextBlock
        {
            Text = KnowledgeTypeLabel(entry.Type),
            Margin = new Thickness(0, 4, 0, 0),
            FontSize = 8,
            Foreground = EntryAccentBrush(entry.Type),
        });
        border.Child = panel;
        Canvas.SetLeft(border, point.X);
        Canvas.SetTop(border, point.Y);
        canvas.Children.Add(border);
    }

    private void AddEmptyCanvasMessage(Canvas canvas, string message, double width, double height)
    {
        canvas.Width = width;
        canvas.Height = height;
        var text = new TextBlock
        {
            Text = message,
            Foreground = (Brush)FindResource("InkFaintBrush"),
            FontSize = 10,
        };
        Canvas.SetLeft(text, 30);
        Canvas.SetTop(text, 28);
        canvas.Children.Add(text);
    }

    private void NotifyChanged(string message, bool refreshAll)
    {
        WindowStatusText.Text = message;
        Changed?.Invoke(this, EventArgs.Empty);
        if (refreshAll) RefreshAll();
    }

    private void AnimateSurface(FrameworkElement target)
    {
        target.Opacity = 0;
        target.RenderTransform = new TranslateTransform(8, 0);
        var ease = (IEasingFunction)FindResource("InterfaceEase");
        target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        ((TranslateTransform)target.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }

    private Brush RelationshipBrush(KnowledgeRelationshipType type) => type switch
    {
        KnowledgeRelationshipType.Parent => (Brush)FindResource("TealBrush"),
        KnowledgeRelationshipType.Spouse => (Brush)FindResource("AccentBrush"),
        KnowledgeRelationshipType.Sibling => (Brush)FindResource("AmberBrush"),
        KnowledgeRelationshipType.Rival => (Brush)FindResource("AccentBrush"),
        _ => (Brush)FindResource("InkFaintBrush"),
    };

    private Brush EntryAccentBrush(KnowledgeEntryType type) => type switch
    {
        KnowledgeEntryType.Location => (Brush)FindResource("AmberBrush"),
        KnowledgeEntryType.Faction => (Brush)FindResource("AccentBrush"),
        KnowledgeEntryType.WorldRule => (Brush)FindResource("InkSoftBrush"),
        _ => (Brush)FindResource("TealBrush"),
    };

    private static List<string> SplitValues(string value) => value
        .Split([',', '，', '、', ';', '；'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    private static List<KnowledgeCustomField> ParseCustomFields(string value)
    {
        var fields = new List<KnowledgeCustomField>();
        foreach (var line in value.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOfAny(['：', ':']);
            if (separator <= 0) continue;
            var name = line[..separator].Trim();
            if (name.Length == 0) continue;
            fields.Add(new KnowledgeCustomField { Name = name, Value = line[(separator + 1)..].Trim() });
        }
        return fields.GroupBy(field => field.Name, StringComparer.CurrentCultureIgnoreCase).Select(group => group.First()).ToList();
    }

    private static ImageSource? DecodeImage(string data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(data));
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static string InitialFor(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim()[..1];

    internal static string KnowledgeTypeLabel(KnowledgeEntryType type) => type switch
    {
        KnowledgeEntryType.Location => "地点",
        KnowledgeEntryType.Faction => "势力",
        KnowledgeEntryType.WorldRule => "世界规则",
        _ => "人物",
    };

    internal static string RelationshipTypeLabel(KnowledgeRelationshipType type, string? customLabel = null)
    {
        if (!string.IsNullOrWhiteSpace(customLabel)) return customLabel.Trim();
        return type switch
        {
            KnowledgeRelationshipType.Parent => "父母 → 子女",
            KnowledgeRelationshipType.Spouse => "配偶",
            KnowledgeRelationshipType.Sibling => "兄弟姐妹",
            KnowledgeRelationshipType.Ally => "盟友",
            KnowledgeRelationshipType.Rival => "对手",
            KnowledgeRelationshipType.Mentor => "导师",
            KnowledgeRelationshipType.Member => "成员",
            _ => "其他",
        };
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

public sealed class SeriesListItem
{
    public SeriesListItem(SeriesDocument series)
    {
        Series = series;
        Name = series.Name;
        Meta = $"{series.ProjectIds.Count} 部作品 · {series.KnowledgeEntries.Count} 条资料";
    }

    public SeriesDocument Series { get; }
    public string Name { get; }
    public string Meta { get; }
}

public sealed record SeriesProjectListItem(string Id, string Title, bool IsMember);

public sealed record KnowledgeOption(string Id, string Name);

public sealed class SeriesKnowledgeListItem
{
    public SeriesKnowledgeListItem(KnowledgeEntry entry)
    {
        Entry = entry;
        Name = entry.Name;
        Initial = string.IsNullOrWhiteSpace(entry.Name) ? "?" : entry.Name.Trim()[..1];
        TypeLabel = SeriesLibraryWindow.KnowledgeTypeLabel(entry.Type);
        Summary = string.IsNullOrWhiteSpace(entry.Summary) ? "暂无摘要" : entry.Summary;
        TagText = entry.Tags.Count == 0 ? "未添加标签" : string.Join(" · ", entry.Tags);
        Avatar = Decode(entry.AvatarImageData);
        (AccentBrush, TintBrush) = entry.Type switch
        {
            KnowledgeEntryType.Location => (new SolidColorBrush(Color.FromRgb(155, 104, 28)), new SolidColorBrush(Color.FromRgb(255, 246, 228))),
            KnowledgeEntryType.Faction => (new SolidColorBrush(Color.FromRgb(201, 79, 66)), new SolidColorBrush(Color.FromRgb(255, 241, 239))),
            KnowledgeEntryType.WorldRule => (new SolidColorBrush(Color.FromRgb(88, 96, 91)), new SolidColorBrush(Color.FromRgb(238, 241, 239))),
            _ => (new SolidColorBrush(Color.FromRgb(32, 117, 107)), new SolidColorBrush(Color.FromRgb(234, 245, 242))),
        };
    }

    public KnowledgeEntry Entry { get; }
    public string Name { get; }
    public string Initial { get; }
    public string TypeLabel { get; }
    public string Summary { get; }
    public string TagText { get; }
    public ImageSource? Avatar { get; }
    public Brush AccentBrush { get; }
    public Brush TintBrush { get; }

    private static ImageSource? Decode(string data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(data));
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}

public sealed class RelationshipListItem
{
    public RelationshipListItem(KnowledgeRelationship relationship, IReadOnlyList<KnowledgeEntry> entries)
    {
        Id = relationship.Id;
        var source = entries.FirstOrDefault(entry => entry.Id == relationship.SourceEntryId)?.Name ?? "未知资料";
        var target = entries.FirstOrDefault(entry => entry.Id == relationship.TargetEntryId)?.Name ?? "未知资料";
        Title = $"{source}  ·  {target}";
        Detail = SeriesLibraryWindow.RelationshipTypeLabel(relationship.Type, relationship.Label);
    }

    public string Id { get; }
    public string Title { get; }
    public string Detail { get; }
}
