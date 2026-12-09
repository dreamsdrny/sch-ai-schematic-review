using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SchAi.Core.Models;
using SchAi.Data.Storage;
using SchAi.Core.Services;
using System.Text.Json;
using SchAi.Desktop.Appearance;

namespace SchAi.Desktop;

public partial class PdfReviewWindow : Window
{
    private readonly string _path;
    private readonly string _source;
    private readonly string _reviewer;
    private readonly PdfReviewDocument _document;
    private double _scale = 1;
    private bool _savedForClose;
    private bool _previewAvailable;

    public PdfReviewWindow(string path, string source, string reviewer)
    {
        _path = path;
        _source = source;
        _reviewer = reviewer;
        try { _document = JsonFileStore.Read<PdfReviewDocument>(path) ?? throw new InvalidDataException("PDF 确认文件缺失。"); }
        catch (InvalidDataException ex)
        {
            // Repair mode does not rewrite the source. Invalid editable enums remain visible.
            _document = JsonSerializer.Deserialize<PdfReviewDocument>(File.ReadAllText(path), JsonFileStore.Options)
                        ?? throw new InvalidDataException("草稿不可读取，请保留文件并重新提取。", ex);
            MessageBox.Show(UiText.Choose("草稿包含不合法字段，将进入修复模式；修改 Kind/坐标等字段后才能保存。原文件暂不改动。\n", "The draft has invalid fields. Repair Kind/coordinates before saving. The original remains unchanged.\n") + ex.Message,
                UiText.Get("PDF 草稿修复"));
        }
        InitializeComponent();
        SourceInitialized += (_, _) => Layout.WindowSizing.ApplyCompactSize(this);
        Loaded += (_, _) => Layout.WindowIcon.Apply(this);
        Loaded += (_, _) => { Presentation.Refresh(this); RefreshCandidates(); };
        PageBox.ItemsSource = _document.Pages;
        KindColumn.ItemsSource = PdfReviewValidator.Kinds;
        PageBox.SelectedIndex = 0;
        RefreshCandidates();
        Closing += (_, e) =>
        {
            if (_savedForClose) return;
            var answer = MessageBox.Show(this, UiText.Choose("是否保存当前 PDF 确认草稿后退出？", "Save this PDF review draft before closing?"), UiText.Get("保存 PDF 草稿"),
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (answer == MessageBoxResult.Yes)
            {
                try { Save(false); }
                catch (Exception ex) { e.Cancel = true; MessageBox.Show(this, ex.Message, UiText.Get("保存草稿失败")); }
            }
        };
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (CandidatesGrid is null) return;
        try { CommitEdits(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("PDF 输入无效")); return; }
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
        var kind = (KindBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        CandidatesGrid.ItemsSource = _document.Candidates.Where(c => (page is null || c.Page == page) &&
            (kind is null or "All" || c.Kind == kind) &&
            (PendingOnly.IsChecked != true || c.Decision == "Pending")).ToList();
        SummaryText.Text = UiText.Format("批准 {0} · 拒绝 {1} · 待确认 {2}（待确认项不导出）", "Accepted {0} · Rejected {1} · Pending {2} (pending items excluded)", _document.Candidates.Count(c => c.Decision == "Accepted"), _document.Candidates.Count(c => c.Decision == "Rejected"), _document.Candidates.Count(c => c.Decision == "Pending"));
    }

    private void ShowPage()
    {
        _previewAvailable = false;
        PageImage.Source = null;
        Highlight.Visibility = Visibility.Hidden;
        ContinueButton.IsEnabled = false;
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
        _previewAvailable = true;
        ContinueButton.IsEnabled = true;
    }

    private void CandidateSelected(object sender, SelectionChangedEventArgs e)
    {
        Highlight.Visibility = Visibility.Hidden;
        if (!_previewAvailable || CandidatesGrid.SelectedItem is not PdfReviewCandidate candidate) return;
        DetailBox.Text = $"{candidate.Id} · page {candidate.Page} · {candidate.Kind}\n{candidate.Reason}\n" +
                         UiText.Format("坐标 ({0:F2}, {1:F2})；跨页目标 {2} {3}", "Coordinates ({0:F2}, {1:F2}); target page {2} {3}", candidate.X, candidate.Y, candidate.TargetPage, candidate.TargetId);
        var box = candidate.Kind == "wire"
            ? new List<double> { Math.Min(candidate.X, candidate.X2), Math.Min(candidate.Y, candidate.Y2),
                Math.Max(candidate.X, candidate.X2), Math.Max(candidate.Y, candidate.Y2) }
            : candidate.Kind is "pin" or "junction"
                ? new List<double> { candidate.X - 2, candidate.Y - 2, candidate.X + 2, candidate.Y + 2 }
                : candidate.Bbox;
        if (box is null || box.Count != 4 || box.Any(v => !double.IsFinite(v))) return;
        Canvas.SetLeft(Highlight, Math.Max(0, box[0] * _scale - 4));
        Canvas.SetTop(Highlight, Math.Max(0, box[1] * _scale - 4));
        Highlight.Width = Math.Max(10, (box[2] - box[0]) * _scale + 8);
        Highlight.Height = Math.Max(10, (box[3] - box[1]) * _scale + 8);
        Highlight.Visibility = Visibility.Visible;
    }

    private void SetDecision(string decision)
    {
        if (decision == "Accepted" && !_previewAvailable)
        {
            MessageBox.Show(this, UiText.Choose("当前页预览缺失，不能批准候选。请重新提取 PDF。", "Page preview is missing. Candidates cannot be accepted; extract the PDF again."), UiText.Get("PDF 确认"));
            return;
        }
        try { CommitEdits(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("PDF 输入无效")); return; }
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
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("打开 PDF 失败")); }
    }

