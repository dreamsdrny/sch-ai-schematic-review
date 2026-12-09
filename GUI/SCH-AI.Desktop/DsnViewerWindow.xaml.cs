using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using SchAi.Application.DsnViewer;
using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Workspace;
using SchAi.Desktop.Appearance;
using IOPath = System.IO.Path;

namespace SchAi.Desktop;

/// <summary>
/// Read-only OrCAD Capture-style schematic viewer: project tree, page canvas
/// (wires, parts, net labels, junctions, power/off-page symbols), zoom/pan and
/// a property pane. Never writes to the source design or extraction files.
/// </summary>
public partial class DsnViewerWindow : Window
{
    private const string DsnFilter =
        "OrCAD Capture 设计 (*.dsn;*.opj;*.dsh)|*.dsn;*.opj;*.dsh|Capture 设计 (*.dsn)|*.dsn|OrCAD 项目 (*.opj)|*.opj|所有文件|*.*";

    // OrCAD-like palette on a white page.
    private static readonly Brush WireBrush = Freeze(Color.FromRgb(0x1F, 0x7A, 0x1F));
    private static readonly Brush BusBrush = Freeze(Color.FromRgb(0x1D, 0x4E, 0x9E));
    private static readonly Brush PartBrush = Freeze(Color.FromRgb(0x1B, 0x2B, 0x1B));
    private static readonly Brush PinBrush = Freeze(Color.FromRgb(0x33, 0x33, 0x33));
    private static readonly Brush LabelBrush = Freeze(Color.FromRgb(0x0B, 0x5E, 0x0B));
    private static readonly Brush RefDesBrush = Freeze(Color.FromRgb(0xA0, 0x1C, 0x1C));
    private static readonly Brush ValueBrush = Freeze(Color.FromRgb(0x1B, 0x5E, 0x20));
    private static readonly Brush PowerBrush = Freeze(Color.FromRgb(0xB3, 0x1B, 0x1B));
    private static readonly Brush GroundBrush = Freeze(Color.FromRgb(0x1B, 0x5E, 0x20));
    private static readonly Brush OffPageBrush = Freeze(Color.FromRgb(0x1D, 0x4E, 0x9E));
    private static readonly Brush PageBorderBrush = Freeze(Color.FromRgb(0x78, 0x90, 0x9C));
    private static readonly Brush TitleTextBrush = Freeze(Color.FromRgb(0x37, 0x47, 0x50));
    private static readonly Brush HighlightBrush = Freeze(Color.FromRgb(0xE6, 0x8A, 0x00));
    private static readonly Brush SelectBrush = Freeze(Color.FromRgb(0xE6, 0x8A, 0x00));
    private static readonly Brush PinNumberBrush = Freeze(Color.FromRgb(0x22, 0x2A, 0x33));
    private static readonly Brush PinNameBrush = Freeze(Color.FromRgb(0x50, 0x60, 0x70));
    private static readonly Brush GridRefBrush = Freeze(Color.FromRgb(0x64, 0x74, 0x82));
    private static readonly Brush CommentBrush = Freeze(Color.FromRgb(0x1D, 0x35, 0x57));

    private const double BodyInset = 25;
    private const double FontSizeRefDes = 19;
    private const double FontSizeLabel = 16;
    private const double FontSizePin = 9;
    private const double FontSizeTitle = 13;

    private readonly WorkspaceManager? _workspace;
    private DsnViewerService? _service;
    private DsnViewerDocument? _document;
    private DsnViewerPage? _currentPage;
    private double _zoom = 1;
    private DsnViewerPart? _selectedPart;
    private string? _highlightNetKey;
    private HashSet<string>? _highlightPartKeys;
    private DsnViewerCacheEntry? _cacheHighlight;
    private List<NetRow> _allNetRows = new();
    private List<DsnSearchResult> _searchResults = new();
    private Dictionary<string, List<DsnViewerOffPage>> _offPagesByName = new(StringComparer.OrdinalIgnoreCase);
    private bool _rendering;
    private int _renderSuspensions;
    private System.Windows.Threading.DispatcherTimer? _zoomRenderTimer;
    private static Brush? _gridBrush;
    private bool _busy;
    private bool _showPinStubs = true;
    private bool _dragged;
    private Point _dragStart;
    private Point _dragScrollStart;

    public DsnViewerWindow(WorkspaceManager? workspace = null)
    {
        _workspace = workspace;
        InitializeComponent();
        Loaded += OnLoadedOnce;
        MouseDown += OnViewerMouseDown;
        MouseUp += OnViewerMouseUp;
        AllowDrop = true;
        DragOver += Viewer_DragOver;
        Drop += Viewer_Drop;
    }

