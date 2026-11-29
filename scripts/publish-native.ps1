[CmdletBinding()]
param(
    [string]$Version = "",
    [string]$OutputRoot = "",
    [switch]$SkipFfmpegFetch,
    [string]$FfmpegSourceExe = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$desktopProject = Join-Path $repoRoot "BiliExtractor.Desktop\BiliExtractor.Desktop.csproj"

if ([string]::IsNullOrWhiteSpace($Version)) {
    $projectText = Get-Content -LiteralPath $desktopProject -Raw
    if ($projectText -notmatch '<Version>([^<]+)</Version>') {
        throw "无法从 BiliExtractor.Desktop.csproj 读取 Version。"
    }
    $Version = $matches[1]
}

$Version = $Version.Trim().TrimStart('v')
if ($Version -notmatch '^\d+\.\d+\.\d+([-.+].*)?$') {
    throw "版本号格式不合法：$Version"
}

if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repoRoot "artifacts"
}
elseif (-not [IO.Path]::IsPathRooted($OutputRoot)) {
    $OutputRoot = Join-Path $repoRoot $OutputRoot
}

New-Item -ItemType Directory -Path $OutputRoot -Force | Out-Null

$packageName = "bili-extractor-native-$Version-win-x64"
$publishDir = Join-Path $OutputRoot $packageName
$zipPath = Join-Path $OutputRoot "$packageName.zip"

if (Test-Path -LiteralPath $publishDir) {
    Remove-Item -LiteralPath $publishDir -Recurse -Force
}

$ffmpegPath = Join-Path $repoRoot "tools\ffmpeg\win-x64\ffmpeg.exe"
if (-not $SkipFfmpegFetch) {
    $fetchArgs = @{ Destination = (Join-Path $repoRoot "tools\ffmpeg\win-x64") }
    if (-not [string]::IsNullOrWhiteSpace($FfmpegSourceExe)) {
        $fetchArgs.SourceExe = $FfmpegSourceExe
    }
    & (Join-Path $PSScriptRoot "fetch-ffmpeg.ps1") @fetchArgs
    if ($LASTEXITCODE -ne 0) {
        throw "FFmpeg 获取失败。"
    }
}

if (-not (Test-Path -LiteralPath $ffmpegPath)) {
    throw "缺少 FFmpeg：$ffmpegPath。请先运行 scripts/fetch-ffmpeg.ps1。"
}

Write-Host "发布原生桌面版：v$Version"
& dotnet publish $desktopProject `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:Version=$Version `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $publishDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 失败。"
}

$updaterProject = Join-Path $repoRoot "BiliExtractor.Updater\BiliExtractor.Updater.csproj"
$updaterDir = Join-Path $publishDir "updater"
Write-Host "发布更新器"
& dotnet publish $updaterProject `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $updaterDir
if ($LASTEXITCODE -ne 0) {
    throw "更新器发布失败。"
}

$debugFiles = Get-ChildItem -LiteralPath $publishDir -Recurse -File -Filter "*.pdb"
if ($debugFiles.Count -gt 0) {
    $debugFiles | Remove-Item -Force
}

$updaterExe = Join-Path $updaterDir "BiliExtractor.Updater.exe"
if (-not (Test-Path -LiteralPath $updaterExe)) {
    throw "发布产物缺少 updater/BiliExtractor.Updater.exe。"
}

$exePath = Join-Path $publishDir "BiliExtractor.Desktop.exe"
$bundledFfmpeg = Join-Path $publishDir "tools\ffmpeg\win-x64\ffmpeg.exe"

if (-not (Test-Path -LiteralPath $exePath)) {
    throw "发布产物缺少 BiliExtractor.Desktop.exe。"
}

if (-not (Test-Path -LiteralPath $bundledFfmpeg)) {
    throw "发布产物缺少 tools/ffmpeg/win-x64/ffmpeg.exe。"
}

if (Test-Path -LiteralPath (Join-Path $publishDir "node_modules")) {
    throw "发布产物包含 node_modules，拒绝打包。"
}

$versionOutput = & $bundledFfmpeg -version 2>&1
$ffmpegExitCode = $LASTEXITCODE
$versionLine = ($versionOutput | Select-Object -First 1)
if ($ffmpegExitCode -ne 0 -or $versionLine -notmatch '^ffmpeg version ') {
    throw "发布包内 FFmpeg 无法运行。"
}

if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}

$zipAttempt = 0
while ($true) {
    try {
        Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
        break
    }
    catch {
        $zipAttempt++
        if (Test-Path -LiteralPath $zipPath) {
            Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
        }
        if ($zipAttempt -ge 3) {
            throw
        }
        Write-Warning "压缩失败，可能被杀毒软件占用，2 秒后重试（$zipAttempt/3）：$($_.Exception.Message)"
        Start-Sleep -Seconds 2
    }
}

$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$sumFile = Join-Path $OutputRoot "SHA256SUMS-native.txt"
"$hash  $(Split-Path -Leaf $zipPath)" | Set-Content -LiteralPath $sumFile -Encoding ascii

$sizeMb = [math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 1)
Write-Host "发布目录：$publishDir"
Write-Host "ZIP：$zipPath ($sizeMb MB)"
Write-Host "SHA256：$hash"
Write-Host "FFmpeg：$versionLine"
Write-Host "校验文件：$sumFile"