using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using SchAi.Adapter.Capture;
using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;
using SchAi.Data.Workspace;
using SchAi.Application;
using SchAi.Application.DsnViewer;
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;
using SchAi.Desktop.Appearance;

namespace SchAi.Desktop;

public partial class MainWindow : Window
{
    private WorkspaceManager _workspace = null!;
    private SchematicAnalysisService _analysisService = null!;
    private ProjectManifest? _activeProject;
    private DesignManifest? _activeDesign;
    private DesignModel? _design;
    private AnalysisResult? _analysis;
    private DesignFacts? _facts;
    private HighSpeedReport? _highSpeed;
    private ChecklistRunResult? _checklist;
    private string? _lastReportPath;
    private DesignRunInfo? _loadedRun;
    private WeakReference<DsnViewerWindow>? _viewerWindow;
    private List<ComponentModel> _allComponents = new();
    private ChecklistTemplateInfo? _templatePreview;
    private bool _busy;
    private CancellationTokenSource? _runCancellation;
    private bool _closeAfterCancellation;
    private const string DesignInputFilter = "原理图文件 (*.dsn;*.dsh;*.opj;*.sch;*.pdf)|*.dsn;*.dsh;*.opj;*.sch;*.pdf|PDF 原理图 (*.pdf)|*.pdf|OrCAD Capture (*.dsn)|*.dsn|Capture 内容识别 (*.dsh)|*.dsh|OrCAD 项目 (*.opj)|*.opj|PSpice (*.sch)|*.sch|所有文件|*.*";

