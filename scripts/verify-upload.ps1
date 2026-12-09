<#
.SYNOPSIS
    校验仓库内容是否符合"仅代码上传"要求（见 docs/上传文件要求.md）。

.DESCRIPTION
    检查已跟踪文件（-Scope Head）或已暂存文件（-Scope Index）：
      1. 路径是否落在禁止目录（dist/、bin/、obj/、.venv/、Data/Samples/ 等）；
      2. 扩展名是否属于允许上传的源码 / 配置 / 文本类型；
      3. 单文件体积是否超过上限（默认 1 MB）；
      4. 文本文件是否包含疑似密钥 / 令牌。
    有违规时以退出码 1 结束，可直接用于本地提交前检查与 CI。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/verify-upload.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/verify-upload.ps1 -Scope Index
#>
[CmdletBinding()]
param(
    [ValidateSet('Head', 'Index')]
    [string]$Scope = 'Head',

    [int]$MaxFileKB = 1024,

    [int]$MaxRepoMB = 50
)

$ErrorActionPreference = 'Stop'

# 允许上传的文本类扩展名（源码 / 工程 / 配置 / 文档）
$allowedExtensions = @(
    '.cs', '.xaml', '.csproj', '.props', '.targets', '.slnx', '.sln',
    '.xml', '.json', '.yml', '.yaml', '.toml', '.cfg', '.ini',
    '.ps1', '.psm1', '.psd1', '.py', '.tcl', '.sh', '.bat', '.cmd',
    '.txt', '.md', '.rst',
    '.gitignore', '.gitattributes', '.editorconfig'
)

# 允许入库的二进制资源（仅限构建必需、体积很小的文件，需在文档中登记）
$allowedBinaryPaths = @(
    'GUI/SCH-AI.Desktop/Assets/Qiao_Sch.ico'
)

# 无扩展名但必须入库的文件
$allowedNoExtension = @(
    'LICENSE', 'NOTICE', 'AUTHORS', 'CONTRIBUTORS', 'COPYING', 'Makefile', 'Dockerfile'
)

# 禁止上传的目录名（出现在任意层级都算违规，如 bin/、obj/、.venv/）
$forbiddenDirNames = @(
    'bin', 'obj', 'dist', 'build', 'artifacts', 'testresults',
    '.vs', '.idea', '.vscode', 'node_modules',
    '.venv', 'venv', 'workspaces', '__pycache__',
    '.pytest_cache', '.mypy_cache', '.ruff_cache', '.tox'
)

# 禁止上传的根级目录（只匹配仓库根目录下的这些目录，避免误伤同名源码目录）
$forbiddenRootPrefixes = @(
    '/checklist/',
    '/data/samples/',
    '/data/templates/',
    '/circuit schematic/'
)

# 仅对这些扩展名做密钥扫描，避免误读二进制
$textExtensions = @(
    '.cs', '.xaml', '.csproj', '.props', '.targets', '.slnx',
    '.xml', '.json', '.yml', '.yaml', '.toml', '.cfg', '.ini',
    '.ps1', '.psm1', '.py', '.tcl', '.sh', '.bat', '.cmd',
    '.txt', '.md', '.rst', '.gitignore', '.editorconfig'
)

# 疑似凭据特征（尽量收紧，只匹配"键 = 值"形式的真实密钥）
$secretPatterns = @(
    @{ Name = '私钥块'; Regex = 'BEGIN[ \t]+(?:RSA|OPENSSH|EC|DSA|PGP)?[ \t]*PRIVATE KEY' },
    @{ Name = 'GitHub Token'; Regex = 'gh[pousr]_[A-Za-z0-9]{30,}' },
    @{ Name = 'AWS Access Key'; Regex = 'AKIA[0-9A-Z]{16}' },
    @{ Name = 'JWT'; Regex = 'eyJ[A-Za-z0-9_\-]{16,}\.[A-Za-z0-9_\-]{16,}\.[A-Za-z0-9_\-]{8,}' },
    @{ Name = '疑似密钥赋值'; Regex = '(?i)(api[_-]?key|client[_-]?secret|access[_-]?token|auth[_-]?token|password|passwd|account[_-]?key)\s*[:=]\s*["''][^"''\s]{12,}["'']' }
)

