param([string]$Exe, [string]$Artifacts)
$ErrorActionPreference = 'Stop'
$Exe = [IO.Path]::GetFullPath($Exe)
$Artifacts = [IO.Path]::GetFullPath($Artifacts)
New-Item -ItemType Directory -Force $Artifacts | Out-Null
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class IconNative {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr CopyIcon(IntPtr icon);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);
}
'@
$oldPython=$env:SCHAI_PYTHON
$oldWorkspace=$env:SCHAI_WORKSPACE
$oldSettings=$env:SCHAI_SETTINGS_ROOT
$env:SCHAI_PYTHON=[IO.Path]::GetFullPath('.venv\Scripts\python.exe')
$env:SCHAI_WORKSPACE=Join-Path $Artifacts 'workspace'
$env:SCHAI_SETTINGS_ROOT=Join-Path $Artifacts 'settings'
$p=$null
try {
    $p=Start-Process -FilePath $Exe -WorkingDirectory $env:TEMP -PassThru
    $deadline=[DateTime]::UtcNow.AddSeconds(30)
    do { Start-Sleep -Milliseconds 100; $p.Refresh() } while (!$p.MainWindowHandle -and !$p.HasExited -and [DateTime]::UtcNow -lt $deadline)
    if (!$p.MainWindowHandle) { throw 'Window did not start' }
    $deadline=[DateTime]::UtcNow.AddSeconds(15)
    do {
        $smallReady=[IconNative]::SendMessage($p.MainWindowHandle,0x7F,[IntPtr]::Zero,[IntPtr]::Zero)
        if ($smallReady -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    $checks=@()
    foreach ($type in @(0,1)) {
        $handle=[IconNative]::SendMessage($p.MainWindowHandle,0x7F,[IntPtr]$type,[IntPtr]::Zero)
        if ($handle -eq [IntPtr]::Zero) { throw "WM_GETICON missing: $type" }
        $copy=[IconNative]::CopyIcon($handle)
        try {
            $icon=[Drawing.Icon]::FromHandle($copy)
            $bitmap=$icon.ToBitmap()
            try {
                $bitmap.Save((Join-Path $Artifacts "window-icon-$type.png"),[Drawing.Imaging.ImageFormat]::Png)
                $checks += [ordered]@{ type=$type; width=$bitmap.Width; height=$bitmap.Height; hwndIconPresent=$true }
            } finally { $bitmap.Dispose() }
        } finally { [IconNative]::DestroyIcon($copy) | Out-Null }
    }
    $exeIcon=[Drawing.Icon]::ExtractAssociatedIcon($Exe)
    try { $bmp=$exeIcon.ToBitmap(); try { $bmp.Save((Join-Path $Artifacts 'exe-icon.png'),[Drawing.Imaging.ImageFormat]::Png) } finally { $bmp.Dispose() } }
    finally { $exeIcon.Dispose() }
    [ordered]@{success=$true;exe=$Exe;windowsIcons=$checks;notes='Actual native window small/big icons and executable icon extracted; original artwork retained'} |
        ConvertTo-Json -Depth 5 | Set-Content (Join-Path $Artifacts 'icon-verification.json') -Encoding UTF8
} finally {
    if ($p -and !$p.HasExited) { $p.CloseMainWindow() | Out-Null; $p.WaitForExit(5000) | Out-Null }
    $env:SCHAI_PYTHON=$oldPython
    $env:SCHAI_WORKSPACE=$oldWorkspace
    $env:SCHAI_SETTINGS_ROOT=$oldSettings
}