    private void CommitEdits()
    {
        if (!CandidatesGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !CandidatesGrid.CommitEdit(DataGridEditingUnit.Row, true))
            throw new InvalidDataException(UiText.Choose("表格有无效输入，请修正后再保存。", "The table has invalid input. Correct it before saving."));
    }

    private void Save(bool completed)
    {
        CommitEdits();
        _document.Completed = completed;
        _document.Reviewer = _reviewer;
        _document.ReviewedUtc = DateTimeOffset.UtcNow;
        PdfReviewValidator.Validate(_document);
        JsonFileStore.Write(_path, _document);
        _savedForClose = true;
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (!_previewAvailable) return;
        try { CommitEdits(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("PDF 输入无效")); return; }
        if (!_document.Candidates.Any(c => c.Kind == "component" && c.Decision == "Accepted") ||
            !_document.Candidates.Any(c => c.Kind == "pin" && c.Decision == "Accepted") ||
            !_document.Candidates.Any(c => c.Kind == "wire" && c.Decision == "Accepted"))
        {
            MessageBox.Show(this, UiText.Choose("请先核对并批准器件、引脚和导线；仅有文字不能生成有效原理图报告。", "Review and accept components, pins and wires first. Text alone cannot form a valid schematic report."), UiText.Get("PDF 确认"));
            return;
        }
        var pending = _document.Candidates.Count(c => c.Decision == "Pending");
        if (MessageBox.Show(this, UiText.Format("将仅使用批准的候选生成局部网表。还有 {0} 项待确认，会排除在分析之外，不能据此证明整图通过。是否继续？", "Only accepted candidates will form a partial netlist. {0} pending items are excluded. This cannot prove that the full design passes. Continue?", pending),
                UiText.Get("确认局部重建"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { Save(true); DialogResult = true; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("保存确认失败")); }
    }

    private void Draft_Click(object sender, RoutedEventArgs e)
        => SaveDraftAndClose();

    internal void SaveDraftAndClose()
    {
        try { Save(false); DialogResult = false; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("保存草稿失败")); }
    }
}
