param(
    [string]$Exe = "GUI\SCH-AI.Desktop\bin\Debug\net10.0-windows\SchAi.Desktop.exe",
    [string]$Design = "D:\Evan\EQ-DFM\26\S-860-000823\S-870-000823_SCH_REV_A.dsn",
    [string]$Artifacts = "dist\DsnViewer-Validation",
    [switch]$SkipScreenshots,
    [int]$TimeoutSeconds = 240
)
# GUI verification for the OrCAD-style .dsn viewer. Run from an interactive desktop.
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (![IO.Path]::IsPathRooted($Exe)) { $Exe = Join-Path $root $Exe }
if (![IO.Path]::IsPathRooted($Artifacts)) { $Artifacts = Join-Path $root $Artifacts }
New-Item -ItemType Directory -Force $Artifacts | Out-Null
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class GuiNative2 {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
using System.Collections.Generic;
public static class WinEnum {
    private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    public static List<string> Titles(uint processId) {
        var result = new List<string>();
        EnumWindows((h, l) => {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == processId && IsWindowVisible(h)) {
                var sb = new StringBuilder(512);
                GetWindowText(h, sb, 512);
                if (sb.Length > 0) { result.Add(sb.ToString() + "|" + h.ToInt64()); }
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }
}
'@
[GuiNative2]::SetProcessDPIAware() | Out-Null
$env:SCHAI_WORKSPACE = Join-Path $Artifacts ("workspace-" + [DateTime]::Now.ToString('yyyyMMdd-HHmmss'))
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
function Invoke-Button([string]$id) {
    $button = Element $id
    Assert-Gui ($null -ne $button -and $button.Current.IsEnabled) "按钮可用：$id"
    ([Windows.Automation.InvokePattern]$button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()
}
function Set-Text([string]$id, [string]$text) {
    $box = Element $id
    ([Windows.Automation.ValuePattern]$box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).SetValue($text)
}
function Wait-Text([string]$id, [string]$pattern, [int]$seconds = 8) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    $value = ''
    do {
        Start-Sleep -Milliseconds 250
        $element = Element $id
        if ($null -ne $element) { $value = $element.Current.Name }
    } while (($value -notmatch $pattern) -and [DateTime]::UtcNow -lt $deadline)
    return $value
}
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Win32Rect {
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint flags);
}
'@
function Capture([string]$name) {
    if ($SkipScreenshots) { return }
    $handle = [IntPtr]$script:window.Current.NativeWindowHandle
    if ($handle -ne [IntPtr]::Zero) {
        if ([Win32Rect]::IsIconic($handle)) {
            [Win32Rect]::ShowWindow($handle, 9) | Out-Null
            Start-Sleep -Milliseconds 250
        }
        # Screen captures pick up whatever is on top; force this window to the foreground first.
        [Win32Rect]::SetForegroundWindow($handle) | Out-Null
        Start-Sleep -Milliseconds 350
    }
    $rect = $script:window.Current.BoundingRectangle
    try {
        $bitmap = [Drawing.Bitmap]::new([Math]::Max(1, [int]$rect.Width), [Math]::Max(1, [int]$rect.Height))
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.CopyFromScreen([int]$rect.X, [int]$rect.Y, 0, 0, $bitmap.Size)
            $bitmap.Save((Join-Path $Artifacts $name), [Drawing.Imaging.ImageFormat]::Png)
        } finally { $graphics.Dispose(); $bitmap.Dispose() }
    } catch {
        # Locked/disconnected sessions cannot capture the screen; keep validating.
        Write-Host "截图跳过（会话无法捕获屏幕）: $name"
    }
}
try {
    Assert-Gui (Test-Path $Exe) "EXE 存在: $Exe"
    Assert-Gui (Test-Path $Design) "测试设计存在: $Design"
    $inputHash = (Get-FileHash $Design).Hash
    $process = Start-Process -FilePath $Exe -WorkingDirectory $env:TEMP -PassThru
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        Start-Sleep -Milliseconds 250
        $script:window = [Windows.Automation.AutomationElement]::RootElement.FindFirst(
            [Windows.Automation.TreeScope]::Children,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id))
        if ($process.HasExited) { throw "程序启动退出：$($process.ExitCode)" }
    } while (!$script:window -and [DateTime]::UtcNow -lt $deadline)
    Assert-Gui ($null -ne $script:window) "主窗口启动"
    $mainWindow = $script:window
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while (!(Element 'RunButton').Current.IsEnabled -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 200 }

    Set-Text 'DesignFileBox' $Design
    Invoke-Button 'OpenViewerButton2'

    # Wait for the viewer window using reliable Win32 enumeration (owned windows are
    # sometimes missed by UIA root-tree walks), then attach UIA via the handle.
    $viewer = $null
    $viewerHandle = [IntPtr]::Zero
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        Start-Sleep -Milliseconds 250
        foreach ($entry in [WinEnum]::Titles([uint32]$process.Id)) {
            $parts = $entry -split '\|'
            if ($parts[0] -like 'SCH-AI 原理图浏览器*') {
                $viewerHandle = [IntPtr][int64]$parts[1]
                $viewer = [Windows.Automation.AutomationElement]::FromHandle($viewerHandle)
            }
        }
    } while (!$viewer -and [DateTime]::UtcNow -lt $deadline)
    Assert-Gui ($null -ne $viewer) "原理图浏览器窗口打开"
    $script:window = $viewer

    # Wait until extraction finished: status text reports the opened design.
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $status = ''
    do {
        Start-Sleep -Milliseconds 400
        if ($process.HasExited) { throw "程序异常退出" }
        $statusElement = Element 'StatusText'
        if ($statusElement) { $status = $statusElement.Current.Name }
    } while (($status -notmatch '已打开') -and [DateTime]::UtcNow -lt $deadline)
    Assert-Gui ($status -match '已打开') "提取并加载完成: $status"
    $pageBox = Element 'PageBox'
    Assert-Gui ($null -ne $pageBox) "页面下拉框存在"
    # Interacting with the window also brings it to the foreground for reliable captures.
    Invoke-Button 'NextPageButton'
    Start-Sleep -Milliseconds 500
    Invoke-Button 'PrevPageButton'
    Start-Sleep -Milliseconds 900
    Capture '01-viewer-page1.png'

    # Status text should mention the opened design.
    $status = (Element 'StatusText').Current.Name
    Assert-Gui ($status -match '已打开') "状态栏显示已打开设计: $status"
    $pageInfo = Wait-Text 'PageInfoText' '页 1/2'
    Assert-Gui ($pageInfo -match '页 1/2') "页信息正常: $pageInfo"

    # Pin number/name labels add many small text runs to the rendered page.
    $pageTexts = $viewer.FindAll([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))
    Assert-Gui ($pageTexts.Count -ge 150) "页面文字元素充足（位号/值/引脚/标注，实际 $($pageTexts.Count)）"
    # Grid reference labels (A-D rows) around the page border, OrCAD style.
    $gridRefLetters = 0
    foreach ($t in $pageTexts) {
        $n = $t.Current.Name
        if ($n.Length -eq 1 -and $n -cmatch '^[A-D]$') { $gridRefLetters++ }
    }
    Assert-Gui ($gridRefLetters -ge 8) "图纸网格参考标签 A-D 存在（实际 $gridRefLetters）"

    # Switch to the second page via the next-page button.
    Invoke-Button 'NextPageButton'
    $pageInfo = Wait-Text 'PageInfoText' '页 2/2'
    Assert-Gui ($pageInfo -match '页 2/2') "翻页正常: $pageInfo"
    # The change-log page consists of comment graphics; its text must now render.
    $page2Texts = $viewer.FindAll([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))
    Assert-Gui ($page2Texts.Count -ge 30) "Change_Log 注释文字已渲染（实际 $($page2Texts.Count)）"
    Capture '02-viewer-page2.png'
    Invoke-Button 'PrevPageButton'
    $pageInfo = Wait-Text 'PageInfoText' '页 1/2'
    Assert-Gui ($pageInfo -match '页 1/2') "返回第 1 页: $pageInfo"

    # Search for a part refdes that exists in the design.
    Set-Text 'SearchBox' 'CMC2'
    $go = $viewer.FindFirst([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, '定位'))
    Assert-Gui ($null -ne $go) "定位按钮可用"
    ([Windows.Automation.InvokePattern]$go.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()
    Start-Sleep -Milliseconds 900
    $status = (Element 'StatusText').Current.Name
    Assert-Gui ($status -match 'CMC2') "搜索定位成功: $status"
    $title = (Element 'PropertiesTitle').Current.Name
    Assert-Gui ($title -match 'CMC2') "属性面板显示器件: $title"

    # The pins table must list the part's pins with net names (CMC2 has 4 pins).
    $pinsGrid = Element 'PartPinsGrid'
    Assert-Gui ($null -ne $pinsGrid) "引脚表格存在"
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 200
        $pinRows = $pinsGrid.FindAll([Windows.Automation.TreeScope]::Descendants,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::DataItem))
    } while ($pinRows.Count -lt 4 -and [DateTime]::UtcNow -lt $deadline)
    Assert-Gui ($pinRows.Count -ge 4) "引脚表显示 4 个引脚（实际 $($pinRows.Count)）"
    Capture '03-viewer-part-selected.png'

    # The find-results panel must be visible with rows after the search.
    $resultsGrid = Element 'SearchResultsGrid'
    Assert-Gui ($null -ne $resultsGrid) "查找结果面板存在"
    $resultRows = $resultsGrid.FindAll([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::DataItem))
    Assert-Gui ($resultRows.Count -ge 1) "查找结果面板有结果行（实际 $($resultRows.Count)）"

    # Cross-page navigation: search a part that lives on page 2 (change log).
    Set-Text 'SearchBox' 'SCH1'
    ([Windows.Automation.InvokePattern]$go.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()
    $pageInfo = Wait-Text 'PageInfoText' '页 2/2'
    Assert-Gui ($pageInfo -match '页 2/2') "查找自动跳转到第 2 页: $pageInfo"
    $title = (Element 'PropertiesTitle').Current.Name
    Assert-Gui ($title -match 'SCH1') "跨页后属性面板显示目标器件: $title"
    Capture '05-viewer-cross-page-jump.png'

    # Net-name search highlights the net and jumps back to the page carrying it.
    Set-Text 'SearchBox' 'CAN_L_TE'
    ([Windows.Automation.InvokePattern]$go.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()
    Start-Sleep -Milliseconds 900
    $status = (Element 'StatusText').Current.Name
    Assert-Gui ($status -match 'CAN_L_TE') "网络高亮成功: $status"
    $pageInfo = Wait-Text 'PageInfoText' '页 1/2'
    Assert-Gui ($pageInfo -match '页 1/2') "网络查找跳回所在页: $pageInfo"
    Capture '04-viewer-net-highlight.png'

    # Nets tab: filter and click a net row to highlight it.
    $netTab = $null
    $tabItems = $viewer.FindAll([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::TabItem))
    foreach ($tab in $tabItems) {
        if ($tab.Current.Name -eq '网络') { $netTab = $tab }
    }
    Assert-Gui ($null -ne $netTab) "网络标签页存在"
    ([Windows.Automation.SelectionItemPattern]$netTab.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    Start-Sleep -Milliseconds 400
    # Regression: the filter box must span the panel (it once collapsed to 22px wide).
    $netFilter = Element 'NetFilterBox'
    Assert-Gui ($null -ne $netFilter) "网络过滤框存在"
    $netFilterRect = $netFilter.Current.BoundingRectangle
    Assert-Gui ($netFilterRect.Width -ge 100) "网络过滤框布局正常（宽 $([int]$netFilterRect.Width)px）"
    Set-Text 'NetFilterBox' 'CAN_L'
    Start-Sleep -Milliseconds 400
    $netsGrid = Element 'NetsListGrid'
    Assert-Gui ($null -ne $netsGrid) "网络列表面板存在"
    $netRows = $netsGrid.FindAll([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::DataItem))
    Assert-Gui ($netRows.Count -ge 1) "网络列表过滤有效（实际 $($netRows.Count)）"
    if ($netRows.Count -ge 1) {
        ([Windows.Automation.SelectionItemPattern]$netRows[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
        Start-Sleep -Milliseconds 800
        $netStatus = (Element 'StatusText').Current.Name
        Assert-Gui ($netStatus -match '已高亮网络') "网络列表点击高亮: $netStatus"
    }

    Assert-Gui ((Get-FileHash $Design).Hash -eq $inputHash) "原理图 SHA256 不变"

    # Re-opening from the main window must reuse the same viewer window, not spawn another.
    $savedViewer = $script:window
    $script:window = $mainWindow
    Invoke-Button 'OpenViewerButton2'
    Start-Sleep -Seconds 3
    $script:window = $savedViewer
    $viewerWindowCount = 0
    foreach ($entry in [WinEnum]::Titles([uint32]$process.Id)) {
        if (($entry -split '\|')[0] -like 'SCH-AI 原理图浏览器*') { $viewerWindowCount++ }
    }
    Assert-Gui ($viewerWindowCount -eq 1) "重复打开复用同一浏览器窗口（实际 $viewerWindowCount 个）"
    $reuseStatus = Wait-Text 'StatusText' '已打开' 10
    Assert-Gui ($reuseStatus -match '已打开') "复用窗口重新加载设计: $reuseStatus"

    # Back to the project tab for the Design Cache checks.
    foreach ($tab in $tabItems) {
        if ($tab.Current.Name -eq '项目') {
            ([Windows.Automation.SelectionItemPattern]$tab.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
        }
    }
    Start-Sleep -Milliseconds 400

    # Design Cache node groups parts by library symbol, OrCAD project-manager style.
    # The tree uses custom StackPanel headers, so the text lives on inner TextBlocks.
    $cacheText = $null
    $textElements = $viewer.FindAll([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))
    foreach ($item in $textElements) {
        if ($item.Current.Name -like 'Design Cache*') { $cacheText = $item }
    }
    Assert-Gui ($null -ne $cacheText) "Design Cache 节点存在"
    if ($cacheText) {
        $cacheNode = [Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($cacheText)
        Assert-Gui ($null -ne $cacheNode -and $cacheNode.Current.ControlType -eq [Windows.Automation.ControlType]::TreeItem) "Design Cache 节点是树节点"
        ([Windows.Automation.ExpandCollapsePattern]$cacheNode.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
        Start-Sleep -Milliseconds 600
        $cacheChildren = $cacheNode.FindAll([Windows.Automation.TreeScope]::Children,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::TreeItem))
        Assert-Gui ($cacheChildren.Count -ge 5) "设计缓存包含多个器件分组（实际 $($cacheChildren.Count)）"
        # Clicking a cache entry highlights its instances on the current page.
        $firstCacheChild = $cacheChildren | Select-Object -First 1
        ([Windows.Automation.SelectionItemPattern]$firstCacheChild.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
        Start-Sleep -Milliseconds 700
        $cacheStatus = (Element 'StatusText').Current.Name
        Assert-Gui ($cacheStatus -match '已高亮') "缓存分组点击高亮实例: $cacheStatus"
    }

    $summary = [ordered]@{
        success = $true; exe = $Exe; design = $Design; workspace = $env:SCHAI_WORKSPACE
        status = $status; pageInfo = $pageInfo; checks = @($checks); timestamp = [DateTime]::Now.ToString('o')
    }
    $summary | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $Artifacts 'validation-summary.json') -Encoding utf8
    $summary | ConvertTo-Json -Depth 5
} finally {
    if ($process -and !$process.HasExited) {
        $process.Refresh()
        $process.CloseMainWindow() | Out-Null
        if (!$process.WaitForExit(5000)) { $process.Kill() }
    }
}
