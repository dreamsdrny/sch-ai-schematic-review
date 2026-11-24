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
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;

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
    private List<ComponentModel> _allComponents = new();
    private ChecklistTemplateInfo? _templatePreview;
    private bool _busy;
    private const string DesignInputFilter = "原理图文件 (*.dsn;*.dsh;*.opj;*.sch;*.pdf)|*.dsn;*.dsh;*.opj;*.sch;*.pdf|PDF 原理图 (*.pdf)|*.pdf|OrCAD Capture (*.dsn)|*.dsn|Capture 内容识别 (*.dsh)|*.dsh|OrCAD 项目 (*.opj)|*.opj|PSpice (*.sch)|*.sch|所有文件|*.*";

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Layout.WindowSizing.ApplyCompactSize(this);
        WorkspaceRootBox.Text = WorkspaceOptions.DefaultRootPath;
        ChecklistTemplateBox.Text = FindChecklistTemplate() ?? string.Empty;
        ReviewMembersBox.Text = Environment.UserName;
        Loaded += async (_, _) =>
        {
            InitializeWorkspace();
            await PreviewChecklistAsync();
            MainTabs.SelectedItem = SetupTab;
        };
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

            StatusText.Text = "就绪";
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
            Header = "工作区",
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
        StatusText.Text = $"项目 {projects.Count} 个";
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var dialog = new PromptDialog(
            "新建项目",
            "请输入项目名称：",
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
            Title = "选择原理图设计文件",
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
            WorkflowStatusText.Text = $"已选择 {source.FileName}，请选择检查表后开始。";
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

        var designPath = DesignFileBox.Text.Trim().Trim('"');
        if (!File.Exists(designPath))
        {
            MessageBox.Show(this, "请先选择原理图，或粘贴有效的 .dsn/.dsh/.opj/.sch/.pdf 完整路径。", "SCH-AI", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var template = ChecklistTemplateBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(template) || !File.Exists(template))
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择 Schematic Design Check List 模板",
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
            MessageBox.Show(this, "请先选择检查表 .xlsx/.xls/.xltx，才能自动填写。", "SCH-AI");
            return;
        }

        try
        {
            EnsureServices();
            var detected = DesignFileDetector.Detect(designPath);
            if (!detected.Kind.IsSupported()) throw new NotSupportedException("所选文件不是支持的原理图格式。");
            var output = ReportOutputBox.Text.Trim().Trim('"');
            if (!ValidateOutputPath(output, template, designPath)) return;
            SetBusy(true);
            var preview = await Task.Run(() => new ChecklistTemplateReader().Read(template));
            if (!ConfirmLegacyConversion(template)) return;
            if (preview.ProfileId == ChecklistProfiles.Unrecognized && MessageBox.Show(this,
                "此模板的检查内容与已支持版本不同。会提取设计资料并填写人工核对提示，不会按编号误套规则。是否继续？", "自定义 Checklist",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _templatePreview = preview;
            TemplateInfoText.Text = $"{Path.GetExtension(template)} · {preview.Items.Count} 项 · {preview.ProfileId}";
            ClearResult();
            if (_activeProject is null)
                _activeProject = _workspace.CreateProject(Path.GetFileNameWithoutExtension(designPath));
            _activeDesign = await _workspace.ImportDesignAsync(_activeProject.ProjectId, designPath);
            string? resumePdfRunId = null;
            if (detected.Kind == DesignFileKind.Pdf)
            {
                var draft = _activeDesign.Runs.LastOrDefault(r => r.Status is "NeedsReview" or "ReviewFailed" &&
                    File.Exists(Path.Combine(r.ExtractDirectory, "pdf-review.json")));
                if (draft is not null && MessageBox.Show(this, "此 PDF 有未完成的确认草稿，是否继续确认？选择否将重新提取。",
                        "PDF 确认草稿", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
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
                        return new PdfReviewWindow(path, designPath, ReviewMembersBox.Text.Trim()) { Owner = this }.ShowDialog() == true;
                    }).Task
                },
                progress);

            if (!result.Success)
            {
                AppendLog("[FAILED] " + result.Error);
                WorkflowStatusText.Text = "提取/填写失败，请查看运行日志：" + result.Error;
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
            WorkflowStatusText.Text = $"完成：已提取设计资料并填写 {_checklist?.Summary.Total ?? 0} 项；待确认项目请人工复核。";
            if (_highSpeed is not null)
                AppendLog($"阻抗标注核对：匹配 {Value(_highSpeed.Summary, "impedanceMatchCount")} / 冲突 {Value(_highSpeed.Summary, "impedanceConflictCount")} / 缺标注 {Value(_highSpeed.Summary, "impedanceMissingCount")} / 未绑定注释 {_highSpeed.UnassignedAnnotations.Count}；不是 PCB 实测合格结论。");
            AppendLog($"分析完成: {_activeDesign.DisplayName}");
            if (!string.IsNullOrWhiteSpace(_lastReportPath))
            {
                AppendLog($"检查表: {_lastReportPath}");
                OpenReportButton.IsEnabled = true;
            }
        }
        catch (Exception ex)
        {
            WorkflowStatusText.Text = "提取/填写失败：" + ex.Message;
            ShowError(ex, "运行分析失败");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OpenReport_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastReportPath) || !File.Exists(_lastReportPath))
        {
            MessageBox.Show(this, "还没有生成检查表。", "SCH-AI", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = _lastReportPath,
            UseShellExecute = true
        });
    }

    private void BrowseImpedanceRules_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择项目阻抗/速率规则（含拓扑与手册依据）", Filter = "阻抗规则 (*.json)|*.json" };
        if (dialog.ShowDialog(this) == true) ImpedanceRulesBox.Text = dialog.FileName;
    }

    private async void GenerateChecklist_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_design is null || _analysis is null || _loadedRun is null || _activeProject is null)
        {
            MessageBox.Show(this, "请先选择已完成分析的设计，或运行解析与检查。", "SCH-AI");
            return;
        }
        var templatePath = ChecklistTemplateBox.Text.Trim();
        if (!File.Exists(templatePath))
        {
            MessageBox.Show(this, "请先选择有效的检查表 .xlsx/.xls/.xltx。", "SCH-AI");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "另存为已填写的原理图检查表",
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
        try
        {
            if (!ValidateOutputPath(dialog.FileName, templatePath, design.SourceFile)) return;
            if (!ConfirmLegacyConversion(templatePath)) return;
            SetBusy(true);
            if (!string.IsNullOrWhiteSpace(ImpedanceRulesBox.Text))
                AppendLog("重新填写仅复用原分析的阻抗规则；要应用新规则，请点击开始重新分析。");
            var checklist = await Task.Run(() =>
            {
                var template = new ChecklistTemplateReader().Read(templatePath);
                var evaluated = new ChecklistEvaluator().Evaluate(design, analysis, template, templatePath, facts, highSpeed);
                new ChecklistReportWriter().Write(templatePath, dialog.FileName, projectName,
                    reviewers, design, analysis, evaluated, facts,
                    design.SourceKind == "Pdf" ? JsonFileStore.Read<PdfReviewDocument>(Path.Combine(run.ExtractDirectory, "pdf-review.json")) : null,
                    highSpeed);
                evaluated.ReportPath = dialog.FileName;
                JsonFileStore.Write(Path.Combine(run.ChecksDirectory, "checklist-results.json"), evaluated);
                return evaluated;
            });
            _checklist = checklist;
            _lastReportPath = dialog.FileName;
            UpdateUi();
            MainTabs.SelectedItem = ChecklistTab;
            WorkflowStatusText.Text = $"检查表已重新填写：{dialog.FileName}";
            AppendLog($"检查表已生成（复用已有原理图分析）: {dialog.FileName}, profile={checklist.TemplateProfile}");
            AppendLog("G 列 Check 仅验证通过（Pass）项填 OK，其余留空；详细原因见 F 列备注及 SCH-AI Checklist。H 列 Approved 由人工批准。");
        }
        catch (Exception ex)
        {
            ShowError(ex, "生成检查表失败");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OpenWorkspace_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureServices();
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_workspace.Options.RootPath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowError(ex, "打开工作区失败");
        }
    }

    private void BrowseWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择 SCH-AI 工作区目录",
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
            Title = "选择 Schematic Design Check List 模板",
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
        var path = ChecklistTemplateBox.Text.Trim();
        if (!File.Exists(path)) return;
        try
        {
            SetBusy(true);
            _templatePreview = await Task.Run(() => new ChecklistTemplateReader().Read(path));
            TemplateInfoText.Text = $"{Path.GetExtension(path)} · {_templatePreview.Items.Count} 项 · {_templatePreview.ProfileId}";
            if (Path.GetExtension(path).Equals(".xls", StringComparison.OrdinalIgnoreCase))
                TemplateInfoText.Text += " · 旧版转换，推荐输出 .xlsx";
            _checklist = null;
            ApplyChecklistFilter();
            ChecklistSummaryText.Text = "模板预览：尚未分析。请点击“启动分析”，不会采用模板预填的 OK。";
        }
        catch (Exception ex)
        {
            _templatePreview = null;
            ApplyChecklistFilter();
            TemplateInfoText.Text = "模板读取失败：" + ex.Message;
            ShowError(ex, "检查表读取失败");
        }
        finally { SetBusy(false); }
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "选择填写后报告的保存位置",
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
        var fullPath = Path.GetFullPath(output);
        if (new[] { template, design }.Where(p => !string.IsNullOrWhiteSpace(p))
            .Any(p => Path.GetFullPath(p).Equals(fullPath, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("报告不能覆盖检查表模板或原理图文件，请另选保存位置。");
        if (Path.GetExtension(fullPath).ToLowerInvariant() is not (".xlsx" or ".xls"))
            throw new NotSupportedException("报告保存格式应为 .xlsx 或 .xls。");
        return !File.Exists(fullPath) || MessageBox.Show(this, "报告已存在，是否覆盖？\n" + fullPath,
            "确认保存", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private bool ConfirmLegacyConversion(string path) => !Path.GetExtension(path).Equals(".xls", StringComparison.OrdinalIgnoreCase) ||
        MessageBox.Show(this, ChecklistWorkbook.LegacyNotice + "\n是否继续？", ".xls 格式提示",
            MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes;

    private void ChecklistFilter_Changed(object sender, RoutedEventArgs e) => ApplyChecklistFilter();

    private void ChecklistGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ChecklistDetailBox is null) return;
        ChecklistDetailBox.Text = ChecklistGrid.SelectedItem is ChecklistResult result
            ? $"第 {result.Item.Number} 项 · {result.Item.Category} · {result.StatusLabel}\n" +
              $"检查要求：{result.Item.DisplayContent}\n填写说明：{result.Note}\n原理图证据：{result.Evidence}"
            : "选择上方条目可查看完整检查要求、填写说明及证据。";
    }

    private void ApplyChecklistFilter()
    {
        if (ChecklistGrid is null || ChecklistSearchBox is null || ChecklistOnlyPending is null) return;
        IEnumerable<ChecklistResult> items = _checklist?.Items ?? _templatePreview?.Items.Select(i => new ChecklistResult
        {
            Item = i, Status = CheckStatus.Unknown, Note = "等待原理图资料提取后填写"
        }).ToList() ?? new List<ChecklistResult>();
        var all = items.ToList();
        var query = ChecklistSearchBox.Text.Trim();
        var filtered = all.Where(r =>
            (ChecklistOnlyPending.IsChecked != true || r.Status is not (CheckStatus.Pass or CheckStatus.NotApplicable)) &&
            (string.IsNullOrWhiteSpace(query) || Contains(r.Item.Number.ToString(), query) || Contains(r.Item.Content, query) ||
                Contains(r.Item.Category, query) || Contains(r.Note, query) || Contains(r.Evidence, query))).ToList();
        ChecklistGrid.ItemsSource = filtered;
        ChecklistCountText.Text = $"{filtered.Count} / {all.Count} 项";
        if (filtered.Count > 0) ChecklistGrid.SelectedIndex = 0;
    }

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
        var run = design.Runs
            .Where(r => r.Status == "Completed" && Directory.Exists(r.ModelDirectory))
            .OrderByDescending(r => r.CompletedUtc ?? r.StartedUtc)
            .FirstOrDefault();

        if (run is null)
        {
            ClearResult();
            StatusText.Text = $"{design.DisplayName}: 尚未完成分析";
            AppendLog($"{design.DisplayName}: 尚无已完成的分析结果。");
            return;
        }

        try
        {
            _design = JsonFileStore.Read<DesignModel>(Path.Combine(run.ModelDirectory, "design.json"));
            _analysis = JsonFileStore.Read<AnalysisResult>(Path.Combine(run.ModelDirectory, "analysis.json"));
            _facts = JsonFileStore.Read<DesignFacts>(Path.Combine(run.ModelDirectory, "facts.json"));
            _highSpeed = JsonFileStore.Read<HighSpeedReport>(Path.Combine(run.ModelDirectory, "highspeed.json"));
            _checklist = JsonFileStore.Read<ChecklistRunResult>(
                Path.Combine(run.ChecksDirectory, "checklist-results.json"));
            _lastReportPath = !string.IsNullOrWhiteSpace(_checklist?.ReportPath) && File.Exists(_checklist.ReportPath)
                ? _checklist.ReportPath
                : Directory.Exists(run.ChecksDirectory)
                ? Directory.GetFiles(run.ChecksDirectory).Where(p => Path.GetExtension(p).ToLowerInvariant() is ".xlsx" or ".xls")
                    .OrderByDescending(File.GetLastWriteTime)
                    .FirstOrDefault()
                : null;
            _loadedRun = run;
            UpdateUi();
            StatusText.Text = $"{design.DisplayName}: 已加载最近一次分析";
            AppendLog($"{design.DisplayName}: 已加载 {run.RunId}");
        }
        catch (Exception ex)
        {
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
        OverviewTitle.Text = "尚未提取原理图资料";
        OverviewDetails.Text = string.Empty;
        FindingsSummaryText.Text = string.Empty;
        ChecklistSummaryText.Text = _templatePreview is null ? "请先选择检查表。" : "模板预览：选择原理图后开始提取并填写。";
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
            $"源文件: {_design.SourceFile}\n" +
            $"SHA256: {_design.SourceHash}\n" +
            $"Cadence: {_design.CadenceVersion}\n" +
            (_design.SourceKind == "Pdf" ? $"PDF 重建置信度: {_design.ExtractionConfidence} · 人工确认: {_design.HumanReviewed} · 排除的待确认候选: {_design.PendingReviewCount}\n" : string.Empty) +
            $"页数: {summary.PageCount}    器件: {summary.ComponentCount}    引脚: {summary.PinCount}    " +
            $"网络: {summary.NetCount}    IC: {summary.IcCount}\n" +
            $"单引脚网络: {summary.SinglePinNetCount}    未连接引脚: {summary.UnconnectedPinCount}    " +
            $"未命名网络: {summary.UnnamedNetCount}\n" +
            $"检查发现: {_analysis?.Findings.Count ?? 0}";

        _allComponents = _design.Components.ToList();
        ApplyComponentFilter();
        NetsGrid.ItemsSource = _design.Nets;
        NetMembersGrid.ItemsSource = null;

        var icComponents = _design.Components.Where(c => c.IsIc).ToList();
        IcComboBox.ItemsSource = icComponents;
        IcComboBox.SelectedIndex = icComponents.Count > 0 ? 0 : -1;

        FindingsGrid.ItemsSource = _analysis?.Findings;
        FindingsSummaryText.Text = _analysis is null
            ? "尚无分析结果。"
            : $"规则发现 {_analysis.Findings.Count} 条：" +
              $"Fail={_analysis.Findings.Count(f => f.Status == CheckStatus.Fail)}, " +
              $"Warning={_analysis.Findings.Count(f => f.Status == CheckStatus.Warning)}, " +
              $"Review={_analysis.Findings.Count(f => f.Status == CheckStatus.Review)}, " +
              $"Unknown={_analysis.Findings.Count(f => f.Status == CheckStatus.Unknown)}";

        ApplyChecklistFilter();
        ChecklistSummaryText.Text = _checklist is null
            ? "尚未生成检查表。"
            : $"{_checklist.TemplateProfile} 检查表 {_checklist.Summary.Total} 项：" +
              $"通过 {_checklist.Summary.Pass} · 不通过 {_checklist.Summary.Fail} · " +
              $"警告 {_checklist.Summary.Warning} · 待复核 {_checklist.Summary.Review} · " +
              $"数据不足 {_checklist.Summary.Unknown} · 人工检查 {_checklist.Summary.Manual} · 不适用 {_checklist.Summary.NotApplicable}";
        FactsBox.Text = BuildFactsText(_facts);
        UpdateHighSpeedUi();
        OpenReportButton.IsEnabled = !string.IsNullOrWhiteSpace(_lastReportPath) && File.Exists(_lastReportPath);
    }

    private void UpdateHighSpeedUi()
    {
        if (_highSpeed is null)
        {
            HsSummaryText.Text = "尚无高速信号资料（请先运行分析）。";
            HsCountText.Text = string.Empty;
            HsGrid.ItemsSource = null;
            HsEndpointGrid.ItemsSource = null;
            HsTermGrid.ItemsSource = null;
            return;
        }

        var s = _highSpeed.Summary;
        HsSummaryText.Text =
            $"高速网络 {Value(s, "highSpeedCount")}｜差分对 {Value(s, "differentialPairCount")}｜" +
            $"需阻抗控制 {Value(s, "impedanceControlCount")}｜待人工确认 {Value(s, "reviewCount")}｜" +
            $"阈值 {_highSpeed.ClockMhzThreshold:g}MHz / {_highSpeed.DataMbpsThreshold:g}Mbps";
        HsSummaryText.Text += $"｜标注匹配 {Value(s, "impedanceMatchCount")}｜冲突 {Value(s, "impedanceConflictCount")}｜缺标注 {Value(s, "impedanceMissingCount")}｜未绑定注释 {_highSpeed.UnassignedAnnotations.Count}（只核对图纸要求，不是 PCB 实测）";
        if (_highSpeed.UnassignedAnnotations.Count > 0)
            HsSummaryText.Text += "\n发现但未绑定网络的注释: " + string.Join("；", _highSpeed.UnassignedAnnotations.Take(5).Select(n => $"{n.Text} @{n.Page}"));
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
            HsCheckDetailsBox.Text = $"规则 {net.CheckRule}: {net.ImpedanceCheck} / rate={net.RateCheck}\n条件: {net.CheckConditions}\n证据: {net.CheckEvidence}";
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
            return "尚无设计资料（请先运行分析）。";
        }

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"电源树: {facts.PowerRails.Count}    连接器: {facts.Connectors.Count}    " +
                      $"时钟: {facts.Clocks.Count}    保护器件: {facts.Protection.Count}");
        sb.AppendLine($"复位网络: {facts.Resets.Count}    JTAG 引脚: {facts.JtagPins.Count}    " +
                      $"测试点: {facts.TestPoints.Count}    差分对: {facts.DifferentialPairs.Count}");
        sb.AppendLine();

        AppendSection(sb, "电源树 Power rails",
            facts.PowerRails.Select(r =>
                $"{r.Net}{(string.IsNullOrWhiteSpace(r.Voltage) ? "" : $" ({r.Voltage})")}" +
                $"  loads={Join(r.LoadIcs)}  caps={Join(r.DecouplingCaps)}@{r.Page}"));

        AppendSection(sb, "连接器 Connectors",
            facts.Connectors.Select(c =>
                $"{c.RefDes} {c.Value}  pins={c.PinCount}  gnd={c.GndPins}  " +
                $"hs={Join(c.HighSpeedNets)}  nc={Join(c.UnconnectedPins)}@{c.Page}"));

        AppendSection(sb, "时钟 Clocks",
            facts.Clocks.Select(c =>
                $"{c.RefDes}={c.Value} [{c.Kind}]  out={Join(c.OutputNets)}  " +
                $"caps={Join(c.LoadCaps)}  targets={Join(c.TargetRefs)}@{c.Page}"));

        AppendSection(sb, "保护器件 Protection",
            facts.Protection.Select(p => $"{p.RefDes}={p.Value}  nets={Join(p.Nets)}@{p.Page}"));

        AppendSection(sb, "复位网络 Reset nets",
            facts.Resets.Select(r =>
                $"{r.Net}  recv={Join(r.Receivers)}  up={Join(r.PullUp)}  down={Join(r.PullDown)}  " +
                $"series={Join(r.SeriesResistors)}  caps={Join(r.CapsToGnd)}@{r.Page}"));

        AppendSection(sb, "JTAG 引脚",
            facts.JtagPins.Select(p =>
                $"{p.RefDes}.{p.PinNumber}({p.PinName})  net={p.Net}  pull={p.Pull}@{p.Page}"));

        AppendSection(sb, "测试点 Test points",
            facts.TestPoints.Select(t => $"{t.RefDes}  net={t.Net}  nearGnd={t.NearGroundTp}@{t.Page}"));

        AppendSection(sb, "差分对 Differential pairs",
            facts.DifferentialPairs.Select(p => $"{p.Base}: {p.Positive} / {p.Negative}@{p.Page}"));

        return sb.ToString();
    }

    private static void AppendSection(System.Text.StringBuilder sb, string title, IEnumerable<string> lines)
    {
        var list = lines.ToList();
        sb.AppendLine($"== {title} ({list.Count}) ==");
        if (list.Count == 0)
        {
            sb.AppendLine("  (无)");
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

    private static bool Contains(string value, string query) =>
        value.Contains(query, StringComparison.OrdinalIgnoreCase);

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
        ProjectTree.IsEnabled = !busy;
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;
        StatusText.Text = busy ? "运行中..." : "就绪";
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
        LogBox.ScrollToEnd();
    }

    private void ShowError(Exception ex, string title)
    {
        AppendLog($"[ERROR] {title}: {ex.Message}");
        MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}



