[CmdletBinding()]
param(
    [string]$Destination = "",
    [string]$SourceZip = "",
    [string]$SourceExe = "",
    [switch]$Force
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
if ([string]::IsNullOrWhiteSpace($Destination)) {
    $Destination = Join-Path $repoRoot "tools\ffmpeg\win-x64"
}
elseif (-not [IO.Path]::IsPathRooted($Destination)) {
    $Destination = Join-Path $repoRoot $Destination
}

$downloadUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip"
$ffmpegPath = Join-Path $Destination "ffmpeg.exe"

function Test-PeMachineX64([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $reader = New-Object IO.BinaryReader($stream)
        if ($reader.ReadUInt16() -ne 0x5A4D) { return $false }
        $stream.Position = 0x3C
        $peOffset = $reader.ReadInt32()
        $stream.Position = $peOffset
        if ($reader.ReadUInt32() -ne 0x00004550) { return $false }
        return $reader.ReadUInt16() -eq 0x8664
    }
    finally {
        $stream.Dispose()
    }
}

function Get-FfmpegVersion([string]$Path) {
    $output = & $Path -version 2>&1
    $exitCode = $LASTEXITCODE
    $line = ($output | Select-Object -First 1)
    if ($exitCode -ne 0 -or [string]::IsNullOrWhiteSpace($line)) {
        throw "ffmpeg 无法运行：$Path"
    }
    if ($line -notmatch '^ffmpeg version ') {
        throw "ffmpeg 版本输出异常：$line"
    }
    return $line
}

if ((Test-Path -LiteralPath $ffmpegPath) -and -not $Force) {
    if (Test-PeMachineX64 $ffmpegPath) {
        try {
            $existingVersion = Get-FfmpegVersion $ffmpegPath
            $existingHash = (Get-FileHash -LiteralPath $ffmpegPath -Algorithm SHA256).Hash.ToLowerInvariant()
            "$existingHash  ffmpeg.exe" | Set-Content -LiteralPath (Join-Path $Destination "ffmpeg.sha256") -Encoding ascii
            Write-Host "已存在可用的 win-x64 FFmpeg：$ffmpegPath"
            Write-Host $existingVersion
            Write-Host "SHA256: $existingHash"
            exit 0
        }
        catch {
            Write-Warning "现有 FFmpeg 不可用，将重新获取：$($_.Exception.Message)"
        }
    }
    else {
        Write-Warning "现有 FFmpeg 不是 win-x64，将重新获取。"
    }
}

if (Test-Path -LiteralPath $Destination) {
    Remove-Item -LiteralPath $Destination -Recurse -Force
}
New-Item -ItemType Directory -Path $Destination -Force | Out-Null

$tempRoot = Join-Path $env:TEMP ("bili-ffmpeg-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    if (-not [string]::IsNullOrWhiteSpace($SourceExe)) {
        $resolvedSource = (Resolve-Path -LiteralPath $SourceExe).Path
        Copy-Item -LiteralPath $resolvedSource -Destination $ffmpegPath -Force
        Write-Host "使用本地 FFmpeg：$resolvedSource"
    }
    else {
        $zipPath = $SourceZip
        if ([string]::IsNullOrWhiteSpace($zipPath)) {
            $zipPath = Join-Path $tempRoot "ffmpeg.zip"
            Write-Host "下载 FFmpeg：$downloadUrl"
            Invoke-WebRequest -Uri $downloadUrl -OutFile $zipPath -UseBasicParsing
        }

        $extractDir = Join-Path $tempRoot "extract"
        Expand-Archive -LiteralPath $zipPath -DestinationPath $extractDir -Force
        $source = Get-ChildItem -Path $extractDir -Filter "ffmpeg.exe" -Recurse -File |
            Select-Object -First 1

        if ($null -eq $source) {
            throw "下载包中未找到 ffmpeg.exe。"
        }

        Copy-Item -LiteralPath $source.FullName -Destination $ffmpegPath -Force
    }

    if (-not (Test-Path -LiteralPath $ffmpegPath)) {
        throw "FFmpeg 获取失败：$ffmpegPath"
    }

    if (-not (Test-PeMachineX64 $ffmpegPath)) {
        throw "FFmpeg 不是 win-x64 可执行文件，拒绝打包。"
    }

    if ((Get-Item -LiteralPath $ffmpegPath).Length -lt 5MB) {
        throw "FFmpeg 文件大小异常，可能下载不完整。"
    }

    $versionLine = Get-FfmpegVersion $ffmpegPath
    $hash = (Get-FileHash -LiteralPath $ffmpegPath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  ffmpeg.exe" | Set-Content -LiteralPath (Join-Path $Destination "ffmpeg.sha256") -Encoding ascii

    Write-Host "FFmpeg 就绪：$ffmpegPath"
    Write-Host $versionLine
    Write-Host "SHA256: $hash"
}
finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}