function Test-ForbiddenPath {
    param([string]$Path)
    $probe = '/' + $Path.ToLowerInvariant().Replace('\', '/')
    foreach ($prefix in $forbiddenRootPrefixes) {
        if ($probe.StartsWith($prefix)) { return $prefix.Trim('/') + '/' }
    }
    foreach ($segment in ($probe.Trim('/') -split '/')) {
        if ($forbiddenDirNames -contains $segment) { return $segment + '/' }
    }
    return $null
}

function Get-FileSizeBytes {
    param([string]$Path)
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        return (Get-Item -LiteralPath $Path).Length
    }
    return 0
}

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $gitPrefix = @('-c', 'core.quotepath=false')
    if ($Scope -eq 'Index') {
        $files = @(& git @gitPrefix diff --cached --name-only --diff-filter=ACMR)
    }
    else {
        $files = @(& git @gitPrefix ls-files)
    }

    $files = @($files | Where-Object { $_ -and $_.Trim().Length -gt 0 })
    if ($files.Count -eq 0) {
        Write-Host "[upload-policy] 没有需要校验的文件（Scope=$Scope）。"
        exit 0
    }

    $violations = New-Object System.Collections.Generic.List[string]
    $totalBytes = [long]0
    $largest = @{ Path = ''; Bytes = 0 }

    foreach ($file in $files) {
        $normalized = $file.Replace('\', '/')
        $bytes = Get-FileSizeBytes -Path $file
        $totalBytes += $bytes
        if ($bytes -gt $largest.Bytes) { $largest = @{ Path = $normalized; Bytes = $bytes } }

        $forbidden = Test-ForbiddenPath -Path $normalized
        if ($forbidden) {
            $violations.Add("禁止目录：$normalized（命中 $forbidden）")
            continue
        }

        $isAllowedBinary = $false
        foreach ($allowed in $allowedBinaryPaths) {
            if ($normalized.Equals($allowed, [System.StringComparison]::OrdinalIgnoreCase)) { $isAllowedBinary = $true }
        }

        $name = [System.IO.Path]::GetFileName($normalized)
        $ext = [System.IO.Path]::GetExtension($name).ToLowerInvariant()
        $isAllowedExtension = $allowedExtensions -contains $ext
        $isAllowedName = $allowedNoExtension -contains $name

        if (-not ($isAllowedExtension -or $isAllowedName -or $isAllowedBinary)) {
            $violations.Add("非代码文件：$normalized（扩展名 '$ext' 不在允许清单）")
            continue
        }

        if ($bytes -gt ($MaxFileKB * 1KB)) {
            $violations.Add(("文件过大：{0}（{1:N0} KB > {2} KB）" -f $normalized, ($bytes / 1KB), $MaxFileKB))
        }

        if (-not $isAllowedBinary -and $textExtensions -contains $ext) {
            $content = Get-Content -LiteralPath $file -Raw -ErrorAction SilentlyContinue
            if ($content) {
                foreach ($pattern in $secretPatterns) {
                    if ($content -match $pattern.Regex) {
                        $violations.Add("疑似凭据：$normalized（$($pattern.Name)）")
                    }
                }
            }
        }
    }

    $totalMB = [math]::Round($totalBytes / 1MB, 2)
    Write-Host ("[upload-policy] Scope={0} 文件={1} 总计={2} MB 最大={3}（{4:N0} KB）" -f `
        $Scope, $files.Count, $totalMB, $largest.Path, ($largest.Bytes / 1KB))

    if ($totalMB -gt $MaxRepoMB) {
        $violations.Add(("仓库体积超限：{0} MB > {1} MB" -f $totalMB, $MaxRepoMB))
    }

    if ($violations.Count -eq 0) {
        Write-Host '[upload-policy] 通过：仅代码与允许的文本文档，无超限、无疑似凭据。'
        exit 0
    }

    Write-Host "[upload-policy] 发现 $($violations.Count) 项违规：" -ForegroundColor Red
    foreach ($v in $violations) { Write-Host "  - $v" -ForegroundColor Red }
    Write-Host '[upload-policy] 处理方式见 docs/上传文件要求.md。' -ForegroundColor Yellow
    exit 1
}
finally {
    Pop-Location
}
