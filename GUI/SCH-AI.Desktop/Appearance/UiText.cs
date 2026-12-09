using System.Globalization;
using System.Windows;
using SchAi.Core.Models;

namespace SchAi.Desktop.Appearance;

/// <summary>Presentation strings only. Design evidence/template contents are never translated.</summary>
public static class UiText
{
    public static bool English { get; private set; }
    public static string Choose(string chinese, string english) => English ? english : chinese;
    public static string Get(string chinese) => English && Catalog.TryGetValue(chinese, out var value) ? value : chinese;
    public static string Format(string chinese, string english, params object?[] args) =>
        string.Format(CultureInfo.CurrentUICulture, Choose(chinese, english), args);

    public static void Apply(string language)
    {
        English = language == "en-US";
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(English ? "en-US" : "zh-CN");
        foreach (var entry in Catalog) System.Windows.Application.Current.Resources["Ui." + entry.Key] = English ? entry.Value : entry.Key;
    }

    public static string Status(CheckStatus status) => status switch
    {
        CheckStatus.Pass => Choose("通过 / OK", "Pass / OK"),
        CheckStatus.Fail => Choose("不通过 / NG", "Fail / NG"),
        CheckStatus.Warning => Choose("警告 / 待核对", "Warning / review"),
        CheckStatus.Review => Choose("待工程师复核", "Engineer review"),
        CheckStatus.NotApplicable => Choose("不适用 / NA", "Not applicable / NA"),
        CheckStatus.Manual => Choose("需人工检查", "Manual check"),
        _ => Choose("数据不足", "Insufficient data")
    };

    public static string Grade(ChecklistItem item) => item.IsMandatory ? Choose("规定", "Mandatory") :
        item.GradeLabel == "推荐" ? Choose("推荐", "Recommended") : item.GradeLabel == "提示" ? Choose("提示", "Advisory") : item.Grade;

