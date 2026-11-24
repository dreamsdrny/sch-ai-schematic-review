param(
    [string]$Exe = "dist\SCH-AI-Compact-Workbench\SchAi.Desktop.exe",
    [string]$Artifacts = "dist\SCH-AI-Compact-Validation",
    [string]$Design = "",
    [string]$Pdf = "",
    [int]$TimeoutSeconds = 300
)
# Run from an interactive Windows desktop, not a headless CI session.
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (![IO.Path]::IsPathRooted($Exe)) { $Exe = Join-Path $root $Exe }
if (![IO.Path]::IsPathRooted($Artifacts)) { $Artifacts = Join-Path $root $Artifacts }
New-Item -ItemType Directory -Force $Artifacts | Out-Null
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class GuiNative {
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
[GuiNative]::SetProcessDPIAware() | Out-Null
$oldWorkspace = $env:SCHAI_WORKSPACE
$env:SCHAI_WORKSPACE = Join-Path $Artifacts ("workspace-" + [DateTime]::Now.ToString("yyyyMMdd-HHmmss"))
$process = $null
$checks = [Collections.Generic.List[string]]::new()
function Assert-Gui($condition, [string]$message) {
    if (!$condition) { throw "验证失败：$message" }
    $checks.Add($message)
}
function Element([string]$id) {
    return $script:window.FindFirst([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id))
}
function Named([string]$name) {
    return $script:window.FindFirst([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name))
}
function Invoke-Button([string]$id) {
    $button = Element $id
    Assert-Gui ($null -ne $button -and $button.Current.IsEnabled) "按钮可用：$id"
    ([Windows.Automation.InvokePattern]$button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()
}
function Select-Tab([string]$name) {
    $tab = Named $name
    Assert-Gui ($null -ne $tab) "导航存在：$name"
    ([Windows.Automation.SelectionItemPattern]$tab.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    Start-Sleep -Milliseconds 150
    Assert-Gui (!$tab.Current.IsOffscreen) "导航可访问：$name"
}
function Set-Text([string]$id, [string]$text) {
    $box = Element $id
    ([Windows.Automation.ValuePattern]$box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).SetValue($text)
}
function Capture([string]$name) {
    $rect = $script:window.Current.BoundingRectangle
    $bitmap = [Drawing.Bitmap]::new([int]$rect.Width, [int]$rect.Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen([int]$rect.X, [int]$rect.Y, 0, 0, $bitmap.Size)
        $bitmap.Save((Join-Path $Artifacts $name), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}
try {
    # Intentionally launch from outside the repository to verify resource path independence.
    $process = Start-Process -FilePath $Exe -WorkingDirectory $env:TEMP -PassThru
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        Start-Sleep -Milliseconds 250
        $script:window = [Windows.Automation.AutomationElement]::RootElement.FindFirst(
            [Windows.Automation.TreeScope]::Children,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id))
        if ($process.HasExited) { throw "程序启动退出：$($process.ExitCode)" }
    } while (!$script:window -and [DateTime]::UtcNow -lt $deadline)
    Assert-Gui ($null -ne $script:window) "新 EXE 成功启动"
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while (!(Element 'RunButton').Current.IsEnabled -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 200 }
    $handle = [IntPtr]$script:window.Current.NativeWindowHandle
    $rect = $script:window.Current.BoundingRectangle
    $area = [Windows.Forms.Screen]::FromHandle($handle).WorkingArea
    $fraction = $rect.Width * $rect.Height / ($area.Width * $area.Height)
    Assert-Gui ($fraction -le 0.5) "初始窗口占用不超过屏幕工作区 1/2"
    Select-Tab '任务配置'
    Assert-Gui (!(Element 'RunButton').Current.IsOffscreen) "启动按钮完整可见"
    Capture '01-compact-setup.png'
    $zoom = Element 'ZoomBox'
    ([Windows.Automation.ExpandCollapsePattern]$zoom.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
    Start-Sleep -Milliseconds 150
    $item = $zoom.FindFirst([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.AndCondition]::new(
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, '125%'),
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)))
    ([Windows.Automation.SelectionItemPattern]$item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    Start-Sleep -Milliseconds 200
    foreach ($name in @('任务配置', '项目历史', '设计概览', '器件', '网络', 'IC 关系', '检查结果', 'Checklist 结果', '设计资料', '高速 / 阻抗', '运行日志')) {
        Select-Tab $name
    }
    $pattern = [Windows.Automation.WindowPattern]$script:window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
    $pattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Minimized)
    Start-Sleep -Milliseconds 200
    Assert-Gui ($pattern.Current.WindowVisualState -eq [Windows.Automation.WindowVisualState]::Minimized) "最小化正常"
    $pattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Maximized)
    Start-Sleep -Milliseconds 300
    Assert-Gui ($pattern.Current.WindowVisualState -eq [Windows.Automation.WindowVisualState]::Maximized) "最大化正常"
    $pattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)
    [GuiNative]::SetWindowPos($handle, [IntPtr]::Zero, [int]$rect.X, [int]$rect.Y, 600, 460, 0x14) | Out-Null
    Start-Sleep -Milliseconds 250
    Select-Tab 'Checklist 结果'
    Assert-Gui (!(Element 'RunButton').Current.IsOffscreen) "小窗口与 125% 缩放时启动按钮可见"
    Capture '02-small-window-125-percent.png'
    [GuiNative]::SetWindowPos($handle, [IntPtr]::Zero, [int]$rect.X, [int]$rect.Y, [int]$rect.Width, [int]$rect.Height, 0x14) | Out-Null
    Select-Tab '任务配置'
    if (!$Design) {
        $Design = Join-Path $Artifacts 'gui-demo.sch'
        @'
*version 6.0
@parts
part 1 R 0 0 h
a 0 u 13 0 28 1 hln 100 VALUE=10k
a 0 ap 9 0 15 0 hln 100 REFDES=R1
part 2 C 100 0 h
a 0 u 13 0 28 1 hln 100 VALUE=1u
a 0 ap 9 0 15 0 hln 100 REFDES=C1
@conn
w 10
s 50 0 100 0 1000
@junction
j 0 0
+ p 1 1
+ s 100
j 50 0
+ p 1 2
+ p 2 1
+ s 101
+ w 10
j 100 0
+ p 2 2
+ s 102
@ports
port 100 interface 0 0 h
a 1 s 3 0 15 10 hcn 100 LABEL=IN
port 101 interface 50 0 h
a 1 s 3 0 15 10 hcn 100 LABEL=OUT
port 102 interface 100 0 h
a 1 s 3 0 15 10 hcn 100 LABEL=GND
'@ | Set-Content -LiteralPath $Design -Encoding utf8
    }
    $Design = [IO.Path]::GetFullPath($Design)
    $template = ([Windows.Automation.ValuePattern](Element 'ChecklistTemplateBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value
    Assert-Gui (Test-Path $template) "自动定位发布包内模板"
    $inputHash = (Get-FileHash $Design).Hash
    $templateHash = (Get-FileHash $template).Hash
    $report = Join-Path $Artifacts ('GUI-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '-filled.xlsx')
    Set-Text 'DesignFileBox' $Design
    Set-Text 'ReportOutputBox' $report
    Invoke-Button 'RunButton'
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Milliseconds 300
        if ($process.HasExited) { throw "程序异常退出" }
    } while ((!(Test-Path $report) -or !(Element 'RunButton').Current.IsEnabled) -and [DateTime]::UtcNow -lt $deadline)
    Assert-Gui (Test-Path $report) "实际 GUI 启动分析并生成 Excel 报告"
    Assert-Gui ((Element 'OpenReportButton').Current.IsEnabled) "生成后打开报告按钮可用"
    Assert-Gui ((Get-FileHash $Design).Hash -eq $inputHash) "原理图 SHA256 不变"
    Assert-Gui ((Get-FileHash $template).Hash -eq $templateHash) "模板 SHA256 不变"
    Select-Tab 'Checklist 结果'
    $grid = Element 'ChecklistGrid'
    $count = (Element 'ChecklistCountText').Current.Name
    Assert-Gui ($count -eq '102 / 102 项') "Checklist 共 102 项"
    Set-Text 'ChecklistSearchBox' 'DRC'
    Start-Sleep -Milliseconds 200
    $filteredCount = (Element 'ChecklistCountText').Current.Name
    Assert-Gui ($filteredCount -match '^(\d+) / 102 项$' -and [int]$Matches[1] -gt 0 -and [int]$Matches[1] -lt 102) "Checklist 搜索筛选正常"
    Set-Text 'ChecklistSearchBox' ''
    Capture '03-checklist-result.png'
    Select-Tab '运行日志'
    $log = ([Windows.Automation.ValuePattern](Element 'LogBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value
    $log | Set-Content (Join-Path $Artifacts 'gui-process.log') -Encoding utf8
    if ($Pdf) {
        $mainWindow = $script:window
        Select-Tab '任务配置'
        Set-Text 'DesignFileBox' ([IO.Path]::GetFullPath($Pdf))
        $pdfReport = Join-Path $Artifacts 'unapproved-pdf-must-not-exist.xlsx'
        Set-Text 'ReportOutputBox' $pdfReport
        Invoke-Button 'RunButton'
        $deadline = [DateTime]::UtcNow.AddSeconds(60)
        $pdfWindow = $null
        do {
            Start-Sleep -Milliseconds 200
            $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.AndCondition]::new(
                    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id),
                    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Window)))
            foreach ($candidate in $windows) {
                if ($candidate.Current.Name.StartsWith('PDF 原理图候选确认')) { $pdfWindow = $candidate }
            }
        } while (!$pdfWindow -and [DateTime]::UtcNow -lt $deadline)
        Assert-Gui ($null -ne $pdfWindow) "PDF 人工确认窗口成功打开"
        $script:window = $pdfWindow
        $pdfRect = $pdfWindow.Current.BoundingRectangle
        $pdfArea = [Windows.Forms.Screen]::FromHandle([IntPtr]$pdfWindow.Current.NativeWindowHandle).WorkingArea
        Assert-Gui ($pdfRect.Width * $pdfRect.Height -le $pdfArea.Width * $pdfArea.Height * 0.5) "PDF 窗口初始面积不超过 1/2"
        Assert-Gui ($null -ne (Element 'CandidatesGrid')) "PDF 候选表格可访问"
        Capture '04-pdf-review.png'
        Select-Tab '图纸预览'
        Capture '05-pdf-preview.png'
        Assert-Gui (!(Element 'DraftButton').Current.IsOffscreen) "PDF 保存草稿按钮完整可见"
        Invoke-Button 'DraftButton'
        $script:window = $mainWindow
        # Cancelling review deliberately shows an information/error message, not a completed report.
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        do {
            Start-Sleep -Milliseconds 200
            $notice = [Windows.Automation.AutomationElement]::RootElement.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.AndCondition]::new(
                    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id),
                    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'SCH-AI'),
                    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Window)))
        } while (!$notice -and [DateTime]::UtcNow -lt $deadline)
        if ($notice) {
            $ok = $notice.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button))
            if ($ok) { ([Windows.Automation.InvokePattern]$ok.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke() }
        }
        Start-Sleep -Milliseconds 300
        Assert-Gui (!(Test-Path $pdfReport)) "未批准 PDF 不生成检查报告"
        $draft = Get-ChildItem $env:SCHAI_WORKSPACE -Recurse -Filter pdf-review.json | Select-Object -First 1
        $draftJson = Get-Content $draft.FullName -Raw -Encoding utf8 | ConvertFrom-Json
        Assert-Gui (!$draftJson.completed -and $draftJson.candidates.Count -gt 0) "PDF 草稿已保存且保持未完成"
    }
    $summary = [ordered]@{ success = $true; exe = $Exe; design = $Design; report = $report; initialWindow = "$rect"; screenAreaFraction = $fraction; checks = @($checks); timestamp = [DateTime]::Now.ToString('o') }
    $summary | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $Artifacts 'validation-summary.json') -Encoding utf8
    $summary | ConvertTo-Json -Depth 5
} finally {
    if ($process -and !$process.HasExited) {
        $process.Refresh()
        [GuiNative]::ShowWindow([IntPtr]$process.MainWindowHandle, 9) | Out-Null
        $process.CloseMainWindow() | Out-Null
        if (!$process.WaitForExit(3000)) {
            # The script owns this process; retry a graceful close after modal UI has settled.
            $process.Refresh()
            $process.CloseMainWindow() | Out-Null
        }
    }
    $env:SCHAI_WORKSPACE = $oldWorkspace
}