    private void Viewer_DragOver(object sender, DragEventArgs e)
    {
        var openable = false;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files)
            {
                if (File.Exists(file) && DsnViewerLaunch.IsViewerOpenable(DesignFileDetector.DetectKind(file)))
                {
                    openable = true;
                    break;
                }
            }
        }

        e.Effects = openable ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Viewer_Drop(object sender, DragEventArgs e)
    {
        if (_busy || e.Data.GetData(DataFormats.FileDrop) is not string[] files)
        {
            return;
        }

        string? path = null;
        foreach (var file in files)
        {
            if (File.Exists(file) && DsnViewerLaunch.IsViewerOpenable(DesignFileDetector.DetectKind(file)))
            {
                path = file;
                break;
            }
        }

        if (path is null)
        {
            StatusText.Text = UiText.Choose("请拖入 .dsn/.opj/.dsh 原理图文件。", "Drop a .dsn/.opj/.dsh design file.");
            return;
        }

        _ = OpenPathAsync(path);
    }

    public DsnViewerWindow(DsnViewerDocument document, WorkspaceManager? workspace = null) : this(workspace)
    {
        _pendingDocument = document;
    }

    public DsnViewerWindow(string designPath, WorkspaceManager? workspace) : this(workspace)
    {
        _pendingPath = designPath;
    }

    private DsnViewerDocument? _pendingDocument;
    private string? _pendingPath;

    /// <summary>Loads a design path into an already-open viewer (reuse path).</summary>
    public void OpenDesignPath(string path) => _ = OpenPathAsync(path);

    /// <summary>A Design Cache entry: all instances of one library part.</summary>
    public sealed class DsnViewerCacheEntry
    {
        public string SourcePart { get; set; } = string.Empty;
        public string SourceLibrary { get; set; } = string.Empty;
        public string PartType { get; set; } = string.Empty;
        public List<DsnViewerPart> Instances { get; } = new();
    }

    /// <summary>View row for the net list tab (binding-friendly projection of DsnViewerNet).</summary>
    public sealed class NetRow
    {
        public string DisplayName { get; set; } = string.Empty;
        public int PinCount { get; set; }
        public string PowerLabel { get; set; } = string.Empty;
        public string Page { get; set; } = string.Empty;
        public string NetKey { get; set; } = string.Empty;
        public bool IsPower { get; set; }
        public bool IsGround { get; set; }
    }

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnLoadedOnce(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedOnce;
        Layout.WindowIcon.Apply(this);
        Presentation.Refresh(this);
        if (_pendingDocument is not null)
        {
            var document = _pendingDocument;
            _pendingDocument = null;
            LoadDocument(document);
        }
        else if (_pendingPath is not null)
        {
            var path = _pendingPath;
            _pendingPath = null;
            _ = OpenPathAsync(path);
        }
    }

    // ---------- Document loading ----------

    public void LoadDocument(DsnViewerDocument document)
    {
        _document = document;
        _selectedPart = null;
        _highlightNetKey = null;
        FallbackNotice.Visibility = document.GeometryAvailable ? Visibility.Collapsed : Visibility.Visible;
        SearchResultsPanel.Visibility = Visibility.Collapsed;
        _searchResults = new List<DsnSearchResult>();
        _offPagesByName = document.OffPages
            .GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        BuildProjectTree();
        BuildNetList();
        PageBox.ItemsSource = document.Pages.Select(p => p.Name).ToList();
        if (PageBox.Items.Count > 0)
        {
            // Suppress the page-changed render; the single render below covers it.
            using (SuspendRender())
            {
                PageBox.SelectedIndex = 0;
            }
        }

        RenderCurrentPage();
        // Open with the whole page content in view, like a schematic editor's default page view.
        if (document.Pages.Count > 0 && document.Pages[0].ContentBounds.IsValid)
        {
            Dispatcher.BeginInvoke(() => ZoomFit(content: true), System.Windows.Threading.DispatcherPriority.Background);
        }
        StatusText.Text = UiText.Format(
            "已打开 {0}：{1} 页 · {2} 器件 · {3} 网络段{4}",
            "{0}: {1} pages · {2} parts · {3} wire segments{4}",
            string.IsNullOrEmpty(document.DesignName) ? IOPath.GetFileName(document.SourceFile) : document.DesignName,
            document.Pages.Count,
            document.Parts.Count,
            document.Wires.Count,
            document.GeometryAvailable ? string.Empty : UiText.Choose("（旧数据，无几何）", " (legacy, no geometry)"));
    }

    private async Task OpenPathAsync(string path)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            _service ??= new DsnViewerService(_workspace ?? new WorkspaceManager(
                new WorkspaceOptions { RootPath = WorkspaceOptions.DefaultRootPath }));
            var progress = new Progress<string>(message =>
            {
                BusyText.Text = message;
                StatusText.Text = message;
            });
            var result = await _service.OpenAsync(path, progress);
            if (!result.Success || result.Document is null)
            {
                StatusText.Text = UiText.Choose("打开失败：", "Open failed: ") + result.Error;
                MessageBox.Show(this, result.Error ?? "打开失败。", UiText.Get("SCH-AI 原理图浏览器"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            LoadDocument(result.Document);
        }
        catch (Exception ex)
        {
            StatusText.Text = UiText.Choose("打开失败：", "Open failed: ") + ex.Message;
            MessageBox.Show(this, ex.Message, UiText.Get("SCH-AI 原理图浏览器"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.IsEnabled = !busy;
        PrevPageButton.IsEnabled = NextPageButton.IsEnabled = !busy;
        PageBox.IsEnabled = !busy;
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;
    }

    private void OpenDesign_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = UiText.Get("选择原理图设计文件"),
            Filter = DsnFilter
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _ = OpenPathAsync(dialog.FileName);
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void Help_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this,
            UiText.Choose(
                "· 左侧树切换页面，Design Cache 按库器件汇总；“网络”标签页可按名称/电源/地过滤并点击高亮；滚轮缩放（对准光标），中键或空白处左键拖动平移，PageUp/PageDown 翻页，+/- 缩放，F 适应。\n" +
                "· 点击器件查看全部属性与引脚表（双击引脚行高亮网络）；点击导线高亮整条网络；网络成员表双击跳到该器件所在页（网络保持高亮）。\n" +
                "· “查找”支持位号/值/料号/封装/描述/属性值/网络名，结果面板双击或回车逐项跳转（含跨页）。\n" +
                "· 双击跨页连接符（五边形）自动跳到其他页的同名连接符并高亮该处网络；连接符旁的“→2,5”是页间引用标注。\n" +
                "· 支持拖放 .dsn/.opj/.dsh 到主窗口或本窗口直接打开；也支持命令行参数\n" +
                "  SchAi.Desktop.exe <设计.dsn>；在资源管理器右键 .dsn →“打开方式”→选择本程序后，双击 .dsn 即可直接查看。\n" +
                "· 视图由 Cadence Tcl 只读提取生成（含导线/标注/结点几何），不修改原设计；可导出当前页面为 PNG。",
                "· Use the left tree to switch pages; Design Cache groups parts by library symbol; the Nets tab filters by name/power/ground and highlights on click; wheel zooms at the cursor; middle-drag or left-drag on empty space pans; PageUp/PageDown changes pages; +/- zoom; F fits.\n" +
                "· Click a part to list properties and pins (double-click a pin row to highlight its net); click a wire to highlight the whole net; double-click a net member row to jump to that part's page with the net still highlighted.\n" +
                "· Find matches RefDes/value/part number/footprint/description/any property/net names; double-click or press Enter on result rows to navigate (across pages).\n" +
                "· Double-click an off-page connector (pentagon) to jump to its counterpart on another page and highlight the net there; the small '→2,5' next to connectors lists the connected pages.\n" +
                "· The view is generated by the read-only Cadence Tcl extraction. The source design is never modified; the current page can be exported as PNG."),
            UiText.Get("SCH-AI 原理图浏览器"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ---------- Project tree ----------

    private void BuildProjectTree()
    {
        ProjectTree.Items.Clear();
        if (_document is null)
        {
            return;
        }

        var root = new TreeViewItem
        {
            Header = TreeHeader("\uE8A5", string.IsNullOrEmpty(_document.DesignName)
                ? IOPath.GetFileName(_document.SourceFile)
                : _document.DesignName, "#E8A33D"),
            IsExpanded = true,
            IsSelected = false
        };

        var schematic = new TreeViewItem
        {
            Header = TreeHeader("\uE8B7",
                string.IsNullOrEmpty(_document.SchematicName)
                    ? UiText.Choose("原理图", "Schematic")
                    : $"SCHEMATIC: {_document.SchematicName}", "#4A6DA7"),
            IsExpanded = true
        };
        foreach (var page in _document.Pages)
        {
            schematic.Items.Add(new TreeViewItem
            {
                Header = TreeHeader("\uE7C1",
                    $"{page.Number}: {page.Name}  ({page.PartCount} parts, {page.WireCount} wires)", "#9AA7B0"),
                Tag = page
            });
        }

        root.Items.Add(schematic);

        // OrCAD-style Design Cache: one node per distinct library part.
        var cache = BuildCacheEntries();
        if (cache.Count > 0)
        {
            var cacheNode = new TreeViewItem
            {
                Header = TreeHeader("\uE8F1", $"Design Cache ({cache.Count})", "#8A7A4A"),
                IsExpanded = false
            };
            foreach (var entry in cache)
            {
                var label = string.IsNullOrEmpty(entry.SourcePart) ? "(unknown)" : entry.SourcePart;
                cacheNode.Items.Add(new TreeViewItem
                {
                    Header = TreeHeader("\uE8A5", $"{label}  ({entry.Instances.Count}×)", "#9AA7B0"),
                    Tag = entry,
                    ToolTip = $"{entry.SourceLibrary} · {entry.PartType}"
                });
            }

            root.Items.Add(cacheNode);
        }

        ProjectTree.Items.Add(root);
    }

    private List<DsnViewerCacheEntry> BuildCacheEntries()
    {
        var byPart = new Dictionary<string, DsnViewerCacheEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in _document!.Parts)
        {
            var key = part.SourcePart + "|" + part.SourceLibrary;
            if (!byPart.TryGetValue(key, out var entry))
            {
                entry = new DsnViewerCacheEntry
                {
                    SourcePart = part.SourcePart,
                    SourceLibrary = part.SourceLibrary,
                    PartType = part.PartType
                };
                byPart[key] = entry;
            }

            entry.Instances.Add(part);
        }

        return byPart.Values.OrderByDescending(e => e.Instances.Count).ToList();
    }

    // ---------- Net list tab ----------

    private void BuildNetList()
    {
        _allNetRows = _document!.Nets
            .Select(net => new NetRow
            {
                DisplayName = net.DisplayName,
                PinCount = net.Members.Count,
                PowerLabel = net.IsPower ? "PWR" : net.IsGround ? "GND" : string.Empty,
                Page = _document.FirstPageOfNet(net.NetKey) ?? net.Page,
                NetKey = net.NetKey,
                IsPower = net.IsPower,
                IsGround = net.IsGround
            })
            .OrderBy(n => n.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        ApplyNetFilter();
    }

    private void ApplyNetFilter()
    {
        if (_document is null)
        {
            return;
        }

        var query = NetFilterBox?.Text.Trim() ?? string.Empty;
        var onlyPower = NetOnlyPower?.IsChecked == true;
        var onlyGround = NetOnlyGround?.IsChecked == true;
        var filtered = _allNetRows.Where(n =>
            (string.IsNullOrWhiteSpace(query) || n.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)) &&
            (!onlyPower || n.IsPower) &&
            (!onlyGround || n.IsGround)).ToList();
        NetsListGrid.ItemsSource = filtered;
        NetCountText.Text = $"{filtered.Count}/{_allNetRows.Count}";
    }

    private void NetFilter_TextChanged(object sender, TextChangedEventArgs e) => ApplyNetFilter();

    private void NetFilter_Changed(object sender, RoutedEventArgs e) => ApplyNetFilter();

    private void NetsListGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NetsListGrid.SelectedItem is not NetRow row || string.IsNullOrEmpty(row.NetKey))
        {
            return;
        }

        // Jump to the page carrying this net when it is not the current one.
        var netPage = _document?.FirstPageOfNet(row.NetKey);
        if (!string.IsNullOrEmpty(netPage) && !string.Equals(netPage, _currentPage?.Name, StringComparison.OrdinalIgnoreCase))
        {
            GoToPageSilently(netPage);
        }

        HighlightNet(row.NetKey, row.DisplayName, false);
    }

    private void GoToPage(string pageName)
    {
        if (_document is null)
        {
            return;
        }

        var index = _document.Pages.FindIndex(p => string.Equals(p.Name, pageName, StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && PageBox.SelectedIndex != index)
        {
            PageBox.SelectedIndex = index;
        }
    }

    /// <summary>Switches pages without rendering; callers render once when the whole
    /// navigation (page + selection + zoom) is complete.</summary>
    private void GoToPageSilently(string pageName)
    {
        if (_document is null)
        {
            return;
        }

        var index = _document.Pages.FindIndex(p => string.Equals(p.Name, pageName, StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && PageBox.SelectedIndex != index)
        {
            using (SuspendRender())
            {
                PageBox.SelectedIndex = index;
            }
        }
    }

    private static StackPanel TreeHeader(string glyph, string text, string color)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5, 0)
        });
        panel.Children.Add(new TextBlock
        {
            Text = text,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 380,
            ToolTip = text,
            VerticalAlignment = VerticalAlignment.Center
        });
        return panel;
    }

    private void ProjectTree_SelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_document is null)
        {
            return;
        }

        if (e.NewValue is TreeViewItem { Tag: DsnViewerPage page })
        {
            var index = _document.Pages.FindIndex(p => ReferenceEquals(p, page));
            if (index < 0)
            {
                return;
            }

            if (PageBox.SelectedIndex != index)
            {
                PageBox.SelectedIndex = index;
            }
            else
            {
                RenderCurrentPage();
            }
        }
        else if (e.NewValue is TreeViewItem { Tag: DsnViewerCacheEntry entry })
        {
            SelectCacheEntry(entry);
        }
    }

    private void SelectCacheEntry(DsnViewerCacheEntry entry)
    {
        _selectedPart = null;
        _highlightNetKey = null;
        _cacheHighlight = entry;
        var pageName = _currentPage?.Name;
        _highlightPartKeys = new HashSet<string>(
            entry.Instances.Where(p => string.Equals(p.Page, pageName, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Key), StringComparer.OrdinalIgnoreCase);
        RenderCurrentPage();
        var rows = new List<KeyValuePair<string, string>>
        {
            new(UiText.Get("类型"), UiText.Choose("设计缓存器件", "Design cache part")),
            new("Source Part", entry.SourcePart),
            new("Source Library", entry.SourceLibrary),
            new("Part Type", entry.PartType),
            new(UiText.Get("实例总数"), entry.Instances.Count.ToString())
        };
        var pages = entry.Instances.Select(p => p.Page).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        rows.Add(new KeyValuePair<string, string>(UiText.Get("出现页面"), string.Join(", ", pages)));
        PropertyList.ItemsSource = rows;
        PartPinsHeader.Visibility = Visibility.Collapsed;
        PartPinsGrid.Visibility = Visibility.Collapsed;
        PartPinsGrid.ItemsSource = null;
        NetMembersGrid.Visibility = Visibility.Collapsed;
        NetMembersHeader.Visibility = Visibility.Collapsed;
        PropertiesTitle.Text = UiText.Format("设计缓存 · {0}", "Design cache · {0}", entry.SourcePart);
        var onPage = _highlightPartKeys.Count;
        StatusText.Text = UiText.Format("已高亮器件 {0} 的 {1} 个实例（当前页）· 全部 {2} 个实例分布在 {3} 页",
            "Highlighted {1} instances of {0} on this page · {2} total across {3} pages",
            entry.SourcePart, onPage, entry.Instances.Count, pages.Count);
    }

    // ---------- Page rendering ----------

    private void PageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_document is null || _rendering || _renderSuspensions > 0)
        {
            return;
        }

        RenderCurrentPage();
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (PageBox.Items.Count == 0)
        {
            return;
        }

        PageBox.SelectedIndex = (PageBox.SelectedIndex - 1 + PageBox.Items.Count) % PageBox.Items.Count;
    }

    private void NextPage_Click(object sender, RoutedEventArgs e)
    {
        if (PageBox.Items.Count == 0)
        {
            return;
        }

        PageBox.SelectedIndex = (PageBox.SelectedIndex + 1) % PageBox.Items.Count;
    }

    private void RenderCurrentPage()
    {
        if (_document is null)
        {
            return;
        }

        var name = PageBox.SelectedItem as string;
        _currentPage = name is null ? null : _document.FindPage(name);
        if (_currentPage is null)
        {
            PageCanvas.Children.Clear();
            return;
        }

        _rendering = true;
        try
        {
            RenderPage(_currentPage);
        }
        finally
        {
            _rendering = false;
        }
    }

    /// <summary>Batches page transitions/navigation into a single canvas rebuild.</summary>
    private IDisposable SuspendRender()
    {
        _renderSuspensions++;
        return new RenderSuspension(this);
    }

    private sealed class RenderSuspension : IDisposable
    {
        private DsnViewerWindow? _owner;
        public RenderSuspension(DsnViewerWindow owner) => _owner = owner;
        public void Dispose()
        {
            if (_owner is null)
            {
                return;
            }
            _owner._renderSuspensions = Math.Max(0, _owner._renderSuspensions - 1);
            _owner = null;
        }
    }

    private double Sy(double y) => _currentPage is null ? -y : _currentPage.Height - y;

    /// <summary>Keeps a minimum on-screen thickness so hairlines stay visible when zoomed out.</summary>
    private double DeviceStroke(double baseThickness) => Math.Max(baseThickness, 1.15 / _zoom);

    private void RenderPage(DsnViewerPage page)
    {
        PageCanvas.Children.Clear();
        PageCanvas.Width = Math.Max(1, page.Width);
        PageCanvas.Height = Math.Max(1, page.Height);
        ApplyZoom();

        DrawPageFrame(page);
        if (_document!.GeometryAvailable)
        {
            foreach (var wire in _document.WiresOnPage(page.Name))
            {
                DrawWire(wire);
            }

            foreach (var busEntry in _document.BusEntries.Where(b =>
                string.Equals(b.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
            {
                var line = new Line
                {
                    X1 = busEntry.Start.X,
                    Y1 = Sy(busEntry.Start.Y),
                    X2 = busEntry.End.X,
                    Y2 = Sy(busEntry.End.Y),
                    Stroke = BusBrush,
                    StrokeThickness = DeviceStroke(1.8)
                };
                PageCanvas.Children.Add(line);
            }

            if (_showPinStubs)
            {
                foreach (var stub in _document.PinStubs.Where(s =>
                    string.Equals(s.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    var line = new Line
                    {
                        X1 = stub.Start.X,
                        Y1 = Sy(stub.Start.Y),
                        X2 = stub.End.X,
                        Y2 = Sy(stub.End.Y),
                        Stroke = PinBrush,
                        StrokeThickness = DeviceStroke(1.3)
                    };
                    PageCanvas.Children.Add(line);
                }
            }

            foreach (var junction in _document.Junctions.Where(j =>
                string.Equals(j.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
            {
                var ellipse = new Ellipse
                {
                    Width = 9,
                    Height = 9,
                    Fill = WireBrush
                };
                Canvas.SetLeft(ellipse, junction.Location.X - 4.5);
                Canvas.SetTop(ellipse, Sy(junction.Location.Y) - 4.5);
                PageCanvas.Children.Add(ellipse);
            }

            foreach (var label in _document.Labels.Where(l =>
                string.Equals(l.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
            {
                DrawLabel(label);
            }

            foreach (var global in _document.Globals.Where(g =>
                string.Equals(g.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
            {
                DrawGlobal(global);
            }

            foreach (var offPage in _document.OffPages.Where(o =>
                string.Equals(o.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
            {
                DrawOffPage(offPage);
            }

            foreach (var graphic in _document.CommentGraphics.Where(cg =>
                string.Equals(cg.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
            {
                DrawCommentGraphic(graphic);
            }
        }

        foreach (var part in _document.PartsOnPage(page.Name))
        {
            DrawPart(part);
        }

        ApplyHighlightOverlay();
        UpdatePageInfoText(page);
    }

    private void DrawPageFrame(DsnViewerPage page)
    {
        var width = page.Width;
        var height = page.Height;
        AddCanvasRect(20, 20, width - 40, height - 40, PageBorderBrush, 2.5, null);
        AddCanvasRect(40, 40, width - 80, height - 80, PageBorderBrush, 1, null);
        DrawGridReferences(page, width, height);

        // Title block in the bottom-right corner (drawn from title-block facts).
        var blockWidth = Math.Min(560, width / 3);
        var blockHeight = Math.Min(170, height / 5);
        if (blockWidth > 100 && blockHeight > 40)
        {
            var left = width - 40 - blockWidth;
            var top = height - 40 - blockHeight;
            AddCanvasRect(left, top, blockWidth, blockHeight, PageBorderBrush, 1.2, null);
            AddCanvasRect(left, top, blockWidth, blockHeight * 0.30, PageBorderBrush, 1, null);
            AddCanvasText("SCH-AI " + UiText.Choose("只读原理图视图", "read-only schematic view"),
                left + 8, top + 6, blockWidth - 16, FontSizeTitle, TitleTextBrush);
            var lines = new List<string>();
            if (!string.IsNullOrEmpty(page.TitleDesignName))
            {
                lines.Add(UiText.Choose("设计: ", "Design: ") + page.TitleDesignName);
            }
            if (!string.IsNullOrEmpty(page.TitleSchematicName))
            {
                lines.Add(UiText.Choose("原理图: ", "Schematic: ") + page.TitleSchematicName);
            }
            var sizeText = string.IsNullOrEmpty(page.TitlePageSize) ? string.Empty : $" [{page.TitlePageSize}]";
            lines.Add(UiText.Choose("页: ", "Page: ") + $"{(page.TitlePageNumber > 0 ? page.TitlePageNumber : page.Number)}: {page.Name}{sizeText}");
            if (page.PageModifyDate > 0)
            {
                lines.Add(UiText.Choose("修改日期: ", "Modified: ") + FormatUnixDate(page.PageModifyDate));
            }
            var y = top + blockHeight * 0.30 + 6;
            foreach (var line in lines)
            {
                AddCanvasText(line, left + 8, y, blockWidth - 16, FontSizeTitle, TitleTextBrush);
                y += FontSizeTitle + 5;
            }
        }
    }

    /// <summary>Border grid references, e.g. numbers 1..n horizontally and letters A..z vertically.</summary>
    private void DrawGridReferences(DsnViewerPage page, double width, double height)
    {
        var horizontal = page.HorizontalLabelCount;
        var vertical = page.VerticalLabelCount;
        if (horizontal <= 0 && vertical <= 0)
        {
            return;
        }

        // Label strips live between the outer border (20) and the inner border (40).
        var labelSize = 11.0;
        var innerLeft = 40.0;
        var innerTop = 40.0;
        var innerRight = width - 40;
        var innerBottom = height - 40;

        if (horizontal > 0)
        {
            var cell = (innerRight - innerLeft) / horizontal;
            for (var i = 0; i < horizontal; i++)
            {
                var label = GridLabel(i, page.HorizontalLabelsAreChars);
                var center = innerLeft + cell * (i + 0.5);
                AddCanvasText(label, center - 30, 30 - labelSize / 2, 60, labelSize, GridRefBrush, center: true);
                AddCanvasText(label, center - 30, height - 30 - labelSize / 2, 60, labelSize, GridRefBrush, center: true);
                if (i > 0)
                {
                    var x = innerLeft + cell * i;
                    AddScreenLine(x, innerTop, x, innerTop - 14, GridRefBrush, 0.8);
                    AddScreenLine(x, innerBottom, x, innerBottom + 14, GridRefBrush, 0.8);
                }
            }
        }

        if (vertical > 0)
        {
            var cell = (innerBottom - innerTop) / vertical;
            for (var i = 0; i < vertical; i++)
            {
                var label = GridLabel(i, page.VerticalLabelsAreChars);
                var center = innerTop + cell * (i + 0.5);
                AddCanvasText(label, 13, center - labelSize / 2, 34, labelSize, GridRefBrush, center: true);
                AddCanvasText(label, innerRight + 13, center - labelSize / 2, 34, labelSize, GridRefBrush, center: true);
                if (i > 0)
                {
                    var y = innerTop + cell * i;
                    AddScreenLine(innerLeft, y, innerLeft - 14, y, GridRefBrush, 0.8);
                    AddScreenLine(innerRight, y, innerRight + 14, y, GridRefBrush, 0.8);
                }
            }
        }
    }

    private static string GridLabel(int index, bool isChar) =>
        isChar ? char.ConvertFromUtf32('A' + index) : (index + 1).ToString();

    private static string FormatUnixDate(long unixSeconds)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime.ToString("yyyy-MM-dd");
        }
        catch (ArgumentOutOfRangeException)
        {
            return string.Empty;
        }
    }

    private void AddScreenLine(double x1, double y1, double x2, double y2, Brush stroke, double thickness)
    {
        var line = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = stroke,
            StrokeThickness = thickness
        };
        PageCanvas.Children.Add(line);
    }

    private void DrawWire(DsnViewerWire wire)
    {
        var visible = new Polyline
        {
            Stroke = wire.IsBus ? BusBrush : WireBrush,
            StrokeThickness = DeviceStroke(wire.IsBus ? 5 : 1.8)
        };
        var hit = new Polyline
        {
            Stroke = Brushes.Transparent,
            StrokeThickness = 16,
            Tag = wire,
            Cursor = Cursors.Hand,
            ToolTip = string.IsNullOrEmpty(wire.NetName)
                ? UiText.Choose("导线（未命名网络）", "Wire (unnamed net)")
                : wire.NetName + (wire.IsBus ? " [bus]" : string.Empty)
        };
        foreach (var point in wire.Points)
        {
            var p = new Point(point.X, Sy(point.Y));
            visible.Points.Add(p);
            hit.Points.Add(p);
        }

        if (wire.IsBus)
        {
            visible.StrokeEndLineCap = PenLineCap.Flat;
        }

        hit.MouseLeftButtonDown += WireHit_MouseLeftButtonDown;
        PageCanvas.Children.Add(visible);
        PageCanvas.Children.Add(hit);
    }

    private void DrawPart(DsnViewerPart part)
    {
        if (!part.HasBounds)
        {
            return;
        }

        var bounds = part.Bounds;
        var insetX = Math.Max(0, Math.Min(BodyInset, bounds.Width / 4));
        var insetY = Math.Max(0, Math.Min(BodyInset, bounds.Height / 4));
        var bodyLeft = bounds.MinX + insetX;
        var bodyRight = bounds.MaxX - insetX;
        var bodyTop = Sy(bounds.MaxY - insetY);
        var bodyHeight = Math.Max(2, bounds.Height - insetY * 2);
        var bodyWidth = Math.Max(2, bodyRight - bodyLeft);

        var selected = ReferenceEquals(part, _selectedPart);
        var cacheHighlighted = _highlightPartKeys?.Contains(part.Key) == true;
        var rect = new Rectangle
        {
            Width = bodyWidth,
            Height = bodyHeight,
            Stroke = selected || cacheHighlighted ? SelectBrush : PartBrush,
            StrokeThickness = DeviceStroke(selected ? 3.2 : cacheHighlighted ? 3 : 1.7),
            Fill = Brushes.White
        };
        Canvas.SetLeft(rect, bodyLeft);
        Canvas.SetTop(rect, bodyTop);
        PageCanvas.Children.Add(rect);

        // Reference above the symbol, value below (OrCAD placement convention).
        AddCanvasText(part.RefDes, bounds.MinX, Sy(bounds.MaxY) - FontSizeRefDes - 2,
            Math.Max(60, bounds.Width + 120), FontSizeRefDes, RefDesBrush);
        if (!string.IsNullOrEmpty(part.Value))
        {
            AddCanvasText(part.Value, bounds.MinX, Sy(bounds.MinY) + 2,
                Math.Max(60, bounds.Width + 120), FontSizeRefDes, ValueBrush);
        }

        // Pin numbers outside the body and pin names inside, OrCAD style.
        if (_showPinStubs)
        {
            var centerX = (bounds.MinX + bounds.MaxX) / 2;
            var centerY = (bounds.MinY + bounds.MaxY) / 2;
            foreach (var pin in part.Pins)
            {
                if (pin.Position is not { } position)
                {
                    continue;
                }

                var directionX = position.X - centerX;
                var directionY = position.Y - centerY;
                var length = Math.Sqrt(directionX * directionX + directionY * directionY);
                if (length < 1)
                {
                    continue;
                }

                directionX /= length;
                directionY /= length;
                if (!string.IsNullOrEmpty(pin.Number))
                {
                    AddCanvasText(pin.Number,
                        position.X + directionX * 16, Sy(position.Y + directionY * 16) - 5,
                        46, FontSizePin, PinNumberBrush, center: true);
                }

                if (!string.IsNullOrEmpty(pin.Name) && !string.Equals(pin.Name, pin.Number, StringComparison.Ordinal))
                {
                    var anchorX = Math.Clamp(position.X - directionX * BodyInset, bodyLeft, bodyRight);
                    var anchorY = Math.Clamp(position.Y - directionY * BodyInset, bounds.MinY + insetY, bounds.MaxY - insetY);
                    AddCanvasText(pin.Name,
                        anchorX + directionX * 5, Sy(anchorY - directionY * 5) - 5,
                        70, FontSizePin, PinNameBrush, center: true);
                }
            }
        }

        // Invisible hit rectangle covering the whole symbol.
        var hit = new Rectangle
        {
            Width = Math.Max(10, bounds.Width),
            Height = Math.Max(10, bounds.Height),
            Fill = Brushes.Transparent,
            Stroke = Brushes.Transparent,
            Tag = part,
            Cursor = Cursors.Hand,
            ToolTip = BuildPartToolTip(part)
        };
        Canvas.SetLeft(hit, bounds.MinX);
        Canvas.SetTop(hit, Sy(bounds.MaxY));
        hit.MouseLeftButtonDown += PartHit_MouseLeftButtonDown;
        PageCanvas.Children.Add(hit);
    }

    private static string BuildPartToolTip(DsnViewerPart part) =>
        string.Join(" · ", new[]
        {
            part.RefDes,
            part.Value,
            string.IsNullOrEmpty(part.PartNumber) ? null : part.PartNumber,
            UiText.Format("{0} 引脚", "{0} pins", part.Pins.Count),
            part.Page
        }.Where(text => !string.IsNullOrEmpty(text)));

    private void DrawLabel(DsnViewerLabel label)
    {
        var text = new TextBlock
        {
            Text = string.IsNullOrEmpty(label.DisplayName) ? label.Name : label.DisplayName,
            Foreground = LabelBrush,
            FontSize = FontSizeLabel
        };
        // OrCAD renders net labels just above the wire.
        Canvas.SetLeft(text, label.Location.X - 4);
        Canvas.SetTop(text, Sy(label.Location.Y) - FontSizeLabel - 2);
        if (label.Rotation is 1 or 3)
        {
            text.RenderTransform = new RotateTransform(label.Rotation == 1 ? 90 : 270);
        }
        var hit = new Rectangle
        {
            Width = Math.Max(40, text.Text.Length * FontSizeLabel * 0.62),
            Height = FontSizeLabel + 4,
            Fill = Brushes.Transparent,
            Tag = label,
            Cursor = Cursors.Hand
        };
        Canvas.SetLeft(hit, Canvas.GetLeft(text));
        Canvas.SetTop(hit, Canvas.GetTop(text));
        hit.MouseLeftButtonDown += LabelHit_MouseLeftButtonDown;
        PageCanvas.Children.Add(text);
        PageCanvas.Children.Add(hit);
    }

    private void DrawGlobal(DsnViewerGlobal global)
    {
        var isGround = IsGroundName(string.IsNullOrEmpty(global.NetName) ? global.Name : global.NetName);
        var brush = isGround ? GroundBrush : PowerBrush;
        var x = global.Location.X;
        var y = global.Location.Y;
        if (isGround)
        {
            // Ground glyph: pin up to the connection point, bars below.
            AddLine(x, y, x, y - 30, brush, 1.6, null);
            AddLine(x - 20, y - 30, x + 20, y - 30, brush, 2.2, null);
            AddLine(x - 13, y - 38, x + 13, y - 38, brush, 1.8, null);
            AddLine(x - 6, y - 46, x + 6, y - 46, brush, 1.5, null);
        }
        else
        {
            // Power glyph: pin up to the connection point, bar above.
            AddLine(x, y, x, y + 30, brush, 1.6, null);
            AddLine(x - 22, y + 30, x + 22, y + 30, brush, 3, null);
        }

        var name = string.IsNullOrEmpty(global.NetName) ? global.Name : global.NetName;
        var text = new TextBlock
        {
            Text = name,
            Foreground = brush,
            FontSize = FontSizeLabel,
            FontWeight = FontWeights.SemiBold
        };
        if (global.Mirrored)
        {
            // Mirrored power/ground symbols put their label on the opposite side.
            text.TextAlignment = TextAlignment.Right;
            Canvas.SetLeft(text, x - 14 - Math.Max(40, name.Length * FontSizeLabel * 0.62));
        }
        else
        {
            Canvas.SetLeft(text, x + 14);
        }
        Canvas.SetTop(text, isGround ? Sy(y - 48) : Sy(y + 34));
        PageCanvas.Children.Add(text);

        var hit = new Rectangle
        {
            Width = Math.Max(46, name.Length * FontSizeLabel * 0.62 + 30),
            Height = 54,
            Fill = Brushes.Transparent,
            Tag = global,
            Cursor = Cursors.Hand
        };
        Canvas.SetLeft(hit, x - 24);
        Canvas.SetTop(hit, Sy(y + (isGround ? -50 : 30)));
        hit.MouseLeftButtonDown += GlobalHit_MouseLeftButtonDown;
        PageCanvas.Children.Add(hit);
    }

    private void DrawOffPage(DsnViewerOffPage offPage)
    {
        var x = offPage.Location.X;
        var y = offPage.Location.Y;
        // OrCAD off-page connector: pentagon arrow at the connection point, pointing
        // right by default; mirrored connectors point left.
        var direction = offPage.Mirrored ? -1 : 1;
        var polygon = new Polygon
        {
            Stroke = OffPageBrush,
            StrokeThickness = DeviceStroke(1.6),
            Fill = new SolidColorBrush(Color.FromArgb(0x28, 0x1D, 0x4E, 0x9E))
        };
        polygon.Points.Add(new Point(x, Sy(y) - 13));
        polygon.Points.Add(new Point(x + 38 * direction, Sy(y) - 13));
        polygon.Points.Add(new Point(x + 52 * direction, Sy(y)));
        polygon.Points.Add(new Point(x + 38 * direction, Sy(y) + 13));
        polygon.Points.Add(new Point(x, Sy(y) + 13));
        PageCanvas.Children.Add(polygon);

        var text = new TextBlock
        {
            Text = offPage.Name,
            Foreground = OffPageBrush,
            FontSize = FontSizeLabel
        };
        if (direction > 0)
        {
            Canvas.SetLeft(text, x + 58);
        }
        else
        {
            text.TextAlignment = TextAlignment.Right;
            Canvas.SetLeft(text, x - 58 - offPage.Name.Length * FontSizeLabel * 0.62);
        }
        Canvas.SetTop(text, Sy(y) - FontSizeLabel / 1.4);
        PageCanvas.Children.Add(text);

        // Intersheet reference: which pages carry the same connector (OrCAD style "→2,5").
        // Uses the name index built at load time: per-offpage scans are too slow on
        // large designs because every zoom step re-renders the page.
        if (_document is not null)
        {
            if (_offPagesByName.TryGetValue(offPage.Name, out var sameName))
            {
                var pages = sameName
                    .Where(o => !string.Equals(o.Page, offPage.Page, StringComparison.OrdinalIgnoreCase))
                    .Select(o => _document.Pages.FirstOrDefault(p =>
                        string.Equals(p.Name, o.Page, StringComparison.OrdinalIgnoreCase))?.Number ?? 0)
                    .Where(number => number > 0)
                    .Distinct()
                    .OrderBy(number => number)
                    .ToList();
                if (pages.Count > 0)
                {
                    var reference = new TextBlock
                    {
                        Text = "→ " + string.Join(",", pages),
                        Foreground = OffPageBrush,
                        FontSize = FontSizePin + 1,
                        Opacity = 0.85
                    };
                    if (direction > 0)
                    {
                        Canvas.SetLeft(reference, x + 58);
                    }
                    else
                    {
                        reference.TextAlignment = TextAlignment.Right;
                        Canvas.SetLeft(reference, x - 58 - 60);
                    }
                    Canvas.SetTop(reference, Sy(y) + 1);
                    PageCanvas.Children.Add(reference);
                }
            }
        }

        var hit = new Rectangle
        {
            Width = 60 + offPage.Name.Length * FontSizeLabel * 0.62,
            Height = 30,
            Fill = Brushes.Transparent,
            Tag = offPage,
            Cursor = Cursors.Hand,
            ToolTip = UiText.Choose("跨页连接符：", "Off-page connector: ") + offPage.Name
        };
        Canvas.SetLeft(hit, direction > 0 ? x - 4 : x - hit.Width + 4);
        Canvas.SetTop(hit, Sy(y) - 16);
        hit.MouseLeftButtonDown += OffPageHit_MouseLeftButtonDown;
        PageCanvas.Children.Add(hit);
    }

    private void DrawCommentGraphic(DsnViewerCommentGraphic graphic)
    {
        // OrCAD renders comment graphics in the annotation color (dark blue-ish).
        switch (graphic.Kind)
        {
            case "text":
                var block = new TextBlock
                {
                    Text = graphic.Text,
                    Foreground = CommentBrush,
                    FontSize = FontSizeLabel
                };
                if (graphic.Rotation is 1 or 3)
                {
                    block.RenderTransform = new RotateTransform(graphic.Rotation == 1 ? 90 : 270);
                }
                Canvas.SetLeft(block, graphic.X1 - 2);
                Canvas.SetTop(block, Sy(graphic.Y1) - FontSizeLabel - 2);
                PageCanvas.Children.Add(block);
                break;
            case "line":
                AddScreenLine(graphic.X1, Sy(graphic.Y1), graphic.X2, Sy(graphic.Y2),
                    CommentBrush, DeviceStroke(1.4));
                break;
            case "box":
                var left = Math.Min(graphic.X1, graphic.X2);
                var top = Sy(Math.Max(graphic.Y1, graphic.Y2));
                AddCanvasRect(left, top, Math.Abs(graphic.X2 - graphic.X1), Math.Abs(graphic.Y2 - graphic.Y1),
                    CommentBrush, DeviceStroke(1.4), null);
                break;
            case "ellipse":
                var ellipse = new Ellipse
                {
                    Stroke = CommentBrush,
                    StrokeThickness = DeviceStroke(1.4),
                    Width = Math.Max(2, Math.Abs(graphic.X2 - graphic.X1)),
                    Height = Math.Max(2, Math.Abs(graphic.Y2 - graphic.Y1))
                };
                Canvas.SetLeft(ellipse, Math.Min(graphic.X1, graphic.X2));
                Canvas.SetTop(ellipse, Sy(Math.Max(graphic.Y1, graphic.Y2)));
                PageCanvas.Children.Add(ellipse);
                break;
            case "arc":
                // Approximate the arc between its endpoints; the exported bounding box
                // gives the true ellipse size when available.
                var arcWidth = graphic.Bounds is { } arcBounds && arcBounds.Width > 1
                    ? arcBounds.Width
                    : Math.Abs(graphic.X2 - graphic.X1);
                var arcHeight = graphic.Bounds is { } arcBounds2 && arcBounds2.Height > 1
                    ? arcBounds2.Height
                    : Math.Abs(graphic.Y2 - graphic.Y1);
                var figure = new PathFigure { StartPoint = new Point(graphic.X1, Sy(graphic.Y1)) };
                figure.Segments.Add(new ArcSegment(
                    new Point(graphic.X2, Sy(graphic.Y2)),
                    new Size(Math.Max(4, arcWidth / 2), Math.Max(4, arcHeight / 2)),
                    0, false, SweepDirection.Clockwise, true));
                var path = new System.Windows.Shapes.Path
                {
                    Data = new PathGeometry(new[] { figure }),
                    Stroke = CommentBrush,
                    StrokeThickness = DeviceStroke(1.4)
                };
                PageCanvas.Children.Add(path);
                break;
            case "poly" when graphic.Points.Count >= 2:
                if (graphic.Closed)
                {
                    var polygon = new Polygon
                    {
                        Stroke = CommentBrush,
                        StrokeThickness = DeviceStroke(1.4),
                        Fill = Brushes.Transparent
                    };
                    foreach (var point in graphic.Points)
                    {
                        polygon.Points.Add(new Point(point.X, Sy(point.Y)));
                    }
                    PageCanvas.Children.Add(polygon);
                }
                else
                {
                    var polyline = new Polyline
                    {
                        Stroke = CommentBrush,
                        StrokeThickness = DeviceStroke(1.4)
                    };
                    foreach (var point in graphic.Points)
                    {
                        polyline.Points.Add(new Point(point.X, Sy(point.Y)));
                    }
                    PageCanvas.Children.Add(polyline);
                }
                break;
        }
    }

    private void AddCanvasRect(double left, double top, double width, double height, Brush stroke, double thickness, object? tag)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var rect = new Rectangle
        {
            Width = width,
            Height = height,
            Stroke = stroke,
            StrokeThickness = thickness,
            Tag = tag
        };
        Canvas.SetLeft(rect, left);
        Canvas.SetTop(rect, top);
        PageCanvas.Children.Add(rect);
    }

    private void AddCanvasText(string text, double left, double top, double maxWidth, double size, Brush brush, bool center = false)
    {
        var block = new TextBlock
        {
            Text = text,
            Foreground = brush,
            FontSize = size,
            MaxWidth = maxWidth,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = text
        };
        if (center)
        {
            block.TextAlignment = TextAlignment.Center;
        }
        Canvas.SetLeft(block, left);
        Canvas.SetTop(block, top);
        PageCanvas.Children.Add(block);
    }

    private void AddLine(double x1, double y1, double x2, double y2, Brush stroke, double thickness, object? tag)
    {
        if (thickness <= 0)
        {
            return;
        }

        var line = new Line
        {
            X1 = x1,
            Y1 = Sy(y1),
            X2 = x2,
            Y2 = Sy(y2),
            Stroke = stroke,
            StrokeThickness = thickness,
            Tag = tag
        };
        PageCanvas.Children.Add(line);
    }

    private void UpdatePageInfoText(DsnViewerPage page)
    {
        PageInfoText.Text = UiText.Format("页 {0}/{1}: {2} · 器件 {3} · 导线 {4} · 段 {5}",
            "Page {0}/{1}: {2} · parts {3} · wires {4} · segments {5}",
            PageBox.SelectedIndex + 1, PageBox.Items.Count, page.Name,
            page.PartCount, page.WireCount, _document?.WiresOnPage(page.Name).Count() ?? 0);
    }

    // ---------- Zoom / pan ----------

    private void ApplyZoom()
    {
        PageCanvas.LayoutTransform = new ScaleTransform(_zoom, _zoom);
        ZoomText.Text = $"{_zoom * 100:0}%";
        UpdateGrid();
    }

    private void ZoomReRender()
    {
        // Stroke widths compensate for zoom, so page content must be rebuilt after
        // zoom changes. Rebuilding on every wheel step is expensive on dense pages,
        // so batch a short burst of zoom changes into one rebuild.
        if (_document is null || _rendering || _renderSuspensions > 0)
        {
            return;
        }

        _zoomRenderTimer ??= new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _zoomRenderTimer.Tick -= ZoomRenderTimer_Tick;
        _zoomRenderTimer.Tick += ZoomRenderTimer_Tick;
        _zoomRenderTimer.Stop();
        _zoomRenderTimer.Start();
    }

    private void ZoomRenderTimer_Tick(object? sender, EventArgs e)
    {
        _zoomRenderTimer?.Stop();
        if (_document is not null && !_rendering && _renderSuspensions == 0)
        {
            RenderCurrentPage();
        }
    }

    private void UpdateGrid()
    {
        if (ShowGridItem.IsChecked == true && _zoom >= 0.45)
        {
            PageCanvas.Background = _gridBrush ??= CreateGridBrush();
        }
        else
        {
            PageCanvas.Background = Brushes.White;
        }
    }

    private static Brush CreateGridBrush()
    {
        var tile = new DrawingBrush
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 10, 10),
            ViewportUnits = BrushMappingMode.Absolute,
            Drawing = new GeometryDrawing
            {
                Geometry = new EllipseGeometry(new Point(1.2, 1.2), 0.55, 0.55),
                Brush = new SolidColorBrush(Color.FromArgb(0x30, 0x60, 0x80, 0x90))
            }
        };
        tile.Freeze();
        return tile;
    }

    private void SetZoom(double zoom, Point? anchor = null)
    {
        var clamped = Math.Clamp(zoom, 0.05, 10);
        if (Math.Abs(clamped - _zoom) < 0.0001)
        {
            return;
        }

        var scroll = PageScroll;
        var oldZoom = _zoom;
        Point anchorPosition = anchor ?? new Point(scroll.ViewportWidth / 2, scroll.ViewportHeight / 2);
        double contentX, contentY;
        if (anchor is null)
        {
            contentX = PageCanvas.Width / 2;
            contentY = PageCanvas.Height / 2;
        }
        else
        {
            contentX = (scroll.HorizontalOffset + anchorPosition.X) / oldZoom;
            contentY = (scroll.VerticalOffset + anchorPosition.Y) / oldZoom;
        }

        _zoom = clamped;
        ApplyZoom();
        ZoomReRender();
        PageCanvas.UpdateLayout();
        scroll.UpdateLayout();
        scroll.ScrollToHorizontalOffset(Math.Max(0, contentX * _zoom - anchorPosition.X));
        scroll.ScrollToVerticalOffset(Math.Max(0, contentY * _zoom - anchorPosition.Y));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_busy || _document is null)
        {
            return;
        }

        // Never swallow keys while the user is typing in a search/filter box.
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.PageUp when PageBox.Items.Count > 0:
                PageBox.SelectedIndex = (PageBox.SelectedIndex - 1 + PageBox.Items.Count) % PageBox.Items.Count;
                e.Handled = true;
                break;
            case Key.PageDown when PageBox.Items.Count > 0:
                PageBox.SelectedIndex = (PageBox.SelectedIndex + 1) % PageBox.Items.Count;
                e.Handled = true;
                break;
            case Key.OemPlus or Key.Add:
                SetZoom(_zoom * 1.25);
                e.Handled = true;
                break;
            case Key.OemMinus or Key.Subtract:
                SetZoom(_zoom / 1.25);
                e.Handled = true;
                break;
            case Key.F when Keyboard.Modifiers == ModifierKeys.None:
                ZoomFit(content: true);
                e.Handled = true;
                break;
        }
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.25);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom / 1.25);

    private void ZoomReset_Click(object sender, RoutedEventArgs e) => SetZoom(1);

    private void GridToggle_Click(object sender, RoutedEventArgs e)
    {
        ShowGridItem.IsChecked = !ShowGridItem.IsChecked;
        UpdateGrid();
    }

    private void PinStubToggle_Click(object sender, RoutedEventArgs e)
    {
        ShowPinStubItem.IsChecked = !ShowPinStubItem.IsChecked;
        _showPinStubs = ShowPinStubItem.IsChecked == true;
        RenderCurrentPage();
    }

    private void ZoomFitContent_Click(object sender, RoutedEventArgs e) => ZoomFit(content: true);

    private void ZoomFitPage_Click(object sender, RoutedEventArgs e) => ZoomFit(content: false);

    private void ZoomFit(bool content)
    {
        if (_currentPage is null)
        {
            return;
        }

        var bounds = content && _currentPage.ContentBounds.IsValid
            ? new Rect(_currentPage.ContentBounds.MinX, _currentPage.Height - _currentPage.ContentBounds.MaxY,
                _currentPage.ContentBounds.Width, _currentPage.ContentBounds.Height)
            : new Rect(0, 0, _currentPage.Width, _currentPage.Height);
        bounds.Inflate(Math.Max(60, bounds.Width * 0.04), Math.Max(60, bounds.Height * 0.04));
        var viewport = new Size(PageScroll.ViewportWidth, PageScroll.ViewportHeight);
        if (bounds.Width <= 0 || bounds.Height <= 0 || viewport.Width <= 0)
        {
            return;
        }

        var zoom = Math.Min(viewport.Width / bounds.Width, viewport.Height / bounds.Height);
        _zoom = Math.Clamp(zoom, 0.05, 10);
        ApplyZoom();
        ZoomReRender();
        PageCanvas.UpdateLayout();
        PageScroll.UpdateLayout();
        PageScroll.ScrollToHorizontalOffset(Math.Max(0, bounds.X * _zoom - (viewport.Width - bounds.Width * _zoom) / 2));
        PageScroll.ScrollToVerticalOffset(Math.Max(0, bounds.Y * _zoom - (viewport.Height - bounds.Height * _zoom) / 2));
    }

    private void PageScroll_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_currentPage is null)
        {
            return;
        }

        var position = e.GetPosition(PageScroll);
        SetZoom(e.Delta > 0 ? _zoom * 1.2 : _zoom / 1.2, position);
        e.Handled = true;
    }

    private void PageCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not Canvas)
        {
            return;
        }

        _dragged = false;
        _dragStart = e.GetPosition(PageScroll);
        _dragScrollStart = new Point(PageScroll.HorizontalOffset, PageScroll.VerticalOffset);
        PageCanvas.CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (ReferenceEquals(Mouse.Captured, PageCanvas))
        {
            var position = e.GetPosition(PageScroll);
            var dx = position.X - _dragStart.X;
            var dy = position.Y - _dragStart.Y;
            if (Math.Abs(dx) + Math.Abs(dy) > 5)
            {
                _dragged = true;
                PageScroll.Cursor = Cursors.ScrollAll;
                PageScroll.ScrollToHorizontalOffset(Math.Max(0, _dragScrollStart.X - dx));
                PageScroll.ScrollToVerticalOffset(Math.Max(0, _dragScrollStart.Y - dy));
            }
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (ReferenceEquals(Mouse.Captured, PageCanvas))
        {
            PageCanvas.ReleaseMouseCapture();
            PageScroll.Cursor = null;
            if (!_dragged)
            {
                ClearSelection();
            }
        }
    }

    private void OnViewerMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle)
        {
            return;
        }

        _dragged = false;
        _dragStart = e.GetPosition(PageScroll);
        _dragScrollStart = new Point(PageScroll.HorizontalOffset, PageScroll.VerticalOffset);
        PageScroll.CaptureMouse();
    }

    private void OnViewerMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && ReferenceEquals(Mouse.Captured, PageScroll))
        {
            PageScroll.ReleaseMouseCapture();
            PageScroll.Cursor = null;
        }
    }

    private void PageCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_document is null || _currentPage is null)
        {
            return;
        }

        var position = e.GetPosition(PageCanvas);
        var dbx = position.X / _zoom;
        var dby = _currentPage.Height - position.Y / _zoom;
        var unitsPerInch = _currentPage.DocUnitsPerInch > 0 ? _currentPage.DocUnitsPerInch
            : _document.DocUnitsPerInch > 0 ? _document.DocUnitsPerInch : 100;
        var inchesPerUnit = 1.0 / unitsPerInch;
        var inchesX = dbx * inchesPerUnit;
        var inchesY = dby * inchesPerUnit;
        PositionText.Text = $"X: {inchesX:0.00}in ({inchesX * 25.4:0.0}mm)  Y: {inchesY:0.00}in ({inchesY * 25.4:0.0}mm)";
    }

    private void PageCanvas_MouseLeave(object sender, MouseEventArgs e) =>
        PositionText.Text = "X: - Y: -";

    // ---------- Selection / highlight ----------

    private void PartHit_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Rectangle { Tag: DsnViewerPart part })
        {
            SelectPart(part);
            e.Handled = true;
        }
    }

    private void WireHit_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Polyline { Tag: DsnViewerWire wire })
        {
            HighlightNet(wire.NetKey, wire.NetName, wire.IsBus);
            e.Handled = true;
        }
    }

    private void LabelHit_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Rectangle { Tag: DsnViewerLabel label })
        {
            HighlightNet(label.NetKey, label.Name, false);
            e.Handled = true;
        }
    }

    private void GlobalHit_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Rectangle { Tag: DsnViewerGlobal global })
        {
            SelectGlobal(global);
            e.Handled = true;
        }
    }

    private void OffPageHit_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Rectangle { Tag: DsnViewerOffPage offPage })
        {
            if (e.ClickCount >= 2)
            {
                // Double-click traces the signal to its counterpart page(s).
                NavigateOffPage(offPage);
            }
            else
            {
                SelectOffPage(offPage);
            }
            e.Handled = true;
        }
    }

    /// <summary>Cross-page tracing: jump to the same-named connector on another page
    /// and highlight the net attached there, OrCAD intersheet navigation style.</summary>
    private void NavigateOffPage(DsnViewerOffPage offPage)
    {
        if (_document is null)
        {
            return;
        }

        var counterparts = _document.FindOffPageCounterparts(offPage.Name, offPage.Page);
        if (counterparts.Count == 0)
        {
            StatusText.Text = UiText.Format("跨页连接符 {0} 在其他页面没有同名连接符", "Off-page {0} has no counterpart on other pages", offPage.Name);
            return;
        }

        var (page, target) = counterparts[0];
        GoToPageSilently(page.Name);
        // Highlight the net attached at the counterpart location.
        var near = _document.WiresNear(page.Name, target.Location, 40);
        var netKey = near.FirstOrDefault()?.NetKey;
        var netName = near.FirstOrDefault()?.NetName ?? offPage.Name;
        if (!string.IsNullOrEmpty(netKey))
        {
            HighlightNet(netKey, netName, false);
        }
        else
        {
            RenderCurrentPage();
        }

        // Center the view on the counterpart connector.
        var rect = new DsnViewerBounds(target.Location.X - 120, target.Location.Y - 90,
            target.Location.X + 120, target.Location.Y + 90);
        if (_zoom < 0.9)
        {
            using (SuspendRender())
            {
                SetZoom(1.2);
            }
        }
        BringIntoView(rect);
        var pagesText = string.Join(",", _document.IntersheetPageNumbers(offPage.Name, offPage.Page));
        StatusText.Text = UiText.Format("已跳转到页 {0} 的跨页连接符 {1}（其他页：{2}）",
            "Jumped to off-page {1} on page {0} (other pages: {2})",
            page.Name, offPage.Name, pagesText);
    }

    private void SelectPart(DsnViewerPart part, bool keepNetHighlight = false)
    {
        _selectedPart = part;
        if (!keepNetHighlight)
        {
            _highlightNetKey = null;
        }
        _highlightPartKeys = null;
        _cacheHighlight = null;
        RenderCurrentPage();
        ShowPartProperties(part);
        StatusText.Text = UiText.Format("已选择器件 {0} ({1}) · 引脚 {2} · 页 {3}",
            "Selected part {0} ({1}) · pins {2} · page {3}",
            part.RefDes, string.IsNullOrEmpty(part.Value) ? "-" : part.Value, part.PinCount, part.Page);
    }

    private void HighlightNet(string netKey, string netName, bool isBus)
    {
        _selectedPart = null;
        _highlightPartKeys = null;
        _cacheHighlight = null;
        _highlightNetKey = string.IsNullOrEmpty(netKey) ? null : netKey;
        RenderCurrentPage();
        ShowNetProperties(netKey, netName, isBus);
        var segments = _highlightNetKey is null ? 0 :
            (_document?.Wires.Count(w => string.Equals(w.NetKey, _highlightNetKey, StringComparison.OrdinalIgnoreCase)) ?? 0);
        StatusText.Text = UiText.Format("已高亮网络 {0}：本页/跨页共 {1} 段导线（橙色）",
            "Highlighted net {0}: {1} wire segments (orange)", string.IsNullOrEmpty(netName) ? netKey : netName, segments);
    }

    private void SelectGlobal(DsnViewerGlobal global)
    {
        _selectedPart = null;
        _highlightNetKey = null;
        _highlightPartKeys = null;
        _cacheHighlight = null;
        RenderCurrentPage();
        var rows = new List<KeyValuePair<string, string>>
        {
            new(UiText.Get("类型"), UiText.Choose("电源/地符号", "Power/ground symbol")),
            new(UiText.Get("名称"), global.Name),
            new("Net", global.NetName),
            new(UiText.Get("页"), global.Page),
            new("X", global.Location.X.ToString("0")),
            new("Y", global.Location.Y.ToString("0"))
        };
        PropertyList.ItemsSource = rows;
        NetMembersGrid.Visibility = Visibility.Collapsed;
        NetMembersHeader.Visibility = Visibility.Collapsed;
        PartPinsHeader.Visibility = Visibility.Collapsed;
        PartPinsGrid.Visibility = Visibility.Collapsed;
        PartPinsGrid.ItemsSource = null;
        PropertiesTitle.Text = UiText.Choose("全局符号属性", "Global symbol");
    }

    private void SelectOffPage(DsnViewerOffPage offPage)
    {
        _selectedPart = null;
        _highlightNetKey = null;
        _highlightPartKeys = null;
        _cacheHighlight = null;
        RenderCurrentPage();
        var rows = new List<KeyValuePair<string, string>>
        {
            new(UiText.Get("类型"), UiText.Choose("跨页连接符", "Off-page connector")),
            new(UiText.Get("名称"), offPage.Name),
            new(UiText.Get("页"), offPage.Page),
            new("X", offPage.Location.X.ToString("0")),
            new("Y", offPage.Location.Y.ToString("0"))
        };
        PropertyList.ItemsSource = rows;
        NetMembersGrid.Visibility = Visibility.Collapsed;
        NetMembersHeader.Visibility = Visibility.Collapsed;
        PartPinsHeader.Visibility = Visibility.Collapsed;
        PartPinsGrid.Visibility = Visibility.Collapsed;
        PartPinsGrid.ItemsSource = null;
        PropertiesTitle.Text = UiText.Choose("跨页连接符属性", "Off-page connector");
    }

    private void ClearSelection()
    {
        _selectedPart = null;
        _highlightNetKey = null;
        _highlightPartKeys = null;
        _cacheHighlight = null;
        RenderCurrentPage();
        PropertyList.ItemsSource = null;
        NetMembersGrid.Visibility = Visibility.Collapsed;
        NetMembersHeader.Visibility = Visibility.Collapsed;
        PartPinsHeader.Visibility = Visibility.Collapsed;
        PartPinsGrid.Visibility = Visibility.Collapsed;
        PartPinsGrid.ItemsSource = null;
        PropertiesTitle.Text = UiText.Choose("属性（点击器件或导线）", "Properties (click a part or wire)");
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || _currentPage is null || PageCanvas.Children.Count == 0)
        {
            StatusText.Text = UiText.Choose("尚未加载页面，无法导出。", "No page loaded; nothing to export.");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = UiText.Get("导出页面 PNG"),
            Filter = "PNG 图片 (*.png)|*.png",
            AddExtension = true,
            DefaultExt = ".png",
            FileName = $"{_document.DesignName}-{_currentPage.Name}-page{_currentPage.Number}.png"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            PageCanvas.UpdateLayout();
            var canvasWidth = Math.Max(1, PageCanvas.ActualWidth);
            var canvasHeight = Math.Max(1, PageCanvas.ActualHeight);
            // Guard against enormous bitmaps at high zoom on large pages.
            const double maxDimension = 12000;
            var exportZoom = _zoom;
            var largest = Math.Max(canvasWidth, canvasHeight) * exportZoom;
            if (largest > maxDimension)
            {
                exportZoom = maxDimension / Math.Max(canvasWidth, canvasHeight);
                StatusText.Text = UiText.Format("导出缩放已限制为 {0:0}%（防止超大图片）",
                    "Export scale capped at {0:0}% (image size limit)", exportZoom * 100);
            }

            var originalTransform = PageCanvas.LayoutTransform;
            BitmapSource bitmap;
            try
            {
                PageCanvas.LayoutTransform = new ScaleTransform(exportZoom, exportZoom);
                PageCanvas.UpdateLayout();
                var width = Math.Max(1, Math.Ceiling(canvasWidth * exportZoom));
                var height = Math.Max(1, Math.Ceiling(canvasHeight * exportZoom));
                var target = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
                target.Render(PageCanvas);
                bitmap = target;
            }
            finally
            {
                PageCanvas.LayoutTransform = originalTransform;
                PageCanvas.UpdateLayout();
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(dialog.FileName);
            encoder.Save(stream);
            StatusText.Text = UiText.Choose("已导出页面图片：", "Page exported: ") + dialog.FileName;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, UiText.Get("导出 PNG 失败"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ClearHighlight_Click(object sender, RoutedEventArgs e) => ClearSelection();

    private void ApplyHighlightOverlay()
    {
        if (_document is null || _currentPage is null)
        {
            return;
        }

        if (_highlightNetKey is not null)
        {
            foreach (var wire in _document.WiresOnPage(_currentPage.Name))
            {
                if (!string.Equals(wire.NetKey, _highlightNetKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var overlay = new Polyline
                {
                    Stroke = HighlightBrush,
                    StrokeThickness = DeviceStroke(wire.IsBus ? 7 : 3.4),
                    Opacity = 0.95
                };
                foreach (var point in wire.Points)
                {
                    overlay.Points.Add(new Point(point.X, Sy(point.Y)));
                }
                PageCanvas.Children.Add(overlay);
            }
        }

        // Design-cache instance highlight: dashed outline around each instance bbox.
        if (_highlightPartKeys is { Count: > 0 })
        {
            foreach (var part in _document.PartsOnPage(_currentPage.Name))
            {
                if (!_highlightPartKeys.Contains(part.Key) || !part.HasBounds)
                {
                    continue;
                }

                var bounds = part.Bounds;
                var outline = new Rectangle
                {
                    Width = bounds.Width + 16,
                    Height = bounds.Height + 16,
                    Stroke = HighlightBrush,
                    StrokeThickness = DeviceStroke(2.2),
                    StrokeDashArray = new DoubleCollection { 6, 4 },
                    Fill = Brushes.Transparent
                };
                Canvas.SetLeft(outline, bounds.MinX - 8);
                Canvas.SetTop(outline, Sy(bounds.MaxY) - 8);
                PageCanvas.Children.Add(outline);
            }
        }
    }

    // ---------- Properties panel ----------

    private void ShowPartProperties(DsnViewerPart part)
    {
        var rows = new List<KeyValuePair<string, string>>
        {
            new("RefDes", part.RefDes),
            new("Value", part.Value),
            new("Part Number", part.PartNumber),
            new("Footprint", part.Footprint),
            new("Part Type", part.PartType),
            new(UiText.Get("引脚"), part.PinCount.ToString()),
            new("IC", part.IsIc ? "Yes" : "No"),
            new(UiText.Get("页"), part.Page),
            new("Source Part", part.SourcePart),
            new("Source Library", part.SourceLibrary),
            new("Rotation", part.Rotation.ToString()),
            new("Mirror", part.Mirrored ? "Yes" : "No")
        };
        foreach (var (name, value) in part.Properties)
        {
            rows.Add(new KeyValuePair<string, string>(name, value));
        }

        PropertyList.ItemsSource = rows;
        NetMembersGrid.Visibility = Visibility.Collapsed;
        NetMembersHeader.Visibility = Visibility.Collapsed;
        if (part.Pins.Count > 0)
        {
            PartPinsHeader.Text = UiText.Choose("引脚（双击行高亮网络）", "Pins (double-click a row to highlight its net)");
            PartPinsHeader.Visibility = Visibility.Visible;
            PartPinsGrid.Visibility = Visibility.Visible;
            PartPinsGrid.ItemsSource = part.Pins.Select(p => new PinRow(
                p.Number, p.Name, PinTypeName(p.TypeCode), p.NetName, p.NetKey)).ToList();
        }
        else
        {
            PartPinsHeader.Visibility = Visibility.Collapsed;
            PartPinsGrid.Visibility = Visibility.Collapsed;
            PartPinsGrid.ItemsSource = null;
        }

        PropertiesTitle.Text = UiText.Format("器件属性 · {0} ({1} 项)",
            "Part properties · {0} ({1} entries)", part.RefDes, rows.Count);
    }

    private static string PinTypeName(int typeCode) => typeCode switch
    {
        1 => "Input",
        2 => "Output",
        3 => "Bidirectional",
        4 => "Passive",
        5 => "TriState",
        6 => "OpenCollector",
        7 => "Power",
        _ => "Unknown"
    };

    private sealed record PinRow(string Number, string Name, string TypeName, string NetName, string NetKey);

    private void PartPinsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as DataGrid)?.SelectedItem is not PinRow row || string.IsNullOrEmpty(row.NetName))
        {
            return;
        }

        HighlightNet(row.NetKey, row.NetName, false);
    }

    private void NetMembersGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_document is null || (sender as DataGrid)?.SelectedItem is not DsnViewerNetMember member)
        {
            return;
        }

        // Cross-probe: jump to the member part's page, keep the net highlighted, select the part.
        var part = _document.Parts.FirstOrDefault(p =>
            string.Equals(p.RefDes, member.RefDes, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.Page, member.Page, StringComparison.OrdinalIgnoreCase)) ??
            _document.FindPartByRefDes(member.RefDes);
        if (part is null)
        {
            StatusText.Text = UiText.Choose("未找到该网络成员对应的器件：", "No part found for net member: ") + member.RefDes;
            return;
        }

        GoToPageSilently(part.Page);
        SelectPart(part, keepNetHighlight: true);
        if (part.HasBounds)
        {
            if (_zoom < 1.1)
            {
                using (SuspendRender())
                {
                    SetZoom(1.5);
                }
            }

            BringIntoView(part.Bounds);
        }

        StatusText.Text = UiText.Format("已跳转到 {0}.{1} 所在页 {2}（网络保持高亮）",
            "Jumped to {0}.{1} on page {2} (net stays highlighted)",
            member.RefDes, member.PinNumber, part.Page);
    }

    private void ShowNetProperties(string netKey, string netName, bool isBus)
    {
        var net = _document?.Nets.FirstOrDefault(n =>
            string.Equals(n.NetKey, netKey, StringComparison.OrdinalIgnoreCase));
        var rows = new List<KeyValuePair<string, string>>
        {
            new("Net", string.IsNullOrEmpty(netName) ? net?.DisplayName ?? netKey : netName),
            new("Net Key", netKey),
            new(UiText.Get("类型"), isBus ? UiText.Choose("总线", "Bus") : UiText.Choose("导线", "Wire")),
            new("Power", net?.IsPower == true ? "Yes" : "No"),
            new("GND", net?.IsGround == true ? "Yes" : "No"),
            new(UiText.Get("成员引脚"), net?.Members.Count.ToString() ?? "0")
        };
        if (net is not null)
        {
            foreach (var (name, value) in net.Properties)
            {
                rows.Add(new KeyValuePair<string, string>(name, value));
            }
        }

        PropertyList.ItemsSource = rows;
        PartPinsHeader.Visibility = Visibility.Collapsed;
        PartPinsGrid.Visibility = Visibility.Collapsed;
        PartPinsGrid.ItemsSource = null;
        if (net is not null && net.Members.Count > 0)
        {
            NetMembersHeader.Visibility = Visibility.Visible;
            NetMembersGrid.Visibility = Visibility.Visible;
            NetMembersGrid.ItemsSource = net.Members;
        }
        else
        {
            NetMembersHeader.Visibility = Visibility.Collapsed;
            NetMembersGrid.Visibility = Visibility.Collapsed;
        }

        PropertiesTitle.Text = UiText.Format("网络属性 · {0}", "Net properties · {0}",
            string.IsNullOrEmpty(netName) ? net?.DisplayName ?? netKey : netName);
    }

    // ---------- Search ----------

    private void SearchGo_Click(object sender, RoutedEventArgs e) => RunSearch();

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            RunSearch();
            e.Handled = true;
        }
    }

    private void RunSearch()
    {
        if (_document is null)
        {
            return;
        }

        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            ClearSelection();
            SearchResultsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        _searchResults = DsnViewerSearch.Search(_document, query);
        if (_searchResults.Count == 0)
        {
            SearchResultsPanel.Visibility = Visibility.Collapsed;
            StatusText.Text = UiText.Choose("未找到匹配的器件、网络或跨页连接符：", "No matching parts, nets or off-page connectors: ") + query;
            return;
        }

        foreach (var row in _searchResults)
        {
            row.KindText = row.Kind switch
            {
                "part" => UiText.Choose("器件", "Part"),
                "net" => UiText.Choose("网络", "Net"),
                _ => UiText.Choose("跨页", "Offpage")
            };
        }

        SearchResultsGrid.ItemsSource = _searchResults;
        SearchResultsPanel.Visibility = Visibility.Visible;
        var truncated = _searchResults.Count >= DsnViewerSearch.MaxResults;
        SearchResultsHeader.Text = UiText.Format("查找结果 {0} 项{1}（双击或回车定位）",
            "Find results {0}{1} (double-click or Enter to navigate)",
            truncated ? $"{_searchResults.Count}+" : _searchResults.Count.ToString(),
            truncated ? UiText.Choose("（已截断）", " (truncated)") : string.Empty);
        SearchResultsGrid.SelectedIndex = 0;

        // Navigate to the first (best) match immediately, OrCAD Find style.
        NavigateToSearchResult(_searchResults[0]);
        StatusText.Text = UiText.Format("{0} 项匹配“{1}”{2}，已定位第 1 项（双击结果行可跳转其余匹配）",
            "{0} matches for \"{1}\"{2}; navigated to the first (double-click rows to jump)",
            truncated ? $"{_searchResults.Count}+" : _searchResults.Count.ToString(), query,
            truncated ? UiText.Choose("（结果已截断，请细化关键词）", " (truncated; refine the query)") : string.Empty);
    }

    private void SearchResultsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SearchResultsGrid.SelectedItem is DsnSearchResult result)
        {
            NavigateToSearchResult(result);
            e.Handled = true;
        }
    }

    private void SearchResultsGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SearchResultsGrid.SelectedItem is DsnSearchResult result)
        {
            NavigateToSearchResult(result);
            e.Handled = true;
        }
    }

    private void SearchResultsClose_Click(object sender, RoutedEventArgs e)
    {
        SearchResultsPanel.Visibility = Visibility.Collapsed;
    }

    private void NavigateToSearchResult(DsnSearchResult result)
    {
        if (_document is null)
        {
            return;
        }

        switch (result.Target)
        {
            case DsnViewerPart part:
            {
                using (SuspendRender())
                {
                    GoToPageSilently(part.Page);
                }

                if (part.HasBounds && _currentPage is not null)
                {
                    if (_zoom < 1.1)
                    {
                        using (SuspendRender())
                        {
                            SetZoom(1.5);
                        }
                    }

                    SelectPart(part, keepNetHighlight: false);
                    BringIntoView(part.Bounds);
                }
                else
                {
                    SelectPart(part, keepNetHighlight: false);
                }
                break;
            }
            case DsnViewerNet net:
            {
                var netPage = _document.FirstPageOfNet(net.NetKey);
                if (!string.IsNullOrEmpty(netPage))
                {
                    GoToPage(netPage);
                }

                HighlightNet(net.NetKey, net.DisplayName, false);
                break;
            }
            case DsnViewerOffPage offPage:
                GoToPage(offPage.Page);
                NavigateOffPage(offPage);
                break;
        }
    }

    private void BringIntoView(DsnViewerBounds bounds)
    {
        var rect = new Rect(bounds.MinX, Sy(bounds.MaxY), bounds.Width, bounds.Height);
        rect.Inflate(240, 180);
        PageCanvas.UpdateLayout();
        PageScroll.UpdateLayout();
        PageScroll.ScrollToHorizontalOffset(Math.Max(0, rect.X * _zoom - 40));
        PageScroll.ScrollToVerticalOffset(Math.Max(0, rect.Y * _zoom - 40));
    }

    private static bool IsGroundName(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name,
            @"^(GND|AGND|DGND|PGND|EARTH|VSS)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