    public MainWindow()
    {
        InitializeComponent();
        InitializeAppearance();
        Closing += (_, e) =>
        {
            if (!_busy) return;
            e.Cancel = true;
            if (_runCancellation is not null && MessageBox.Show(this, UiText.Choose("分析正在运行，是否取消？取消完成后关闭窗口。", "Analysis is running. Cancel it and close when cleanup finishes?"),
                    UiText.Get("取消分析"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                _closeAfterCancellation = true;
                _runCancellation.Cancel();
            }
        };
        SourceInitialized += (_, _) => Layout.WindowSizing.ApplyCompactSize(this);
        Loaded += (_, _) => Layout.WindowIcon.Apply(this);
        WorkspaceRootBox.Text = WorkspaceOptions.DefaultRootPath;
        ChecklistTemplateBox.Text = FindChecklistTemplate() ?? string.Empty;
        ReviewMembersBox.Text = Environment.UserName;
        AllowDrop = true;
        DragOver += MainWindow_DragOver;
        Drop += MainWindow_Drop;
        Loaded += async (_, _) =>
        {
            Presentation.Refresh(this);
            InitializeWorkspace();
            await PreviewChecklistAsync();
            MainTabs.SelectedItem = SetupTab;
            OpenDesignFromCommandLine();
        };
    }

    /// <summary>Opens the design passed on the command line, e.g. `SchAi.Desktop.exe board.dsn`
    /// or Explorer's "Open with": fills the task setup and launches the read-only viewer.</summary>
    private void OpenDesignFromCommandLine()
    {
        try
        {
            var path = DsnViewerLaunch.FindDesignArgument(Environment.GetCommandLineArgs().Skip(1));
            if (path is null)
            {
                return;
            }

            DesignFileBox.Text = path;
            _activeDesign = null;
            ClearResult();
            AppendLog("命令行设计文件: " + path);
            WorkflowStatusText.Text = UiText.Format("已从命令行载入 {0}。", "Loaded {0} from the command line.", Path.GetFileName(path));
            var kind = DesignFileDetector.DetectKind(path);
            if (!kind.IsSupported())
            {
                return;
            }

            if (DsnViewerLaunch.IsViewerOpenable(kind))
            {
                AppendLog("自动打开原理图浏览器: " + path);
                ShowDsnViewer(path: path);
            }
        }
        catch (Exception ex)
        {
            ShowError(ex, "打开命令行设计失败");
        }
    }

    private void MainWindow_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = HasDesignDrop(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void MainWindow_Drop(object sender, DragEventArgs e)
    {
        if (_busy || !HasDesignDrop(e))
        {
            return;
        }

        try
        {
            var path = GetDesignDrop(e);
            if (path is null)
            {
                return;
            }

            DesignFileBox.Text = path;
            _activeDesign = null;
            ClearResult();
            AppendLog("拖入原理图: " + path);
            WorkflowStatusText.Text = UiText.Format("已拖入 {0}，可选择检查表后开始。", "Dropped {0}. Choose a template to start.", Path.GetFileName(path));
            if (DsnViewerLaunch.IsViewerOpenable(DesignFileDetector.DetectKind(path)))
            {
                ShowDsnViewer(path: path);
            }
        }
        catch (Exception ex)
        {
            ShowError(ex, "打开拖入的原理图失败");
        }
    }

    private static bool HasDesignDrop(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) &&
        e.Data.GetData(DataFormats.FileDrop) is string[] files &&
        files.Any(file => File.Exists(file) && DesignFileDetector.DetectKind(file).IsSupported());

    private static string? GetDesignDrop(DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files)
        {
            return null;
        }

        foreach (var file in files)
        {
            if (File.Exists(file) && DesignFileDetector.DetectKind(file).IsSupported())
            {
                return file;
            }
        }

        return null;
    }

    private void InitializeWorkspace()
    {
        try
        {
            EnsureServices();
            RefreshProjectTree();
            AppendLog($"Workspace: {_workspace.Options.RootPath}");

            var cadence = new CadenceOptions();
            AppendLog(cadence.IsValid
                ? $"Cadence Tcl: {cadence.InstallRoot}"
                : $"Cadence Tcl environment not found. InstallRoot={cadence.InstallRoot}");

            var parser = new PythonParserOptions();
            AppendLog(parser.IsValid
                ? $"Python parser: {parser.ParserRoot}"
                : $"Python parser environment not found. ParserRoot={parser.ParserRoot}");

            StatusText.Text = UiText.Get("就绪");
        }
        catch (Exception ex)
        {
            ShowError(ex, "初始化工作区失败");
        }
    }

    private void EnsureServices()
    {
        var root = WorkspaceRootBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(root))
        {
            root = WorkspaceOptions.DefaultRootPath;
            WorkspaceRootBox.Text = root;
        }

        root = Path.GetFullPath(root);
        if (_workspace is not null &&
            string.Equals(_workspace.Options.RootPath, root, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _workspace = new WorkspaceManager(new WorkspaceOptions { RootPath = root });
        _workspace.Options.RootPath = root;
        Directory.CreateDirectory(root);
        _analysisService = new SchematicAnalysisService(_workspace);
    }

    private void RefreshProjectTree()
    {
        EnsureServices();
        ProjectTree.Items.Clear();
        var projects = _workspace.ListProjects();
        var rootItem = new TreeViewItem
        {
            Header = UiText.Get("工作区"),
            IsExpanded = true
        };

        foreach (var project in projects)
        {
            var projectItem = new TreeViewItem
            {
                Header = $"{project.Name} ({project.DesignIds.Count})",
                Tag = project,
                IsExpanded = true
            };

            foreach (var design in _workspace.ListDesigns(project.ProjectId))
            {
                projectItem.Items.Add(new TreeViewItem
                {
                    Header = $"{design.DisplayName} [{design.Status}]",
                    Tag = design
                });
            }

            rootItem.Items.Add(projectItem);
        }

        ProjectTree.Items.Add(rootItem);
        StatusText.Text = UiText.Format("项目 {0} 个", "{0} projects", projects.Count);
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var dialog = new PromptDialog(
            UiText.Get("新建项目"),
            UiText.Get("请输入项目名称："),
            $"Project-{DateTime.Now:yyyyMMdd-HHmmss}")
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            EnsureServices();
            _activeProject = _workspace.CreateProject(dialog.Value);
            AppendLog($"已创建项目: {_activeProject.Name} ({_activeProject.ProjectId})");
            RefreshProjectTree();
        }
        catch (Exception ex)
        {
            ShowError(ex, "创建项目失败");
        }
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
            Filter = DesignInputFilter
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var source = DesignFileDetector.Detect(dialog.FileName);
            if (!source.Kind.IsSupported()) throw new NotSupportedException("请选择 .dsn/.dsh/.opj/.sch/.pdf 原理图文件。");
            DesignFileBox.Text = dialog.FileName;
            _activeDesign = null;
            ClearResult();
            WorkflowStatusText.Text = UiText.Format("已选择 {0}，请选择检查表后开始。", "Selected {0}. Choose a template to start.", source.FileName);
            AppendLog($"选择原理图: {dialog.FileName} ({source.Kind.ToDisplayName()})");
        }
        catch (Exception ex)
        {
            ShowError(ex, "选择原理图失败");
        }
    }

    private async void RunAnalysis_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var designPath = DesignFileBox.Text.Trim().Trim('"');
            if (!File.Exists(designPath))
            {
                MessageBox.Show(this, UiText.Choose("请先选择原理图，或粘贴有效的 .dsn/.dsh/.opj/.sch/.pdf 完整路径。", "Choose a schematic or paste a valid .dsn/.dsh/.opj/.sch/.pdf path."), "SCH-AI", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var template = ChecklistTemplateBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(template) || !File.Exists(template))
            {
                var dialog = new OpenFileDialog
                {
                    Title = UiText.Get("选择 Schematic Design Check List 模板"),
                    Filter = ChecklistWorkbook.InputFilter
                };
                if (dialog.ShowDialog(this) == true)
                {
                    template = dialog.FileName;
                    ChecklistTemplateBox.Text = template;
                }
            }

            if (string.IsNullOrWhiteSpace(template) || !File.Exists(template))
            {
                MessageBox.Show(this, UiText.Choose("请先选择检查表 .xlsx/.xls/.xltx，才能自动填写。", "Select a .xlsx/.xls/.xltx Checklist template first."), "SCH-AI");
                return;
            }

            EnsureServices();
            var detected = DesignFileDetector.Detect(designPath);
            if (!detected.Kind.IsSupported()) throw new NotSupportedException("所选文件不是支持的原理图格式。");
            var output = ReportOutputBox.Text.Trim().Trim('"');
            if (!ValidateOutputPath(output, template, designPath)) return;
            var preview = await Task.Run(() => new ChecklistTemplateReader().Read(template));
            if (!ConfirmLegacyConversion(template)) return;
            if (preview.ProfileId == ChecklistProfiles.Unrecognized && MessageBox.Show(this,
                UiText.Choose("此模板的检查内容与已支持版本不同。会提取设计资料并填写人工核对提示，不会按编号误套规则。是否继续？", "This template differs from supported versions. Items will require manual review; numbered rules will not be misapplied. Continue?"), "Custom Checklist",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _templatePreview = preview;
            TemplateInfoText.Text = UiText.Format("{0} · {1} 项 · {2}", "{0} · {1} items · {2}", Path.GetExtension(template), preview.Items.Count, preview.ProfileId);
            ClearResult();
            if (_activeProject is null)
                _activeProject = _workspace.CreateProject(Path.GetFileNameWithoutExtension(designPath));
            _runCancellation = new CancellationTokenSource();
            CancelRunButton.IsEnabled = true;
            _activeDesign = await Task.Run(() => _workspace.ImportDesignAsync(_activeProject.ProjectId, designPath, _runCancellation.Token));
            string? resumePdfRunId = null;
            if (detected.Kind == DesignFileKind.Pdf)
            {
                var draft = _activeDesign.Runs.LastOrDefault(r => RunStatus.IsReviewable(r.Status) &&
                    File.Exists(Path.Combine(r.ExtractDirectory, "pdf-review.json")));
                if (draft is not null && MessageBox.Show(this, UiText.Choose("此 PDF 有未完成的确认草稿，是否继续确认？选择否将重新提取。", "A review draft exists for this PDF. Resume it? Choose No to extract again."),
                        UiText.Choose("PDF 确认草稿", "PDF review draft"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    resumePdfRunId = draft.RunId;
            }
            _activeProject = _workspace.LoadProject(_activeProject.ProjectId);
            AppendLog($"开始分析: {_activeDesign.DisplayName} ({_activeDesign.DesignId})");
            var progress = new Progress<string>(message =>
            {
                AppendLog(message);
                WorkflowStatusText.Text = message;
            });
            var result = await _analysisService.RunAsync(
                _activeProject.ProjectId,
                _activeDesign,
                new AnalysisRunOptions
                {
                    ChecklistTemplatePath = template,
                    ReviewMembers = ReviewMembersBox.Text.Trim(),
                    ReportOutputPath = string.IsNullOrWhiteSpace(output) ? null : output,
                    ResumePdfRunId = resumePdfRunId,
                    ImpedanceRulesPath = string.IsNullOrWhiteSpace(ImpedanceRulesBox.Text) ? null : ImpedanceRulesBox.Text.Trim().Trim('"'),
                    ReviewPdfAsync = (path, token) => Dispatcher.InvokeAsync(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        var reviewWindow = new PdfReviewWindow(path, _activeDesign.ResolvedDsnPath ?? designPath, ReviewMembersBox.Text.Trim()) { Owner = this };
                        using var registration = token.Register(() => Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (reviewWindow.IsVisible) reviewWindow.SaveDraftAndClose();
                        })));
                        return reviewWindow.ShowDialog() == true;
                    }).Task
                },
                progress, _runCancellation.Token);

            if (result.Outcome is AnalysisOutcome.DraftSaved or AnalysisOutcome.Cancelled)
            {
                RefreshProjectTree();
                WorkflowStatusText.Text = result.Outcome == AnalysisOutcome.DraftSaved
                    ? UiText.Choose("PDF 草稿已保留，可下次继续确认；未生成检查报告。", "PDF draft saved for later review. No report was generated.") : UiText.Choose("分析已取消。", "Analysis cancelled.");
                AppendLog(WorkflowStatusText.Text);
                return;
            }

            if (!result.Success)
            {
                AppendLog("[FAILED] " + result.Error);
                WorkflowStatusText.Text = UiText.Choose("提取/填写失败，请查看运行日志：", "Extraction/report failed. See the run log: ") + result.Error;
                MessageBox.Show(
                    this,
                    result.Error ?? "分析失败。",
                    "SCH-AI",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            _design = result.Design;
            _analysis = result.Analysis;
            _facts = result.Facts;
            _highSpeed = result.HighSpeed;
            _checklist = result.Checklist;
            _lastReportPath = result.ReportPath;
            _loadedRun = result.Run;
            _activeDesign = _workspace.LoadDesign(_activeProject.ProjectId, _activeDesign.DesignId);

            UpdateUi();
            RefreshProjectTree();
            SelectDesign(_activeDesign.DesignId);
            MainTabs.SelectedItem = ChecklistTab;
            WorkflowStatusText.Text = UiText.Format("完成：已提取设计资料并填写 {0} 项；待确认项目请人工复核。", "Complete: {0} Checklist items written. Unresolved items require human review.", _checklist?.Summary.Total ?? 0);
            if (_highSpeed is not null)
                AppendLog($"阻抗标注核对：匹配 {Value(_highSpeed.Summary, "impedanceMatchCount")} / 冲突 {Value(_highSpeed.Summary, "impedanceConflictCount")} / 缺标注 {Value(_highSpeed.Summary, "impedanceMissingCount")} / 未绑定注释 {_highSpeed.UnassignedAnnotations.Count}；不是 PCB 实测合格结论。");
            AppendLog($"分析完成: {_activeDesign.DisplayName}");
            if (!string.IsNullOrWhiteSpace(_lastReportPath))
            {
                AppendLog($"检查表: {_lastReportPath}");
                OpenReportButton.IsEnabled = true;
            }
        }
        catch (OperationCanceledException)
        {
            WorkflowStatusText.Text = UiText.Choose("分析已取消。", "Analysis cancelled.");
            AppendLog(WorkflowStatusText.Text);
        }
        catch (Exception ex)
        {
            WorkflowStatusText.Text = UiText.Choose("提取/填写失败：", "Extraction/report failed: ") + ex.Message;
            ShowError(ex, "运行分析失败");
        }
        finally
        {
            _runCancellation?.Dispose();
            _runCancellation = null;
            SetBusy(false);
            if (_closeAfterCancellation) Close();
        }
    }

    private void OpenReport_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastReportPath) || !File.Exists(_lastReportPath))
        {
            MessageBox.Show(this, UiText.Choose("还没有生成检查表。", "No report has been generated yet."), "SCH-AI", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try { Process.Start(new ProcessStartInfo
        {
            FileName = _lastReportPath,
            UseShellExecute = true
        }); }
        catch (Exception ex) { ShowError(ex, "打开报告失败"); }
    }

    private void BrowseImpedanceRules_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择项目阻抗/速率规则（含拓扑与手册依据）", Filter = "阻抗规则 (*.json)|*.json" };
        if (dialog.ShowDialog(this) == true) ImpedanceRulesBox.Text = dialog.FileName;
    }

    private async void GenerateChecklist_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            if (_design is null || _analysis is null || _loadedRun is null || _activeProject is null)
            {
                MessageBox.Show(this, UiText.Choose("请先选择已完成分析的设计，或运行解析与检查。", "Select a completed design or run analysis first."), "SCH-AI");
                return;
            }
            var templatePath = ChecklistTemplateBox.Text.Trim();
            if (!File.Exists(templatePath))
            {
                MessageBox.Show(this, UiText.Choose("请先选择有效的检查表 .xlsx/.xls/.xltx。", "Select a valid .xlsx/.xls/.xltx template first."), "SCH-AI");
                return;
            }
            var dialog = new SaveFileDialog
            {
                Title = UiText.Get("另存为已填写的原理图检查表"),
                Filter = ChecklistWorkbook.OutputFilter,
                AddExtension = true,
                DefaultExt = ".xlsx",
                FileName = _design.Name + "-Checklist-filled.xlsx",
                InitialDirectory = _loadedRun.ChecksDirectory
            };
            Directory.CreateDirectory(_loadedRun.ChecksDirectory);
            if (dialog.ShowDialog(this) != true) return;

            var design = _design;
            var analysis = _analysis;
            var facts = _facts;
            var highSpeed = _highSpeed;
            var run = _loadedRun;
            var projectName = _activeProject.Name;
            var reviewers = ReviewMembersBox.Text.Trim();
            if (!ValidateOutputPath(dialog.FileName, templatePath, design.SourceFile)) return;
            if (!ConfirmLegacyConversion(templatePath)) return;
            if (!string.IsNullOrWhiteSpace(ImpedanceRulesBox.Text))
                AppendLog("重新填写仅复用原分析的阻抗规则；要应用新规则，请点击开始重新分析。");
            _runCancellation = new CancellationTokenSource();
            CancelRunButton.IsEnabled = true;
            var checklist = await ReportExportService.ExportAsync(templatePath, dialog.FileName, projectName,
                reviewers, design, analysis, run, facts, highSpeed, _runCancellation.Token);
            _checklist = checklist;
            _lastReportPath = dialog.FileName;
            UpdateUi();
            MainTabs.SelectedItem = ChecklistTab;
            WorkflowStatusText.Text = UiText.Choose("检查表已重新填写：", "Checklist exported: ") + dialog.FileName;
            AppendLog($"检查表已生成（复用已有原理图分析）: {dialog.FileName}, profile={checklist.TemplateProfile}");
            AppendLog("G 列 Check 仅验证通过（Pass）项填 OK，其余留空；详细原因见 F 列备注及 SCH-AI Checklist。H 列 Approved 由人工批准。");
        }
        catch (OperationCanceledException)
        {
            WorkflowStatusText.Text = UiText.Choose("报告导出已取消，原报告和历史记录保持不变。", "Report export cancelled. Existing reports and history are unchanged.");
        }
        catch (Exception ex) { ShowError(ex, "生成检查表失败"); }
        finally
        {
            _runCancellation?.Dispose();
            _runCancellation = null;
            SetBusy(false);
            if (_closeAfterCancellation) Close();
        }
    }

    private void OpenWorkspace_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureServices();
            Process.Start(new ProcessStartInfo(_workspace.Options.RootPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError(ex, "打开工作区失败");
        }
    }

    /// <summary>Shows a single viewer window reused across opens; brings an existing
    /// window to the front and loads the new design into it.</summary>
    private void ShowDsnViewer(string? path = null, DsnViewerDocument? document = null)
    {
        if (_viewerWindow is not null && _viewerWindow.TryGetTarget(out var existing) && existing.IsLoaded)
        {
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }
            existing.Activate();
            if (path is not null)
            {
                existing.OpenDesignPath(path);
            }
            else if (document is not null)
            {
                existing.LoadDocument(document);
            }
            return;
        }

        var window = path is not null
            ? new DsnViewerWindow(path, _workspace) { Owner = this }
            : new DsnViewerWindow(document ?? new DsnViewerDocument(), _workspace) { Owner = this };
        _viewerWindow = new WeakReference<DsnViewerWindow>(window);
        window.Show();
    }

    private void OpenDsnViewer_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        try
        {
            EnsureServices();
            // Prefer the extraction of the currently loaded run: instant, no re-extract.
            if (_loadedRun is not null && Directory.Exists(_loadedRun.ExtractDirectory))
            {
                var document = new SchAi.Application.DsnViewer.DsnViewerService(_workspace)
                    .ReadFromExtraction(_loadedRun.ExtractDirectory);
                if (document is not null)
                {
                    document.SourceFile = _activeDesign?.SourcePath ?? document.SourceFile;
                    if (string.IsNullOrEmpty(document.DesignName) || document.DesignName.Contains('\\') || document.DesignName.Contains('/'))
                    {
                        document.DesignName = _activeDesign?.DisplayName ??
                            Path.GetFileNameWithoutExtension(document.SourceFile);
                    }
                    AppendLog("原理图浏览器: 复用提取数据 " + _loadedRun.ExtractDirectory);
                    ShowDsnViewer(document: document);
                    return;
                }
            }

            var designPath = DesignFileBox.Text.Trim().Trim('"');
            if (File.Exists(designPath) && DesignFileDetector.DetectKind(designPath) is DesignFileKind.Dsn
                or DesignFileKind.Opj or DesignFileKind.Dsh)
            {
                AppendLog("原理图浏览器: 打开 " + designPath);
                ShowDsnViewer(path: designPath);
                return;
            }

            AppendLog("原理图浏览器: 等待选择 .dsn/.opj/.dsh 文件");
            ShowDsnViewer();
        }
        catch (Exception ex)
        {
            ShowError(ex, "打开原理图浏览器失败");
        }
    }

    private void BrowseWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new OpenFolderDialog
        {
            Title = UiText.Get("选择 SCH-AI 工作区目录"),
            InitialDirectory = WorkspaceRootBox.Text
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        WorkspaceRootBox.Text = dialog.FolderName;
        _activeProject = null;
        _activeDesign = null;
        ClearResult();
        try
        {
            EnsureServices();
            RefreshProjectTree();
            AppendLog($"工作区切换为: {_workspace.Options.RootPath}");
        }
        catch (Exception ex)
        {
            ShowError(ex, "切换工作区失败");
        }
    }

    private async void BrowseChecklist_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = UiText.Get("选择 Schematic Design Check List 模板"),
            Filter = ChecklistWorkbook.InputFilter
        };
        if (dialog.ShowDialog(this) == true)
        {
            ChecklistTemplateBox.Text = dialog.FileName;
            await PreviewChecklistAsync();
        }
    }

    private async Task PreviewChecklistAsync()
    {
        if (_busy) return;
        var path = ChecklistTemplateBox.Text.Trim();
        if (!File.Exists(path)) return;
        try
        {
            SetBusy(true);
            _templatePreview = await Task.Run(() => new ChecklistTemplateReader().Read(path));
            TemplateInfoText.Text = UiText.Format("{0} · {1} 项 · {2}", "{0} · {1} items · {2}", Path.GetExtension(path), _templatePreview.Items.Count, _templatePreview.ProfileId);
            if (Path.GetExtension(path).Equals(".xls", StringComparison.OrdinalIgnoreCase))
                TemplateInfoText.Text += UiText.Choose(" · 旧版转换，推荐输出 .xlsx", " · legacy conversion; .xlsx recommended");
            _checklist = null;
            ApplyChecklistFilter();
            ChecklistSummaryText.Text = UiText.Choose("模板预览：尚未分析。请点击“启动分析”，不会采用模板预填的 OK。", "Template preview: not analyzed. Start analysis; prefilled OK is not evidence.");
        }
        catch (Exception ex)
        {
            _templatePreview = null;
            ApplyChecklistFilter();
            TemplateInfoText.Text = UiText.Choose("模板读取失败：", "Template read failed: ") + ex.Message;
            ShowError(ex, "检查表读取失败");
        }
        finally { SetBusy(false); }
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = UiText.Get("选择填写后报告的保存位置"),
            Filter = ChecklistWorkbook.OutputFilter,
            DefaultExt = ".xlsx", AddExtension = true,
            FileName = (string.IsNullOrWhiteSpace(DesignFileBox.Text) ? "Schematic" :
                Path.GetFileNameWithoutExtension(DesignFileBox.Text)) + "-Checklist-filled.xlsx"
        };
        if (dialog.ShowDialog(this) == true) ReportOutputBox.Text = dialog.FileName;
    }

    private bool ValidateOutputPath(string output, string template, string design)
    {
        if (string.IsNullOrWhiteSpace(output)) return true;
        var fullPath = ReportPathValidator.Validate(output, template, design, _activeDesign?.ResolvedDsnPath);
        return true; // Existing paths are rejected centrally; historical reports are never overwritten.
    }

    private bool ConfirmLegacyConversion(string path) => !Path.GetExtension(path).Equals(".xls", StringComparison.OrdinalIgnoreCase) ||
        MessageBox.Show(this, UiText.Choose(ChecklistWorkbook.LegacyNotice + "\n是否继续？", "Legacy .xls conversion preserves values, formulas, common formatting, merged cells and lists. Macros, images, charts, rich text, comments, links, conditional formats, panes and special print settings may be lost. .xlsx is recommended. Continue?"), UiText.Get(".xls 格式提示"),
            MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes;

    private void ProjectTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not TreeViewItem item)
        {
            return;
        }

        switch (item.Tag)
        {
            case DesignManifest design:
                DesignFileBox.Text = design.SourcePath;
                _activeDesign = design;
                _activeProject = _workspace.LoadProject(design.ProjectId);
                LoadLatestResult(design);
                break;
            case ProjectManifest project:
                DesignFileBox.Text = string.Empty;
                _activeProject = project;
                _activeDesign = null;
                ClearResult();
                StatusText.Text = $"项目: {project.Name}";
                break;
        }
    }

    private void LoadLatestResult(DesignManifest design)
    {
        foreach (var candidate in design.Runs.Where(r => r.RunId != "raw" && Directory.Exists(r.ChecksDirectory)))
        {
            try
            {
                ReportCommitter.Recover(candidate.ChecksDirectory);
                if (candidate.Status != RunStatus.Completed && File.Exists(Path.Combine(candidate.ChecksDirectory,"checklist-results.json")))
                {
                    _workspace.CompleteRun(design.ProjectId,design.DesignId,candidate.RunId,RunStatus.Completed);
                    candidate.Status=RunStatus.Completed;
                }
            }
            catch (Exception ex) { DiagnosticLog.Write("恢复报告提交",ex); AppendLog("[ERROR] 恢复记录需人工检查: "+ex.Message); }
        }
        var run = design.Runs
            .Where(r => (r.Status == RunStatus.Completed || ReportCommitter.IsRecoverable(r)) &&
                Directory.Exists(r.ModelDirectory) && File.Exists(Path.Combine(r.ModelDirectory, "design.json")))
            .OrderByDescending(r => r.CompletedUtc ?? r.StartedUtc)
            .FirstOrDefault();

        if (run is null)
        {
            ClearResult();
            StatusText.Text = design.DisplayName + UiText.Choose(": 尚未完成分析", ": no completed analysis");
            AppendLog($"{design.DisplayName}: 尚无已完成的分析结果。");
            return;
        }

        try
        {
            ReportCommitter.Recover(run.ChecksDirectory);
            if (run.Status != RunStatus.Completed && File.Exists(Path.Combine(run.ChecksDirectory, "checklist-results.json")))
                _workspace.CompleteRun(design.ProjectId, design.DesignId, run.RunId, RunStatus.Completed);
            _design = JsonFileStore.Read<DesignModel>(Path.Combine(run.ModelDirectory, "design.json"));
            _analysis = JsonFileStore.Read<AnalysisResult>(Path.Combine(run.ModelDirectory, "analysis.json"));
            _facts = JsonFileStore.Read<DesignFacts>(Path.Combine(run.ModelDirectory, "facts.json"));
            _highSpeed = JsonFileStore.Read<HighSpeedReport>(Path.Combine(run.ModelDirectory, "highspeed.json"));
            var resultFiles = Directory.GetFiles(run.ChecksDirectory, "checklist*.json")
                .Where(p => Path.GetFileName(p) == "checklist-results.json" || Path.GetFileName(p).StartsWith("checklist-export-"))
                .OrderByDescending(File.GetLastWriteTime).ToList();
            _checklist = resultFiles.Select(JsonFileStore.Read<ChecklistRunResult>).FirstOrDefault(r => r is not null);
            _lastReportPath = !string.IsNullOrWhiteSpace(_checklist?.ReportPath) && File.Exists(_checklist.ReportPath)
                ? _checklist.ReportPath
                : Directory.Exists(run.ChecksDirectory)
                ? Directory.GetFiles(run.ChecksDirectory).Where(p => Path.GetExtension(p).ToLowerInvariant() is ".xlsx" or ".xls")
                    .OrderByDescending(File.GetLastWriteTime)
                    .FirstOrDefault()
                : null;
            _loadedRun = run;
            UpdateUi();
            StatusText.Text = design.DisplayName + UiText.Choose(": 已加载最近一次分析", ": latest analysis loaded");
            AppendLog($"{design.DisplayName}: 已加载 {run.RunId}");
        }
        catch (Exception ex)
        {
            ClearResult();
            ShowError(ex, "加载分析结果失败");
        }
    }

    private void ClearResult()
    {
        _design = null;
        _analysis = null;
        _facts = null;
        _highSpeed = null;
        _checklist = null;
        _lastReportPath = null;
        _loadedRun = null;
        _allComponents.Clear();
        ComponentsGrid.ItemsSource = null;
        NetsGrid.ItemsSource = null;
        NetMembersGrid.ItemsSource = null;
        IcComboBox.ItemsSource = null;
        IcPinsGrid.ItemsSource = null;
        IcConnectedGrid.ItemsSource = null;
        FindingsGrid.ItemsSource = null;
        ApplyChecklistFilter();
        OverviewTitle.Text = UiText.Choose("尚未提取原理图资料", "No schematic data extracted");
        OverviewDetails.Text = string.Empty;
        FindingsSummaryText.Text = string.Empty;
        ChecklistSummaryText.Text = _templatePreview is null ? UiText.Choose("请先选择检查表。", "Choose a Checklist template.") : UiText.Choose("模板预览：选择原理图后开始提取并填写。", "Template preview: choose a schematic and start analysis.");
        FactsBox.Text = string.Empty;
        HsSummaryText.Text = string.Empty;
        HsCountText.Text = string.Empty;
        HsGrid.ItemsSource = null;
        HsCheckDetailsBox.Text = string.Empty;
        HsEndpointGrid.ItemsSource = null;
        HsTermGrid.ItemsSource = null;
        OpenReportButton.IsEnabled = false;
    }

    private void UpdateUi()
    {
        if (_design is null)
        {
            ClearResult();
            return;
        }

        OverviewTitle.Text = $"{_design.Name}  ({_design.DesignId})";
        var summary = _design.Summary;
        OverviewDetails.Text =
            $"{UiText.Choose("源文件", "Source file")}: {_design.SourceFile}\n" +
            $"SHA256: {_design.SourceHash}\n" +
            $"Cadence: {_design.CadenceVersion}\n" +
            (_design.SourceKind == "Pdf" ? UiText.Format("PDF 重建置信度: {0} · 人工确认: {1} · 排除的待确认候选: {2}\n", "PDF confidence: {0} · Human reviewed: {1} · Pending candidates excluded: {2}\n", _design.ExtractionConfidence, _design.HumanReviewed, _design.PendingReviewCount) : string.Empty) +
            UiText.Format("页数: {0}    器件: {1}    引脚: {2}    网络: {3}    IC: {4}\n", "Pages: {0}    Components: {1}    Pins: {2}    Nets: {3}    ICs: {4}\n", summary.PageCount, summary.ComponentCount, summary.PinCount, summary.NetCount, summary.IcCount) +
            UiText.Format("单引脚网络: {0}    未连接引脚: {1}    未命名网络: {2}\n", "Single-pin nets: {0}    Unconnected pins: {1}    Unnamed nets: {2}\n", summary.SinglePinNetCount, summary.UnconnectedPinCount, summary.UnnamedNetCount) +
            UiText.Format("检查发现: {0}", "Findings: {0}", _analysis?.Findings.Count ?? 0);

        _allComponents = _design.Components.ToList();
        ApplyComponentFilter();
        NetsGrid.ItemsSource = _design.Nets;
        NetMembersGrid.ItemsSource = null;

        var icComponents = _design.Components.Where(c => c.IsIc).ToList();
        IcComboBox.ItemsSource = icComponents;
        IcComboBox.SelectedIndex = icComponents.Count > 0 ? 0 : -1;

        FindingsGrid.ItemsSource = _analysis?.Findings;
        FindingsSummaryText.Text = _analysis is null
            ? UiText.Choose("尚无分析结果。", "No analysis results.")
            : UiText.Format("规则发现 {0} 条：", "{0} findings: ", _analysis.Findings.Count) +
              $"Fail={_analysis.Findings.Count(f => f.Status == CheckStatus.Fail)}, " +
              $"Warning={_analysis.Findings.Count(f => f.Status == CheckStatus.Warning)}, " +
              $"Review={_analysis.Findings.Count(f => f.Status == CheckStatus.Review)}, " +
              $"Unknown={_analysis.Findings.Count(f => f.Status == CheckStatus.Unknown)}";

        ApplyChecklistFilter();
        ChecklistSummaryText.Text = _checklist is null
            ? UiText.Choose("尚未生成检查表。", "No Checklist report generated.")
            : UiText.Format("{0} 检查表 {1} 项：通过 {2} · 不通过 {3} · 警告 {4} · 待复核 {5} · 数据不足 {6} · 人工检查 {7} · 不适用 {8}",
                "{0} Checklist: {1} items · Pass {2} · Fail {3} · Warning {4} · Review {5} · Unknown {6} · Manual {7} · NA {8}",
                _checklist.TemplateProfile, _checklist.Summary.Total, _checklist.Summary.Pass, _checklist.Summary.Fail, _checklist.Summary.Warning, _checklist.Summary.Review, _checklist.Summary.Unknown, _checklist.Summary.Manual, _checklist.Summary.NotApplicable);
        FactsBox.Text = BuildFactsText(_facts);
        UpdateHighSpeedUi();
        OpenReportButton.IsEnabled = !string.IsNullOrWhiteSpace(_lastReportPath) && File.Exists(_lastReportPath);
    }

    private void UpdateHighSpeedUi()
    {
        if (_highSpeed is null)
        {
            HsSummaryText.Text = UiText.Choose("尚无高速信号资料（请先运行分析）。", "No high-speed data. Run analysis first.");
            HsCountText.Text = string.Empty;
            HsGrid.ItemsSource = null;
            HsEndpointGrid.ItemsSource = null;
            HsTermGrid.ItemsSource = null;
            return;
        }

        var s = _highSpeed.Summary;
        HsSummaryText.Text = UiText.Format("高速网络 {0}｜差分对 {1}｜需阻抗控制 {2}｜待人工确认 {3}｜阈值 {4}MHz / {5}Mbps", "High-speed nets {0} | Differential pairs {1} | Impedance control {2} | Review {3} | Thresholds {4}MHz / {5}Mbps",
            Value(s, "highSpeedCount"), Value(s, "differentialPairCount"), Value(s, "impedanceControlCount"), Value(s, "reviewCount"), _highSpeed.ClockMhzThreshold, _highSpeed.DataMbpsThreshold);
        HsSummaryText.Text += UiText.Format("｜标注匹配 {0}｜冲突 {1}｜缺标注 {2}｜未绑定注释 {3}（只核对图纸要求，不是 PCB 实测）", " | Match {0} | Conflict {1} | Missing {2} | Unassigned notes {3} (drawing requirements only, not measured PCB impedance)", Value(s, "impedanceMatchCount"), Value(s, "impedanceConflictCount"), Value(s, "impedanceMissingCount"), _highSpeed.UnassignedAnnotations.Count);
        if (_highSpeed.UnassignedAnnotations.Count > 0)
            HsSummaryText.Text += UiText.Choose("\n发现但未绑定网络的注释: ", "\nUnassigned notes: ") + string.Join("；", _highSpeed.UnassignedAnnotations.Take(5).Select(n => $"{n.Text} @{n.Page}"));
        ApplyHighSpeedFilter();
    }

    private static int Value(Dictionary<string, int> summary, string key) =>
        summary.TryGetValue(key, out var value) ? value : 0;

    private void ApplyHighSpeedFilter()
    {
        if (_highSpeed is null)
        {
            return;
        }

        var query = HsFilterBox.Text.Trim();
        var onlyImpedance = HsOnlyImpedance.IsChecked == true;
        var includeReview = HsIncludeReview.IsChecked == true;

        var filtered = _highSpeed.Nets.Where(net =>
            (!onlyImpedance || net.ImpedanceControl) &&
            (includeReview || !net.SignalClass.StartsWith("Unclassified")) &&
            (string.IsNullOrWhiteSpace(query) ||
             Contains(net.Net, query) ||
             Contains(net.SignalClass, query) ||
              Contains(net.Evidence, query) ||
              Contains(net.TargetImpedance, query) || Contains(net.AnnotatedImpedance, query) ||
              Contains(net.ExpectedImpedance, query) || Contains(net.ImpedanceCheck, query) ||
              Contains(net.CheckConditions, query))).ToList();

        HsGrid.ItemsSource = filtered;
        HsCountText.Text = $"{filtered.Count} / {_highSpeed.Nets.Count}";
    }

    private void HsFilter_TextChanged(object sender, TextChangedEventArgs e) => ApplyHighSpeedFilter();

    private void HsFilter_Changed(object sender, RoutedEventArgs e) => ApplyHighSpeedFilter();

    private void HsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HsGrid.SelectedItem is HighSpeedNet net)
        {
            HsEndpointGrid.ItemsSource = net.Endpoints;
            HsTermGrid.ItemsSource = net.Terminations;
            StatusText.Text = $"{net.Net} | {net.SignalClass} | {net.TargetImpedance}";
            HsCheckDetailsBox.Text = UiText.Format("规则 {0}: {1} / rate={2}\n条件: {3}\n证据: {4}", "Rule {0}: {1} / rate={2}\nConditions: {3}\nEvidence: {4}", net.CheckRule, net.ImpedanceCheck, net.RateCheck, net.CheckConditions, net.CheckEvidence);
        }
        else
        {
            HsEndpointGrid.ItemsSource = null;
            HsTermGrid.ItemsSource = null;
            HsCheckDetailsBox.Text = string.Empty;
        }
    }

    private static string BuildFactsText(DesignFacts? facts)
    {
        if (facts is null)
        {
            return UiText.Choose("尚无设计资料（请先运行分析）。", "No design facts. Run analysis first.");
        }

        var sb = new System.Text.StringBuilder();
        sb.AppendLine(UiText.Format("电源树: {0}    连接器: {1}    时钟: {2}    保护器件: {3}", "Power rails: {0}    Connectors: {1}    Clocks: {2}    Protection: {3}", facts.PowerRails.Count, facts.Connectors.Count, facts.Clocks.Count, facts.Protection.Count));
        sb.AppendLine(UiText.Format("复位网络: {0}    JTAG 引脚: {1}    测试点: {2}    差分对: {3}", "Reset nets: {0}    JTAG pins: {1}    Test points: {2}    Differential pairs: {3}", facts.Resets.Count, facts.JtagPins.Count, facts.TestPoints.Count, facts.DifferentialPairs.Count));
        sb.AppendLine();

        AppendSection(sb, UiText.Choose("电源树 Power rails", "Power rails"),
            facts.PowerRails.Select(r =>
                $"{r.Net}{(string.IsNullOrWhiteSpace(r.Voltage) ? "" : $" ({r.Voltage})")}" +
                $"  loads={Join(r.LoadIcs)}  caps={Join(r.DecouplingCaps)}@{r.Page}"));

        AppendSection(sb, UiText.Choose("连接器 Connectors", "Connectors"),
            facts.Connectors.Select(c =>
                $"{c.RefDes} {c.Value}  pins={c.PinCount}  gnd={c.GndPins}  " +
                $"hs={Join(c.HighSpeedNets)}  nc={Join(c.UnconnectedPins)}@{c.Page}"));

        AppendSection(sb, UiText.Choose("时钟 Clocks", "Clocks"),
            facts.Clocks.Select(c =>
                $"{c.RefDes}={c.Value} [{c.Kind}]  out={Join(c.OutputNets)}  " +
                $"caps={Join(c.LoadCaps)}  targets={Join(c.TargetRefs)}@{c.Page}"));

        AppendSection(sb, UiText.Choose("保护器件 Protection", "Protection"),
            facts.Protection.Select(p => $"{p.RefDes}={p.Value}  nets={Join(p.Nets)}@{p.Page}"));

        AppendSection(sb, UiText.Choose("复位网络 Reset nets", "Reset nets"),
            facts.Resets.Select(r =>
                $"{r.Net}  recv={Join(r.Receivers)}  up={Join(r.PullUp)}  down={Join(r.PullDown)}  " +
                $"series={Join(r.SeriesResistors)}  caps={Join(r.CapsToGnd)}@{r.Page}"));

        AppendSection(sb, UiText.Choose("JTAG 引脚", "JTAG pins"),
            facts.JtagPins.Select(p =>
                $"{p.RefDes}.{p.PinNumber}({p.PinName})  net={p.Net}  pull={p.Pull}@{p.Page}"));

        AppendSection(sb, UiText.Choose("测试点 Test points", "Test points"),
            facts.TestPoints.Select(t => $"{t.RefDes}  net={t.Net}  nearGnd={t.NearGroundTp}@{t.Page}"));

        AppendSection(sb, UiText.Choose("差分对 Differential pairs", "Differential pairs"),
            facts.DifferentialPairs.Select(p => $"{p.Base}: {p.Positive} / {p.Negative}@{p.Page}"));

        return sb.ToString();
    }

    private static void AppendSection(System.Text.StringBuilder sb, string title, IEnumerable<string> lines)
    {
        var list = lines.ToList();
        sb.AppendLine($"== {title} ({list.Count}) ==");
        if (list.Count == 0)
        {
            sb.AppendLine(UiText.Choose("  (无)", "  (none)"));
        }
        else
        {
            foreach (var line in list)
            {
                sb.AppendLine("  " + line);
            }
        }
        sb.AppendLine();
    }

    private static string Join(IEnumerable<string> values)
    {
        var list = values.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
        return list.Count == 0 ? "-" : string.Join(",", list);
    }

    private void ApplyComponentFilter()
    {
        var query = ComponentSearchBox.Text.Trim();
        var filtered = string.IsNullOrWhiteSpace(query)
            ? _allComponents
            : _allComponents.Where(c =>
                Contains(c.RefDes, query) ||
                Contains(c.Value, query) ||
                Contains(c.PartNumber, query) ||
                Contains(c.Footprint, query) ||
                Contains(c.Page, query)).ToList();

        ComponentsGrid.ItemsSource = filtered;
        ComponentCountText.Text = $"{filtered.Count} / {_allComponents.Count}";
    }

    private static bool Contains(string? value, string query) =>
        value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

    private void ComponentSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_design is not null)
        {
            ApplyComponentFilter();
        }
    }

    private void ComponentsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ComponentsGrid.SelectedItem is ComponentModel component)
        {
            StatusText.Text = $"{component.RefDes} | {component.Value} | {component.PartNumber} | {component.Page}";
        }
    }

    private void NetsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        NetMembersGrid.ItemsSource = (NetsGrid.SelectedItem as NetModel)?.Members;
    }

    private void IcComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IcComboBox.SelectedItem is not ComponentModel component || _analysis is null)
        {
            IcPinsGrid.ItemsSource = null;
            IcConnectedGrid.ItemsSource = null;
            IcInfoText.Text = string.Empty;
            return;
        }

        var relation = _analysis.IcRelations.FirstOrDefault(r => r.ComponentId == component.Id);
        IcPinsGrid.ItemsSource = relation?.Pins;
        IcInfoText.Text = relation is null
            ? "未找到该 IC 的关系数据"
            : $"{relation.RefDes} | {relation.PartNumber} | {relation.PinCount} pins | {relation.Page}";
        IcConnectedGrid.ItemsSource = null;
    }

    private void IcPinsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        IcConnectedGrid.ItemsSource = (IcPinsGrid.SelectedItem as IcPinRelation)?.ConnectedComponents;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        NewProjectButton.IsEnabled = !busy;
        ProjectMenu.IsEnabled = !busy;
        LanguageBox.IsEnabled = ThemeBox.IsEnabled = !busy;
        ChooseBackgroundButton.IsEnabled = ResetAppearanceButton.IsEnabled = !busy;
        RemoveBackgroundButton.IsEnabled = !busy && BackdropImage.Source is not null;
        BackgroundOpacitySlider.IsEnabled = !busy && BackdropImage.Source is not null;
        OpenDesignButton.IsEnabled = !busy;
        RunButton.IsEnabled = !busy;
        BrowseWorkspaceButton.IsEnabled = !busy;
        GenerateChecklistButton.IsEnabled = !busy;
        BrowseChecklistButton.IsEnabled = !busy;
        BrowseOutputButton.IsEnabled = !busy;
        BrowseImpedanceRulesButton.IsEnabled = !busy;
        ImpedanceRulesBox.IsEnabled = !busy;
        DesignFileBox.IsEnabled = !busy;
        ChecklistTemplateBox.IsEnabled = !busy;
        ReportOutputBox.IsEnabled = !busy;
        ReviewMembersBox.IsEnabled = !busy;
        WorkspaceRootBox.IsEnabled = !busy;
        CancelRunButton.IsEnabled = busy && _runCancellation is not null;
        OpenViewerButton2.IsEnabled = !busy;
        ProjectTree.IsEnabled = !busy;
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;
        StatusText.Text = UiText.Get(busy ? "运行中..." : "就绪");
    }

    private void SelectDesign(string designId)
    {
        if (ProjectTree.Items.Count == 0)
        {
            return;
        }

        foreach (var root in ProjectTree.Items.OfType<TreeViewItem>())
        {
            foreach (var projectItem in root.Items.OfType<TreeViewItem>())
            {
                foreach (var item in projectItem.Items.OfType<TreeViewItem>())
                {
                    if (item.Tag is DesignManifest design &&
                        string.Equals(design.DesignId, designId, StringComparison.OrdinalIgnoreCase))
                    {
                        item.IsSelected = true;
                        item.BringIntoView();
                        return;
                    }
                }
            }
        }
    }

    private static string? FindChecklistTemplate()
    {
        return ApplicationPaths.FindChecklistTemplate(ChecklistProfiles.RevA13FileName)
            ?? ApplicationPaths.FindChecklistTemplate(ChecklistProfiles.LegacyFileName);
    }

    private void AppendLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => AppendLog(message));
            return;
        }

        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        if (message.StartsWith("[ERROR]", StringComparison.Ordinal)) DiagnosticLog.Write(message);
        LogBox.ScrollToEnd();
    }

    private void ShowError(Exception ex, string title)
    {
        AppendLog($"[ERROR] {title}: {ex}");
        MessageBox.Show(this, ex.Message, UiText.Get(title), MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void CancelRun_Click(object sender, RoutedEventArgs e)
    {
        _runCancellation?.Cancel();
        CancelRunButton.IsEnabled = false;
        WorkflowStatusText.Text = UiText.Choose("正在取消，等待外部进程退出…", "Cancelling; waiting for external processes to exit…");
    }
}