    public static readonly IReadOnlyDictionary<string, string> Catalog = new Dictionary<string, string>
    {
        ["SCH-AI · 原理图资料提取与 Checklist 自动填写"] = "SCH-AI · Schematic review & Checklist reports",
        ["项目与文件"] = "Projects & files",
        ["新建项目"] = "New project",
        ["打开工作区"] = "Open workspace folder",
        ["在工作区建立独立项目；分析时也可自动创建。"] = "Create a separate project. Analysis can also create one automatically.",
        ["在资源管理器打开归档与报告目录，不会切换工作区。"] = "Open archives and reports in File Explorer. This does not switch workspaces.",
        ["显示设置"] = "Display settings", ["界面语言"] = "Language", ["主题"] = "Theme",
        ["浅色"] = "Light", ["深色"] = "Dark", ["背景图片"] = "Background image",
        ["选择背景图片"] = "Choose background image", ["移除背景图片"] = "Remove background image",
        ["背景强度"] = "Image strength", ["恢复默认显示"] = "Reset display settings",
        ["支持 PNG / JPEG / BMP；图片仅保存在本机，不上传。"] = "PNG / JPEG / BMP. Images stay on this computer; no uploads.",
        ["显示设置仅影响界面，不改原图、模板、分析结论或报告。"] = "Display settings do not change designs, templates, analysis results or reports.",
        ["未设置背景图片"] = "No background image", ["图片已保存在本机"] = "Image saved locally",
        ["缩放"] = "Zoom", ["界面缩放"] = "UI zoom", ["原理图检查工作台"] = "Schematic review workbench",
        ["任务配置"] = "Task setup", ["项目历史"] = "Project history", ["设计概览"] = "Design overview",
        ["器件"] = "Components", ["网络"] = "Nets", ["IC 关系"] = "IC connections",
        ["检查结果"] = "Findings", ["Checklist 结果"] = "Checklist results", ["设计资料"] = "Design facts",
        ["高速 / 阻抗"] = "High speed / impedance", ["运行日志"] = "Run log",
        ["选择文件，然后启动分析"] = "Choose files, then start analysis",
        ["① 原理图"] = "1. Schematic", ["② Checklist 检查表"] = "2. Checklist template",
        ["③ 报告保存位置（留空自动保存）"] = "3. Report output (blank = automatic)",
        ["选择文件"] = "Browse file", ["选择表格"] = "Browse template", ["另存位置"] = "Output path",
        ["选择文件，或粘贴完整原理图路径"] = "Choose a file or paste its full path",
        ["支持 .xlsx / .xls / .xltx"] = ".xlsx / .xls / .xltx supported",
        ["选择后可预览检查条目"] = "Select a template to preview checklist items",
        [".dsn / .opj / .sch / .pdf / .dsh；PDF 须人工确认"] = ".dsn / .opj / .sch / .pdf / .dsh; PDF requires human review",
        [".xlsx / .xls；留空自动保存到工作区"] = ".xlsx / .xls; leave blank to save in the workspace",
        ["更多设置：人员 / 工作区 / 阻抗规则"] = "More: reviewers / workspace / impedance rules",
        ["评审人员（不代替签核）"] = "Reviewers (not approval signatures)",
        ["工作区 / 历史结果"] = "Workspace / saved results", ["浏览"] = "Browse",
        ["阻抗 / 速率规则（可选 JSON）"] = "Impedance / rate rules (optional JSON)",
        ["选择规则"] = "Browse rules", ["留空使用内置协议参考"] = "Blank = built-in protocol references",
        ["原文件只读。G 列仅 Pass 填 OK，H 列由人工批准。旧版 .xls 转换不保证保留宏和图形。"] = "Inputs are read-only. Only Pass writes OK to G; H is human approval. Legacy .xls conversion may lose macros and graphics.",
        ["尚未导入设计"] = "No design imported", ["搜索:"] = "Search:", ["选择 IC:"] = "Select IC:",
        ["RefDes"] = "RefDes", ["Value"] = "Value", ["Part Number"] = "Part number", ["Footprint"] = "Footprint",
        ["Page"] = "Page", ["Pins"] = "Pins", ["Network"] = "Net", ["HS"] = "HS", ["Power"] = "Power",
        ["GND"] = "GND", ["ID"] = "ID", ["IC"] = "IC", ["Pin"] = "Pin", ["Pin Name"] = "Pin name",
        ["Type"] = "Type", ["Net"] = "Net", ["Decoupling"] = "Decoupling", ["Part Type"] = "Part type",
        ["Rule"] = "Rule", ["Status"] = "Status", ["Severity"] = "Severity", ["Title"] = "Title",
        ["Message"] = "Message", ["Evidence"] = "Evidence", ["目标阻抗"] = "Target impedance",
        ["网络成员"] = "Net members", ["该引脚连接的其他器件"] = "Other components on this pin's net",
        ["仅看待复核/问题项"] = "Pending / problems only", ["编号"] = "No.", ["类别"] = "Category",
        ["级别"] = "Grade", ["检查内容"] = "Requirement", ["状态"] = "Status",
        ["搜索编号、检查内容、原因或证据"] = "Search number, requirement, note or evidence",
        ["选中条目：检查要求 / 填写说明 / 原理图证据"] = "Selected item: requirement / note / schematic evidence",
        ["仅需阻抗控制"] = "Impedance control only", ["含待人工确认"] = "Include review candidates",
        ["拓扑"] = "Topology", ["速率"] = "Rate", ["原有目标/线索"] = "Original target / hint",
        ["图纸标注阻抗"] = "Drawing impedance", ["核对要求"] = "Expected impedance", ["阻抗核对"] = "Impedance check",
        ["标注数据速率(Mbps)"] = "Drawing rate (Mbps)", ["标注时钟(MHz)"] = "Drawing clock (MHz)",
        ["速率核对"] = "Rate check", ["规则/条件"] = "Rules / conditions", ["阻抗控制"] = "Impedance control",
        ["等长组"] = "Length group", ["skew建议"] = "Skew guidance", ["置信度"] = "Confidence", ["依据"] = "Evidence",
        ["选中网络：规则与条件 / 端点 / 端接器件"] = "Selected net: rules / endpoints / terminations",
        ["端接"] = "Termination", ["Kind"] = "Kind", ["Net A"] = "Net A", ["Net B"] = "Net B",
        ["启动分析"] = "Start analysis", ["取消分析"] = "Cancel analysis", ["用已有资料重新填写"] = "Export from saved analysis",
        ["打开填写报告"] = "Open report", ["提取设计资料并自动填写 Checklist"] = "Extract design data and fill the Checklist",
        ["就绪：在任务配置中选择原理图和检查表"] = "Ready: choose a schematic and template in Task setup",
        ["就绪"] = "Ready", ["运行中..."] = "Running...", ["工作区"] = "Workspace",
        ["请输入项目名称："] = "Enter a project name:", ["请输入名称"] = "Enter a name", ["名称不能为空。"] = "The name cannot be empty.",
        ["确定"] = "OK", ["取消"] = "Cancel", ["全部"] = "All",
        ["PDF 原理图候选确认（批准后才进入分析网表）"] = "PDF candidate review (only accepted items enter analysis)",
        ["PDF 重建为启发式候选，并非原生网表。请对照预览逐项确认；Pending/Rejected 不参与分析。"] = "PDF reconstruction is heuristic, not a native netlist. Check each candidate against the preview. Pending/Rejected items are excluded.",
        ["Kind: component=器件 / pin=引脚 / label=网名 / wire=导线 / junction=连接点 / crossPage=跨页 / annotation=阻抗或速率注释（Value 原文，Net name 绑定网络，多网用分号）。X/Y 为 PDF 点坐标；wire 用 X2/Y2 终点。"] = "Kind: component / pin / label / wire / junction / crossPage / annotation. For notes, Value is original text and Net name binds nets (semicolon separated). X/Y are PDF points; wire endpoints use X2/Y2.",
        ["页:"] = "Page:", ["仅待确认"] = "Pending only", ["批准选中"] = "Accept selected", ["拒绝选中"] = "Reject selected",
        ["恢复待确认"] = "Set pending", ["新增候选"] = "Add candidate", ["打开原 PDF"] = "Open archived PDF",
        ["候选关系与编辑"] = "Candidates & editing", ["图纸预览"] = "Drawing preview",
        ["所属器件/跨页起点 ID"] = "Component / source ID", ["跨页终点 ID"] = "Target ID",
        ["X2（导线）"] = "X2 (wire)", ["Y2（导线）"] = "Y2 (wire)",
        ["保存确认并继续分析"] = "Save review & continue", ["保存草稿并退出"] = "Save draft & exit",
        ["保存 PDF 草稿"] = "Save PDF draft", ["保存草稿失败"] = "Could not save draft",
        ["PDF 输入无效"] = "Invalid PDF input", ["打开 PDF 失败"] = "Could not open PDF",
        ["保存确认失败"] = "Could not save review", ["确认局部重建"] = "Confirm partial reconstruction",
        ["PDF 确认"] = "PDF review", ["PDF 草稿修复"] = "Repair PDF draft",
        ["SCH-AI 原理图浏览器（OrCAD Capture 风格 · 只读）"] = "SCH-AI Schematic viewer (OrCAD Capture style · read-only)",
        ["SCH-AI 原理图浏览器"] = "SCH-AI schematic viewer",
        ["打开 DSN 原理图浏览器"] = "Open DSN schematic viewer",
        ["原理图浏览器"] = "Schematic viewer",
        ["项目管理器"] = "Project manager", ["属性（点击器件或导线）"] = "Properties (click a part or wire)",
        ["文件"] = "File", ["视图"] = "View", ["帮助"] = "Help",
        ["打开原理图..."] = "Open design...", ["关闭窗口"] = "Close window",
        ["放大"] = "Zoom in", ["缩小"] = "Zoom out", ["适应内容"] = "Fit content", ["适应整页"] = "Fit page",
        ["显示网格"] = "Show grid", ["显示引脚示意"] = "Show pin hints", ["使用说明"] = "How to use",
        ["上页"] = "Previous page", ["下页"] = "Next page", ["缩放"] = "Zoom", ["查找"] = "Find", ["定位"] = "Go",
        ["清除高亮"] = "Clear highlight", ["网络成员"] = "Net members",
        ["导出PNG"] = "Export PNG", ["导出页面 PNG"] = "Export page as PNG", ["导出 PNG 失败"] = "PNG export failed",
        ["引脚（双击行高亮网络）"] = "Pins (double-click a row to highlight its net)",
        ["实例总数"] = "Total instances", ["出现页面"] = "Pages", ["设计缓存"] = "Design cache",
        ["项目"] = "Project", ["网络"] = "Nets", ["电源"] = "Power", ["地"] = "Ground",
        ["查找结果"] = "Find results", ["查找结果 {0} 项（双击或回车定位）"] = "Find results {0} (double-click or Enter)",
        ["初始化工作区失败"] = "Could not initialize workspace", ["创建项目失败"] = "Could not create project",
        ["打开原理图浏览器失败"] = "Could not open the schematic viewer",
        ["选择原理图失败"] = "Could not select schematic", ["运行分析失败"] = "Analysis failed",
        ["打开报告失败"] = "Could not open report", ["生成检查表失败"] = "Could not export checklist",
        ["打开工作区失败"] = "Could not open workspace", ["切换工作区失败"] = "Could not switch workspace",
        ["检查表读取失败"] = "Could not read template", ["加载分析结果失败"] = "Could not load saved analysis",
        ["选择原理图设计文件"] = "Select schematic", ["选择 Schematic Design Check List 模板"] = "Select Checklist template",
        ["另存为已填写的原理图检查表"] = "Save filled Checklist as", ["选择 SCH-AI 工作区目录"] = "Select workspace folder",
        ["选择填写后报告的保存位置"] = "Select report output", [".xls 格式提示"] = "Legacy .xls notice",
        ["component"] = "component", ["wire"] = "wire", ["pin"] = "pin", ["label"] = "label",
        ["junction"] = "junction", ["crossing"] = "crossing", ["crossPage"] = "crossPage", ["marker"] = "marker",
        ["annotation"] = "annotation", ["Decision"] = "Decision",
        ["Pin name"] = "Pin name", ["Net name"] = "Net name"
    };
}
