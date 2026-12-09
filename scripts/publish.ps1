param(
    [string]$DotNet = "",
    [string]$Output = "dist\SCH-AI-Compact-Workbench"
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (!$DotNet) {
    $local = "D:\Evan\tools\dotnet\dotnet.exe"
    $DotNet = if (Test-Path $local) { $local } else { "dotnet" }
}
if (![IO.Path]::IsPathRooted($Output)) { $Output = Join-Path $root $Output }
# An existing release is never overwritten implicitly.
if (Test-Path $Output) { throw "发布目录已存在，请指定新的 -Output：$Output" }
& $DotNet publish (Join-Path $root "GUI\SCH-AI.Desktop\SchAi.Desktop.csproj") `
    -c Release -r win-x64 --self-contained true -o $Output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败" }
foreach ($relative in @("SchAi.Desktop.exe", "IO\Parser\schai_parser\__main__.py", "IO\Parser\requirements.txt", "IO\Scripts\extract_design.tcl")) {
    if (!(Test-Path (Join-Path $Output $relative))) { throw "发布缺少文件：$relative" }
}
if (!(Get-ChildItem (Join-Path $Output "Data\Templates\Checklist") -Filter *.xlsx)) { throw "发布缺少 Checklist 模板" }
Copy-Item (Join-Path $root "docs\开发文档.md") (Join-Path $Output "开发文档.md")
if (Test-Path (Join-Path $root "docs\正确性修复与验证.md")) {
    Copy-Item (Join-Path $root "docs\正确性修复与验证.md") (Join-Path $Output "正确性修复与验证.md")
}
Write-Host "发布完成：$(Join-Path $Output 'SchAi.Desktop.exe')"
if (Test-Path (Join-Path $root "docs\P0-P2闭环与Qiao图标.md")) {
    Copy-Item (Join-Path $root "docs\P0-P2闭环与Qiao图标.md") (Join-Path $Output "P0-P2闭环与Qiao图标.md")
}
Copy-Item (Join-Path $root "LICENSE") (Join-Path $Output "LICENSE")
if (Test-Path (Join-Path $root "docs\界面语言主题与背景.md")) {
    Copy-Item (Join-Path $root "docs\界面语言主题与背景.md") (Join-Path $Output "界面语言主题与背景.md")
}
if (Test-Path (Join-Path $root "docs\加固7-12与性能验证.md")) {
    Copy-Item (Join-Path $root "docs\加固7-12与性能验证.md") (Join-Path $Output "加固7-12与性能验证.md")
}
if (Test-Path (Join-Path $root "docs\架构总览.md")) {
    Copy-Item (Join-Path $root "docs\架构总览.md") (Join-Path $Output "架构总览.md")
}
