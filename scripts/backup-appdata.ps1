[CmdletBinding()]
param(
    [string]$Destination = "",
    [switch]$RemoveSource
)

$ErrorActionPreference = "Stop"
$source = Join-Path $env:LOCALAPPDATA "BiliExtractor"

if (-not (Test-Path -LiteralPath $source)) {
    Write-Host "应用数据目录不存在，无需备份：$source"
    exit 0
}

if ([string]::IsNullOrWhiteSpace($Destination)) {
    $Destination = Join-Path $env:TEMP ("BiliExtractor-backup-" + [DateTime]::UtcNow.ToString("yyyyMMddHHmmss"))
}

if (Test-Path -LiteralPath $Destination) {
    throw "备份目标已存在，拒绝覆盖：$Destination"
}

New-Item -ItemType Directory -Path $Destination -Force | Out-Null

try {
    foreach ($item in Get-ChildItem -LiteralPath $source -Force) {
        Copy-Item -LiteralPath $item.FullName -Destination $Destination -Recurse -Force
    }
}
catch {
    throw "复制应用数据失败，已终止，不执行任何删除：$($_.Exception.Message)"
}

$sourceFiles = Get-ChildItem -LiteralPath $source -Recurse -File
$backupFiles = Get-ChildItem -LiteralPath $Destination -Recurse -File

if ($sourceFiles.Count -ne $backupFiles.Count) {
    throw "备份文件数量不一致（源 $($sourceFiles.Count)，备份 $($backupFiles.Count)），已终止。"
}

foreach ($file in $sourceFiles) {
    $relative = $file.FullName.Substring($source.Length).TrimStart('\', '/')
    $backupPath = Join-Path $Destination $relative
    if (-not (Test-Path -LiteralPath $backupPath)) {
        throw "备份缺少文件：$relative，已终止。"
    }

    $sourceHash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    $backupHash = (Get-FileHash -LiteralPath $backupPath -Algorithm SHA256).Hash
    if ($sourceHash -ne $backupHash) {
        throw "备份校验失败：$relative，已终止。"
    }
}

Write-Host "备份完成并校验通过：$Destination"
Write-Host "文件数：$($backupFiles.Count)"

if ($RemoveSource) {
    Remove-Item -LiteralPath $source -Recurse -Force
    Write-Host "已按 -RemoveSource 删除原应用数据目录。"
}