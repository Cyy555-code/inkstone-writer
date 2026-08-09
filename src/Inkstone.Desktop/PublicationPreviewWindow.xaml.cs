using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Microsoft.Win32;

namespace Inkstone.Desktop;

public partial class PublicationPreviewWindow : Window
{
    private readonly ProjectDocument _project;
    private readonly AdvancedExportOptions _options;
    private readonly FlowDocument _document;

    public PublicationPreviewWindow(ProjectDocument project, AdvancedExportOptions options)
    {
        InitializeComponent();
        _project = project;
        _options = options;
        _document = PublicationPreviewDocumentBuilder.Build(project, options);
        DocumentViewer.Document = _document;
        var chapters = AdvancedExportService.SelectChapters(project, options);
        PreviewMetaText.Text = $"{project.Title} · {chapters.Count} 章 · {chapters.Sum(chapter => ProofreadingService.CountWords(chapter.Content)):N0} 字";
        StatusText.Text = "使用底部页码和缩放工具检查分页";
    }

    private async void ExportPdf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出出版 PDF",
            FileName = SafeFileName(_project.Title),
            DefaultExt = ".pdf",
            Filter = "PDF 文档 (*.pdf)|*.pdf",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            IsEnabled = false;
            StatusText.Text = "正在生成 PDF…";
            var result = await PublicationPdfService.ExportAsync(_project, dialog.FileName, _options);
            StatusText.Text = $"PDF 已生成 · {result.ChapterCount} 章 · {result.WordCount:N0} 字";
        }
        catch (Exception error)
        {
            StatusText.Text = $"PDF 导出失败：{error.Message}";
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        try
        {
            var paginator = ((IDocumentPaginatorSource)_document).DocumentPaginator;
            paginator.PageSize = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
            dialog.PrintDocument(paginator, _project.Title);
            StatusText.Text = "打印任务已发送";
        }
        catch (Exception error)
        {
            StatusText.Text = $"打印失败：{error.Message}";
        }
    }

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var safe = new string(value.Where(character => !invalid.Contains(character)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(safe) ? "未命名作品" : safe;
    }
}
