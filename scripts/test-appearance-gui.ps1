param([string]$Exe, [string]$Artifacts, [string]$Image)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$Exe=[IO.Path]::GetFullPath((Join-Path $root $Exe))
$Artifacts=[IO.Path]::GetFullPath((Join-Path $root $Artifacts))
$Image=[IO.Path]::GetFullPath((Join-Path $root $Image))
if (Test-Path $Artifacts) { throw 'Use a new artifacts directory' }
New-Item -ItemType Directory $Artifacts | Out-Null
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class AppearanceDialogNative {
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr w,IntPtr l);
}
'@
$oldSettings=$env:SCHAI_SETTINGS_ROOT
$oldWorkspace=$env:SCHAI_WORKSPACE
$oldPython=$env:SCHAI_PYTHON
$env:SCHAI_SETTINGS_ROOT=Join-Path $Artifacts 'settings'
$env:SCHAI_WORKSPACE=Join-Path $Artifacts 'workspace'
$env:SCHAI_PYTHON=Join-Path $root '.venv\Scripts\python.exe'
$checks=[Collections.Generic.List[string]]::new()
$p=$null
function Check($condition,[string]$message) { if (!$condition) { throw $message }; $checks.Add($message) }
function Element([string]$id) {
 return $script:window.FindFirst([Windows.Automation.TreeScope]::Descendants,
  [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$id))
}
function Start-App {
 $script:p=Start-Process -FilePath $Exe -WorkingDirectory $env:TEMP -PassThru
 $deadline=[DateTime]::UtcNow.AddSeconds(30)
 do {
  Start-Sleep -Milliseconds 100
  $script:window=[Windows.Automation.AutomationElement]::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,
   [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$script:p.Id))
 } while (!$script:window -and [DateTime]::UtcNow -lt $deadline)
 Check ($null -ne $script:window) 'Published window starts'
 while (!(Element 'RunButton').Current.IsEnabled -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
}
function Select-Choice([string]$id,[string]$name) {
 $combo=Element $id
 ([Windows.Automation.ExpandCollapsePattern]$combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
 $deadline=[DateTime]::UtcNow.AddSeconds(5)
 do {
  try { $candidates=$combo.FindAll([Windows.Automation.TreeScope]::Descendants,
   [Windows.Automation.AndCondition]::new(
    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$name),
    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))) }
  catch { Start-Sleep -Milliseconds 100; continue }
  $item=$null
  foreach ($candidate in $candidates) {
   if ($candidate.GetSupportedPatterns().ProgrammaticName -contains 'SelectionItemPatternIdentifiers.Pattern') { $item=$candidate; break }
  }
  if (!$item) { Start-Sleep -Milliseconds 100 }
 } while (!$item -and [DateTime]::UtcNow -lt $deadline)
 Check ($null -ne $item) "Dropdown item exists: $id / $name"
 ([Windows.Automation.SelectionItemPattern]$item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
 Start-Sleep -Milliseconds 150
 Write-Output "Selected $id / $name; $(Get-Content (Join-Path $env:SCHAI_SETTINGS_ROOT 'appearance.json') -Raw -Encoding UTF8)"
}
function Invoke([string]$id) {
 $button=Element $id
 ([Windows.Automation.InvokePattern]$button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()
 Start-Sleep -Milliseconds 200
}
function Read-Settings { Get-Content (Join-Path $env:SCHAI_SETTINGS_ROOT 'appearance.json') -Raw -Encoding UTF8 | ConvertFrom-Json }
try {
 Start-App
 Select-Choice 'LanguageBox' 'English'
 Select-Choice 'ThemeBox' 'Dark'
 Start-Sleep -Milliseconds 200
 Check ((Element 'RunButton').Current.Name -eq 'Start analysis') 'English action is applied in real window'
 Check ((Read-Settings).language -eq 'en-US' -and (Read-Settings).theme -eq 'Dark') 'Language/theme persisted'
 Invoke 'DisplaySettingsButton'
 Invoke 'ChooseBackgroundButton'
 $deadline=[DateTime]::UtcNow.AddSeconds(10)
 do {
  $dialog=$script:window.FindFirst([Windows.Automation.TreeScope]::Descendants,
   [Windows.Automation.AndCondition]::new(
    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Window),
    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'Choose background image')))
  if (!$dialog) { Start-Sleep -Milliseconds 100 }
 } while (!$dialog -and [DateTime]::UtcNow -lt $deadline)
 Check ($null -ne $dialog) 'Background file picker opens in selected language'
 $fileBox=$dialog.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new(
  [Windows.Automation.AutomationElement]::AutomationIdProperty,'1148'))
 $edit=$fileBox
 if ($fileBox.Current.ControlType -ne [Windows.Automation.ControlType]::Edit) {
  $edit=$fileBox.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new(
   [Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Edit))
 }
 ([Windows.Automation.ValuePattern]$edit.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).SetValue($Image)
 Start-Sleep -Milliseconds 200
 $open=$dialog.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.AndCondition]::new(
  [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'1'),
  [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Button)))
 try { ([Windows.Automation.InvokePattern]$open.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke() }
 catch {
  $buttonHandle=[IntPtr]$open.Current.NativeWindowHandle
  Check ($buttonHandle -ne [IntPtr]::Zero) 'Native file dialog confirmation is available'
  [AppearanceDialogNative]::PostMessage($buttonHandle,0xF5,[IntPtr]::Zero,[IntPtr]::Zero) | Out-Null
 }
 $deadline=[DateTime]::UtcNow.AddSeconds(15)
 while (!(Element 'RemoveBackgroundButton').Current.IsEnabled -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
 Check ((Element 'RemoveBackgroundButton').Current.IsEnabled) 'Background imported by actual file picker'
 $settings=Read-Settings
 Check ((Test-Path (Join-Path (Join-Path $env:SCHAI_SETTINGS_ROOT 'backgrounds') $settings.backgroundFile))) 'App-owned background file exists'
 $script:p.CloseMainWindow() | Out-Null
 Check ($script:p.WaitForExit(5000)) 'Window closes cleanly'
 Start-App
 Check ((Element 'RunButton').Current.Name -eq 'Start analysis') 'English survives process restart'
 Invoke 'DisplaySettingsButton'
 Check ((Element 'RemoveBackgroundButton').Current.IsEnabled) 'Background survives process restart'
 Invoke 'RemoveBackgroundButton'
 $deadline=[DateTime]::UtcNow.AddSeconds(5)
 while ((Read-Settings).backgroundFile -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
 Check ($null -eq (Read-Settings).backgroundFile) 'Background removal persists'
 Invoke 'ResetAppearanceButton'
 $deadline=[DateTime]::UtcNow.AddSeconds(5)
 while ((Element 'RunButton').Current.Name -ne '启动分析' -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
 Check ((Element 'RunButton').Current.Name -eq '启动分析') 'Reset returns to Chinese'
 Check ((Read-Settings).theme -eq 'Light') 'Reset returns to light theme'
 [ordered]@{success=$true;exe=$Exe;checks=@($checks);settingsRoot=$env:SCHAI_SETTINGS_ROOT} |
  ConvertTo-Json -Depth 5 | Set-Content (Join-Path $Artifacts 'summary.json') -Encoding UTF8
 $checks
} finally {
 if ($script:p -and !$script:p.HasExited) { $script:p.CloseMainWindow() | Out-Null; $script:p.WaitForExit(5000) | Out-Null }
 $env:SCHAI_SETTINGS_ROOT=$oldSettings
 $env:SCHAI_WORKSPACE=$oldWorkspace
 $env:SCHAI_PYTHON=$oldPython
}
