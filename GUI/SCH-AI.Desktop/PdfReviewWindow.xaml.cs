using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SchAi.Core.Models;
using SchAi.Data.Storage;

namespace SchAi.Desktop;

public partial class PdfReviewWindow : Window
{
    private readonly string _path;
    private readonly string _source;
    private readonly string _reviewer;
    private readonly PdfReviewDocument _document;
    private double _scale = 1;

    public PdfReviewWindow(string path, string source, string reviewer)
    {
        _path = path;
        _source = source;
        _reviewer = reviewer;
        _document = JsonFileStore.Read<PdfReviewDocument>(path) ?? throw new InvalidDataException("PDF 确认文件缺失。");
        InitializeComponent();
        SourceInitialized += (_, _) => Layout.WindowSizing.ApplyCompactSize(this);
        PageBox.ItemsSource = _document.Pages;
        PageBox.SelectedIndex = 0;
        RefreshCandidates();
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (CandidatesGrid is null) return;
        CommitEdits();
        ShowPage();
        RefreshCandidates();
    }

    private void ReviewViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ReviewBody is not null) ReviewBody.Height = Math.Max(480, e.NewSize.Height - 24);
    }

    private void RefreshCandidates()
    {
        var page = (PageBox.SelectedItem as PdfReviewPage)?.Number;
        var kind = (KindBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        CandidatesGrid.ItemsSource = _document.Candidates.Where(c => (page is null || c.Page == page) &&
            (kind is null or "全部" || c.Kind == kind) &&
            (PendingOnly.IsChecked != true || c.Decision == "Pending")).ToList();
        SummaryText.Text = $"批准 {_document.Candidates.Count(c => c.Decision == "Accepted")} · 拒绝 {_document.Candidates.Count(c => c.Decision == "Rejected")} · 待确认 {_document.Candidates.Count(c => c.Decision == "Pending")}（待确认项不导出）";
    }

    private void ShowPage()
    {
        if (PageBox.SelectedItem is not PdfReviewPage page) return;
        // Resolve only our local extraction preview; do not trust JSON to load arbitrary URIs.
        var preview = Path.Combine(Path.GetDirectoryName(_path)!, $"page-{page.Number:0000}.png");
        if (!File.Exists(preview)) return;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(preview);
        image.EndInit();
        _scale = image.PixelWidth / Math.Max(1, page.Width);
        PageImage.Source = image;
        PageImage.Width = image.PixelWidth;
        PageImage.Height = image.PixelHeight;
        PreviewCanvas.Width = image.PixelWidth;
        PreviewCanvas.Height = image.PixelHeight;
        Highlight.Visibility = Visibility.Hidden;
    }

    private void CandidateSelected(object sender, SelectionChangedEventArgs e)
    {
        if (CandidatesGrid.SelectedItem is not PdfReviewCandidate candidate) return;
        DetailBox.Text = $"{candidate.Id} · page {candidate.Page} · {candidate.Kind}\n{candidate.Reason}\n" +
                         $"坐标 ({candidate.X:F2}, {candidate.Y:F2})；跨页目标 {candidate.TargetPage} {candidate.TargetId}";
        var box = candidate.Kind == "wire"
            ? new List<double> { Math.Min(candidate.X, candidate.X2), Math.Min(candidate.Y, candidate.Y2),
                Math.Max(candidate.X, candidate.X2), Math.Max(candidate.Y, candidate.Y2) }
            : candidate.Kind is "pin" or "junction"
                ? new List<double> { candidate.X - 2, candidate.Y - 2, candidate.X + 2, candidate.Y + 2 }
                : candidate.Bbox;
        if (box.Count != 4) return;
        Canvas.SetLeft(Highlight, Math.Max(0, box[0] * _scale - 4));
        Canvas.SetTop(Highlight, Math.Max(0, box[1] * _scale - 4));
        Highlight.Width = Math.Max(10, (box[2] - box[0]) * _scale + 8);
        Highlight.Height = Math.Max(10, (box[3] - box[1]) * _scale + 8);
        Highlight.Visibility = Visibility.Visible;
    }

    private void SetDecision(string decision)
    {
        CommitEdits();
        foreach (var item in CandidatesGrid.SelectedItems.OfType<PdfReviewCandidate>().ToList()) item.Decision = decision;
        RefreshCandidates();
    }
    private void Accept_Click(object sender, RoutedEventArgs e) => SetDecision("Accepted");
    private void Reject_Click(object sender, RoutedEventArgs e) => SetDecision("Rejected");
    private void Pending_Click(object sender, RoutedEventArgs e) => SetDecision("Pending");

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (PageBox.SelectedItem is not PdfReviewPage page) return;
        var candidate = new PdfReviewCandidate { Id = "manual-" + Guid.NewGuid().ToString("N"), Page = page.Number,
            Kind = "pin", Confidence = "Manual", Reason = "人工新增；可改 Kind：pin 须填所属器件 ID/编号，wire 须填 X/Y 起点和 X2/Y2 终点，crossPage 须填两个 label ID。",
            Bbox = new() { 0, 0, 10, 10 } };
        _document.Candidates.Add(candidate);
        KindBox.SelectedIndex = 0;
        RefreshCandidates();
        CandidatesGrid.SelectedItem = candidate;
        CandidatesGrid.ScrollIntoView(candidate);
    }

    private void OpenPdf_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_source) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "打开 PDF 失败"); }
    }

    private void CommitEdits()
    {
        CandidatesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        CandidatesGrid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    private void Save(bool completed)
    {
        CommitEdits();
        _document.Completed = completed;
        _document.Reviewer = _reviewer;
        _document.ReviewedUtc = DateTimeOffset.UtcNow;
        var temporary = _path + ".tmp";
        JsonFileStore.Write(temporary, _document);
        File.Move(temporary, _path, overwrite: true);
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        CommitEdits();
        if (!_document.Candidates.Any(c => c.Kind == "component" && c.Decision == "Accepted") ||
            !_document.Candidates.Any(c => c.Kind == "pin" && c.Decision == "Accepted") ||
            !_document.Candidates.Any(c => c.Kind == "wire" && c.Decision == "Accepted"))
        {
            MessageBox.Show(this, "请先核对并批准器件、引脚和导线；仅有文字不能生成有效原理图报告。", "PDF 确认");
            return;
        }
        var pending = _document.Candidates.Count(c => c.Decision == "Pending");
        if (MessageBox.Show(this, $"将仅使用批准的候选生成局部网表。还有 {pending} 项待确认，会排除在分析之外，不能据此证明整图通过。是否继续？",
                "确认局部重建", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { Save(true); DialogResult = true; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "保存确认失败"); }
    }

    private void Draft_Click(object sender, RoutedEventArgs e)
    {
        try { Save(false); DialogResult = false; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "保存草稿失败"); }
    }
}
